namespace Allinone.Models.Hwa
{
    /// <summary>
    /// ADC 模拟量信号信息。
    /// </summary>
    public sealed class ParsedAdcSignal : ParsedSignalInfo
    {
        /// <summary>ADC 类型："MCU"（直连）或 "MUX"（多路复用）</summary>
        public string AdcType { get; set; } = string.Empty;
    }
}
