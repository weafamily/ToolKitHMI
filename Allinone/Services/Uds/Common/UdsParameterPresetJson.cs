using System.Text.Json.Serialization;

namespace Allinone.Services.Uds.Common
{
    /// <summary>JSON 参数预设基类（读/写服务通用：IsDefault + DataIdentifier）</summary>
    public class UdsParameterPresetJson
    {
        [JsonPropertyName("IsDefault"), JsonPropertyOrder(0)]
        public bool IsDefault { get; set; }

        [JsonPropertyName("DataIdentifier"), JsonPropertyOrder(1)]
        public UdsDataIdentifierJson DataIdentifier { get; set; } = new();
    }
}
