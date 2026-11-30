using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Allinone.Services;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Can.Observer
{
    /// <summary>
    /// CAN 消息主题（观察者模式中的 Subject）。
    /// 线程安全，管理观察者注册/注销和批量通知。
    /// <para>
    /// P1-16 修复：派发模型重构——
    /// 1. <b>写时复制观察者列表</b>：Attach/Detach 时重建快照数组，通知路径迭代零分配（不再每帧 Values.ToArray()）；
    /// 2. <b>单消费者批量派发</b>：报文限额 4096，控制通知共享 FIFO 但不占报文限额——
    ///    消除"每帧每观察者一个 QueueUserWorkItem"的线程池洪泛/无界排队/乱序问题；
    /// 3. <b>背压显式化</b>：队列满时丢弃新帧 + Warn（消费者过慢不再无限积压）；
    ///    同时按观察者累计丢弃条目数（<see cref="GetDroppedCount"/>），便于定位是哪个消费者拖慢；
    /// 4. 观察者异常隔离保留（消费循环内逐条 try-catch）；
    /// 5. 释放支持 <see cref="DisposeAsync"/>（有界异步等待），避免关闭路径阻塞 UI 线程。
    /// </para>
    /// 修复 P2-1：_disposed 改为 int + Interlocked 模式；Attach 在 Dispose 后调用抛出 ObjectDisposedException；
    /// Notify 方法在 Dispose 后不再入队（返回），不再接受新观察者。
    /// </summary>
    public sealed class CanMessageSubject : IDisposable, IAsyncDisposable
    {
        /// <summary>派发队列容量上限（背压阈值）</summary>
        private const int MaxDispatchQueue = 4096;

        /// <summary>单批派发条数（P1-4：64→256，降低高负载下的批循环与唤醒开销）</summary>
        private const int DispatchBatchSize = 256;

        // 单一写锁覆盖订阅变更和快照发布；派发路径不持锁。
        private readonly object _subscriptions = new();
        private readonly Dictionary<string, ICanMessageObserver> _observers = new();
        private int _queuedMessages;

        /// <summary>
        /// 观察者快照（写时复制）：仅在 Attach/Detach/Clear 变更字典时重建；
        /// 通知路径只读迭代此数组（foreach 数组无枚举器分配），实现每帧零分配。
        /// </summary>
        private ICanMessageObserver[] _observerSnapshot = Array.Empty<ICanMessageObserver>();

        private readonly ILogService? _log;
        private readonly Channel<DispatchItem> _dispatchChannel;
        private readonly CancellationTokenSource _dispatchCts = new();
        private readonly Task _dispatchTask;
        private int _disposed;

        /// <summary>报文配额耗尽时累计丢弃的消息数；状态通知不因该限额丢弃。</summary>
        private long _droppedCount;

        /// <summary>
        /// 按观察者累计丢弃条目数（键 = ObserverId）。队列满时同一条目会先计入全局
        /// <see cref="_droppedCount"/> 再计入对应观察者，便于识别是哪个消费者拖慢派发。
        /// </summary>
        private readonly ConcurrentDictionary<string, long> _observerDrops = new();

        /// <summary>累计丢弃条目数（阶段 1：丢弃可观测）。</summary>
        public long DroppedCount => Interlocked.Read(ref _droppedCount);

        /// <summary>读取指定观察者累计被丢弃的派发条目数；未注册或无丢弃返回 0。</summary>
        public long GetDroppedCount(string observerId)
            => !string.IsNullOrEmpty(observerId) && _observerDrops.TryGetValue(observerId, out var count)
                ? count
                : 0;

        /// <summary>当前各观察者累计丢弃条目的快照（排障用；避免外部持有内部字典）。</summary>
        public IReadOnlyDictionary<string, long> GetDroppedCounters()
        {
            var snapshot = new Dictionary<string, long>(_observerDrops.Count, StringComparer.Ordinal);
            foreach (var pair in _observerDrops)
                snapshot[pair.Key] = pair.Value;
            return snapshot;
        }

        /// <summary>派发条目（不可变值类型：发送者 + 观察者 + 事件载荷）。</summary>
        private readonly record struct DispatchItem(
            object Sender, ICanMessageObserver Observer,
            bool IsMessage, CanMessage? Message, ChannelStatusInfo? Status);

        public int ObserverCount => Volatile.Read(ref _observerSnapshot).Length;

        /// <summary>当前待派发条目数（背压观测用）。</summary>
        public int PendingCount => _dispatchChannel.Reader.Count;

        /// <summary>无参构造（向后兼容单测 / 老调用方，无日志能力，观察者异常静默）</summary>
        public CanMessageSubject() : this(null) { }

        /// <summary>注入构造（生产环境使用）</summary>
        /// <param name="log">日志服务，可空；为 null 时不输出（仅单测/无 DI 场景）</param>
        public CanMessageSubject(ILogService? log)
        {
            _log = log;
            // 报文单独计容量，低频控制通知不占其配额；共用 FIFO 保持两者顺序。
            _dispatchChannel = Channel.CreateUnbounded<DispatchItem>();
            _dispatchTask = Task.Run(RunDispatchLoopAsync);
        }

        /// <summary>
        /// 统一日志处理（规则 6.4）：无日志实例（单测/无 DI 场景）时静默，不走 Trace/Debug 直打。
        /// </summary>
        private void LogObserverError(string observerId, string operation, Exception ex)
        {
            if (_log != null)
            {
                try { _log.Error(ex, $"Observer '{observerId}' {operation} 异常"); }
                catch (Exception) { } // 日志兜底：故障源即日志通道自身，无日志可写（AGENTS §5.2.1-4）
            }
        }

        /// <summary>注册观察者。同一 ObserverId 重复注册会覆盖旧实例。</summary>
        public void Attach(ICanMessageObserver observer)
        {
            if (observer == null) throw new ArgumentNullException(nameof(observer));
            var id = observer.ObserverId;
            lock (_subscriptions)
            {
                if (Volatile.Read(ref _disposed) != 0)
                    throw new ObjectDisposedException(nameof(CanMessageSubject));
                _observers[id] = observer;
                RebuildSnapshot();
            }
        }

        /// <summary>注销指定观察者。</summary>
        public void Detach(ICanMessageObserver observer)
        {
            if (observer == null) return;
            Detach(observer.ObserverId);
        }

        /// <summary>根据 ObserverId 注销观察者。</summary>
        public void Detach(string observerId)
        {
            if (string.IsNullOrEmpty(observerId)) return;
            lock (_subscriptions)
            {
                if (!_observers.Remove(observerId)) return;
                _observerDrops.TryRemove(observerId, out _);
                RebuildSnapshot();
            }
        }

        /// <summary>清空所有观察者。</summary>
        public void Clear()
        {
            lock (_subscriptions)
            {
                _observers.Clear();
                _observerDrops.Clear();
                RebuildSnapshot();
            }
        }

        /// <summary>
        /// 写时复制：从字典重建观察者快照数组（仅注册/注销/清空时调用）。
        /// 字典是唯一事实源，重建总是读取当前字典状态，并发变更下最终快照收敛一致。
        /// </summary>
        private void RebuildSnapshot()
        {
            Volatile.Write(ref _observerSnapshot, _observers.Values.ToArray());
        }

        /// <summary>
        /// 向所有已注册的观察者通知报文接收事件（P1-16：入队由单消费者批量派发）。
        /// </summary>
        public void NotifyMessageReceived(object sender, CanMessage message)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            // P1-16：写时复制快照——通知路径只读迭代，零分配（不再每帧 Values.ToArray()）
            foreach (var observer in Volatile.Read(ref _observerSnapshot))
            {
                Enqueue(new DispatchItem(sender, observer, IsMessage: true, Message: message, Status: null));
            }
        }

        /// <summary>
        /// 向所有已注册的观察者通知通道状态变更（P1-16：入队由单消费者批量派发）。
        /// </summary>
        public void NotifyChannelStatus(object sender, ChannelStatusInfo status)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            // P1-16：写时复制快照——通知路径只读迭代，零分配（不再每帧 Values.ToArray()）
            foreach (var observer in Volatile.Read(ref _observerSnapshot))
            {
                Enqueue(new DispatchItem(sender, observer, IsMessage: false, Message: null, Status: status));
            }
        }

        /// <summary>入队派发条目；队列满（消费者过慢）时丢弃新帧并限频告警。</summary>
        private void Enqueue(DispatchItem item)
        {
            if (!item.IsMessage)
            {
                _dispatchChannel.Writer.TryWrite(item);
                return;
            }
            if (Interlocked.Increment(ref _queuedMessages) > MaxDispatchQueue || !_dispatchChannel.Writer.TryWrite(item))
            {
                Interlocked.Decrement(ref _queuedMessages);
                long total = Interlocked.Increment(ref _droppedCount);
                long observerTotal = _observerDrops.AddOrUpdate(
                    item.Observer.ObserverId, 1, static (_, current) => current + 1);
                // 限频：满载时逐帧 Warn 会放大日志 I/O，只保留首次与每 1000 条一次
                if (total == 1 || total % 1000 == 0)
                    _log?.Warn($"[CanMessageSubject] 派发队列已满，丢弃新帧（累计 {total}，观察者 '{item.Observer.ObserverId}' 累计 {observerTotal}）");
            }
        }

        /// <summary>
        /// 单消费者派发循环：批量取出 → 逐条派发（异常隔离）→ 清空批次。
        /// 同一队列内 FIFO 顺序保证（不再乱序）；线程池不再被每帧每观察者洪泛。
        /// </summary>
        private async Task RunDispatchLoopAsync()
        {
            var batch = new List<DispatchItem>(DispatchBatchSize);
            try
            {
                await foreach (var item in _dispatchChannel.Reader.ReadAllAsync(_dispatchCts.Token))
                {
                    batch.Add(item);
                    // 批量 drain：一次取满一批，减少循环次数
                    while (batch.Count < DispatchBatchSize && _dispatchChannel.Reader.TryRead(out var more))
                        batch.Add(more);

                    foreach (var i in batch)
                    {
                        if (i.IsMessage) Interlocked.Decrement(ref _queuedMessages);
                        try
                        {
                            if (i.IsMessage)
                                i.Observer.OnMessageReceived(i.Sender, i.Message!);
                            else
                                i.Observer.OnChannelStatusChanged(i.Sender, i.Status!);
                        }
                        catch (Exception ex)
                        {
                            // P1-16：异常隔离保留——单个观察者异常不影响同批其他观察者
                            LogObserverError(i.Observer.ObserverId,
                                i.IsMessage ? "OnMessageReceived" : "OnChannelStatusChanged", ex);
                        }
                    }
                    batch.Clear();
                }
            }
            catch (OperationCanceledException) { /* 正常停止 */ }
            catch (Exception ex)
            {
                _log?.Error(ex, "[CanMessageSubject] 派发循环异常退出");
            }
            finally
            {
                _dispatchChannel.Writer.TryComplete();
                _dispatchCts.Dispose();
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Clear();
            StopDispatchLoop();
            // 停止派发循环：取消 → 完成写入端 → 带超时等待消费任务退出
            try
            {
                _dispatchTask.Wait(TimeSpan.FromSeconds(3));
            }
            catch (AggregateException) { /* 派发任务异常已由任务侧观察，释放路径不外抛（AGENTS §5.2.1-1）*/ }
            catch (ObjectDisposedException) { }
        }

        /// <summary>
        /// 异步释放：与 <see cref="Dispose"/> 语义一致，但用 <see cref="Task.WaitAsync(TimeSpan)"/>
        /// 等待派发循环退出，不阻塞调用线程（适用于 UI 线程关闭/切驱动等场景）。
        /// 超时后放弃等待，由进程结束回收；幂等。
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Clear();
            StopDispatchLoop();
            try
            {
                await _dispatchTask.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                _log?.Warn("[CanMessageSubject] 异步释放等待派发循环超时（3s），已放弃等待");
            }
            catch (OperationCanceledException) { /* 取消属正常停止 */ }
            catch (Exception ex)
            {
                // 释放路径不外抛（AGENTS §5.2.1-1）；日志自身失败也不影响关闭
                try { _log?.Error(ex, "[CanMessageSubject] 异步释放异常"); }
                catch (Exception) { }
            }
        }

        /// <summary>停止派发循环：取消消费任务并关闭写入端。</summary>
        private void StopDispatchLoop()
        {
            try { _dispatchCts.Cancel(); } catch (ObjectDisposedException) { } // CTS 已释放（AGENTS §5.2.1-2）
            _dispatchChannel.Writer.TryComplete();
        }
    }
}
