using System;
using System.Collections.Generic;
using System.Globalization;

namespace Allinone.Services.Uds.Common
{
    /// <summary>
    /// 参数标识符名称目录（不可变实例）。按「服务 SID + 标识符」索引
    /// DID（0x22/0x2E/0x2F）与例程 RID（0x31）的名称，数据来自 UDS 配置的 ParameterPreset 节。
    /// 由 <see cref="UdsConfigService"/> 在配置加载成功后构造并注入，替代旧的静态全局表；
    /// 服务清单通过 <see cref="UdsParameterPresetConfig.EnumerateAll"/> 枚举，本类不硬编码服务分支。
    /// </summary>
    public sealed class ParameterNameCatalog
    {
        /// <summary>空目录：所有标识符仅显示十六进制。</summary>
        public static readonly ParameterNameCatalog Empty = new(null);

        private readonly Dictionary<(byte Sid, ushort Identifier), string> _names;

        public ParameterNameCatalog(UdsParameterPresetConfig? presets) => _names = Build(presets);

        /// <summary>按服务查询名称；未收录返回空串，由调用方回退为仅十六进制。</summary>
        public string Describe(byte sid, ushort identifier) =>
            _names.TryGetValue((sid, identifier), out var name) ? name : string.Empty;

        private static Dictionary<(byte Sid, ushort Identifier), string> Build(UdsParameterPresetConfig? presets)
        {
            var map = new Dictionary<(byte, ushort), string>();
            if (presets == null)
                return map;

            foreach (var (sid, servicePresets) in presets.EnumerateAll())
            {
                foreach (var preset in servicePresets)
                {
                    var identifier = preset?.DataIdentifier;
                    if (identifier == null || string.IsNullOrWhiteSpace(identifier.DataIdentifier))
                        continue;

                    string hex = identifier.DataIdentifier.Trim();
                    if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                        hex = hex[2..];
                    if (!ushort.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort id))
                        continue;

                    string name = identifier.DidDescription?.Trim() ?? string.Empty;
                    if (name.Length == 0)
                        continue;

                    map.TryAdd((sid, id), name);
                }
            }
            return map;
        }
    }
}
