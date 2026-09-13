using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using Allinone.Globals;
using Allinone.Models.Uds;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Common;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Uds
{
    /// <summary>
    /// <see cref="IUdsCanIdConfigProvider"/> 的内嵌资源实现。
    /// 从程序集内嵌 JSON 资源（<c>Files.Uds_BuiltinCanIdPresets.json</c>，由 csproj
    /// EmbeddedResource 嵌入，随单文件自包含发布打包进 exe）读取内置诊断 CanId 预设
    /// （每组含 Name/RequestCanId/ResponseCanId/FunctionCanId/EmbeddedConfig 字段，
    /// JSON 结构见该资源文件）。资源缺失/空/全部非法/JSON 格式错误时返回
    /// <b>空集合</b>（真实加载，无硬编码兜底）：寻址下拉无可选项、不执行安全算法
    /// 单向联动、不加载嵌入式出厂配置，CanId 门禁同样拒绝外部配置加载——
    /// 运维需修正嵌入资源后重新发布恢复。
    /// </summary>
    public class AppConfigUdsCanIdConfigProvider : IUdsCanIdConfigProvider
    {
        /// <summary>内嵌 JSON 资源名（csproj EmbeddedResource 的 LogicalName）</summary>
        public const string ResourceName = "Files.Uds_BuiltinCanIdPresets.json";

        /// <summary>29 位扩展帧 CAN ID 上限</summary>
        private const uint MaxCanIdValue = 0x1FFFFFFF;

        private static readonly JsonSerializerOptions ReadOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        private readonly ILogService? _log;
        private readonly Func<string?>? _jsonLoader;
        private IReadOnlyList<CanIdSet>? _cachedPresets;

        /// <summary>
        /// 构造提供者。
        /// </summary>
        /// <param name="log">日志服务（可为 null，仅影响告警输出）</param>
        /// <param name="jsonLoader">JSON 原文加载委托（测试注入，绕过内嵌资源读取）；
        /// null 时经 <see cref="EmbeddedResourceHelper.ReadResourceAsString"/> 读取内嵌资源</param>
        public AppConfigUdsCanIdConfigProvider(ILogService? log = null, Func<string?>? jsonLoader = null)
        {
            _log = log;
            _jsonLoader = jsonLoader;
        }

        /// <inheritdoc />
        public IReadOnlyList<CanIdSet> GetBuiltInPresets()
        {
            if (_cachedPresets != null)
                return _cachedPresets;

            var presets = ParsePresets(LoadJson());
            if (presets.Count == 0)
            {
                _log?.Warn($"[UDS Config] 内嵌 UDS CanId 预设缺失或全部非法（资源={ResourceName}），" +
                           "返回空集合：寻址下拉无可选项、安全算法不联动、CanId 门禁将拒绝外部配置加载");
            }
            else
            {
                _log?.Debug($"[UDS Config] 已加载内嵌 UDS CanId 预设 {presets.Count} 组（资源={ResourceName}）");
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

        /// <summary>加载内嵌 JSON：优先测试注入委托，否则读内嵌资源；资源缺失/解析异常时兜底返回 null</summary>
        private UdsBuiltinCanIdPresetsDto? LoadJson()
        {
            string? json;
            try
            {
                json = _jsonLoader != null
                    ? _jsonLoader()
                    : EmbeddedResourceHelper.ReadResourceAsString(ResourceName);
            }
            catch (Exception ex)
            {
                _log?.Warn($"[UDS Config] 读取内嵌资源 {ResourceName} 失败，预设返回空集合 — {ex.Message}");
                return null;
            }

            if (string.IsNullOrWhiteSpace(json))
                return null;

            try
            {
                return JsonSerializer.Deserialize<UdsBuiltinCanIdPresetsDto>(json, ReadOptions);
            }
            catch (JsonException ex)
            {
                _log?.Warn($"[UDS Config] 解析内嵌资源 {ResourceName} 失败（JSON 格式错误），预设返回空集合 — {ex.Message}");
                return null;
            }
        }

        /// <summary>解析 JSON 内全部预设条目；非法条目跳过（仅收集可完整解析的条目）</summary>
        private List<CanIdSet> ParsePresets(UdsBuiltinCanIdPresetsDto? dto)
        {
            var result = new List<CanIdSet>();
            var elements = dto?.Presets;
            if (elements == null)
                return result;

            foreach (var element in elements)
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
                               $"（期望：RequestCanId/ResponseCanId/FunctionCanId 均为 0x 前缀十六进制且 ≤ 0x1FFFFFFF）");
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

        /// <summary>DTO：内嵌 JSON 根对象</summary>
        private sealed class UdsBuiltinCanIdPresetsDto
        {
            public List<UdsBuiltinCanIdPresetDto>? Presets { get; set; }
        }

        /// <summary>DTO：单条预设</summary>
        private sealed class UdsBuiltinCanIdPresetDto
        {
            public string? Name { get; set; }
            public string? RequestCanId { get; set; }
            public string? ResponseCanId { get; set; }
            public string? FunctionCanId { get; set; }
            public string? EmbeddedConfig { get; set; }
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
