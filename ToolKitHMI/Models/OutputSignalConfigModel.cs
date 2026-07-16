using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ToolKitHMI.Models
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

    /// <summary>
    /// 输出测试帧元信息。
    /// </summary>
    public sealed class OutputTestFrameInfo
    {
        [JsonPropertyName("TestFrameIndex")]
        public int TestFrameIndex { get; set; }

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
