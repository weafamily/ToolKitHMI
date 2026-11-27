using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Allinone.Services;
using Allinone.Services.Can.Common;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Can.Manager
{
    /// <summary>
    /// CAN 发送队列（有界、显式淘汰、条目生命周期完整管理）。P0-3 修复。
    /// <para>
    /// 单一职责：容量控制 + 淘汰策略 + 条目完成契约。
    /// 契约：任何被本队列接收的条目，其 <see cref="TaskCompletionSource{TResult}"/> 必定被完成——
    /// 正常消费完成 / 显式淘汰（TrySetResult(false)）/ 排空（TrySetCanceled()），
    /// 不存在"数据结构静默丢弃导致调用方永久挂起"的路径。
    /// 内部使用 Channel（Wait 模式）：禁止 Channel 自身静默丢弃，淘汰由本队列显式执行。
    /// </para>
    /// </summary>
    public sealed class CanSendQueue : IDisposable
    {
        /// <summary>队列容量上限（与 AGENTS.md §9.1 发送队列上限 1000 条一致）</summary>
        public const int MaxCapacity = 1000;

        private readonly Channel<SendEntry> _channel;
        private readonly SendQueueEvictionPolicy _policy;
        private readonly ILogService? _log;
        private int _disposed; // 0=未释放, 1=已释放（Interlocked 原子）
        private long _evictedCount;

        /// <summary>当前积压数量（监控用）</summary>
        public int Count => _channel.Reader.Count;

        /// <summary>因队列满被淘汰的条目累计数（DropOldest）。</summary>
        public long EvictedCount => Interlocked.Read(ref _evictedCount);

        /// <summary>创建有界发送队列。</summary>
        /// <param name="log">日志服务（可为 null）</param>
        /// <param name="policy">满队列时的淘汰策略，默认丢弃最旧条目</param>
        public CanSendQueue(ILogService? log = null, SendQueueEvictionPolicy policy = SendQueueEvictionPolicy.DropOldest)
        {
            _log = log;
            _policy = policy;
            _channel = Channel.CreateBounded<SendEntry>(new BoundedChannelOptions(MaxCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait
            });
        }

        /// <summary>
        /// 入队报文并返回本条目完成信号。
        /// 满时按淘汰策略处理：DropOldest → 弹出最旧条目并完成其 TCS(QueueEvicted) + Warn；
        /// RejectNew → 本条目立即完成(QueueFull) 并返回 false。
        /// 返回 true 表示报文已进入队列（不等同于硬件发送成功）。
        /// </summary>
        public bool TryEnqueue(CanMessage message, out Task<CanSendResult> completion)
            => TryEnqueue(message, CanSendOptions.Default, out completion);

        /// <summary>
        /// 入队报文（携带发送选项）并返回本条目完成信号。
        /// 满时按淘汰策略处理：DropOldest → 弹出最旧条目并完成其 TCS(QueueEvicted) + Warn；
        /// RejectNew → 本条目立即完成(QueueFull) 并返回 false。
        /// 返回 true 表示报文已进入队列（不等同于硬件发送成功）。
        /// </summary>
        public bool TryEnqueue(CanMessage message, CanSendOptions options, out Task<CanSendResult> completion)
        {
            var entry = new SendEntry(message, options,
                new TaskCompletionSource<CanSendResult>(TaskCreationOptions.RunContinuationsAsynchronously));
            completion = entry.Tcs.Task;

            if (Volatile.Read(ref _disposed) != 0)
            {
                // 队列已释放：立即完成，保证调用方不悬挂
                entry.Tcs.TrySetResult(CanSendResult.Fail(
                    CanSendStatus.QueueClosed, "发送队列已关闭"));
                return false;
            }

            if (_policy == SendQueueEvictionPolicy.DropOldest)
                EvictOldestIfFull();

            if (_channel.Writer.TryWrite(entry))
                return true;

            // 写入失败兜底（通道已关闭或 RejectNew 满队列）：立即完成，保证不悬挂
            entry.Tcs.TrySetResult(CanSendResult.Fail(
                Volatile.Read(ref _disposed) != 0 ? CanSendStatus.QueueClosed : CanSendStatus.QueueFull,
                "发送队列不可用（已关闭或已满）"));
            return false;
        }

        /// <summary>消费端：读取所有条目（消费循环使用）。</summary>
        public IAsyncEnumerable<SendEntry> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);

        /// <summary>
        /// 排空队列并以取消完成所有未决条目（Dispose / 消费循环异常退出时调用）。幂等。
        /// </summary>
        public void DrainAndCompleteCanceled()
        {
            while (_channel.Reader.TryRead(out var entry))
            {
                try { entry.Tcs.TrySetCanceled(); } catch (InvalidOperationException) { /* TCS 已被并发完成，竞态容忍 */ }
            }
        }

        /// <summary>释放队列：关闭写入端并排空未决条目。幂等。</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            _channel.Writer.TryComplete();
            DrainAndCompleteCanceled();
        }

        /// <summary>显式淘汰：容量满时弹出最旧条目并完成其 TCS（DropOldest 策略）。</summary>
        private void EvictOldestIfFull()
        {
            while (_channel.Reader.Count >= MaxCapacity)
            {
                if (_channel.Reader.TryRead(out var oldest))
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
