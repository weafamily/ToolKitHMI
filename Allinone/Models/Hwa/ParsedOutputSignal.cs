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
        public int MonitorByteIdx { get; set; }
        public int MonitorBitOffset { get; set; }
    }
}
