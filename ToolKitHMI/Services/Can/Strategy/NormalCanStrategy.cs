using System;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Models;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Common;

namespace ToolKitHMI.Services.Can.Strategy
{
    /// <summary>
    /// 标准 CAN 发送策略（策略模式）。
    /// 处理 11/29 位 ID、标准帧/扩展帧/远程帧，单帧最多 8 字节。
    /// </summary>
    public sealed class NormalCanStrategy : ITransmissionStrategy
    {
        public string StrategyName => "NormalCAN";
        public bool SupportsCanFd => false;

        /// <summary>
        /// 底层真实发送委托——由硬件服务在构造时注入。
        /// 签名：(channel, id, data, isCanFd, cancellationToken) => bool
        /// </summary>
        internal Func<int, CanMessage, CancellationToken, Task<TransmitResult>>? TransmitImpl { get; set; }

        public Task<TransmitResult> TransmitAsync(int channel, CanMessage message, CancellationToken ct = default)
        {
            if (TransmitImpl == null)
                return Task.FromResult(TransmitResult.Fail("发送实现未注入"));

            if (message.DataLength > 8)
                return Task.FromResult(TransmitResult.Fail("标准 CAN 帧数据长度不能超过 8 字节"));

            return TransmitImpl(channel, message, ct);
        }

        public bool ValidateConfig(CanChannelConfig config)
        {
            if (config == null) return false;
            if (config.Baudrate <= 0) return false;
            if (config.Baudrate > 1_000_000) return false; // std CAN max 1Mbps
            return true;
        }
    }
}
