using System.Text.Json.Serialization;

namespace Allinone.Models.Input
{
    /// <summary>
    /// CAN 帧元信息。
    /// CanId 为十进制 CAN ID（不含 FD_FLAG），用于与 ICanServiceManager 接收到的报文 Id 做匹配。
    /// </summary>
    public class InputFrameInfo
    {
        /// <summary>帧索引（0-based）</summary>
        [JsonPropertyName("FrameIndex")]
        public int FrameIndex { get; set; }

        /// <summary>十进制 CAN ID（如 1535 = 0x5FF）</summary>
        [JsonPropertyName("CanId")]
        public int CanId { get; set; }

        /// <summary>十六进制 CAN ID 字符串（仅供人阅读）</summary>
        [JsonPropertyName("CanIdHex")]
        public string CanIdHex { get; set; } = string.Empty;

        /// <summary>是否为 CAN FD 帧</summary>
        [JsonPropertyName("IsCanFd")]
        public bool IsCanFd { get; set; }

        /// <summary>CAN 帧总数据长度（字节数，CANFD 最大 64）</summary>
        [JsonPropertyName("DataLength")]
        public int DataLength { get; set; }

        /// <summary>C 代码中的数组名（如 s_au8_inputData0）</summary>
        [JsonPropertyName("ArrayName")]
        public string ArrayName { get; set; } = string.Empty;
    }
}
