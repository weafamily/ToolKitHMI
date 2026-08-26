using System;
using System.Collections.Generic;
using System.Configuration;
using System.Globalization;
using System.Linq;
using ToolKitHMI.Models.Uds;

namespace ToolKitHMI.Services.Uds
{
    /// <summary>
    /// <see cref="IUdsCanIdConfigProvider"/> 的 app.config 实现。
    /// 从自定义配置节 udsCanIdPresets 读取内置诊断 CanId 预设
    /// （每组 &lt;add&gt; 元素含 name/requestCanId/responseCanId/functionCanId 独立属性，
    /// XML 结构见 App.config）。配置节缺失/空/全部非法/配置文件格式错误时返回
    /// <b>空集合</b>（真实加载，无硬编码兜底）：寻址下拉无可选项、不执行安全算法
    /// 单向联动、不加载嵌入式出厂配置，CanId 门禁同样拒绝外部配置加载——
    /// 运维需修正 app.config 后重启应用恢复。
    /// </summary>
    public class AppConfigUdsCanIdConfigProvider : IUdsCanIdConfigProvider
    {
        /// <summary>app.config 自定义配置节名：内置诊断 CanId 预设</summary>
        public const string SectionName = "udsCanIdPresets";

        /// <summary>29 位扩展帧 CAN ID 上限</summary>
        private const uint MaxCanIdValue = 0x1FFFFFFF;

        private readonly ILogService? _log;
        private readonly Func<UdsCanIdPresetsSection?>? _sectionLoader;
        private IReadOnlyList<CanIdSet>? _cachedPresets;

        /// <summary>
        /// 构造提供者。
        /// </summary>
        /// <param name="log">日志服务（可为 null，仅影响告警输出）</param>
        /// <param name="sectionLoader">配置节加载委托（测试注入，绕过 app.config 读取）；
        /// null 时经 ConfigurationManager.GetSection 读取 app.config 的 udsCanIdPresets 节</param>
        public AppConfigUdsCanIdConfigProvider(ILogService? log = null,
            Func<UdsCanIdPresetsSection?>? sectionLoader = null)
        {
            _log = log;
            _sectionLoader = sectionLoader;
        }

        /// <inheritdoc />
        public IReadOnlyList<CanIdSet> GetBuiltInPresets()
        {
            if (_cachedPresets != null)
                return _cachedPresets;

            var presets = ParsePresets(LoadSection());
            if (presets.Count == 0)
            {
                _log?.Warn($"[UDS Config] app.config 内置 CanId 预设缺失或全部非法（配置节={SectionName}），" +
                           "返回空集合：寻址下拉无可选项、安全算法不联动、CanId 门禁将拒绝外部配置加载");
            }
            else
            {
                _log?.Debug($"[UDS Config] 已加载 app.config 内置 CanId 预设 {presets.Count} 组（配置节={SectionName}）");
            }
            _cachedPresets = presets;
            return _cachedPresets;
        }

        /// <inheritdoc />
        public bool IsMatch(UdsConnectionConfig connection)
        {
            if (connection == null)
                return false;

            // 外部配置侧任一 CanId 非法（无法解析）→ 直接判不匹配（由门禁拒绝加载）
            if (!TryParseCanIdValue(connection.RequestCanId, out var cfgTx) ||
                !TryParseCanIdValue(connection.ResponseCanId, out var cfgRx) ||
                !TryParseCanIdValue(connection.FunctionCanId, out var cfgFn))
                return false;

            foreach (var preset in GetBuiltInPresets())
            {
                if (TryParseCanIdValue(preset.RequestCanId, out var tx) &&
                    TryParseCanIdValue(preset.ResponseCanId, out var rx) &&
                    TryParseCanIdValue(preset.FunctionCanId, out var fn) &&
                    tx == cfgTx && rx == cfgRx && fn == cfgFn)
                    return true;
            }
            return false;
        }

        /// <summary>加载配置节：优先测试注入委托，否则读 app.config；配置文件格式错误时兜底返回 null</summary>
        private UdsCanIdPresetsSection? LoadSection()
        {
            try
            {
                return _sectionLoader != null
                    ? _sectionLoader()
                    : ConfigurationManager.GetSection(SectionName) as UdsCanIdPresetsSection;
            }
            catch (ConfigurationErrorsException ex)
            {
                _log?.Warn($"[UDS Config] 读取配置节 {SectionName} 失败（配置文件格式错误或节声明类型异常），" +
                           $"预设返回空集合 — {ex.Message}");
                return null;
            }
        }

        /// <summary>解析配置节内全部预设条目；非法条目跳过（仅收集可完整解析的条目）</summary>
        private List<CanIdSet> ParsePresets(UdsCanIdPresetsSection? section)
        {
            var result = new List<CanIdSet>();
            var elements = section?.Presets;
            if (elements == null)
                return result;

            foreach (var element in elements.Cast<UdsCanIdPresetElement>())
            {
                // 容忍属性值周围空白（与历史 appSettings 解析行为一致）
                var tx = element.RequestCanId?.Trim();
                var rx = element.ResponseCanId?.Trim();
                var fn = element.FunctionCanId?.Trim();
                if (!TryParseCanIdValue(tx, out _) ||
                    !TryParseCanIdValue(rx, out _) ||
                    !TryParseCanIdValue(fn, out _))
                {
                    _log?.Warn($"[UDS Config] 内置 CanId 预设条目非法，已跳过 — name='{element.Name}' " +
                               $"TX={tx} RX={rx} FN={fn}" +
                               $"（期望：requestCanId/responseCanId/functionCanId 均为 0x 前缀十六进制且 ≤ 0x1FFFFFFF）");
                    continue;
                }

                result.Add(new CanIdSet
                {
                    Name = element.Name?.Trim() ?? string.Empty,
                    EmbeddedConfigResource = element.EmbeddedConfig?.Trim() ?? string.Empty,
                    RequestCanId = tx!,
                    ResponseCanId = rx!,
                    FunctionCanId = fn!
                });
            }
            return result;
        }

        /// <summary>
        /// 解析十六进制 CanId 字符串（"0x" 前缀，容忍大小写），值域 (0, 0x1FFFFFFF]。
        /// </summary>
        internal static bool TryParseCanIdValue(string? hex, out uint value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(hex))
                return false;
            if (!hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return false;
            if (!uint.TryParse(hex.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
                return false;
            return value > 0 && value <= MaxCanIdValue;
        }
    }
}
