using System;

namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// CAN 位时序参数（不可变）。
    /// <para>
    /// 两种表达方式：
    /// 1) <see cref="FromSegments"/>：直接给定 TSEG1/TSEG2/SJW（量化数），完全可控；
    /// 2) <see cref="FromSamplePoint"/>：给定采样点百分比，由 <see cref="BitTimingSolver"/>
    ///    结合波特率求解 TSEG1/TSEG2。
    /// </para>
    /// <para>
    /// 说明：位时序只有在驱动/硬件提供“按量化数配置”的接口时才生效；当前 Kvaser 适配层已接入。
    /// TOSUN 另有低层 <c>tsapp_configure_can{fd}_regs</c> 可下发 TSEG/SJW/预分频，但公开 API
    /// 不提供控制器时钟查询（无法由波特率反算预分频），也不暴露 TDC/SSP，适配层保持
    /// <c>tsapp_configure_baudrate_*</c> 的波特率预置并对传入的时序参数告警。
    /// </para>
    /// </summary>
    public sealed record CanBitTiming
    {
        /// <summary>常用采样点（80%，多数整车厂规范取值）。</summary>
        public const double DefaultSamplePointPercent = 80.0;

        /// <summary>TSEG1/TSEG2 的合法范围（canlib 量化数上限 255）。</summary>
        public const int MaxSegments = 255;

        private CanBitTiming(int? tseg1, int? tseg2, int? sjw, double samplePointPercent, bool tdc)
        {
            Tseg1 = tseg1;
            Tseg2 = tseg2;
            Sjw = sjw;
            SamplePointPercent = samplePointPercent;
            Tdc = tdc;
        }

        /// <summary>传播段 + 相位段 1（量化数）；采样点模式下为 null。</summary>
        public int? Tseg1 { get; }

        /// <summary>相位段 2（量化数）；采样点模式下为 null。</summary>
        public int? Tseg2 { get; }

        /// <summary>同步跳转宽度（量化数）；null 表示由求解器按 TSEG 自动取值。</summary>
        public int? Sjw { get; }

        /// <summary>采样点百分比（0~100，不含端点）。显式 TSEG 模式下由 TSEG 反算。</summary>
        public double SamplePointPercent { get; }

        /// <summary>
        /// 是否启用发送延迟补偿（TDC，仅 CAN FD 数据域有意义）。
        /// Kvaser 适配层通过 canSetBusParamsFdTq 且 arbitration.prescaler&lt;=2 落实；
        /// TOSUN 公开 API 不暴露 TDC/SSP，适配层仅告警。
        /// </summary>
        public bool Tdc { get; }

        /// <summary>是否为显式 TSEG 模式。</summary>
        public bool UsesExplicitSegments => Tseg1.HasValue && Tseg2.HasValue;

        /// <summary>直接指定 TSEG1/TSEG2/SJW。</summary>
        public static CanBitTiming FromSegments(int tseg1, int tseg2, int sjw, bool tdc = false)
        {
            if (tseg1 < 1 || tseg1 > MaxSegments)
                throw new ArgumentOutOfRangeException(nameof(tseg1), $"TSEG1 须在 1~{MaxSegments} 之间");
            if (tseg2 < 1 || tseg2 > MaxSegments)
                throw new ArgumentOutOfRangeException(nameof(tseg2), $"TSEG2 须在 1~{MaxSegments} 之间");
            if (sjw < 1 || sjw > Math.Min(tseg1, tseg2))
                throw new ArgumentOutOfRangeException(nameof(sjw), "SJW 须在 1~min(TSEG1, TSEG2) 之间");

            double samplePoint = 100.0 * (1 + tseg1) / (1 + tseg1 + tseg2);
            return new CanBitTiming(tseg1, tseg2, sjw, samplePoint, tdc);
        }

        /// <summary>按采样点百分比生成（SJW 可空，由求解器给出推荐值）。</summary>
        public static CanBitTiming FromSamplePoint(
            double samplePointPercent = DefaultSamplePointPercent,
            int? sjw = null,
            bool tdc = false)
        {
            if (double.IsNaN(samplePointPercent) || samplePointPercent <= 0 || samplePointPercent >= 100)
                throw new ArgumentOutOfRangeException(nameof(samplePointPercent), "采样点必须位于 0~100% 之间（不含端点）");
            if (sjw is int value && (value < 1 || value > MaxSegments))
                throw new ArgumentOutOfRangeException(nameof(sjw), $"SJW 须在 1~{MaxSegments} 之间");

            return new CanBitTiming(null, null, sjw, samplePointPercent, tdc);
        }

        public override string ToString()
            => UsesExplicitSegments
                ? $"BT[tseg1={Tseg1}, tseg2={Tseg2}, sjw={Sjw}, sp={SamplePointPercent:F2}%{(Tdc ? ", TDC" : "")}]"
                : $"BT[sp={SamplePointPercent:F2}%{(Sjw is int s ? $", sjw={s}" : "")}{(Tdc ? ", TDC" : "")}]";
    }
}
