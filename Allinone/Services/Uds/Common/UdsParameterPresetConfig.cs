using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Allinone.Services.Uds.Common
{
    /// <summary>参数预设总配置</summary>
    public class UdsParameterPresetConfig
    {
        [JsonPropertyName("0x22")]
        public List<UdsParameterPresetJson>? Service0x22 { get; set; }

        [JsonPropertyName("0x2E")]
        public List<UdsWriteParameterPresetJson>? Service0x2E { get; set; }

        [JsonPropertyName("0x2F")]
        public List<UdsWriteParameterPresetJson>? Service0x2F { get; set; }

        [JsonPropertyName("0x31")]
        public List<UdsWriteParameterPresetJson>? Service0x31 { get; set; }

        public List<UdsParameterPresetJson> GetForService(byte sid) => sid switch
        {
            0x22 => Service0x22 ?? new(),
            0x2E => Service0x2E?.ToList<UdsParameterPresetJson>() ?? new(),
            0x2F => Service0x2F?.ToList<UdsParameterPresetJson>() ?? new(),
            0x31 => Service0x31?.ToList<UdsParameterPresetJson>() ?? new(),
            _ => new()
        };
    }
}
