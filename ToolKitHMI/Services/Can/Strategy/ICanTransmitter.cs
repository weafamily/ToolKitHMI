using System;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Models;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Common;

namespace ToolKitHMI.Services.Can.Strategy
{
    /// <summary>
    /// 底层发送能力接口（由硬件服务实现并注入到 Strategy）。
    /// 修复 P1：原 internal Func 属性可空赋值会静默失败；改为接口后构造函数必传，编译期保证。
    /// </summary>
    public interface ICanTransmitter
    {
        Task<TransmitResult> TransmitAsync(int channel, CanMessage message, CancellationToken ct);
    }
}
