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
    /// PR6 修复：派发模型由"全局单队列"改为"每观察者独立队列"——
    /// 1. 每个观察者拥有独立有界配额（4096 帧）与独立消费任务，慢消费者只阻塞自己；
    /// 2. 队列溢出只丢弃该观察者的帧，不再因某一慢消费者让整条链路丢帧；
    /// 3. 观察者内部保持 FIFO（报文与状态通知共用同一队列），逐条异常隔离；
    /// 4. 写时复制观察者快照，通知路径零分配；
    /// 5. 释放时取消并回收所有消费任务，<see cref="DisposeAsync"/> 有界等待不阻塞 UI。
    /// </para>
    /// </summary>
    public sealed class CanMessageSubject : IDisposable, IAsyncDisposable
    {
        /// <summary>单观察者派发队列容量上限（背压阈值）</summary>
        private const int MaxDispatchQueue = 4096;

        /// <summary>单批派发条数：降低高负载下的批循环与唤醒开销</summary>
        private const int DispatchBatchSize = 256;

        // 单一写锁覆盖订阅变更和快照发布；派发路径不持锁。
        private readonly object _subscriptions = new();
        private readonly Dictionary<string, ObserverState> _observers = new();

        /// <summary>
        /// 观察者快照（写时复制）：仅在 Attach/Detach/Clear 变更字典时重建；
        /// 通知路径只读迭代此数组（foreach 数组无枚举器分配）。
        /// </summary>
        private ObserverState[] _observerSnapshot = Array.Empty<ObserverState>();

        private readonly ILogService? _log;
        private int _disposed;

        /// <summary>任观察者队列满时累计丢弃的消息数；状态通知不因限额丢弃。</summary>
        private long _droppedCount;

        /// <summary>
        /// 按观察者累计丢弃条目数（键 = ObserverId）。队列满时同一条目先计入全局
        /// <see cref="_droppedCount"/> 再计入对应观察者，便于识别是哪个消费者拖慢。
        /// </summary>
        private readonly ConcurrentDictionary<string, long> _observerDrops = new();

        /// <summary>累计丢弃条目数（丢弃可观测）。</summary>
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

        /// <summary>单观察者的派发状态：队列 + 消费任务 + 待派发计数（仅报文计入配额）。</summary>
        private sealed class ObserverState
        {
            public ObserverState(ICanMessageObserver observer) => Observer = observer;

            public ICanMessageObserver Observer { get; }

            public Channel<DispatchItem> Queue { get; } = Channel.CreateUnbounded<DispatchItem>(
                new UnboundedChannelOptions { SingleReader = true, SingleWriter = false, AllowSynchronousContinuations = false });

            public CancellationTokenSource Cts { get; } = new();

            public Task Pump { get; set; } = Task.CompletedTask;

            /// <summary>该观察者待派发的报文数（不含状态通知）。</summary>
            public int QueuedMessages;
        }

        public int ObserverCount => Volatile.Read(ref _observerSnapshot).Length;

        /// <summary>当前待派发报文数（各观察者之和，背压观测用）。</summary>
        public int PendingCount
        {
            get
            {
                int total = 0;
                foreach (var state in Volatile.Read(ref _observerSnapshot))
                    total += Volatile.Read(ref state.QueuedMessages);
                return total;
            }
        }

        /// <summary>无参构造（向后兼容单测 / 老调用方，无日志能力，观察者异常静默）</summary>
        public CanMessageSubject() : this(null) { }

        /// <summary>注入构造（生产环境使用）</summary>
        /// <param name="log">日志服务，可空；为 null 时不输出（仅单测/无 DI 场景）</param>
        public CanMessageSubject(ILogService? log) => _log = log;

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

        /// <summary>注册观察者。同一 ObserverId 重复注册会覆盖旧实例（旧实例队列立即停止）。</summary>
        public void Attach(ICanMessageObserver observer)
        {
            if (observer == null) throw new ArgumentNullException(nameof(observer));
            var id = observer.ObserverId;
            ObserverState? replaced;
            var state = new ObserverState(observer);

            lock (_subscriptions)
            {
                if (Volatile.Read(ref _disposed) != 0)
                    throw new ObjectDisposedException(nameof(CanMessageSubject));

                _observers.TryGetValue(id, out replaced);
                _observers[id] = state;
                state.Pump = Task.Run(() => AsyncRunObserverPump(state));
                RebuildSnapshot();
            }

            if (replaced != null)
                StopObserver(replaced);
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
                if (!_observers.Remove(observerId, out var state)) return;
                _observerDrops.TryRemove(observerId, out _);
                RebuildSnapshot();
                StopObserver(state);
            }
        }

        /// <summary>清空所有观察者（不停止主题本身，可继续 Attach）。</summary>
        public void Clear() => ClearCore();

        /// <summary>
        /// 写时复制：从字典重建观察者快照数组（仅注册/注销/清空时调用）。
        /// 字典是唯一事实源，重建总是读取当前字典状态，并发变更下最终快照收敛一致。
        /// </summary>
        private void RebuildSnapshot()
        {
            Volatile.Write(ref _observerSnapshot, _observers.Values.ToArray());
        }

        /// <summary>向所有已注册的观察者通知报文接收事件（各自入队，互不影响）。</summary>
        public void NotifyMessageReceived(object sender, CanMessage message)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            foreach (var state in Volatile.Read(ref _observerSnapshot))
                Enqueue(new DispatchItem(sender, state.Observer, IsMessage: true, Message: message, Status: null), state);
        }

        /// <summary>向所有已注册的观察者通知通道状态变更（各自入队，互不影响）。</summary>
        public void NotifyChannelStatus(object sender, ChannelStatusInfo status)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            foreach (var state in Volatile.Read(ref _observerSnapshot))
                Enqueue(new DispatchItem(sender, state.Observer, IsMessage: false, Message: null, Status: status), state);
        }

        /// <summary>入队派发条目；仅报文计入配额，队列满时只丢弃该观察者的新帧并限频告警。</summary>
        private void Enqueue(in DispatchItem item, ObserverState state)
        {
            if (item.IsMessage &&
                Interlocked.Increment(ref state.QueuedMessages) > MaxDispatchQueue)
            {
                Interlocked.Decrement(ref state.QueuedMessages);
                RecordDrop(state.Observer.ObserverId);
                return;
            }

            if (!state.Queue.Writer.TryWrite(item) && item.IsMessage)
                Interlocked.Decrement(ref state.QueuedMessages);
        }

        private void RecordDrop(string observerId)
        {
            long total = Interlocked.Increment(ref _droppedCount);
            long observerTotal = _observerDrops.AddOrUpdate(
                observerId, 1, static (_, current) => current + 1);

            // 限频：满载时逐帧 Warn 会放大日志 I/O，只保留首次与每 1000 条一次
            if (total == 1 || total % 1000 == 0)
                _log?.Warn($"[CanMessageSubject] 观察者 '{observerId}' 派发队列已满，丢弃新帧（该观察者累计 {observerTotal}，全局累计 {total}）");
        }

        /// <summary>
        /// 单观察者派发循环：批量取出 → 逐条派发（异常隔离）→ 清空批次。
        /// 该观察者内部 FIFO 顺序保证；其阻塞不会影响其它观察者的消费任务。
        /// </summary>
        private async Task AsyncRunObserverPump(ObserverState state)
        {
            var batch = new List<DispatchItem>(DispatchBatchSize);
            try
            {
                await foreach (var item in state.Queue.Reader.ReadAllAsync(state.Cts.Token))
                {
                    batch.Add(item);
                    while (batch.Count < DispatchBatchSize && state.Queue.Reader.TryRead(out var more))
                        batch.Add(more);

                    foreach (var i in batch)
                    {
                        if (i.IsMessage) Interlocked.Decrement(ref state.QueuedMessages);
                        try
                        {
                            if (i.IsMessage)
                                i.Observer.OnMessageReceived(i.Sender, i.Message!);
                            else
                                i.Observer.OnChannelStatusChanged(i.Sender, i.Status!);
                        }
                        catch (Exception ex)
                        {
                            // 异常隔离：该观察者的单条回调异常不影响其后续条目，更不影响其它观察者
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
                _log?.Error(ex, $"[CanMessageSubject] 观察者 '{state.Observer.ObserverId}' 派发循环异常退出");
            }
            finally
            {
                state.Queue.Writer.TryComplete();
                state.Cts.Dispose();
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            var pumps = ClearCore();
            try
            {
                if (pumps.Length > 0)
                    Task.WaitAll(pumps, TimeSpan.FromSeconds(3));
            }
            catch (AggregateException) { /* 派发任务异常已由任务侧观察，释放路径不外抛（AGENTS §5.2.1-1）*/ }
            catch (ObjectDisposedException) { }
        }

        /// <summary>
        /// 异步释放：与 <see cref="Dispose"/> 语义一致，但用 <see cref="Task.WaitAsync(TimeSpan)"/>
        /// 等待消费任务退出，不阻塞调用线程（适用于 UI 线程关闭/切驱动等场景）。幂等。
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            var pumps = ClearCore();
            if (pumps.Length == 0) return;

            try
            {
                await Task.WhenAll(pumps).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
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

        /// <summary>清空观察者并停止其消费任务，返回待等待的消费任务列表。</summary>
        private Task[] ClearCore()
        {
            lock (_subscriptions)
            {
                var states = _observers.Values.ToArray();
                foreach (var state in states)
                    StopObserver(state);

                _observers.Clear();
                _observerDrops.Clear();
                RebuildSnapshot();

                return states.Select(s => s.Pump).Where(p => p != null).ToArray()!;
            }
        }

        /// <summary>停止单个观察者的消费任务：取消 → 关闭写入端。</summary>
        private static void StopObserver(ObserverState state)
        {
            try { state.Cts.Cancel(); } catch (ObjectDisposedException) { } // CTS 已释放（AGENTS §5.2.1-2）
            state.Queue.Writer.TryComplete();
        }
    }
}
