using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ToolKitHMI.Models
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

    /// <summary>
    /// 单个 DI 信号的位布局。
    /// 约定：每个信号占 1 bit，ByteIdx 指定所在字节，BitOffset 指定该字节内的位偏移（0=LSB）。
    /// </summary>
    public class InputSignalConfig
    {
        /// <summary>所属帧索引</summary>
        [JsonPropertyName("FrameIndex")]
        public int FrameIndex { get; set; }

        /// <summary>数据字节索引（0-based，从报文数据起始位置计算）</summary>
        [JsonPropertyName("ByteIdx")]
        public int ByteIdx { get; set; }

        /// <summary>该字节内的位偏移（0=LSB, 7=MSB）</summary>
        [JsonPropertyName("BitOffset")]
        public int BitOffset { get; set; }

        /// <summary>对应 hwa_inputs_cfg.h 中的枚举成员名（如 SI_DOWN_TRUNK_RESET_1_IN）</summary>
        [JsonPropertyName("EnumId")]
        public string EnumId { get; set; } = string.Empty;

        /// <summary>中文描述</summary>
        [JsonPropertyName("Description")]
        public string Description { get; set; } = string.Empty;
    }
}
