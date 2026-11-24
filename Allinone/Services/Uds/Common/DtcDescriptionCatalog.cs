using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json.Serialization;

namespace Allinone.Services.Uds.Common
{
    /// <summary>DTC 描述条目（对应 UDS 配置 JSON 中 <c>DtcDescriptions</c> 数组的一条记录）。</summary>
    public sealed class DtcDescriptionEntry
    {
        /// <summary>DTC 3 字节十六进制码（6 字符，运行时查表键）。</summary>
        [JsonPropertyName("Code")]
        public string Code { get; set; } = string.Empty;

        /// <summary>英文含义。</summary>
        [JsonPropertyName("NameEn")]
        public string NameEn { get; set; } = string.Empty;

        /// <summary>中文含义。</summary>
        [JsonPropertyName("Name")]
        public string Name { get; set; } = string.Empty;

        /// <summary>故障等级（1/2/3）。</summary>
        [JsonPropertyName("Level")]
        public string Level { get; set; } = string.Empty;

        /// <summary>故障属性（开路/短路/过流/粘连/电压故障/网络故障…）。</summary>
        [JsonPropertyName("FaultType")]
        public string FaultType { get; set; } = string.Empty;

        /// <summary>故障造成影响。</summary>
        [JsonPropertyName("Effect")]
        public string Effect { get; set; } = string.Empty;

        /// <summary>可能故障原因。</summary>
        [JsonPropertyName("Causes")]
        public string Causes { get; set; } = string.Empty;

        /// <summary>维修建议。</summary>
        [JsonPropertyName("Repair")]
        public string Repair { get; set; } = string.Empty;

        /// <summary>备注。</summary>
        [JsonPropertyName("Note")]
        public string Note { get; set; } = string.Empty;
    }

    /// <summary>
    /// DTC 描述查表器（数据源为 UDS 配置的 <c>DtcDescriptions</c> 节）。
    /// 由 <see cref="UdsConfigService"/> 在每次配置加载成功后调用 <see cref="Update"/> 刷新，
    /// 因此 DTC 库随 ECU 预设（VIU/VDC）切换而切换；
    /// 配置未加载或条目缺失时查表返回空，调用方回退到「未定义的故障码」。
    /// </summary>
    public static class DtcDescriptionCatalog
    {
        /// <summary>不可变字典快照：加载线程整体替换引用，UI 读取无需加锁。</summary>
        private static volatile Dictionary<uint, DtcDescriptionEntry> _entries = new();

        /// <summary>用配置中的 DTC 列表重建查表器（空/非法条目被跳过）。</summary>
        public static void Update(IEnumerable<DtcDescriptionEntry>? entries)
        {
            var map = new Dictionary<uint, DtcDescriptionEntry>();

            if (entries != null)
            {
                foreach (var item in entries)
                {
                    if (item == null || string.IsNullOrWhiteSpace(item.Code))
                        continue;
                    if (!uint.TryParse(item.Code.Trim(), NumberStyles.HexNumber,
                            CultureInfo.InvariantCulture, out uint code))
                        continue;

                    // 同码保留首条，避免配置错误时后者覆盖前者
                    map.TryAdd(code, item);
                }
            }

            _entries = map;
        }

        /// <summary>
        /// 查 DTC 描述文本（中文名+故障属性，如「左后转向灯驱动（过流）」）；
        /// 未收录返回空串，由调用方决定回退文案。
        /// 配置中的 Name/FaultType 可能含换行（英文与中文分两行书写），
        /// 日志解析区为单行一条 DTC，故统一折叠为单个空格，避免出现意外换行。
        /// </summary>
        public static string Describe(uint code)
        {
            var entry = _entries.GetValueOrDefault(code);
            if (entry == null)
                return string.Empty;

            string name = Flatten(string.IsNullOrWhiteSpace(entry.Name) ? entry.NameEn : entry.Name);
            if (name.Length == 0)
                return string.Empty;

            string faultType = Flatten(entry.FaultType);
            return faultType.Length == 0 ? name : $"{name}（{faultType}）";
        }

        /// <summary>把任意空白（含 \r\n、制表符）折叠为单个空格，并去除首尾空白。</summary>
        private static string Flatten(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }
    }
}
