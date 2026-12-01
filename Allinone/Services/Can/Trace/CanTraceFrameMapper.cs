using System;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Trace
{
    /// <summary>
    /// Trace 帧 → <see cref="CanMessage"/> 的唯一映射入口（在线回放使用）。
    /// </summary>
    public static class CanTraceFrameMapper
    {
        /// <summary>驱动通道号上限（0 基，共 <see cref="CanLimits.MaxChannelCount"/> 通道）。</summary>
        private const int MaxChannel = CanLimits.MaxChannelNumber;

        /// <summary>
        /// 把 Trace 帧转换为可发送的 <see cref="CanMessage"/>。
        /// 通道优先使用 <paramref name="channelOverride"/>，否则沿用记录通道，并钳制到 0~<see cref="CanLimits.MaxChannelNumber"/>。
        /// </summary>
        public static CanMessage CreateMessage(CanTraceFrame frame, int? channelOverride)
        {
            if (frame == null)
                throw new ArgumentNullException(nameof(frame));

            int channel = channelOverride.HasValue
                ? Math.Clamp(channelOverride.Value, 0, MaxChannel)
                : Math.Clamp(frame.Channel, 0, MaxChannel);

            // 防御性归一化：Trace 可能来自外部工具或手工构造。
            // • 远程帧 + CAN FD 属非法组合：忽略远程位，保留 FD 数据段；
            // • 远程帧携带数据属非法组合：远程位优先，丢弃数据段，DLC 作为请求长度（0~8）。
            bool isRemote = frame.IsRemoteFrame && !frame.IsCanFd;
            ReadOnlyMemory<byte> data = isRemote ? ReadOnlyMemory<byte>.Empty : frame.Data;
            int? dlc = isRemote
                ? Math.Clamp(frame.Dlc >= 0 ? frame.Dlc : 0, 0, CanDlc.MaxClassicLength)
                : frame.Dlc >= 0 ? frame.Dlc : (int?)null;

            return new CanMessage(
                // TimestampUs 语义为"进程相对微秒"（UI 时间列与 J1939 排序使用）。
                // 回放时不应写 0（会被当作"原点之前"钳到 T+0），而应取映射/发送时刻的进程相对时间；
                // Trace 的原始时间轴由回放调度器还原，记录中的墙钟时间保留在 SystemTimestampUs。
                timestampUs: CanTime.NowProcessMicroseconds(),
                channel: channel,
                id: frame.Id,
                data: data,
                direction: frame.Direction,
                frameFormat: frame.IsCanFd ? CanFrameFormat.CANFD : CanFrameFormat.CAN,
                isCanFd: frame.IsCanFd,
                bitRateSwitch: frame.BitRateSwitch,
                allowTimeoutRetry: false,
                isExtended: frame.IsExtended,
                isRemoteFrame: isRemote,
                systemTimestampUs: frame.UnixTimeUs,
                dlc: dlc);
        }
    }
}
