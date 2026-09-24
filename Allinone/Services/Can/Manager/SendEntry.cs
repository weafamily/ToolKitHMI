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

        /// <summary>发送完成信号（true=硬件发送成功；false=淘汰/写入失败；Canceled=排空）</summary>
        public TaskCompletionSource<bool> Tcs { get; }

        /// <summary>创建发送队列条目。</summary>
        public SendEntry(CanMessage message, TaskCompletionSource<bool> tcs)
        {
            Message = message;
            Tcs = tcs;
        }
    }
}