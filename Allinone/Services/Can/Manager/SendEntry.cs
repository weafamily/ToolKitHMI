using System.Threading.Tasks;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Manager
{
    /// <summary>
    /// 发送队列条目：报文 + 完成信号。
    /// TCS 生命周期由 <see cref="CanSendQueue"/> 全权管理（入队即承诺完成），外部不可干预。
    /// </summary>
    public readonly struct SendEntry
    {
        /// <summary>待发送报文</summary>
        public CanMessage Message { get; }

        /// <summary>
        /// 发送完成信号：Ok=硬件发送成功；QueueEvicted/QueueFull/QueueClosed 等=未发送原因；
        /// Canceled=排空/取消（TaskCanceledException）。
        /// </summary>
        public TaskCompletionSource<CanSendResult> Tcs { get; }

        /// <summary>创建发送队列条目。</summary>
        public SendEntry(CanMessage message, TaskCompletionSource<CanSendResult> tcs)
        {
            Message = message;
            Tcs = tcs;
        }
    }
}