using System;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Strategy
{
    /// <summary>
    /// 标准 CAN 发送策略（策略模式）。
    /// 处理 11/29 位 ID、标准帧/扩展帧/远程帧，单帧最多 8 字节。
    /// 修复 P1：TransmitImpl 由 internal Func 改为构造函数必传的 ICanTransmitter，编译期保证注入。
    /// </summary>
    public sealed class NormalCanStrategy : ITransmissionStrategy
    {
        public string StrategyName => "NormalCAN";
        public bool SupportsCanFd => false;

        private readonly ICanTransmitter _transmitter;

        public NormalCanStrategy(ICanTransmitter transmitter)
        {
            _transmitter = transmitter ?? throw new ArgumentNullException(nameof(transmitter));
        }

        public Task<TransmitResult> TransmitAsync(int channel, CanMessage message, CancellationToken ct = default)
            => TransmitAsync(channel, message, CanSendOptions.Default, ct);

        public Task<TransmitResult> TransmitAsync(
            int channel, CanMessage message, CanSendOptions options, CancellationToken ct = default)
        {
            if (message.DataLength > 8)
                return Task.FromResult(TransmitResult.Fail(
                    "标准 CAN 帧数据长度不能超过 8 字节", CanSendStatus.InvalidFrame));

            return _transmitter.TransmitAsync(channel, message, options, ct);
        }
    }
}
