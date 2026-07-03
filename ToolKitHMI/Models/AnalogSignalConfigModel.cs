using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ToolKitHMI.Models
{
    /// <summary>
    /// analog.json 根配置 — 描述 ADC 模拟量信号及其 CAN 帧布局。
    /// Frames / Signals 结构与 input.json 类似，Signals 额外包含 AdcType。
    /// </summary>
    public class AnalogFrameConfig
    {
        [JsonPropertyName("GeneratedAt")]
        public string GeneratedAt { get; set; } = string.Empty;

        [JsonPropertyName("SourceFiles")]
        public List<string> SourceFiles { get; set; } = new();

        [JsonPropertyName("Frames")]
        public List<InputFrameInfo> Frames { get; set; } = new();

        [JsonPropertyName("SignalCount")]
        public int SignalCount { get; set; }

        [JsonPropertyName("Signals")]
        public List<AnalogSignalConfig> Signals { get; set; } = new();
    }

    /// <summary>
    /// 单个 ADC 模拟量信号配置。
    /// ByteIdx 指定报文中的字节偏移，AdValue = message.Data[ByteIdx]（0-255 原始 AD 值）。
    /// </summary>
    public class AnalogSignalConfig
    {
        /// <summary>枚举标识名（如 AIN_VBAT_B_AN）</summary>
        [JsonPropertyName("EnumId")]
        public string EnumId { get; set; } = string.Empty;

        /// <summary>ADC 类型：MCU（直连）或 MUX（多路复用）</summary>
        [JsonPropertyName("AdcType")]
        public string AdcType { get; set; } = string.Empty;

        /// <summary>所属帧索引</summary>
        [JsonPropertyName("FrameIndex")]
        public int FrameIndex { get; set; }

        /// <summary>数据字节索引（0-based）</summary>
        [JsonPropertyName("ByteIdx")]
        public int ByteIdx { get; set; }

        /// <summary>位偏移（当前 ADC 信号占用整字节，恒为 0）</summary>
        [JsonPropertyName("BitOffset")]
        public int BitOffset { get; set; }

        /// <summary>描述信息</summary>
        [JsonPropertyName("Description")]
        public string Description { get; set; } = string.Empty;
    }
}
