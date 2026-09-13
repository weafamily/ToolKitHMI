using System.Text.Json.Serialization;

namespace Allinone.Models.Input
{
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
