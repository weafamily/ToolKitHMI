using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Navigation.Regions;
using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Common;
using ToolKitHMI.Services.Can.Manager;
using ToolKitHMI.Services.Uds;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.ViewModels
{
    /// <summary>
    /// LIN / UDS 诊断工具页面 ViewModel。
    /// 集成 CAN 总线管理、UDS 诊断服务调度、JSON 配置加载。
    /// </summary>
    public class LinToolViewModel : BindableBase, INavigationAware, IDestructible
    {
        private readonly ILogService _log;
        private readonly ICanServiceManager _canManager;
        private readonly IUdsConfigService _configService;
        private readonly IUdsProtocolStack? _udsStack;

        #region 构造函数

        public LinToolViewModel(ILogService log, ICanServiceManager canManager,
            IUdsProtocolStack? udsStack = null)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _canManager = canManager ?? throw new ArgumentNullException(nameof(canManager));
            _udsStack = udsStack;

            var configPath = System.IO.Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "Configs", "UdsServiceConfig.json");
            _configService = new UdsConfigService(configPath);

            // 默认 SID 列表（13 种 UDS 服务）
            ServiceDescriptors = new ObservableCollection<UdsServiceDescriptor>
            {
                new() { Sid = 0x10, DisplayName = "诊断会话控制" },
                new() { Sid = 0x11, DisplayName = "ECU 复位" },
                new() { Sid = 0x27, DisplayName = "安全访问" },
                new() { Sid = 0x22, DisplayName = "按标识符读取" },
                new() { Sid = 0x2E, DisplayName = "按标识符写入" },
                new() { Sid = 0x2F, DisplayName = "输入输出控制" },
                new() { Sid = 0x31, DisplayName = "路试控制" },
                new() { Sid = 0x3E, DisplayName = "诊断设备在线" },
                new() { Sid = 0x14, DisplayName = "清除诊断信息" },
                new() { Sid = 0x19, DisplayName = "读取 DTC 信息" },
                new() { Sid = 0x28, DisplayName = "通信控制" },
                new() { Sid = 0x85, DisplayName = "DTC 设置控制" },
                new() { Sid = 0x23, DisplayName = "按地址读内存" }
            };

            InitializeCommands();
            InitializeCollections();

            _log.Debug($"[{nameof(LinToolViewModel)}] 构造函数");
        }

        private void InitializeCommands()
        {
            SendUdsCommand = new DelegateCommand(async () => await SendUdsRequestAsync());
            LoadConfigCommand = new DelegateCommand(() => LoadConfiguration());
            SaveConfigCommand = new DelegateCommand(() => SaveConfiguration());
            ClearLogCommand = new DelegateCommand(() => DiagnosticLog.Clear());
            CycleTesterPresentCommand = new DelegateCommand(() => ToggleTesterPresent());
        }

        private void InitializeCollections()
        {
            // 集合已在属性声明处初始化
        }

        #endregion

        #region CAN 总线属性（复用 CanToolViewModel 模式）

        private string _selectedDriverType = string.Empty;
        public string SelectedDriverType
        {
            get => _selectedDriverType;
            set => SetProperty(ref _selectedDriverType, value);
        }
        public ObservableCollection<string> DriverTypes { get; } =
            new(Enum.GetNames<CanHardwareType>());

        private CanBaudrateInfo? _selectedBaudrate;
        public CanBaudrateInfo? SelectedBaudrate
        {
            get => _selectedBaudrate;
            set => SetProperty(ref _selectedBaudrate, value);
        }

        #endregion

        #region UDS 服务选择

        private UdsServiceDescriptor? _selectedService;
        public UdsServiceDescriptor? SelectedService
        {
            get => _selectedService;
            set
            {
                if (SetProperty(ref _selectedService, value))
                {
                    OnServiceChanged();
                }
            }
        }
        public ObservableCollection<UdsServiceDescriptor> ServiceDescriptors { get; }

        private string _targetEcuAddress = "0x7E0";
        public string TargetEcuAddress
        {
            get => _targetEcuAddress;
            set => SetProperty(ref _targetEcuAddress, value);
        }

        public const string FunctionalAddress = "0x7DF";

        private bool _isFunctionalAddressing;
        public bool IsFunctionalAddressing
        {
            get => _isFunctionalAddressing;
            set
            {
                if (SetProperty(ref _isFunctionalAddressing, value))
                {
                    TargetEcuAddress = value ? FunctionalAddress
                        : (TargetEcuAddress == FunctionalAddress ? "0x7E0" : TargetEcuAddress);
                }
            }
        }

        #endregion

        #region 子功能 / DID / 安全算法（根据 SID 动态切换）

        private EnumOption? _selectedSubFunction;
        public EnumOption? SelectedSubFunction
        {
            get => _selectedSubFunction;
            set
            {
                if (SetProperty(ref _selectedSubFunction, value))
                {
                    OnSubFunctionChanged();
                }
            }
        }
        public ObservableCollection<EnumOption> SubFunctionOptions { get; } = new();

        private UdsDidDefinition? _selectedDidPreset;
        public UdsDidDefinition? SelectedDidPreset
        {
            get => _selectedDidPreset;
            set => SetProperty(ref _selectedDidPreset, value);
        }
        public ObservableCollection<UdsDidDefinition> DidPresetOptions { get; } = new();

        private string _customDid = string.Empty;
        public string CustomDid
        {
            get => _customDid;
            set => SetProperty(ref _customDid, value);
        }

        private bool _isCustomDidEnabled;
        public bool IsCustomDidEnabled
        {
            get => _isCustomDidEnabled;
            set => SetProperty(ref _isCustomDidEnabled, value);
        }

        private string _dataPayload = string.Empty;
        public string DataPayload
        {
            get => _dataPayload;
            set => SetProperty(ref _dataPayload, value);
        }

        private string _selectedSecurityAlgorithm = "General";
        public string SelectedSecurityAlgorithm
        {
            get => _selectedSecurityAlgorithm;
            set => SetProperty(ref _selectedSecurityAlgorithm, value);
        }
        public ObservableCollection<string> SecurityAlgorithmOptions { get; } = new()
            { "Avatr", "Supplier", "General" };

        #endregion

        #region 诊断日志

        private ObservableCollection<UdsLogEntry> _diagnosticLog = new();
        public ObservableCollection<UdsLogEntry> DiagnosticLog
        {
            get => _diagnosticLog;
            set => SetProperty(ref _diagnosticLog, value);
        }

        #endregion

        #region 会话状态

        private UdsSessionInfo _sessionInfo = new();
        public UdsSessionInfo SessionInfo
        {
            get => _sessionInfo;
            set => SetProperty(ref _sessionInfo, value);
        }

        private bool _isTesterPresentRunning;
        public bool IsTesterPresentRunning
        {
            get => _isTesterPresentRunning;
            set => SetProperty(ref _isTesterPresentRunning, value);
        }

        #endregion

        #region 面板折叠

        private bool _isServicePanelExpanded = true;
        public bool IsServicePanelExpanded
        {
            get => _isServicePanelExpanded;
            set => SetProperty(ref _isServicePanelExpanded, value);
        }

        private bool _isLogPanelExpanded = true;
        public bool IsLogPanelExpanded
        {
            get => _isLogPanelExpanded;
            set => SetProperty(ref _isLogPanelExpanded, value);
        }

        #endregion

        #region 命令属性

        public ICommand SendUdsCommand { get; private set; }
        public ICommand LoadConfigCommand { get; private set; }
        public ICommand SaveConfigCommand { get; private set; }
        public ICommand ClearLogCommand { get; private set; }
        public ICommand CycleTesterPresentCommand { get; private set; }

        #endregion

        #region 服务切换逻辑

        private void OnServiceChanged()
        {
            if (_selectedService == null) return;

            // 1. 填充子功能选项（根据 SID 类型）
            PopulateSubFunctionOptions(_selectedService.Sid);

            // 2. 填充 DID 预设（仅 0x22 / 0x2E）
            if (_selectedService.NeedsDataIdentifier)
                PopulateDidPresets(_selectedService.Sid);

            // 3. 重置数据负载
            DataPayload = string.Empty;
        }

        private void OnSubFunctionChanged()
        {
            if (_selectedSubFunction == null) return;

            // DID 选择变更时更新数据负载为默认值
            if (_selectedService is { NeedsDataIdentifier: true } && SelectedDidPreset != null)
            {
                DataPayload = string.Join(" ",
                    Enumerable.Repeat("00", SelectedDidPreset.DataLength));
            }
        }

        private void PopulateSubFunctionOptions(byte sid)
        {
            SubFunctionOptions.Clear();
            // 不同 SID 对应的子功能枚举列表
            var options = sid switch
            {
                0x10 => Enum.GetValues<SessionType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = e.ToString() }).ToArray(),
                0x11 => Enum.GetValues<EcuResetType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = e.ToString() }).ToArray(),
                0x19 => Enum.GetValues<DtcReportType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = e.ToString() }).ToArray(),
                0x28 => Enum.GetValues<CommunicationControlType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = e.ToString() }).ToArray(),
                0x31 => Enum.GetValues<RoutineControlType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = e.ToString() }).ToArray(),
                0x85 => Enum.GetValues<DtcControlType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = e.ToString() }).ToArray(),
                0x2F => Enum.GetValues<InputOutputControlType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = e.ToString() }).ToArray(),
                0x27 => Enum.GetValues<SecurityAccessLevelType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = e.ToString() }).ToArray(),
                _ => Array.Empty<EnumOption>()
            };

            foreach (var opt in options)
                SubFunctionOptions.Add(opt);

            SelectedSubFunction = SubFunctionOptions.FirstOrDefault();
        }

        private void PopulateDidPresets(byte sid)
        {
            DidPresetOptions.Clear();
            var presets = _configService.GetPresetsForService(sid);

            foreach (var p in presets)
            {
                var did = new UdsDidDefinition
                {
                    DisplayName = p.DisplayName,
                    DisplayValue = p.DisplayValue,
                    IsDefault = p.IsDefault
                };

                // 解析 DID 值
                var hex = p.ParameterValues.DataIdentifier.DataIdentifier.Replace("0x", "");
                if (ushort.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var didVal))
                {
                    did.DataIdentifier = didVal;
                    did.DataLength = p.ParameterValues.DataIdentifier.DataLength;
                    did.DidDescription = p.ParameterValues.DataIdentifier.DidDescription;
                }

                DidPresetOptions.Add(did);
            }

            // 默认选中第一个预设
            SelectedDidPreset = DidPresetOptions.FirstOrDefault(p => p.IsDefault)
                                ?? DidPresetOptions.FirstOrDefault();
        }

        #endregion

        #region UDS 发送

        private async System.Threading.Tasks.Task SendUdsRequestAsync()
        {
            if (_selectedService == null) return;
            if (_udsStack == null)
            {
                _log.Warn("[UDS] 协议栈未初始化，无法发送请求");
                return;
            }

            var svc = _selectedService;

            // 合并子功能值
            if (SelectedSubFunction != null)
                svc.SubFunctionId = (byte)SelectedSubFunction.Value;

            // 使用新架构的协议栈执行（策略模式 + 责任链 + 工厂模式）
            var result = await _udsStack.ExecuteAsync(
                svc.Sid,
                svc.SubFunctionId,
                dataIdentifier: null,
                dataPayload: null);

            // 添加到日志
            DiagnosticLog.Add(result.ToLogEntry($"0x{svc.Sid:X2} {svc.DisplayName}"));
        }

        private void ToggleTesterPresent()
        {
            IsTesterPresentRunning = !IsTesterPresentRunning;
            _log.Info(IsTesterPresentRunning
                ? "[UDS] Tester Present 已启动（周期 2s）"
                : "[UDS] Tester Present 已停止");
        }

        #endregion

        #region JSON 配置

        private void LoadConfiguration()
        {
            var success = _configService.LoadConfig();
            if (success)
                _log.Info("[UDS] 配置文件加载成功");
            else
                _log.Warn("[UDS] 配置文件加载失败，已使用默认配置");

            // 刷新当前选中服务的 DID 预设
            if (_selectedService?.NeedsDataIdentifier == true)
                PopulateDidPresets(_selectedService.Sid);
        }

        private void SaveConfiguration()
        {
            // 同步当前选项到配置
            if (_selectedService != null)
                SyncServiceToConfig();

            var success = _configService.SaveConfig();
            if (success)
                _log.Info("[UDS] 配置保存成功");
            else
                _log.Warn("[UDS] 配置保存失败");
        }

        private void SyncServiceToConfig()
        {
            if (_selectedService == null) return;

            var svc = _configService.CurrentConfig.Services
                .FirstOrDefault(s => s.Sid == $"0x{_selectedService.Sid:X2}");
            if (svc == null)
            {
                svc = new UdsServiceConfig { Sid = $"0x{_selectedService.Sid:X2}" };
                _configService.CurrentConfig.Services.Add(svc);
            }

            svc.DisplayName = _selectedService.DisplayName;
            svc.SubFunctionId = SelectedSubFunction != null
                ? $"0x{SelectedSubFunction.Value:X2}" : null;
            svc.Did = IsCustomDidEnabled ? CustomDid
                : SelectedDidPreset != null ? $"0x{SelectedDidPreset.DataIdentifier:X4}" : null;
            svc.DataPayload = DataPayload;
        }

        #endregion

        #region INavigationAware

        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            _log.Info($"[{nameof(LinToolViewModel)}] 页面激活");
            LoadConfiguration();
        }

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;

        public void OnNavigatedFrom(NavigationContext navigationContext)
        {
            _log.Info($"[{nameof(LinToolViewModel)}] 页面失活");
        }

        #endregion

        #region IDestructible

        public void Destroy()
        {
            _log.Warn($"[{nameof(LinToolViewModel)}] Destroy — ViewModel 被销毁");

            if (IsTesterPresentRunning)
                ToggleTesterPresent();

            // 不要同步关闭总线 — 可能被其他工具页面使用
        }

        #endregion
    }

    /// <summary>通用枚举选项模型，用于 ComboBox 绑定</summary>
    public class EnumOption
    {
        public int Value { get; set; }
        public string Name { get; set; } = string.Empty;
        public string DisplayText => $"{Name} (0x{Value:X2})";
    }
}
