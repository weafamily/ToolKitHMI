using System;
using System.Collections.Generic;
using System.Configuration;
using System.Globalization;
using System.Linq;

namespace ToolKitHMI.Services.Uds
{
    /// <summary>
    /// <see cref="IUdsStandardServiceConfigProvider"/> 的 app.config 实现。
    /// 从自定义配置节 udsStandardServices 读取标准诊断服务目录
    /// （每个 &lt;add&gt; 元素含 sid/displayName 独立属性，XML 结构见 App.config）。
    /// 配置节缺失/空/全部非法/配置文件格式错误时返回<b>空集合</b>（真实加载，
    /// 无硬编码兜底）：服务下拉无可选项、SelectedService 保持 null——
    /// 运维需修正 app.config 后重启应用恢复。
    /// </summary>
    public class AppConfigUdsStandardServiceConfigProvider : IUdsStandardServiceConfigProvider
    {
        /// <summary>app.config 自定义配置节名：UDS 标准诊断服务目录</summary>
        public const string SectionName = "udsStandardServices";

        private readonly ILogService? _log;
        private readonly Func<UdsStandardServicesSection?>? _sectionLoader;
        private IReadOnlyList<UdsServiceDescriptor>? _cachedServices;

        /// <summary>
        /// 构造提供者。
        /// </summary>
        /// <param name="log">日志服务（可为 null，仅影响告警输出）</param>
        /// <param name="sectionLoader">配置节加载委托（测试注入，绕过 app.config 读取）；
        /// null 时经 ConfigurationManager.GetSection 读取 app.config 的 udsStandardServices 节</param>
        public AppConfigUdsStandardServiceConfigProvider(ILogService? log = null,
            Func<UdsStandardServicesSection?>? sectionLoader = null)
        {
            _log = log;
            _sectionLoader = sectionLoader;
        }

        /// <inheritdoc />
        public IReadOnlyList<UdsServiceDescriptor> GetStandardServices()
        {
            if (_cachedServices != null)
                return _cachedServices;

            var services = ParseServices(LoadSection());
            if (services.Count == 0)
            {
                _log?.Warn($"[UDS Config] app.config 标准服务目录缺失或全部非法（配置节={SectionName}），" +
                           "返回空集合：诊断服务下拉无可选项、SelectedService 保持 null");
            }
            else
            {
                _log?.Debug($"[UDS Config] 已加载 app.config 标准服务目录 {services.Count} 项（配置节={SectionName}）");
            }
            _cachedServices = services;
            return _cachedServices;
        }

        /// <summary>加载配置节：优先测试注入委托，否则读 app.config；配置文件格式错误时兜底返回 null</summary>
        private UdsStandardServicesSection? LoadSection()
        {
            try
            {
                return _sectionLoader != null
                    ? _sectionLoader()
                    : ConfigurationManager.GetSection(SectionName) as UdsStandardServicesSection;
            }
            catch (ConfigurationErrorsException ex)
            {
                _log?.Warn($"[UDS Config] 读取配置节 {SectionName} 失败（配置文件格式错误或节声明类型异常），" +
                           $"标准服务目录返回空集合 — {ex.Message}");
                return null;
            }
        }

        /// <summary>解析配置节内全部服务条目；非法条目跳过（仅收集可完整解析的条目）</summary>
        private List<UdsServiceDescriptor> ParseServices(UdsStandardServicesSection? section)
        {
            var result = new List<UdsServiceDescriptor>();
            var elements = section?.Services;
            if (elements == null)
                return result;

            foreach (var element in elements.Cast<UdsStandardServiceElement>())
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
