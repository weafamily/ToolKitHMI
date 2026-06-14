using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace ToolKitHMI.Services.Uds
{
    /// <summary>
    /// UDS 配置服务（Repository 模式）。
    /// 负责从 JSON 文件加载/保存诊断服务配置和 DID 预设。
    /// </summary>
    public class UdsConfigService : IUdsConfigService
    {
        private readonly string _configFilePath;
        private UdsServiceRootConfig _config = new();

        public UdsServiceRootConfig CurrentConfig => _config;
        public string ConfigFilePath => _configFilePath;
        public bool ConfigFileExists => File.Exists(_configFilePath);

        public event EventHandler? ConfigChanged;

        private static readonly JsonSerializerOptions _jsonOptions = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = null, // 保持原始属性名
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
        };

        public UdsConfigService(string configFilePath)
        {
            _configFilePath = configFilePath;
        }

        /// <summary>从 JSON 文件加载配置，文件不存在则从默认资源创建</summary>
        public bool LoadConfig()
        {
            try
            {
                if (File.Exists(_configFilePath))
                {
                    var json = File.ReadAllText(_configFilePath, Encoding.UTF8);
                    var config = JsonSerializer.Deserialize<UdsServiceRootConfig>(json, _jsonOptions);
                    if (config != null)
                    {
                        _config = config;
                        ConfigChanged?.Invoke(this, EventArgs.Empty);
                        return true;
                    }
                }
                else
                {
                    CreateDefaultConfig();
                    SaveConfig();
                }
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[UDS] 加载配置失败: {ex.Message}");
                CreateDefaultConfig();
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

        /// <summary>获取指定 SID 的 DID 预设列表</summary>
        public List<UdsParameterPresetJson> GetPresetsForService(byte sid)
            => _config.ParameterPreset.GetForService(sid);

        /// <summary>创建默认诊断服务配置</summary>
        private void CreateDefaultConfig()
        {
            _config = new UdsServiceRootConfig
            {
                Version = "1.0",
                LastModified = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Description = "UDS 诊断服务默认配置",
                Services = new List<UdsServiceConfig>
                {
                    new() { Sid = "0x10", DisplayName = "诊断会话控制" },
                    new() { Sid = "0x11", DisplayName = "ECU 复位" },
                    new() { Sid = "0x27", DisplayName = "安全访问" },
                    new() { Sid = "0x22", DisplayName = "按标识符读取数据" },
                    new() { Sid = "0x2E", DisplayName = "按标识符写入数据" },
                    new() { Sid = "0x2F", DisplayName = "输入输出控制" },
                    new() { Sid = "0x31", DisplayName = "路试控制" },
                    new() { Sid = "0x3E", DisplayName = "诊断设备在线" },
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
                            DisplayName = "VIN 码", DisplayValue = "F190",
                            IsDefault = true,
                            ParameterValues = new UdsParameterValuesJson
                            {
                                DataIdentifier = new UdsDataIdentifierJson
                                {
                                    DataIdentifier = "0xF190",
                                    DidDescription = "车辆识别码 (VIN)",
                                    DataLength = 17
                                }
                            }
                        },
                        new()
                        {
                            DisplayName = "ECU 硬件号", DisplayValue = "F191",
                            ParameterValues = new UdsParameterValuesJson
                            {
                                DataIdentifier = new UdsDataIdentifierJson
                                {
                                    DataIdentifier = "0xF191",
                                    DidDescription = "ECU 硬件编号",
                                    DataLength = 10
                                }
                            }
                        },
                        new()
                        {
                            DisplayName = "ECU 软件号", DisplayValue = "F192",
                            ParameterValues = new UdsParameterValuesJson
                            {
                                DataIdentifier = new UdsDataIdentifierJson
                                {
                                    DataIdentifier = "0xF192",
                                    DidDescription = "ECU 软件版本号",
                                    DataLength = 16
                                }
                            }
                        },
                        new()
                        {
                            DisplayName = "系统供应商", DisplayValue = "F193",
                            ParameterValues = new UdsParameterValuesJson
                            {
                                DataIdentifier = new UdsDataIdentifierJson
                                {
                                    DataIdentifier = "0xF193",
                                    DidDescription = "系统供应商信息",
                                    DataLength = 8
                                }
                            }
                        },
                        new()
                        {
                            DisplayName = "ECU 序列号", DisplayValue = "F194",
                            ParameterValues = new UdsParameterValuesJson
                            {
                                DataIdentifier = new UdsDataIdentifierJson
                                {
                                    DataIdentifier = "0xF194",
                                    DidDescription = "ECU 序列号",
                                    DataLength = 8
                                }
                            }
                        }
                    },
                    Service0x2E = new List<UdsParameterPresetJson>
                    {
                        new()
                        {
                            DisplayName = "VIN 码写入", DisplayValue = "F190",
                            ParameterValues = new UdsParameterValuesJson
                            {
                                DataIdentifier = new UdsDataIdentifierJson
                                {
                                    DataIdentifier = "0xF190",
                                    DidDescription = "写入车辆识别码 (VIN)",
                                    DataLength = 17
                                }
                            }
                        }
                    }
                }
            };
        }
    }
}
