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

        /// <summary>
        /// 按 SID 枚举所有已配置服务的预设。名称目录据此建索引，
        /// 无需在查表器里硬编码各服务分支；新增预设服务时在此登记一行即可。
        /// </summary>
        public IEnumerable<(byte Sid, IReadOnlyList<UdsParameterPresetJson> Presets)> EnumerateAll()
        {
            if (Service0x22 != null) yield return (0x22, Service0x22);
            if (Service0x2E != null) yield return (0x2E, Service0x2E);
            if (Service0x2F != null) yield return (0x2F, Service0x2F);
            if (Service0x31 != null) yield return (0x31, Service0x31);
        }
    }
}
