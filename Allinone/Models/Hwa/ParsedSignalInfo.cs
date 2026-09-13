namespace Allinone.Models.Hwa
{
    /// <summary>
    /// 通用信号信息（输入/ADC 共用基类）。
    /// </summary>
    public class ParsedSignalInfo
    {
        public string EnumId { get; set; } = string.Empty;
        public int FrameIndex { get; set; }
        public int ByteIdx { get; set; }
        public int BitOffset { get; set; }
    }
}
