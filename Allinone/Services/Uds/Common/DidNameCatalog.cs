using System;
using System.Collections.Generic;
using System.Globalization;

namespace Allinone.Services.Uds.Common
{
    /// <summary>
    /// DID 名称查表器（数据源为 UDS 配置的 <c>ParameterPreset</c> 节，0x22/0x2E/0x2F 共用）。
    /// 由 <see cref="UdsConfigService"/> 在配置加载成功后调用 <see cref="Update"/> 刷新，
    /// 使诊断日志卡片的服务描述第二列可显示「0xF195 ECUSoftwareVersionNumber」；
    /// 未收录的 DID 由调用方回退为仅十六进制。
    /// </summary>
    public static class DidNameCatalog
    {
        /// <summary>不可变字典快照：加载线程整体替换引用，UI 读取无需加锁。</summary>
        private static volatile Dictionary<ushort, string> _names = new();

        /// <summary>用配置中的 DID 预设重建查表器（空/非法条目被跳过，同 DID 保留首条）。</summary>
        public static void Update(UdsParameterPresetConfig? presets)
        {
            var map = new Dictionary<ushort, string>();

            if (presets != null)
            {
                Add(map, presets.Service0x22);
                Add(map, presets.Service0x2E);
                Add(map, presets.Service0x2F);
            }

            _names = map;
        }

        /// <summary>查 DID 名称；未收录返回空串，由调用方回退为仅十六进制。</summary>
        public static string Describe(ushort did) =>
            _names.TryGetValue(did, out var name) ? name : string.Empty;

        private static void Add(Dictionary<ushort, string> map, IEnumerable<UdsParameterPresetJson>? presets)
        {
            if (presets == null)
                return;

            foreach (var preset in presets)
            {
                var identifier = preset?.DataIdentifier;
                if (identifier == null || string.IsNullOrWhiteSpace(identifier.DataIdentifier))
                    continue;

                string hex = identifier.DataIdentifier.Trim();
                if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                    hex = hex[2..];
                if (!ushort.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort did))
                    continue;

                string name = identifier.DidDescription?.Trim() ?? string.Empty;
                if (name.Length == 0)
                    continue;

                map.TryAdd(did, name);
            }
        }
    }
}
