using System.Text.Json.Serialization;

namespace Allinone.Services.Uds.Common
{
    /// <summary>JSON 写服务参数预设（0x2E/0x2F/0x31）：在基类基础上增加 DefaultValue</summary>
    public class UdsWriteParameterPresetJson : UdsParameterPresetJson
    {
        [JsonPropertyName("DefaultValue"), JsonPropertyOrder(2)]
        public string DefaultValue { get; set; } = string.Empty;
    }
}
