using System.Collections.Generic;
using System.Text.Json.Serialization;
using Allinone.Models.Input;

namespace Allinone.Models.Analog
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
}
