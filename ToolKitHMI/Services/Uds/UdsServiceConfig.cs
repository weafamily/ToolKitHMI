using System.Text.Json.Serialization;

namespace ToolKitHMI.Services.Uds
{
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
}
