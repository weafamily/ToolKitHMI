namespace Allinone.Models.Hwa
{
    /// <summary>
    /// 输出信号信息（合并 Monitor 位置 + Test 位置）。
    /// </summary>
    public sealed class ParsedOutputSignal : ParsedSignalInfo
    {
        public bool IsPwm { get; set; }
        public int TestFrameIndex { get; set; }
        public int TestByteIdx { get; set; }       // PWM: 字节槽；DIG: 字节偏移
        public int TestBitOffset { get; set; }     // PWM 恒 0；DIG: 0~7

        /// <summary>
        /// SA5290x 内部 PWM H 桥：正/反转共用占空比字节；-1 表示不适用。
        /// 方向仍由 TestByteIdx/TestBitOffset 的 2 bit 表示。
        /// </summary>
        public int TestDutyByteIdx { get; set; } = -1;
        public int MonitorByteIdx { get; set; }
        public int MonitorBitOffset { get; set; }
    }
}
