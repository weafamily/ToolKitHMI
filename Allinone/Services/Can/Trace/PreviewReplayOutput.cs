using System;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Can.Abstractions;

namespace Allinone.Services.Can.Trace
{
    /// <summary>
    /// 离线预览输出：不发送任何报文，只把帧回传给调用方（UI 渲染到预览表格）。
    /// </summary>
    public sealed class PreviewReplayOutput : ICanTraceReplayOutput
    {
        private readonly Action<CanTraceFrame> _onFrame;

        /// <summary>
        /// 创建预览输出。
        /// </summary>
        /// <param name="onFrame">帧回调（在回放后台线程逐帧调用，实现方需保证线程安全）</param>
        public PreviewReplayOutput(Action<CanTraceFrame> onFrame)
        {
            _onFrame = onFrame ?? throw new ArgumentNullException(nameof(onFrame));
        }

        /// <inheritdoc />
        public Task<bool> AsyncEmit(CanTraceFrame frame, int? channelOverride, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _onFrame(frame);
            return Task.FromResult(true);
        }
    }
}
