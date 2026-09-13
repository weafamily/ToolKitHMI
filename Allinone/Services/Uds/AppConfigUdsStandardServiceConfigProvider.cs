using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Allinone.Globals;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Uds
{
    /// <summary>
    /// <see cref="IUdsStandardServiceConfigProvider"/> 的内嵌资源实现。
    /// 从程序集内嵌 JSON 资源（<c>Files.Uds_BuiltinStandardServices.json</c>，由 csproj
    /// EmbeddedResource 嵌入，随单文件自包含发布打包进 exe）读取标准诊断服务目录
    /// （每个条目含 Sid/DisplayName 字段，JSON 结构见该资源文件）。
    /// 资源缺失/空/全部非法/JSON 格式错误时返回<b>空集合</b>（真实加载，
    /// 无硬编码兜底）：服务下拉无可选项、SelectedService 保持 null——
    /// 运维需修正嵌入资源后重新发布恢复。
    /// </summary>
    public class AppConfigUdsStandardServiceConfigProvider : IUdsStandardServiceConfigProvider
    {
        /// <summary>内嵌 JSON 资源名（csproj EmbeddedResource 的 LogicalName）</summary>
        public const string ResourceName = "Files.Uds_BuiltinStandardServices.json";

        private static readonly JsonSerializerOptions ReadOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        private readonly ILogService? _log;
        private readonly Func<string?>? _jsonLoader;
        private IReadOnlyList<UdsServiceDescriptor>? _cachedServices;

        /// <summary>
        /// 构造提供者。
        /// </summary>
        /// <param name="log">日志服务（可为 null，仅影响告警输出）</param>
        /// <param name="jsonLoader">JSON 原文加载委托（测试注入，绕过内嵌资源读取）；
        /// null 时经 <see cref="EmbeddedResourceHelper.ReadResourceAsString"/> 读取内嵌资源</param>
        public AppConfigUdsStandardServiceConfigProvider(ILogService? log = null, Func<string?>? jsonLoader = null)
        {
            _log = log;
            _jsonLoader = jsonLoader;
        }

        /// <inheritdoc />
        public IReadOnlyList<UdsServiceDescriptor> GetStandardServices()
        {
            if (_cachedServices != null)
                return _cachedServices;

            var services = ParseServices(LoadJson());
            if (services.Count == 0)
            {
                _log?.Warn($"[UDS Config] 内嵌标准服务目录缺失或全部非法（资源={ResourceName}），" +
                           "返回空集合：诊断服务下拉无可选项、SelectedService 保持 null");
            }
            else
            {
                _log?.Debug($"[UDS Config] 已加载内嵌标准服务目录 {services.Count} 项（资源={ResourceName}）");
            }
            _cachedServices = services;
            return _cachedServices;
        }

        /// <summary>加载内嵌 JSON：优先测试注入委托，否则读内嵌资源；资源缺失/解析异常时兜底返回 null</summary>
        private UdsBuiltinStandardServicesDto? LoadJson()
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
                _log?.Warn($"[UDS Config] 读取内嵌资源 {ResourceName} 失败，标准服务目录返回空集合 — {ex.Message}");
                return null;
            }

            if (string.IsNullOrWhiteSpace(json))
                return null;

            try
            {
                return JsonSerializer.Deserialize<UdsBuiltinStandardServicesDto>(json, ReadOptions);
            }
            catch (JsonException ex)
            {
                _log?.Warn($"[UDS Config] 解析内嵌资源 {ResourceName} 失败（JSON 格式错误），标准服务目录返回空集合 — {ex.Message}");
                return null;
            }
        }

        /// <summary>解析 JSON 内全部服务条目；非法条目跳过（仅收集可完整解析的条目）</summary>
        private List<UdsServiceDescriptor> ParseServices(UdsBuiltinStandardServicesDto? dto)
        {
            var result = new List<UdsServiceDescriptor>();
            var elements = dto?.Services;
            if (elements == null)
                return result;

            foreach (var element in elements)
            {
                // 容忍属性值周围空白（与 udsCanIdPresets 解析行为一致）
                var sidHex = element.Sid?.Trim();
                var displayName = element.DisplayName?.Trim();
                if (!TryParseSidValue(sidHex, out var sid) || string.IsNullOrWhiteSpace(displayName))
                {
                    _log?.Warn($"[UDS Config] 标准服务条目非法，已跳过 — sid='{sidHex}' displayName='{displayName}'" +
                               "（期望：sid 为 0x 前缀十六进制字节（≤ 0xFF），displayName 非空）");
                    continue;
                }

                result.Add(new UdsServiceDescriptor
                {
                    Sid = sid,
                    // 显示层统一格式（与历史 VM 硬编码格式一致）
                    DisplayName = $"0x{sid:X2} - {displayName}"
                });
            }
            return result;
        }

        /// <summary>DTO：内嵌 JSON 根对象</summary>
        private sealed class UdsBuiltinStandardServicesDto
        {
            public List<UdsBuiltinStandardServiceDto>? Services { get; set; }
        }

        /// <summary>DTO：单条服务</summary>
        private sealed class UdsBuiltinStandardServiceDto
        {
            public string? Sid { get; set; }
            public string? DisplayName { get; set; }
        }

        /// <summary>
        /// 解析十六进制 SID 字符串（"0x" 前缀，容忍大小写），值域 (0, 0xFF]。
        /// </summary>
        internal static bool TryParseSidValue(string? hex, out byte value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(hex))
                return false;
            if (!hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return false;
            if (!byte.TryParse(hex.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
                return false;
            return value > 0;
        }
    }
}
