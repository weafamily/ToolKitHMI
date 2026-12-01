using System;

namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// 位时序求解：把“采样点/显式 TSEG”换算为驱动需要的 TSEG1/TSEG2/SJW 量化数。
    /// <para>
    /// 量化数总量取 20（≤4Mbps）或 16（&gt;4Mbps）。该取值在常见 Kvaser 80MHz 时钟下
    /// 对 125k~5Mbps 都能整除（预分频为整数），并且 80% 采样点在 20 量化下精确成立。
    /// </para>
    /// </summary>
    public static class BitTimingSolver
    {
        private const int DefaultQuantumCount = 20;
        private const int HighSpeedQuantumCount = 16;
        private const int HighSpeedThresholdBps = 4_000_000;

        /// <summary>求解 TSEG1/TSEG2/SJW。</summary>
        /// <param name="timing">位时序配置</param>
        /// <param name="bitrate">对应域波特率（bps），用于选择量化数总量</param>
        /// <param name="isFd">是否为 CAN FD 数据域</param>
        public static (int Tseg1, int Tseg2, int Sjw) Resolve(CanBitTiming timing, int bitrate, bool isFd)
        {
            if (timing == null) throw new ArgumentNullException(nameof(timing));

            if (timing.UsesExplicitSegments)
            {
                int tseg1 = timing.Tseg1!.Value;
                int tseg2 = timing.Tseg2!.Value;
                int maxSjw = Math.Max(1, Math.Min(tseg1, tseg2));
                int sjw = Math.Clamp(timing.Sjw ?? Math.Min(4, maxSjw), 1, maxSjw);
                return (tseg1, tseg2, sjw);
            }

            int total = ChooseQuantumCount(bitrate, isFd);
            int samplePointTseg2 = (int)Math.Round(
                total * (1.0 - timing.SamplePointPercent / 100.0),
                MidpointRounding.AwayFromZero);
            int resolvedTseg2 = Math.Clamp(samplePointTseg2, 1, total - 2);
            int resolvedTseg1 = total - 1 - resolvedTseg2;

            int resolvedMaxSjw = Math.Max(1, Math.Min(resolvedTseg1, resolvedTseg2));
            int resolvedSjw = Math.Clamp(timing.Sjw ?? Math.Min(4, resolvedMaxSjw), 1, resolvedMaxSjw);

            return (resolvedTseg1, resolvedTseg2, resolvedSjw);
        }

        /// <summary>选择每位量化数总量。</summary>
        public static int ChooseQuantumCount(int bitrate, bool isFd)
            => bitrate > HighSpeedThresholdBps ? HighSpeedQuantumCount : DefaultQuantumCount;

        /// <summary>由 TSEG 反算采样点百分比（含同步段）。</summary>
        public static double SamplePointPercent(int tseg1, int tseg2)
            => 100.0 * (1 + tseg1) / (1 + tseg1 + tseg2);
    }
}
