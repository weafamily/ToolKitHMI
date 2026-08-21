namespace ToolKitHMI.Models
{
    /// <summary>
    /// 输出测试帧信息（含 TestFrameIndex）。
    /// </summary>
    public sealed class ParsedTestFrameInfo : ParsedFrameInfo
    {
        public int TestFrameIndex { get; set; }
    }
}
