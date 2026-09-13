using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Allinone.Models.Input
{
    /// <summary>
    /// input.json 根配置 — 完整描述一个 CAN 输入帧及其携带的信号布局。
    /// </summary>
    public class InputFrameConfig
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
        public List<InputSignalConfig> Signals { get; set; } = new();
    }
}
