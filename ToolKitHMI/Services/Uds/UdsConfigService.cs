using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace ToolKitHMI.Services.Uds
{
    /// <summary>
    /// UDS 配置服务（Repository 模式）。
    /// 负责从 JSON 文件加载/保存诊断服务配置和 DID 预设。
    /// </summary>
    public class UdsConfigService : IUdsConfigService
    {
        private string _configFilePath;
        private UdsServiceRootConfig _config = new();
        private UdsServiceRootConfig? _templateCache;

        public UdsServiceRootConfig CurrentConfig => _config;
        public string ConfigFilePath => _configFilePath;
        public bool ConfigFileExists => File.Exists(_configFilePath);

        public event EventHandler? ConfigChanged;

        /// <summary>用默认模板替换当前配置（保留所有 DID 预设和完整服务列表）。</summary>
        public void ApplyDefaultTemplate()
        {
            CreateDefaultConfig();
        }

        private static readonly JsonSerializerOptions _jsonOptions = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = null, // 保持原始属性名
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping // 保留中文等非 ASCII 字符原文
        };

        public UdsConfigService(string configFilePath)
        {
            _configFilePath = configFilePath;
        }

        /// <summary>
        /// 从指定路径的 JSON 文件加载配置。
        /// 加载成功后更新内部 ConfigFilePath，后续 SaveConfig() 将保存到新路径。
        /// </summary>
        /// <param name="filePath">JSON 配置文件完整路径</param>
        /// <returns>成功返回 true；文件不存在或解析失败返回 false（保持原有配置不变）</returns>
        public bool LoadConfig(string filePath)
        {
            try
            {
                if (!File.Exists(filePath))
                    return false;

                var json = File.ReadAllText(filePath, Encoding.UTF8);
                var config = JsonSerializer.Deserialize<UdsServiceRootConfig>(json, _jsonOptions);
                if (config == null)
                    return false;

                _config = config;
                _configFilePath = filePath;  // 后续 SaveConfig 保存到新路径
                ConfigChanged?.Invoke(this, EventArgs.Empty);
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[UDS] 从 {filePath} 加载配置失败: {ex.Message}");
                return false;
            }
        }

        /// <summary>保存当前配置到 JSON 文件</summary>
        public bool SaveConfig(string? filePath = null)
        {
            try
            {
                var target = filePath ?? _configFilePath;
                var dir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                var json = JsonSerializer.Serialize(_config, _jsonOptions);
                File.WriteAllText(target, json, Encoding.UTF8);
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[UDS] 保存配置失败: {ex.Message}");
                return false;
            }
        }

        /// <summary>获取指定 SID 的 DID 预设列表（若当前配置无预设则回退到模板默认值）。</summary>
        public List<UdsParameterPresetJson> GetPresetsForService(byte sid)
        {
            var presets = _config.ParameterPreset.GetForService(sid);
            if (presets.Count > 0)
                return presets;

            // 回退到模板预设（缓存惰性创建）
            _templateCache ??= BuildTemplateConfig();
            return _templateCache.ParameterPreset.GetForService(sid);
        }

        /// <summary>创建默认诊断服务配置（设置到当前工作配置）。</summary>
        private void CreateDefaultConfig()
        {
            _config = BuildTemplateConfig();
        }

        /// <summary>构建完整默认模板配置（不影响当前工作配置）。</summary>
        private UdsServiceRootConfig BuildTemplateConfig()
        {
            return new UdsServiceRootConfig
            {
                Version = "1.0",
                LastModified = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Description = "UDS 诊断服务默认配置",
                Connection = new UdsConnectionConfig
                {
                    RequestCanId = "0x7E4",
                    ResponseCanId = "0x7EC",
                    FunctionCanId = "0x7DF",
                    SecurityAlgorithm = "B70KS"
                },
                Services = new List<UdsServiceConfig>
                {
                    new() { Sid = "0x10", DisplayName = "诊断会话控制" },                    
                    new() { Sid = "0x27", DisplayName = "安全访问" },
                    new() { Sid = "0x22", DisplayName = "按标识符读取数据" },
                    new() { Sid = "0x2E", DisplayName = "按标识符写入数据" },
                    new() { Sid = "0x2F", DisplayName = "输入输出控制" },
                    new() { Sid = "0x31", DisplayName = "路由控制" },
                    //new() { Sid = "0x3E", DisplayName = "诊断设备在线" },
                    new() { Sid = "0x11", DisplayName = "ECU 复位" },
                    new() { Sid = "0x14", DisplayName = "清除诊断信息" },
                    new() { Sid = "0x19", DisplayName = "读取 DTC 信息" },
                    new() { Sid = "0x28", DisplayName = "通信控制" },
                    new() { Sid = "0x85", DisplayName = "DTC 设置控制" },
                    new() { Sid = "0x23", DisplayName = "按地址读取内存" }
                },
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
                        },
                        new()
                        {
                            IsDefault = true,
                            DataIdentifier = new UdsDataIdentifierJson
                            {
                                DataIdentifier = "0xF191",
                                DidDescription = "ECUHardwareVersionNumber",
                            }
                        },
                        new()
                        {
                            IsDefault = false,
                            DataIdentifier = new UdsDataIdentifierJson
                            {
                                DataIdentifier = "0xF190",
                                DidDescription = "VIN",
                            }
                        },
                        new()
                        {
                            IsDefault = false,
                            DataIdentifier = new UdsDataIdentifierJson
                            {
                                DataIdentifier = "0xF1A1",
                                DidDescription = "VehicleConfiguration",
                            }
                        },
                        new()
                        {
                            IsDefault = false,
                            DataIdentifier = new UdsDataIdentifierJson
                            {
                                DataIdentifier = "0xF183",
                                DidDescription = "BootloaderSoftwareVersionNumber",
                            }
                        },
                        new()
                        {
                            IsDefault = false,
                            DataIdentifier = new UdsDataIdentifierJson
                            {
                                DataIdentifier = "0xF184",
                                DidDescription = "ApplicationSoftwareFingerPrint",
                            }
                        },
                        new()
                        {
                            IsDefault = false,
                            DataIdentifier = new UdsDataIdentifierJson
                            {
                                DataIdentifier = "0xF18A",
                                DidDescription = "SupplierCode",
                            }
                        },
                        new()
                        {
                            IsDefault = false,
                            DataIdentifier = new UdsDataIdentifierJson
                            {
                                DataIdentifier = "0x0FD1",
                                DidDescription = "VehicleFunctionID",
                            }
                        },
                        new()
                        {
                            IsDefault = false,
                            DataIdentifier = new UdsDataIdentifierJson
                            {
                                DataIdentifier = "0xF010",
                                DidDescription = "CalibrationSoftwareVersionNumber",
                            }
                        },
                        new()
                        {
                            IsDefault = false,
                            DataIdentifier = new UdsDataIdentifierJson
                            {
                                DataIdentifier = "0x20F7",
                                DidDescription = "Read Key Number",
                            }
                        },
                        new()
                        {
                            DataIdentifier = new UdsDataIdentifierJson
                            {
                                DataIdentifier = "0xFDA0",
                                DidDescription = "HardwardOutputPortStatus",
                            }
                        },

                    },
                    Service0x2E = new List<UdsParameterPresetJson>
                    {
                        new()
                        {
                            DataIdentifier = new UdsDataIdentifierJson
                            {
                                DataIdentifier = "0xF190",
                                DidDescription = "VIN",
                            }
                        },
                        new()
                        {
                            DataIdentifier = new UdsDataIdentifierJson
                            {
                                DataIdentifier = "0xF1A1",
                                DidDescription = "VehicleConfiguration",
                            }
                        }
                    },
                    Service0x2F = new List<UdsParameterPresetJson>
                    {
                        new()
                        {
                            DataIdentifier = new UdsDataIdentifierJson
                            {
                                DataIdentifier = "0xFDA0",
                                DidDescription = "HardwardOutputPortStatus",
                            }
                        }
                    },
                    Service0x31 = new List<UdsParameterPresetJson>
                    {
                        new()
                        {
                            DataIdentifier = new UdsDataIdentifierJson
                            {
                                DataIdentifier = "0x8023",
                                DidDescription = "VDC Test Frame",
                            }
                        },
                        new()
                        {
                            DataIdentifier = new UdsDataIdentifierJson
                            {
                                DataIdentifier = "0x3048",
                                DidDescription = "IGN Control",
                            }
                        },
                    }
                }
            };
        }
    }
}
