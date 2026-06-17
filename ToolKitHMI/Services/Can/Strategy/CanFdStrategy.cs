using System;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Models;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Common;

namespace ToolKitHMI.Services.Can.Strategy
{
    /// <summary>
    /// CAN FD 发送策略（策略模式）。
    /// 支持最多 64 字节数据场、可选的 BRS 比特率切换。
    /// 修复 P1：TransmitImpl 由 internal Func 改为构造函数必传的 ICanTransmitter，编译期保证注入。
    /// </summary>
    public sealed class CanFdStrategy : ITransmissionStrategy
    {
        public string StrategyName => "CANFD";
        public bool SupportsCanFd => true;

        private readonly ICanTransmitter _transmitter;

        public CanFdStrategy(ICanTransmitter transmitter)
        {
            _transmitter = transmitter ?? throw new ArgumentNullException(nameof(transmitter));
        }

        public Task<TransmitResult> TransmitAsync(int channel, CanMessage message, CancellationToken ct = default)
        {
            if (message.DataLength > 64)
                return Task.FromResult(TransmitResult.Fail("CAN FD 帧数据长度不能超过 64 字节"));

            return _transmitter.TransmitAsync(channel, message, ct);
        }

        public bool ValidateConfig(CanChannelConfig config)
        {
            if (config == null) return false;
            if (!config.IsCanFdEnabled) return false;
            if (config.FdBaudrate <= 0) return false;
            return true;
        }
    }
}
