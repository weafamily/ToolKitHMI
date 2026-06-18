using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Navigation.Regions;
using ToolKitHMI.Models;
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
    /// 
    /// 修复 P0：补齐事件订阅、数据传递、TesterPresent 调用、CAN 通道管理。
    /// </summary>
    public class LinToolViewModel : BindableBase, INavigationAware, IDestructible, ICanMessageObserver
    {
        private readonly ILogService _log;
        private readonly ICanServiceManager _canManager;
        private readonly IUdsConfigService _configService;
        private readonly IUdsProtocolStack? _udsStack;

        #region 构造函数

        public LinToolViewModel(ILogService log, ICanServiceManager canManager,
            IUdsProtocolStack? udsStack = null, IUdsConfigService? configService = null)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _canManager = canManager ?? throw new ArgumentNullException(nameof(canManager));
            _udsStack = udsStack;
            _configService = configService ?? new UdsConfigService(System.IO.Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory, "Configs", "UdsServiceConfig.json"));

            // 注册为 CAN 消息观察者，通道连接/断开时自动刷新状态
            _canManager.AttachObserver(this);

            // 初始化 CAN 状态
            RefreshCanStatus();

            // 默认 SID 列表（12 种 UDS 服务，0x3E 诊断在线由 ToggleButton 独立控制）
            ServiceDescriptors = new ObservableCollection<UdsServiceDescriptor>
            {
                new() { Sid = 0x10, DisplayName = "0x10 - 诊断会话控制" },
                new() { Sid = 0x11, DisplayName = "0x11 - ECU 复位" },
                new() { Sid = 0x27, DisplayName = "0x27 - 安全访问" },
                new() { Sid = 0x22, DisplayName = "0x22 - 按标识符读取" },
                new() { Sid = 0x2E, DisplayName = "0x2E - 按标识符写入" },
                new() { Sid = 0x2F, DisplayName = "0x2F - 输入输出控制" },
                new() { Sid = 0x31, DisplayName = "0x31 - 路试控制" },
                new() { Sid = 0x14, DisplayName = "0x14 - 清除诊断信息" },
                new() { Sid = 0x19, DisplayName = "0x19 - 读取 DTC 信息" },
                new() { Sid = 0x28, DisplayName = "0x28 - 通信控制" },
                new() { Sid = 0x85, DisplayName = "0x85 - DTC 设置控制" },
                new() { Sid = 0x23, DisplayName = "0x23 - 按地址读内存" }
            };

            InitializeCommands();
            InitializeCollections();
            SubscribeToEvents();

            _log.Debug($"[{nameof(LinToolViewModel)}] 构造函数");
        }

        private void InitializeCommands()
        {
            SendUdsCommand = new DelegateCommand(async () => await SendUdsRequestAsync());
            LoadConfigCommand = new DelegateCommand(() => LoadConfiguration());
            SaveConfigCommand = new DelegateCommand(() => SaveConfiguration());
            ClearLogCommand = new DelegateCommand(() => DiagnosticLog.Clear());
            CycleTesterPresentCommand = new DelegateCommand(async () => await ToggleTesterPresentAsync());
        }

        private void InitializeCollections() { }

        /// <summary>
        /// 修复 P0：订阅协议栈事件，实时获取诊断日志、会话状态变更、错误事件。
        /// </summary>
        private void SubscribeToEvents()
        {
            if (_udsStack == null) return;

            _udsStack.DiagnosticEvent += OnDiagnosticEvent;
            _udsStack.SessionChanged += OnSessionChanged;
            _udsStack.StackError += OnStackError;
        }

        private void OnDiagnosticEvent(object? sender, UdsLogEntry entry)
        {
            Application.Current?.Dispatcher.Invoke(() =>
                DiagnosticLog.Add(entry));
        }

        private void OnSessionChanged(object? sender, UdsSessionInfo info)
        {
            _log.Info($"[UDS] 会话变更: {info.CurrentSession} 安全等级={info.SecurityLevel}");
            Application.Current?.Dispatcher.Invoke(() =>
                SessionInfo = info);
        }

        private void OnStackError(object? sender, UdsStackError error)
        {
            _log.Error(error.Exception!, $"[UDS Stack Error] {error.Message}");
            Application.Current?.Dispatcher.Invoke(() =>
                DiagnosticLog.Add(new UdsLogEntry
                {
                    Timestamp = error.Timestamp.ToString("HH:mm:ss.fff"),
                    Direction = "ERR",
                    Service = "Stack Error",
                    Data = error.Message,
                    Status = "错误",
                    IsPositive = false
                }));
        }

        #endregion

        #region CAN 总线状态（从 Services/Can 驱动读取，自动更新）

        private CanHardwareType _canDriverType;
        public CanHardwareType CanDriverType
        {
            get => _canDriverType;
            set => SetProperty(ref _canDriverType, value);
        }

        /// <summary>CAN 服务是否可用</summary>
        public bool IsCanAvailable => _canManager.IsAvailable;

        private string _connectedChannelName = "—";
        public string ConnectedChannelName
        {
            get => _connectedChannelName;
            set => SetProperty(ref _connectedChannelName, value);
        }

        private bool _isCanConnected;
        public bool IsCanConnected
        {
            get => _isCanConnected;
            set => SetProperty(ref _isCanConnected, value);
        }

        /// <summary>
        /// 刷新 CAN 状态（驱动类型、通道、连接状态），通知 UI 更新。
        /// 通过定时器自动调用，也可手动触发。
        /// </summary>
        public void RefreshCanStatus()
        {
            CanDriverType = _canManager.CurrentHardwareType;

            var ch = _canManager.GetConnectedChannel();
            IsCanConnected = ch >= 0;
            ConnectedChannelName = IsCanConnected
                ? _canManager.GetAvailableChannels()
                    .FirstOrDefault(c => c.ChannelValue == ch)?.ChannelName ?? $"CH{ch}"
                : "—";

            RaisePropertyChanged(nameof(IsCanAvailable));
            RaisePropertyChanged(nameof(CanStatusDisplay));
        }

        /// <summary>
        /// CAN 驱动状态显示文本： 已连接 (Kvaser-CH0) / 未连接 (—-—)
        /// </summary>
        public string CanStatusDisplay => IsCanConnected
            ? $" 已连接 ({CanDriverType}-{ConnectedChannelName})"
            : $" 未连接 (—-—)";

        #endregion

        #region ICanMessageObserver 实现

        string ICanMessageObserver.ObserverId => nameof(LinToolViewModel);

        void ICanMessageObserver.OnMessageReceived(object sender, CanMessage message)
        {
            // 不处理 CAN 报文，仅关注通道状态变化
        }

        void ICanMessageObserver.OnChannelStatusChanged(object sender, ChannelStatusInfo status)
        {
            // 通道状态变化时立即刷新
            Application.Current?.Dispatcher.InvokeAsync(() => RefreshCanStatus());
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

        public ICommand SendUdsCommand { get; private set; } = default!;
        public ICommand LoadConfigCommand { get; private set; } = default!;
        public ICommand SaveConfigCommand { get; private set; } = default!;
        public ICommand ClearLogCommand { get; private set; } = default!;
        public ICommand CycleTesterPresentCommand { get; private set; } = default!;

        #endregion

        #region 服务切换逻辑

        private void OnServiceChanged()
        {
            if (_selectedService == null) return;

            PopulateSubFunctionOptions(_selectedService.Sid);

            if (_selectedService.NeedsDataIdentifier)
                PopulateDidPresets(_selectedService.Sid);

            DataPayload = string.Empty;
        }

        private void OnSubFunctionChanged()
        {
            if (_selectedSubFunction == null) return;

            if (_selectedService is { NeedsDataIdentifier: true } && SelectedDidPreset != null)
            {
                DataPayload = string.Join(" ",
                    Enumerable.Repeat("00", SelectedDidPreset.DataLength));
            }
        }

        private void PopulateSubFunctionOptions(byte sid)
        {
            SubFunctionOptions.Clear();
            var options = sid switch
            {
                0x10 => Enum.GetValues<SessionType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = SessionTypeName(e) }).ToArray(),
                0x11 => Enum.GetValues<EcuResetType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = EcuResetTypeName(e) }).ToArray(),
                0x19 => Enum.GetValues<DtcReportType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = DtcReportTypeName(e) }).ToArray(),
                0x28 => Enum.GetValues<CommunicationControlType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = CommunicationControlTypeName(e) }).ToArray(),
                0x31 => Enum.GetValues<RoutineControlType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = RoutineControlTypeName(e) }).ToArray(),
                0x85 => Enum.GetValues<DtcControlType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = DtcControlTypeName(e) }).ToArray(),
                0x2F => Enum.GetValues<InputOutputControlType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = InputOutputControlTypeName(e) }).ToArray(),
                0x27 => Enum.GetValues<SecurityAccessLevelType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = SecurityAccessLevelName(e) }).ToArray(),
                _ => Array.Empty<EnumOption>()
            };

            foreach (var opt in options)
                SubFunctionOptions.Add(opt);

            SelectedSubFunction = SubFunctionOptions.FirstOrDefault();
        }

        #region 子功能中文名称映射

        private static string SessionTypeName(SessionType t) => t switch
        {
            SessionType.Default => "默认会话",
            SessionType.Programming => "编程会话",
            SessionType.Extended => "扩展会话",
            _ => t.ToString()
        };

        private static string EcuResetTypeName(EcuResetType t) => t switch
        {
            EcuResetType.HardReset => "硬复位",
            EcuResetType.KeyOffOnReset => "钥匙复位",
            EcuResetType.SoftReset => "软复位",
            _ => t.ToString()
        };

        private static string DtcReportTypeName(DtcReportType t) => t switch
        {
            DtcReportType.ReportNumberOfDtcByStatusMask => "按状态掩码报告DTC数量",
            DtcReportType.ReportDtcByStatusMask => "按状态掩码报告DTC",
            DtcReportType.ReportDtcSnapshotIdentification => "报告DTC快照标识",
            DtcReportType.ReportDtcSnapshotRecordByDtcNumber => "按DTC编号报告快照记录",
            DtcReportType.ReportDtcExtendedDataRecord => "报告DTC扩展数据记录",
            DtcReportType.ReportSupportedDtc => "报告支持的DTC",
            _ => t.ToString()
        };

        private static string CommunicationControlTypeName(CommunicationControlType t) => t switch
        {
            CommunicationControlType.EnableRxAndTx => "启用收发",
            CommunicationControlType.EnableRxAndDisableTx => "启用接收/禁用发送",
            CommunicationControlType.DisableRxAndEnableTx => "禁用接收/启用发送",
            CommunicationControlType.DisableRxAndTx => "禁用收发",
            _ => t.ToString()
        };

        private static string RoutineControlTypeName(RoutineControlType t) => t switch
        {
            RoutineControlType.StartRoutine => "启动例程",
            RoutineControlType.StopRoutine => "停止例程",
            RoutineControlType.RequestRoutineResults => "请求例程结果",
            _ => t.ToString()
        };

        private static string DtcControlTypeName(DtcControlType t) => t switch
        {
            DtcControlType.EnableDtcSetting => "启用DTC设置",
            DtcControlType.DisableDtcSetting => "禁用DTC设置",
            _ => t.ToString()
        };

        private static string InputOutputControlTypeName(InputOutputControlType t) => t switch
        {
            InputOutputControlType.ShortTermAdjustment => "短期调整",
            _ => t.ToString()
        };

        private static string SecurityAccessLevelName(SecurityAccessLevelType t) => t switch
        {
            SecurityAccessLevelType.RequestSeedLevel1 => "请求种子(等级1)",
            SecurityAccessLevelType.SendKeyLevel1 => "发送密钥(等级1)",
            SecurityAccessLevelType.RequestSeedLevel3 => "请求种子(等级3)",
            SecurityAccessLevelType.SendKeyLevel3 => "发送密钥(等级3)",
            SecurityAccessLevelType.RequestSeedLevel5 => "请求种子(等级5)",
            SecurityAccessLevelType.SendKeyLevel5 => "发送密钥(等级5)",
            _ => t.ToString()
        };

        #endregion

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

                var hex = p.ParameterValues.DataIdentifier.DataIdentifier.Replace("0x", "");
                if (ushort.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var didVal))
                {
                    did.DataIdentifier = didVal;
                    did.DataLength = p.ParameterValues.DataIdentifier.DataLength;
                    did.DidDescription = p.ParameterValues.DataIdentifier.DidDescription;
                }

                DidPresetOptions.Add(did);
            }

            SelectedDidPreset = DidPresetOptions.FirstOrDefault(p => p.IsDefault)
                                ?? DidPresetOptions.FirstOrDefault();
        }

        #endregion

        #region UDS 发送

        /// <summary>
        /// 修复 P0：完整传递诊断请求参数（DID、数据负载、功能寻址）。
        /// </summary>
        private async Task SendUdsRequestAsync()
        {
            if (_selectedService == null) return;
            if (_udsStack == null)
            {
                _log.Warn("[UDS] 协议栈未初始化，无法发送请求");
                return;
            }

            if (!_udsStack.IsOpen && !IsCanConnected)
            {
                _log.Warn("[UDS] CAN 未连接，请先连接 CAN 总线");
                DiagnosticLog.Add(new UdsLogEntry
                {
                    Timestamp = DateTime.Now.ToString("HH:mm:ss.fff"),
                    Direction = "ERR",
                    Service = "发送失败",
                    Data = "CAN 未连接",
                    Status = "失败",
                    IsPositive = false
                });
                return;
            }

            var svc = _selectedService;

            // 获取子功能值
            byte? subFunction = SelectedSubFunction != null
                ? (byte)SelectedSubFunction.Value : null;

            // 构建 DID 数据标识符
            byte[]? didBytes = null;
            if (svc.NeedsDataIdentifier)
            {
                ushort didValue;
                if (IsCustomDidEnabled && !string.IsNullOrWhiteSpace(CustomDid))
                {
                    var hex = CustomDid.Replace("0x", "").Replace("0X", "");
                    if (ushort.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var customDidVal))
                        didValue = customDidVal;
                    else
                        didValue = SelectedDidPreset?.DataIdentifier ?? 0;
                }
                else
                {
                    didValue = SelectedDidPreset?.DataIdentifier ?? 0;
                }

                didBytes = new[] { (byte)(didValue >> 8), (byte)(didValue & 0xFF) };
            }

            // 构建数据负载
            byte[]? payload = null;
            if (!string.IsNullOrWhiteSpace(DataPayload))
            {
                var hexParts = DataPayload.Split(new[] { ' ', '\t', '\n', '\r' },
                    StringSplitOptions.RemoveEmptyEntries);
                payload = new byte[hexParts.Length];
                for (int i = 0; i < hexParts.Length; i++)
                {
                    if (byte.TryParse(hexParts[i], System.Globalization.NumberStyles.HexNumber, null, out var b))
                        payload[i] = b;
                    else
                        payload[i] = 0;
                }
            }

            var result = await _udsStack.ExecuteAsync(
                svc.Sid,
                subFunction,
                dataIdentifier: didBytes,
                dataPayload: payload);

            // 通过事件订阅已自动添加到日志，此处无需手动添加
        }

        /// <summary>
        /// 修复 P0：实际调用协议栈的 TesterPresent 启动/停止。
        /// </summary>
        private async Task ToggleTesterPresentAsync()
        {
            if (_udsStack == null)
            {
                _log.Warn("[UDS] 协议栈未初始化");
                return;
            }

            if (IsTesterPresentRunning)
            {
                await _udsStack.StopTesterPresentAsync();
                IsTesterPresentRunning = false;
                _log.Info("[UDS] Tester Present 已停止");
            }
            else
            {
                await _udsStack.StartTesterPresentAsync(UdsTiming.DefaultTesterPresentInterval);
                IsTesterPresentRunning = true;
                _log.Info("[UDS] Tester Present 已启动（周期 2s）");
            }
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

            if (_selectedService?.NeedsDataIdentifier == true)
                PopulateDidPresets(_selectedService.Sid);
        }

        private void SaveConfiguration()
        {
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

            // 注销 CAN 观察者
            try { _canManager.DetachObserver(this); }
            catch { /* 忽略注销失败 */ }

            if (IsTesterPresentRunning && _udsStack != null)
            {
                _ = _udsStack.StopTesterPresentAsync();
            }

            // 退订事件
            if (_udsStack != null)
            {
                _udsStack.DiagnosticEvent -= OnDiagnosticEvent;
                _udsStack.SessionChanged -= OnSessionChanged;
                _udsStack.StackError -= OnStackError;
            }
        }

        #endregion
    }

    /// <summary>通用枚举选项模型，用于 ComboBox 绑定</summary>
    public class EnumOption
    {
        public int Value { get; set; }
        public string Name { get; set; } = string.Empty;
        public string DisplayName => $"0x{Value:X2} - {Name}";
    }
}
