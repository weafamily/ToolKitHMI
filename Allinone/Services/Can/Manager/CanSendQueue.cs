using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Allinone.Services;
using Allinone.Services.Can.Common;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Can.Manager
{
    /// <summary>
    /// CAN 发送队列（有界、分级、显式淘汰、条目生命周期完整管理）。P0-3 / P1-5。
    /// <para>
    /// P1-5：发送队列分级——高优先级（手动/诊断/UDS）走独立保留通道，不会被周期帧洪峰淘汰；
    /// 普通/低优先级共用主通道，容量与既有 <see cref="MaxCapacity"/> 保持一致。
    /// 高优先级通道满时返回 <see cref="CanSendStatus.QueueFull"/>，不静默丢弃。
    /// </para>
    /// <para>
    /// 契约：任何被本队列接收的条目，其 <see cref="TaskCompletionSource{TResult}"/> 必定被完成——
    /// 正常消费完成 / 显式淘汰（TrySetResult(false)）/ 排空（TrySetCanceled()），
    /// 不存在"数据结构静默丢弃导致调用方永久挂起"的路径。
    /// </para>
    /// </summary>
    public sealed class CanSendQueue : IDisposable
    {
        /// <summary>普通/低优先级主通道容量上限（与 AGENTS.md §9.1 保持一致）</summary>
        public const int MaxCapacity = 1000;

        /// <summary>高优先级保留通道容量（独立于主通道，防止周期帧占满后淘汰诊断帧）</summary>
        public const int HighPriorityCapacity = 100;

        private readonly Channel<SendEntry> _mainChannel;
        private readonly Channel<SendEntry> _highChannel;
        private readonly SendQueueEvictionPolicy _policy;
        private readonly ILogService? _log;
        private readonly SemaphoreSlim _signal = new(0, int.MaxValue);
        /// <summary>是否有未被消费端取走的唤醒令牌（0/1）。用于合并唤醒，避免令牌随报文数累积。</summary>
        private int _signalPending;
        private int _disposed; // 0=未释放, 1=已释放（Interlocked 原子）
        private long _evictedCount;

        /// <summary>当前积压数量（监控用，含高优先级通道）</summary>
        public int Count => _mainChannel.Reader.Count + _highChannel.Reader.Count;

        /// <summary>因主通道满被淘汰的条目累计数（DropOldest）。</summary>
        public long EvictedCount => Interlocked.Read(ref _evictedCount);

        /// <summary>创建有界发送队列。</summary>
        /// <param name="log">日志服务（可为 null）</param>
        /// <param name="policy">主通道满队列时的淘汰策略，默认丢弃最旧条目</param>
        public CanSendQueue(ILogService? log = null, SendQueueEvictionPolicy policy = SendQueueEvictionPolicy.DropOldest)
        {
            _log = log;
            _policy = policy;
            _mainChannel = Channel.CreateBounded<SendEntry>(new BoundedChannelOptions(MaxCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait
            });
            _highChannel = Channel.CreateBounded<SendEntry>(new BoundedChannelOptions(HighPriorityCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait
            });
        }

        /// <summary>
        /// 入队报文并返回本条目完成信号。
        /// </summary>
        public bool TryEnqueue(CanMessage message, out Task<CanSendResult> completion)
            => TryEnqueue(message, CanSendOptions.Default, out completion);

        /// <summary>
        /// 入队报文（携带发送选项）并返回本条目完成信号。
        /// <para>
        /// High：进入独立保留通道；满时立即完成 QueueFull，不淘汰已有条目。<br/>
        /// Normal/Low：进入主通道；DropOldest → 弹出最旧条目并完成其 TCS(QueueEvicted) + Warn；
        /// RejectNew → 本条目立即完成 QueueFull 并返回 false。
        /// </para>
        /// 返回 true 表示报文已进入队列（不等同于硬件发送成功）。
        /// </summary>
        public bool TryEnqueue(CanMessage message, CanSendOptions options, out Task<CanSendResult> completion)
        {
            var entry = new SendEntry(message, options,
                new TaskCompletionSource<CanSendResult>(TaskCreationOptions.RunContinuationsAsynchronously));
            completion = entry.Tcs.Task;
            return TryEnqueue(entry);
        }

        internal bool TryEnqueue(SendEntry entry)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                // 队列已释放：立即完成，保证调用方不悬挂
                entry.Tcs.TrySetResult(CanSendResult.Fail(
                    CanSendStatus.QueueClosed, "发送队列已关闭"));
                return false;
            }

            bool isHigh = entry.Options.Priority == CanSendPriority.High;

            if (!isHigh && _policy == SendQueueEvictionPolicy.DropOldest)
                EvictOldestIfFull();

            var target = isHigh ? _highChannel : _mainChannel;
            if (target.Writer.TryWrite(entry))
            {
                Signal();
                return true;
            }

            // 写入失败兜底（通道已关闭或已满）：立即完成，保证不悬挂
            entry.Tcs.TrySetResult(CanSendResult.Fail(
                Volatile.Read(ref _disposed) != 0 ? CanSendStatus.QueueClosed : CanSendStatus.QueueFull,
                isHigh
                    ? $"高优先级发送队列已满({HighPriorityCapacity})"
                    : "发送队列不可用（已关闭或已满）"));
            return false;
        }

        /// <summary>消费端：高优先级优先，其次主通道；无条目时等待入队信号。</summary>
        public async IAsyncEnumerable<SendEntry> ReadAllAsync(
            [EnumeratorCancellation] CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                if (TryDequeue(out var entry))
                {
                    yield return entry;
                    continue;
                }

                if (Volatile.Read(ref _disposed) != 0)
                {
                    // 关闭后最后再排空一次，避免写入与关闭竞态漏读
                    if (TryDequeue(out entry))
                    {
                        yield return entry;
                        continue;
                    }
                    yield break;
                }

                try { await _signal.WaitAsync(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { yield break; }

                // 已消费唤醒令牌：允许下一次入队重新唤醒。
                Interlocked.Exchange(ref _signalPending, 0);
            }
        }

        private bool TryDequeue(out SendEntry entry)
        {
            if (_highChannel.Reader.TryRead(out entry!))
                return true;
            if (_mainChannel.Reader.TryRead(out entry!))
                return true;
            entry = null!;
            return false;
        }

        /// <summary>
        /// 入队成功后唤醒消费端。
        /// <para>
        /// 唤醒令牌按"是否需要唤醒"合并，而不是按报文数逐个释放：消费端忙碌期间只保留一个
        /// 未消费令牌。否则信号量计数会随累计入队量线性增长，队列空闲后消费端需要空转
        /// 消耗海量陈旧令牌（极端情况下 SemaphoreSlim 计数饱和）。
        /// 消费端在真正消费掉令牌后会把 <see cref="_signalPending"/> 复位。
        /// </para>
        /// <para>信号量失败仅影响唤醒，不影响数据（消费端每轮先直接尝试出队）。</para>
        /// </summary>
        private void Signal()
        {
            if (Interlocked.Exchange(ref _signalPending, 1) != 0)
                return; // 已有未消费令牌，消费端醒来后会继续排空队列

            try { _signal.Release(); }
            catch (SemaphoreFullException) { }
            catch (ObjectDisposedException) { }
        }

        /// <summary>
        /// 排空队列并以取消完成所有未决条目（Dispose / 消费循环异常退出时调用）。幂等。
        /// </summary>
        public void DrainAndCompleteCanceled()
        {
            while (_highChannel.Reader.TryRead(out var entry))
            {
                try { entry.Tcs.TrySetCanceled(); } catch (InvalidOperationException) { /* TCS 已被并发完成，竞态容忍 */ }
            }

            while (_mainChannel.Reader.TryRead(out var entry))
            {
                try { entry.Tcs.TrySetCanceled(); } catch (InvalidOperationException) { /* TCS 已被并发完成，竞态容忍 */ }
            }
        }

        /// <summary>释放队列：关闭写入端并排空未决条目。幂等。</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            _highChannel.Writer.TryComplete();
            _mainChannel.Writer.TryComplete();
            Signal(); // 唤醒可能正在等待的消费循环
            DrainAndCompleteCanceled();
        }

        /// <summary>显式淘汰：主通道容量满时弹出最旧条目并完成其 TCS（DropOldest 策略）。</summary>
        private void EvictOldestIfFull()
        {
            while (_mainChannel.Reader.Count >= MaxCapacity)
            {
                if (_mainChannel.Reader.TryRead(out var oldest))
                {
                    oldest.Tcs.TrySetResult(CanSendResult.Fail(
                        CanSendStatus.QueueEvicted,
                        $"发送队列已满({MaxCapacity})，本条在排队期间被淘汰"));
                    Interlocked.Increment(ref _evictedCount);
                    _log?.Warn($"[CAN] 发送队列已满({MaxCapacity})，丢弃最旧报文 ID=0x{oldest.Message.Id:X} Ch={oldest.Message.Channel}");
                }
                else
                {
                    // 竞争消费方已取走条目，容量已释放
                    break;
                }
            }
        }
    }
}
