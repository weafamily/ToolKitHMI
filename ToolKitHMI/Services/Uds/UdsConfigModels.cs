using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ToolKitHMI.Services.Uds
{
    /// <summary>JSON 诊断服务配置根对象</summary>
    public class UdsServiceRootConfig
    {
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

    /// <summary>JSON 参数预设定义</summary>
    public class UdsParameterPresetJson
    {
        [JsonPropertyName("DisplayName")]
        public string DisplayName { get; set; } = string.Empty;

        [JsonPropertyName("DisplayValue")]
        public string DisplayValue { get; set; } = string.Empty;

        [JsonPropertyName("IsDefault")]
        public bool IsDefault { get; set; }

        [JsonPropertyName("ParameterValues")]
        public UdsParameterValuesJson ParameterValues { get; set; } = new();
    }

    /// <summary>JSON 参数值</summary>
    public class UdsParameterValuesJson
    {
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

        [JsonPropertyName("DataLength")]
        public int DataLength { get; set; }
    }
}
