using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Allinone.Models.Output
{
    /// <summary>
    /// output.json 根配置 — 描述输出信号的测试帧（下发控制）和监控帧（上报状态）。
    /// 修正点：TestFrames / Frames 从单个对象改为数组，与 input.json/analog.json 格式一致。
    /// </summary>
    public sealed class OutputFrameConfig
    {
        [JsonPropertyName("GeneratedAt")]
        public string GeneratedAt { get; set; } = string.Empty;

        [JsonPropertyName("SourceFiles")]
        public List<string> SourceFiles { get; set; } = new();

        /// <summary>输出测试帧列表（下发控制，对应 HWA_vTestOutput 函数）</summary>
        [JsonPropertyName("TestFrames")]
        public List<OutputTestFrameInfo> TestFrames { get; set; } = new();

        /// <summary>输出监控帧列表（上报 ECU 输出状态，对应 OutputMonitor 函数）</summary>
        [JsonPropertyName("Frames")]
        public List<OutputFrameInfo> Frames { get; set; } = new();

        [JsonPropertyName("SignalCount")]
        public int SignalCount { get; set; }

        [JsonPropertyName("Signals")]
        public List<OutputSignalConfig> Signals { get; set; } = new();
    }
}
