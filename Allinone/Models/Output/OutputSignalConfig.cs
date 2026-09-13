using System.Text.Json.Serialization;

namespace Allinone.Models.Output
{
    /// <summary>
    /// 单个输出信号配置（同时包含测试帧位置和监控帧位置）。
    /// </summary>
    public sealed class OutputSignalConfig
    {
        [JsonPropertyName("EnumId")]
        public string EnumId { get; set; } = string.Empty;

        [JsonPropertyName("IsPwm")]
        public bool IsPwm { get; set; }

        [JsonPropertyName("TestFrameIndex")]
        public int TestFrameIndex { get; set; }

        /// <summary>测试帧中的字节索引（PWM: 字节槽；DIG: 字节偏移）</summary>
        [JsonPropertyName("TestByteIdx")]
        public int TestByteIdx { get; set; }

        /// <summary>测试帧中的位偏移（PWM 恒 0；DIG: 0~7）</summary>
        [JsonPropertyName("TestBitOffset")]
        public int TestBitOffset { get; set; }

        [JsonPropertyName("FrameIndex")]
        public int FrameIndex { get; set; }

        /// <summary>监控帧中的字节偏移</summary>
        [JsonPropertyName("MonitorByteIdx")]
        public int MonitorByteIdx { get; set; }

        /// <summary>监控帧中的位偏移</summary>
        [JsonPropertyName("MonitorBitOffset")]
        public int MonitorBitOffset { get; set; }

        [JsonPropertyName("Description")]
        public string Description { get; set; } = string.Empty;
    }
}
