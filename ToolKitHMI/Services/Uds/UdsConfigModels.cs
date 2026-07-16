using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ToolKitHMI.Services.Uds
{
    /// <summary>JSON 诊断服务配置根对象</summary>
    public class UdsServiceRootConfig
    {
        [JsonPropertyName("Connection")]
        public UdsConnectionConfig Connection { get; set; } = new();

        [JsonPropertyName("Services")]
        public List<UdsServiceConfig> Services { get; set; } = new();

        [JsonPropertyName("ParameterPreset")]
        public UdsParameterPresetConfig ParameterPreset { get; set; } = new();

        [JsonPropertyName("Version")]
        public string Version { get; set; } = "1.0";

        [JsonPropertyName("LastModified")]
        public string LastModified { get; set; } = string.Empty;

        [JsonPropertyName("Description")]
        public string Description { get; set; } = "UDS 诊断服务配置";
    }

    /// <summary>UDS 连接配置（CAN ID + 安全算法）</summary>
    public class UdsConnectionConfig
    {
        /// <summary>物理寻址请求 CAN ID（Tester → ECU）</summary>
        [JsonPropertyName("RequestCanId")]
        public string RequestCanId { get; set; } = "0x7E4";

        /// <summary>物理寻址响应 CAN ID（ECU → Tester）</summary>
        [JsonPropertyName("ResponseCanId")]
        public string ResponseCanId { get; set; } = "0x7EC";

        /// <summary>功能寻址 CAN ID（默认 0x7DF，用于 TesterPresent 广播）</summary>
        [JsonPropertyName("FunctionCanId")]
        public string FunctionCanId { get; set; } = "0x7DF";

        /// <summary>安全算法类型（对应 OemType 枚举名，如 B70KS / Avatr / Supplier）</summary>
        [JsonPropertyName("SecurityAlgorithm")]
        public string SecurityAlgorithm { get; set; } = "B70KS";

        /// <summary>S3 会话超时时间（秒），ISO 14229-1 默认 5 秒</summary>
        [JsonPropertyName("SessionTimeoutSeconds")]
        public int SessionTimeoutSeconds { get; set; } = 5;
    }

    /// <summary>单个 UDS 服务配置节点</summary>
    public class UdsServiceConfig
    {
        [JsonPropertyName("Sid")]
        public string Sid { get; set; } = "0x00";

        [JsonPropertyName("DisplayName")]
        public string DisplayName { get; set; } = string.Empty;

        [JsonPropertyName("SubFunctionId")]
        public string? SubFunctionId { get; set; }

        [JsonPropertyName("Did")]
        public string? Did { get; set; }

        [JsonPropertyName("DataPayload")]
        public string? DataPayload { get; set; }
    }

    /// <summary>参数预设总配置</summary>
    public class UdsParameterPresetConfig
    {
        [JsonPropertyName("0x22")]
        public List<UdsParameterPresetJson>? Service0x22 { get; set; }

        [JsonPropertyName("0x2E")]
        public List<UdsParameterPresetJson>? Service0x2E { get; set; }

        [JsonPropertyName("0x2F")]
        public List<UdsParameterPresetJson>? Service0x2F { get; set; }

        [JsonPropertyName("0x31")]
        public List<UdsParameterPresetJson>? Service0x31 { get; set; }

        public List<UdsParameterPresetJson> GetForService(byte sid) => sid switch
        {
            0x22 => Service0x22 ?? new(),
            0x2E => Service0x2E ?? new(),
            0x2F => Service0x2F ?? new(),
            0x31 => Service0x31 ?? new(),
            _ => new()
        };
    }

    /// <summary>JSON 参数预设定义（简化版：仅保留 IsDefault + DataIdentifier）</summary>
    public class UdsParameterPresetJson
    {
        [JsonPropertyName("IsDefault")]
        public bool IsDefault { get; set; }

        [JsonPropertyName("DataIdentifier")]
        public UdsDataIdentifierJson DataIdentifier { get; set; } = new();
    }

    /// <summary>JSON DataIdentifier 定义</summary>
    public class UdsDataIdentifierJson
    {
        [JsonPropertyName("DataIdentifier")]
        public string DataIdentifier { get; set; } = string.Empty;

        [JsonPropertyName("DidDescription")]
        public string DidDescription { get; set; } = string.Empty;
    }
}
