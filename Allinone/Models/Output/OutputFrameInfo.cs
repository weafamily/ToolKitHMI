using System.Text.Json.Serialization;

namespace Allinone.Models.Output
{
    /// <summary>
    /// 输出监控帧元信息。
    /// </summary>
    public sealed class OutputFrameInfo
    {
        [JsonPropertyName("FrameIndex")]
        public int FrameIndex { get; set; }

        [JsonPropertyName("CanId")]
        public int CanId { get; set; }

        [JsonPropertyName("CanIdHex")]
        public string CanIdHex { get; set; } = string.Empty;

        [JsonPropertyName("IsCanFd")]
        public bool IsCanFd { get; set; }

        [JsonPropertyName("DataLength")]
        public int DataLength { get; set; }

        [JsonPropertyName("ArrayName")]
        public string ArrayName { get; set; } = string.Empty;
    }
}
