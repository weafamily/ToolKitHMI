using System;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Trace
{
    /// <summary>
    /// 在线回放输出：把帧映射为 <see cref="CanMessage"/> 后发送到总线。
    /// </summary>
    public sealed class BusReplayOutput : ICanTraceReplayOutput
    {
        private readonly Func<CanMessage, CancellationToken, Task<bool>> _sendAsync;

        /// <summary>
        /// 创建总线输出。
        /// </summary>
        /// <param name="sendAsync">发送委托（生产环境为 <c>ICanServiceManager.SendAsync</c>）</param>
        public BusReplayOutput(Func<CanMessage, CancellationToken, Task<bool>> sendAsync)
        {
            _sendAsync = sendAsync ?? throw new ArgumentNullException(nameof(sendAsync));
        }

        /// <inheritdoc />
        public Task<bool> AsyncEmit(CanTraceFrame frame, int? channelOverride, CancellationToken cancellationToken)
        {
            var message = CanTraceFrameMapper.CreateMessage(frame, channelOverride);
            return _sendAsync(message, cancellationToken);
        }
    }
}
