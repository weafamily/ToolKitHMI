using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ToolKitHMI.Services.Uds
{
    /// <summary>JSON 诊断服务配置根对象</summary>
    public class UdsServiceRootConfig
    {
        [JsonPropertyName("Connection")]
        public UdsConnectionConfig Connection { get; set; } = new();

        /// <summary>
        /// 上次使用的 UDS 服务 SID（十六进制字符串，如 "0x22"）。
        /// 加载配置时优先按此 SID 恢复 SelectedService，
        /// 缺省为 null（向后兼容：旧版本 JSON 无此字段时降级恢复 0x27 安全访问）。
        /// </summary>
        [JsonPropertyName("LastUsedSid")]
        public string? LastUsedSid { get; set; }

        [JsonPropertyName("Services")]
        public List<UdsServiceConfig> Services { get; set; } = new();

        [JsonPropertyName("ParameterPreset")]
        public UdsParameterPresetConfig ParameterPreset { get; set; } = new();

        /// <summary>
        /// 命令序列预设列表，每个元素为 "$Cmd:..." 格式字符串。
        /// 格式：$Cmd:{cmd1},{cmd2},...,{name}，其中 cmd 为连续十六进制字节流，
        /// 最后一个字段为命令序列名称（如 "$Cmd:1003,31011234,3101FFFF,boot热身"）。
        /// </summary>
        [JsonPropertyName("CmdPresets")]
        public List<string> CmdPresets { get; set; } = new();

        [JsonPropertyName("Version")]
        public string Version { get; set; } = "1.0";

        [JsonPropertyName("LastModified")]
        public string LastModified { get; set; } = string.Empty;

        [JsonPropertyName("Description")]
        public string Description { get; set; } = "UDS 诊断服务配置";
    }
}