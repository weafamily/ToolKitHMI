using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Strategy
{
    /// <summary>
    /// 底层发送能力接口（由硬件服务实现并注入到 Strategy）。
    /// 修复 P1：原 internal Func 属性可空赋值会静默失败；改为接口后构造函数必传，编译期保证。
    /// </summary>
    public interface ICanTransmitter
    {
        Task<TransmitResult> AsyncTransmit(int channel, CanMessage message, CancellationToken ct);

        /// <summary>发送并携带 ACK 等待等选项。</summary>
        Task<TransmitResult> AsyncTransmit(
            int channel, CanMessage message, CanSendOptions options, CancellationToken ct);
    }
}
