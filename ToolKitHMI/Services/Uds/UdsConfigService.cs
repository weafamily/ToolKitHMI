using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Globals;

namespace ToolKitHMI.Services.Uds
{
    /// <summary>
    /// UDS 配置服务（Repository 模式）。
    /// 负责从 JSON 文件/嵌入式 JSON 资源加载、保存诊断服务配置和 DID 预设。
    /// </summary>
    public class UdsConfigService : IUdsConfigService
    {
        private readonly ILogService? _log;
        private readonly IUdsCanIdConfigProvider? _canIdConfigProvider;
        private readonly IUdsStandardServiceConfigProvider? _standardServiceConfigProvider;
        private readonly Func<string, string?> _embeddedResourceReader;
        private string _configFilePath;
        private UdsServiceRootConfig _config = new();

        // M-9 修复：使用 Lazy 线程安全初始化模板缓存
        private readonly Lazy<UdsServiceRootConfig> _templateCache;

        // M-10 修复：事件锁，保护订阅/退订/Invoke 的线程安全
        private readonly object _eventLock = new();
        private EventHandler? _configChangedHandlers;

        /// <summary>
        /// 当前配置（P1-20：防御性深拷贝——服务是配置的唯一所有权人）。
        /// 返回 JSON 往返拷贝：外部修改返回对象不影响服务内部状态（内部状态只经
        /// LoadConfigAsync/SaveConfigAsync/ConfigChanged 变更），杜绝"外部改引用绕过
        /// 加载流程"的状态不一致；配置 KB 级、低频访问，拷贝开销可忽略。
        /// </summary>
        public UdsServiceRootConfig CurrentConfig
        {
            get
            {
                var json = JsonSerializer.Serialize(_config, _jsonOptions);
                return JsonSerializer.Deserialize<UdsServiceRootConfig>(json, _jsonOptions)
                    ?? new UdsServiceRootConfig();
            }
        }
        public string ConfigFilePath => _configFilePath;
        public bool ConfigFileExists => File.Exists(_configFilePath);

        public event EventHandler? ConfigChanged
        {
            add { lock (_eventLock) _configChangedHandlers += value; }
            remove { lock (_eventLock) _configChangedHandlers -= value; }
        }

        private static readonly JsonSerializerOptions _jsonOptions = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = null,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        /// <summary>
        /// 构造配置服务。
        /// </summary>
        /// <param name="configFilePath">默认配置文件路径</param>
        /// <param name="log">日志服务（可为 null）</param>
        /// <param name="canIdConfigProvider">内置 CanId 预设提供者（app.config）；
        /// 非 null 时启用加载门禁——外部/嵌入式配置的诊断 CanId 三元组与内置预设均不匹配则拒绝加载；
        /// null 时跳过门禁（生产经 DI 注入，测试可不注入）</param>
        /// <param name="standardServiceConfigProvider">标准服务目录提供者（app.config）；
        /// 非 null 时导出模板的 Services 段由其生成（单一数据源）；
        /// null 时模板 Services 段为空（服务目录不写入 JSON）</param>
        /// <param name="embeddedResourceReader">嵌入式资源读取委托（默认
        /// <see cref="EmbeddedResourceHelper.ReadResourceAsString"/>；测试注入内存字典模拟）</param>
        public UdsConfigService(string configFilePath, ILogService? log = null,
            IUdsCanIdConfigProvider? canIdConfigProvider = null,
            IUdsStandardServiceConfigProvider? standardServiceConfigProvider = null,
            Func<string, string?>? embeddedResourceReader = null)
        {
            _configFilePath = configFilePath;
            _log = log;
            _canIdConfigProvider = canIdConfigProvider;
            _standardServiceConfigProvider = standardServiceConfigProvider;
            _embeddedResourceReader = embeddedResourceReader ?? EmbeddedResourceHelper.ReadResourceAsString;
            _templateCache = new Lazy<UdsServiceRootConfig>(BuildTemplateConfig,
                LazyThreadSafetyMode.ExecutionAndPublication);
        }

        /// <summary>
        /// 从指定路径的 JSON 文件异步加载配置。
        /// 加载成功后更新内部 ConfigFilePath，后续 SaveConfigAsync() 将保存到新路径。
        /// </summary>
        /// <param name="filePath">JSON 配置文件完整路径</param>
        /// <returns>成功返回 true；文件不存在或解析失败返回 false（保持原有配置不变）</returns>
        public async Task<bool> LoadConfigAsync(string filePath)
        {
            try
            {
                if (!File.Exists(filePath))
                    return false;

                var json = await File.ReadAllTextAsync(filePath, Encoding.UTF8);
                var config = DeserializeConfig(json);
                if (config == null)
                    return false;

                if (!ApplyLoadedConfig(config, filePath))
                    return false;

                _configFilePath = filePath;  // 后续 SaveConfigAsync 保存到新路径
                return true;
            }
            catch (Exception ex)
            {
                _log?.Error(ex, $"[UDS Config] 从 {filePath} 加载配置失败");
                return false;
            }
        }

