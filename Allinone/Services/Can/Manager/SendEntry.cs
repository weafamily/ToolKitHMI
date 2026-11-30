using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Manager
{
    /// <summary>
    /// 发送队列条目：报文 + 完成信号。
    /// TCS 生命周期由 <see cref="CanSendQueue"/> 全权管理（入队即承诺完成），外部不可干预。
    /// </summary>
    public sealed class SendEntry
    {
        private int _claimed;
        internal CanSendSession? Session { get; init; }

        // 提交和排队取消只能有一个胜者；提交后仍等待真实驱动结果。
        internal bool TrySubmit() => Interlocked.CompareExchange(ref _claimed, 1, 0) == 0;

        internal void CancelPending(CancellationToken ct)
        {
            if (TrySubmit()) Tcs.TrySetCanceled(ct);
        }
        /// <summary>待发送报文</summary>
        public CanMessage Message { get; }

        /// <summary>发送选项（ACK 等待等）；默认不等待 ACK。</summary>
        public CanSendOptions Options { get; }

        /// <summary>
        /// 发送完成信号：Ok=驱动已接受（Queued）或已确认总线 ACK（BusAck）；
        /// QueueEvicted/QueueFull/QueueClosed 等=未发送原因；
        /// Canceled=排空/取消（TaskCanceledException）。
        /// </summary>
        public TaskCompletionSource<CanSendResult> Tcs { get; }

        /// <summary>入队时刻（Stopwatch 时间戳），用于统计排队等待时间。</summary>
        public long EnqueuedTimestamp { get; }

        /// <summary>创建发送队列条目（默认发送选项）。</summary>
        public SendEntry(CanMessage message, TaskCompletionSource<CanSendResult> tcs)
            : this(message, CanSendOptions.Default, tcs)
        {
        }

        /// <summary>创建发送队列条目（携带发送选项）。</summary>
        public SendEntry(CanMessage message, CanSendOptions options, TaskCompletionSource<CanSendResult> tcs)
        {
            Message = message;
            Options = options;
            Tcs = tcs;
            EnqueuedTimestamp = Stopwatch.GetTimestamp();
        }
    }
}