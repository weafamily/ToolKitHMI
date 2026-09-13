namespace Allinone.Models.Hwa
{
    /// <summary>
    /// CAN 帧元信息（解析中间格式）。
    /// </summary>
    public class ParsedFrameInfo
    {
        public int FrameIndex { get; set; }
        public int CanId { get; set; }           // 十进制（已剥离 CANIF_FD_FLAG）
        public string CanIdHex { get; set; } = string.Empty;
        public bool IsCanFd { get; set; }
        public int DataLength { get; set; }
        public string ArrayName { get; set; } = string.Empty;
    }
}
