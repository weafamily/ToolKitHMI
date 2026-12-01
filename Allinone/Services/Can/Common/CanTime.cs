using System;
using System.Diagnostics;

namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// CAN 时间戳工具。
    /// <para>
    /// 现有 <see cref="CanMessage.TimestampUs"/> 表示"驱动提供的、进程相对的微秒时间"（UI 时间列使用）；
    /// <see cref="NowUnixMicroseconds"/> 提供给 <see cref="CanMessage.SystemTimestampUs"/>，
    /// 表示接收落地时的墙钟时间（Unix 纪元微秒），用于日志/跨天对齐，两者语义互不替代。
    /// </para>
    /// </summary>
    public static class CanTime
    {
        private static readonly double s_ticksToMicroseconds = 1_000_000.0 / Stopwatch.Frequency;
        private static readonly long s_epochTicks = Stopwatch.GetTimestamp();

        /// <summary>
        /// 当前墙钟时间（Unix 纪元微秒）。
        /// <para>
        /// 必须保留亚毫秒精度：驱动（Kvaser 10µs / TOSUN 1µs）与 BLF（10µs）都以微秒为单位，
        /// 若在此按毫秒取整，整条录制链路会退化为 1ms 分辨率，帧间隔分析失真。
        /// </para>
        /// </summary>
        public static long NowUnixMicroseconds()
            => ToUnixMicroseconds(DateTimeOffset.UtcNow);

        /// <summary>把 <see cref="DateTimeOffset"/> 换算为 Unix 纪元微秒（100ns 精度截断到微秒）。</summary>
        public static long ToUnixMicroseconds(DateTimeOffset value)
            => (value.Ticks - DateTimeOffset.UnixEpoch.Ticks) / 10L;

        /// <summary>当前进程相对时间（自本类首次加载起的微秒数），用于需要单调时钟的场景。</summary>
        public static long NowProcessMicroseconds()
            => (long)((Stopwatch.GetTimestamp() - s_epochTicks) * s_ticksToMicroseconds);
    }
}