        /// <summary>
        /// 从嵌入式 JSON 资源加载配置（app.config udsCanIdPresets 的 embeddedConfig 关联）。
        /// 应用作出厂默认配置（启动时自动加载）或切换寻址预设时的联动加载。
        /// 同样受 CanId 门禁约束（嵌入式配置 CanId 必须匹配内置预设）；
        /// 加载成功<b>不更新</b> ConfigFilePath（嵌入式资源无文件路径，
        /// SaveConfigAsync 仍保存到原路径）。
        /// </summary>
        /// <param name="resourceName">嵌入式资源名（csproj EmbeddedResource 的 LogicalName）</param>
        /// <returns>成功返回 true；资源不存在或解析失败返回 false（保持原有配置不变）</returns>
        public Task<bool> LoadEmbeddedConfigAsync(string resourceName)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(resourceName))
                    return Task.FromResult(false);

                var json = _embeddedResourceReader(resourceName);
                if (string.IsNullOrWhiteSpace(json))
                {
                    _log?.Warn($"[UDS Config] 嵌入式配置资源不存在或为空 — 资源={resourceName}");
                    return Task.FromResult(false);
                }

                var config = DeserializeConfig(json);
                if (config == null)
                    return Task.FromResult(false);

                return Task.FromResult(ApplyLoadedConfig(config, $"embedded:{resourceName}"));
            }
            catch (Exception ex)
            {
                _log?.Error(ex, $"[UDS Config] 从嵌入式资源 {resourceName} 加载配置失败");
                return Task.FromResult(false);
            }
        }

        /// <summary>反序列化 JSON 文本为配置对象（null/空文本返回 null）。
        /// 剥离 UTF-8 BOM 前缀：StreamReader 读流时已剥离，但字符串直传场景
        /// （委托注入/未来读取方式）需防御——<see cref="JsonSerializer"/> 不容忍 BOM。</summary>
        private static UdsServiceRootConfig? DeserializeConfig(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;
            if (json[0] == '\uFEFF')
                json = json[1..];
            return JsonSerializer.Deserialize<UdsServiceRootConfig>(json, _jsonOptions);
        }

        /// <summary>
        /// 应用已反序列化的配置到服务内部状态（文件/嵌入式资源加载的公共路径）：
        /// null 字段防御 → CanId 门禁 → 更新 _config → 触发 ConfigChanged。
        /// </summary>
        /// <param name="config">已反序列化的配置对象</param>
        /// <param name="sourceDescription">来源描述（文件路径或 embedded:资源名，用于日志）</param>
        /// <returns>门禁通过并应用返回 true；拒绝返回 false（内部状态不变）</returns>
        private bool ApplyLoadedConfig(UdsServiceRootConfig config, string sourceDescription)
        {
            // 防御 JSON 中显式 null 字段覆盖默认值（System.Text.Json 会用 null 覆盖 = new() 初始值）
            config.Connection ??= new UdsConnectionConfig();
            config.Services ??= new List<UdsServiceConfig>();
            config.ParameterPreset ??= new UdsParameterPresetConfig();
            config.CmdPresets ??= new List<string>();

            // 加载门禁：配置的诊断 CanId 三元组必须匹配内置预设（app.config
            // udsCanIdPresets）之一，均不匹配则拒绝加载——防止错误 ECU 的配置把
            // 诊断报文发往错误 CAN ID。拒绝时 CurrentConfig/ConfigFilePath 保持
            // 不变（"不加载外部配置数据"）；provider 未注入（null）时跳过门禁。
            if (_canIdConfigProvider != null && !_canIdConfigProvider.IsMatch(config.Connection))
            {
                _log?.Warn($"[UDS Config] 配置诊断 CanId (TX={config.Connection.RequestCanId} " +
                           $"RX={config.Connection.ResponseCanId} FN={config.Connection.FunctionCanId}) " +
                           $"与 app.config 内置预设均不匹配，拒绝加载 — 来源={sourceDescription}");
                return false;
            }

            _config = config;
            // M-10 修复：安全触发事件，锁内获取委托引用后锁外 Invoke
            EventHandler? handlers;
            lock (_eventLock) handlers = _configChangedHandlers;
            handlers?.Invoke(this, EventArgs.Empty);
            return true;
        }

        /// <summary>异步保存当前配置到 JSON 文件</summary>
        public async Task<bool> SaveConfigAsync(string? filePath = null)
        {
            try
            {
                var target = filePath ?? _configFilePath;
                var dir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                var json = JsonSerializer.Serialize(_config, _jsonOptions);
                await File.WriteAllTextAsync(target, json, Encoding.UTF8);
                return true;
            }
            catch (Exception ex)
            {
                _log?.Error(ex, $"[UDS Config] 保存配置失败: {filePath ?? _configFilePath}");
                return false;
            }
        }

        /// <summary>
        /// P1-5：导出标准模板到指定文件（只读操作）。
        /// 构建默认模板 → 序列化 → 写文件；<b>不修改当前内存配置</b>（_config 保持不变），
        /// 导出后已加载的用户配置不受影响。
        /// </summary>
        public async Task<bool> ExportTemplateAsync(string filePath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(filePath))
                    return false;

                var dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                // 每次导出新建模板实例（LastModified 带当前时间戳），不触碰 _config
                var template = BuildTemplateConfig();
                var json = JsonSerializer.Serialize(template, _jsonOptions);
                await File.WriteAllTextAsync(filePath, json, Encoding.UTF8);
                return true;
            }
            catch (Exception ex)
            {
                _log?.Error(ex, $"[UDS Config] 导出配置模板失败: {filePath}");
                return false;
            }
        }

        /// <summary>获取指定 SID 的 DID 预设列表（若当前配置无预设则回退到模板默认值）。</summary>
        public List<UdsParameterPresetJson> GetPresetsForService(byte sid)
        {
            if (_config.ParameterPreset == null)
                return new List<UdsParameterPresetJson>();

            var presets = _config.ParameterPreset.GetForService(sid);
            if (presets.Count > 0)
                return presets;

            // M-9 修复：使用 Lazy 线程安全访问模板缓存
            return _templateCache.Value.ParameterPreset.GetForService(sid);
        }

        /// <summary>获取命令序列预设列表（当前配置为空时回退到模板默认值）。</summary>
        public List<string> GetCmdPresets()
        {
            if (_config.CmdPresets != null && _config.CmdPresets.Count > 0)
                return _config.CmdPresets;

            // 未加载配置前使用模板默认命令序列
            return _templateCache.Value.CmdPresets;
        }

        /// <summary>构建完整默认模板配置（不影响当前工作配置）。
        /// Services 段由标准服务目录提供者（app.config）生成——单一数据源；
        /// provider 未注入时为空列表（服务目录不写入 JSON，加载时目录固定来自 app.config）。</summary>
        private UdsServiceRootConfig BuildTemplateConfig()
        {
            return new UdsServiceRootConfig
            {
                Version = "1.0",
                LastModified = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Description = "UDS 诊断服务默认配置",
                Connection = new UdsConnectionConfig
                {
                    RequestCanId = "0x725",
                    ResponseCanId = "0x7A5",
                    FunctionCanId = "0x7DF",
                    SecurityAlgorithm = "B70KSVIU",
                    SessionTimeoutSeconds = 5,
                    FdFrame = true,
                    FdBrs = true
                },
                Services = _standardServiceConfigProvider != null
                    ? _standardServiceConfigProvider.GetStandardServices()
                        .Select(d => new UdsServiceConfig
                        {
                            Sid = $"0x{d.Sid:X2}",
                            // 原始名（不含 SID 前缀，与模板历史格式一致）——
                            // DisplayName 在 JSON 中仅作文档性信息，加载时不覆盖 UI 目录
                            DisplayName = d.DisplayName.StartsWith($"0x{d.Sid:X2} - ", StringComparison.Ordinal)
                                ? d.DisplayName.Substring($"0x{d.Sid:X2} - ".Length)
                                : d.DisplayName
                        })
                        .ToList()
                    : new List<UdsServiceConfig>(),
                ParameterPreset = new UdsParameterPresetConfig
                {
                    Service0x22 = new List<UdsParameterPresetJson>
                    {
                        new()
                        {
                            IsDefault = true,
                            DataIdentifier = new UdsDataIdentifierJson
                            {
                                DataIdentifier = "0xF195",
                                DidDescription = "ECUSoftwareVersionNumber",
                            }
                        }

                    },
                    Service0x2E = new List<UdsWriteParameterPresetJson>
                    {
                        new()
                        {
                            IsDefault = true,
                            DataIdentifier = new UdsDataIdentifierJson
                            {
                                DataIdentifier = "0xF190",
                                DidDescription = "VIN",
                            },
                            DefaultValue = "00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00"
                        },
                        new()
                        {
                            DataIdentifier = new UdsDataIdentifierJson
                            {
                                DataIdentifier = "0xF1A1",
                                DidDescription = "VehicleConfiguration",
                            },
                            DefaultValue = "00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00"
                        }
                    },
                    Service0x2F = new List<UdsWriteParameterPresetJson>
                    {
                        new()
                        {
                            IsDefault = true,
                            DataIdentifier = new UdsDataIdentifierJson
                            {
                                DataIdentifier = "0xFDA0",
                                DidDescription = "HardwardOutputPortStatus",
                            },
                            DefaultValue = "00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00"
                        }
                    },
                    Service0x31 = new List<UdsWriteParameterPresetJson>
                    {
                        new()
                        {
                            IsDefault = true,
                            DataIdentifier = new UdsDataIdentifierJson
                            {
                                DataIdentifier = "0x7C23",
                                DidDescription = "Test Frame Control",
                            },
                            DefaultValue = "00 00 00 00 00 00 00 00"
                        }
                    }
                },
                CmdPresets = new List<string>
                {
                    "$Cmd:1003,2701,解锁安全等级Level1"
                }
            };
        }
    }
}
