using System;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Trace
{
    /// <summary>
    /// Trace 帧 → <see cref="CanMessage"/> 的唯一映射入口（在线回放使用）。
    /// </summary>
    public static class CanTraceFrameMapper
    {
        /// <summary>驱动通道号上限（0 基，共 32 通道）。</summary>
        private const int MaxChannel = 31;

        /// <summary>
        /// 把 Trace 帧转换为可发送的 <see cref="CanMessage"/>。
        /// 通道优先使用 <paramref name="channelOverride"/>，否则沿用记录通道，并钳制到 0..31。
        /// </summary>
        public static CanMessage CreateMessage(CanTraceFrame frame, int? channelOverride)
        {
            if (frame == null)
                throw new ArgumentNullException(nameof(frame));

            int channel = channelOverride.HasValue
                ? Math.Clamp(channelOverride.Value, 0, MaxChannel)
                : Math.Clamp(frame.Channel, 0, MaxChannel);

            return new CanMessage(
                timestampUs: 0,
                channel: channel,
                id: frame.Id,
                data: frame.Data,
                direction: frame.Direction,
                frameFormat: frame.IsCanFd ? CanFrameFormat.CANFD : CanFrameFormat.CAN,
                isCanFd: frame.IsCanFd,
                bitRateSwitch: frame.BitRateSwitch,
                allowTimeoutRetry: false,
                isExtended: frame.IsExtended,
                isRemoteFrame: frame.IsRemoteFrame,
                systemTimestampUs: frame.UnixTimeUs);
        }
    }
}
