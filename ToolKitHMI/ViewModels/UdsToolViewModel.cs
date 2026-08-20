using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Navigation.Regions;
using ToolKitHMI.Globals;
using ToolKitHMI.Models;
using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Common;
using ToolKitHMI.Services.Uds;
using ToolKitHMI.Services.Uds.Common;
using ToolKitHMI.Services.Uds.Core;
using ToolKitHMI.Services.Uds.Interfaces;
using ToolKitHMI.Services.Uds.Presentation;
using ToolKitHMI.Services.Uds.Services;

namespace ToolKitHMI.ViewModels
{
    /// <summary>
    /// LIN / UDS 诊断工具页面 ViewModel。
    /// 集成 CAN 总线管理、UDS 诊断服务调度、JSON 配置加载。
    /// 
    /// 修复 P0：补齐事件订阅、数据传递、TesterPresent 调用、CAN 通道管理。
    /// </summary>
    public class UdsToolViewModel : BindableBase, INavigationAware, IDestructible, ICanMessageObserver, IRegionMemberLifetime
    {
        private readonly ILogService _log;
        private readonly ICanServiceManager _canManager;
        private readonly IUdsConfigService _configService;
        private readonly IUdsProtocolStack _udsStack;
        private readonly UdsErrorPresenterRegistry _errorPresenterRegistry;

        [Conditional("ENABLE_LOG_UDSTOOL")]
        private void LogDebug(string message) => _log.Debug(message);
        [Conditional("ENABLE_LOG_UDSTOOL")]
        private void LogInfo(string message) => _log.Info(message);
        [Conditional("ENABLE_LOG_UDSTOOL")]
        private void LogWarn(string message) => _log.Warn(message);
        private void LogError(string message) => _log.Error(message);
        private void LogError(Exception ex, string message) => _log.Error(ex, message);

        /// <summary>CAN ID 批量更新标志：为 true 时 UpdateStackAddressesIfOpen 跳过（避免中间态热更新），
        /// 同时也被 SelectedCanIdSet setter 用于跳过非批量分支（快速路径赋值），
        /// 由调用方在批量结束后手动触发一次 UpdateStackAddressesIfOpen。</summary>
        private bool _isBatchUpdatingCanIds;

        /// <summary>S3 修复：服务切换标志。为 true 时 OnSubFunctionChanged 和 CustomDid setter 跳过 DataPayload 清空，
        /// 由 OnServiceChanged 末尾统一清空一次，避免 3 次冗余清空。</summary>
        private bool _isServiceChanging;

        /// <summary>U-10 修复：从配置文件读取的 S3 会话超时时间（秒），ISO 14229-1 默认 5 秒。
        /// 在 LoadConfiguration 中赋值，TryOpenUdsStackAsync 中应用到底层协议栈。</summary>
        private int _configuredS3TimeoutSeconds = 5;
        private bool _configuredFdFrame = true;
        private bool _configuredFdBrs = true;

        #region 构造函数

        public UdsToolViewModel(ILogService log, ICanServiceManager canManager,
            IUdsProtocolStack udsStack, IUdsConfigService configService,
            UdsErrorPresenterRegistry errorPresenterRegistry)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _canManager = canManager ?? throw new ArgumentNullException(nameof(canManager));
            _udsStack = udsStack ?? throw new ArgumentNullException(nameof(udsStack));
            _configService = configService ?? throw new ArgumentNullException(nameof(configService));
            _errorPresenterRegistry = errorPresenterRegistry ?? throw new ArgumentNullException(nameof(errorPresenterRegistry));

            // 注册为 CAN 消息观察者，通道连接/断开时自动刷新状态
            _canManager.AttachObserver(this);

            // 默认 SID 列表（12 种 UDS 服务，0x3E 诊断在线独立控制）
            ServiceDescriptors = new ObservableCollection<UdsServiceDescriptor>
            {
                new() { Sid = 0x10, DisplayName = "0x10 - 诊断会话控制" },                
                new() { Sid = 0x27, DisplayName = "0x27 - 安全访问" },
                new() { Sid = 0x22, DisplayName = "0x22 - 按标识符读取" },
                new() { Sid = 0x2E, DisplayName = "0x2E - 按标识符写入" },
                new() { Sid = 0x2F, DisplayName = "0x2F - 输入输出控制" },
                new() { Sid = 0x31, DisplayName = "0x31 - 路由控制" },
                new() { Sid = 0x11, DisplayName = "0x11 - ECU 复位" },
                new() { Sid = 0x14, DisplayName = "0x14 - 清除诊断信息" },
                new() { Sid = 0x19, DisplayName = "0x19 - 读取 DTC 信息" },
                new() { Sid = 0x28, DisplayName = "0x28 - 通信控制" },
                new() { Sid = 0x85, DisplayName = "0x85 - DTC 设置控制" },
                new() { Sid = 0x23, DisplayName = "0x23 - 按地址读内存" }
            };

            InitializeCommands();
            SubscribeToEvents();

            // 默认选中第一个 CAN ID 配置
            SelectedCanIdSet = CanIdSets[0];

            // 默认选中 0x27 安全访问
            SelectedService = ServiceDescriptors.FirstOrDefault(s => s.Sid == 0x27);

            // 初始化 CAN 状态（必须在命令初始化之后，避免 RaiseCanExecuteChanged 空引用）
            RefreshCanStatus();

            // 未加载配置前也填充默认模板中的命令序列选项
            PopulateCmdCommandOptions();

            LogDebug($"[{nameof(UdsToolViewModel)}] 构造函数");
        }

        private void InitializeCommands()
        {
            SendUdsCommand = new DelegateCommand(
                async () => await SendUdsRequestAsync(),
                () => !IsSending && !IsBatchSending && IsCanConnected && _selectedService != null && IsUdsStackOpen)
                .ObservesProperty(() => IsSending)
                .ObservesProperty(() => IsBatchSending)
                .ObservesProperty(() => IsCanConnected)
                .ObservesProperty(() => IsUdsStackOpen) // P1-25：栈打开状态变化时刷新使能
                .ObservesProperty(() => SelectedService);
            LoadConfigCommand = new DelegateCommand(async () => await LoadConfigurationAsync(), () => _configService != null);
            ExportTemplateCommand = new DelegateCommand(async () => await ExportTemplateAsync());
            ClearLogCommand = new DelegateCommand(() => DiagnosticLog.Clear());
            CommitCustomDidCommand = new DelegateCommand(CommitCustomDid);
            BatchSendDidsCommand = new DelegateCommand(
                async () =>
                {
                    // 批量执行中再次点击 → 取消当前批量任务
                    if (IsBatchSending)
                    {
                        CancelBatchIfRunning();
                        return;
                    }
                    await BatchSendDidsAsync();
                },
                () => !IsSending && IsCanConnected && _selectedService != null
                      && _selectedService.NeedsDataIdentifier && DidPresetOptions.Count > 0
                      && IsUdsStackOpen) // P1-25：栈打开状态可观察
                .ObservesProperty(() => IsSending)
                .ObservesProperty(() => IsBatchSending)
                .ObservesProperty(() => IsCanConnected)
                .ObservesProperty(() => IsUdsStackOpen) // P1-25：栈打开状态变化时刷新使能
                .ObservesProperty(() => SelectedService);

            ExecuteCmdCommand = new DelegateCommand(
                async () => await ExecuteCmdCommandAsync(),
                () => !IsSending && !IsBatchSending && IsCanConnected
                      && SelectedCmdCommand != null && IsUdsStackOpen) // P1-25：栈打开状态可观察
                .ObservesProperty(() => IsSending)
                .ObservesProperty(() => IsBatchSending)
                .ObservesProperty(() => IsCanConnected)
                .ObservesProperty(() => IsUdsStackOpen) // P1-25：栈打开状态变化时刷新使能
                .ObservesProperty(() => SelectedCmdCommand);
        }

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
            UiDispatcher.TryBeginInvoke(() =>
                AddDiagnosticLog(entry));
        }

        private void OnSessionChanged(object? sender, UdsSessionInfo info)
        {
            LogInfo($"[UDS] 会话变更: {info.CurrentSession} 安全等级={info.SecurityLevelDisplay}");
            UiDispatcher.TryBeginInvoke(() =>
                SessionInfo = info);
        }

        private void OnStackError(object? sender, UdsStackError error)
        {
            if (error.Exception != null)
                LogError(error.Exception, $"[UDS Stack Error] {error.Message}");
            else
                LogError($"[UDS Stack Error] {error.Message}");

            UiDispatcher.TryBeginInvoke(() =>
                AddDiagnosticLog(new UdsLogEntry
                {
                    Timestamp = error.Timestamp.ToString("HH:mm:ss.fff"),
                    Direction = "ERR",
                    Service = "Stack Error",
                    RequestData = "",
                    StatusDetail = error.Message,
                    Status = UdsResponseStatus.Error,
                    IsPositive = false
                }));
        }

        #endregion

        #region CAN 总线状态（从 Services/Can 驱动读取，自动更新）

        private CanHardwareType _canDriverType;
        public CanHardwareType CanDriverType
        {
            get => _canDriverType;
            set
            {
                if (SetProperty(ref _canDriverType, value))
                    RaisePropertyChanged(nameof(CanStatusDisplay));
            }
        }

        /// <summary>CAN 服务是否可用</summary>
        public bool IsCanAvailable => _canManager.IsAvailable;

        private string _connectedChannelName = "—";
        public string ConnectedChannelName
        {
            get => _connectedChannelName;
            set
            {
                if (SetProperty(ref _connectedChannelName, value))
                    RaisePropertyChanged(nameof(CanStatusDisplay));
            }
        }

        private bool _isCanConnected;
        public bool IsCanConnected
        {
            get => _isCanConnected;
            set
            {
                if (SetProperty(ref _isCanConnected, value))
                {
                    RaisePropertyChanged(nameof(CanStatusDisplay));
                    _ = OnCanConnectionChangedAsync(value);
                }
            }
        }

        // P1-25：协议栈打开状态的可观察镜像（_udsStack.IsOpen 是非通知属性，
        // 命令使能谓词直接读它会导致"OpenAsync 成功后按钮状态陈旧"；
        // 本属性由连接/断开流程维护，命令通过 ObservesProperty 声明式依赖）
        private bool _isUdsStackOpen;
        public bool IsUdsStackOpen
        {
            get => _isUdsStackOpen;
            private set
            {
                if (SetProperty(ref _isUdsStackOpen, value))
                {
                    LogDebug($"[{nameof(UdsToolViewModel)}] IsUdsStackOpen -> {value}");
                }
            }
        }

        /// <summary>
        /// CAN 连接状态变化时自动联动 UDS 协议栈：
        ///   连接 (true)  → 自动 OpenAsync (使用当前 UI 的 RequestCanId/ResponseCanId)
        ///   断开 (false) → 自动 CloseAsync 释放资源，并停止 Tester Present
        /// </summary>
        private async Task OnCanConnectionChangedAsync(bool connected)
        {
            if (_udsStack == null) return;

            try
            {
                if (connected)
                {
                    if (_udsStack.IsOpen)
                    {
                        // P1-25：已打开路径也同步镜像——幂等保护（不重复 OpenAsync）的同时
                        // 保证 IsUdsStackOpen 与真实状态一致（命令使能随属性通知刷新）
                        IsUdsStackOpen = true;
                        return;
                    }
                    if (!await TryOpenUdsStackAsync())
                    {
                        LogWarn("[UDS] CAN 已连接但协议栈自动打开失败");
                    }
                }
                else
                {
                    // P1-2：CAN 断开即取消在途请求（重建令牌，重连后可继续使用）
                    CancelAndResetRequestToken();
                    CancelBatchIfRunning(); // CAN 断开时取消批量任务
                    if (_udsStack.IsOpen)
                    {
                        await _udsStack.CloseAsync();
                        IsTesterPresentRunning = false;
                        LogInfo("[UDS] CAN 断开，协议栈已自动关闭");
                    }
                    // P1-25：断开后栈状态同步（命令使能随 IsUdsStackOpen 通知刷新）
                    IsUdsStackOpen = false;
                }
            }
            catch (Exception ex)
            {
                LogError(ex, "[UDS] CAN 连接状态变化时处理异常");
            }
            finally
            {
                if (SendUdsCommand != null)
                {
                    ((DelegateCommand)SendUdsCommand).RaiseCanExecuteChanged();
                }
            }
        }

        /// <summary>
        /// 使用当前 UI 的 RequestCanId/ResponseCanId 打开 UDS 协议栈。
        /// </summary>
        private async Task<bool> TryOpenUdsStackAsync()
        {
            // P1-25：每次尝试打开前复位栈状态（失败路径不再遗漏——所有 return false 均保持 false）
            IsUdsStackOpen = false;

            // 校验 CAN ID 有效性（0 值表示输入非法，如空字符串或无效十六进制）
            if (!IsValidCanId(RequestCanId) || !IsValidCanId(ResponseCanId) || !IsValidCanId(FunctionCanId))
            {
                LogWarn($"[UDS] CAN ID 无效，无法打开协议栈 — TX={RequestCanId} RX={ResponseCanId} FN={FunctionCanId}");
                return false;
            }

            var txId = ParseHexToUInt(RequestCanId);
            var rxId = ParseHexToUInt(ResponseCanId);
            var funcId = ParseHexToUInt(FunctionCanId);
            var channel = _canManager.GetConnectedChannel();
            if (channel < 0)
            {
                LogWarn("[UDS] 无法获取已连接的 CAN 通道");
                return false;
            }

            var opened = await _udsStack.OpenAsync(channel, txId, rxId,
                useCanFd: _configuredFdFrame, bitRateSwitch: _configuredFdBrs, functionCanId: funcId);
            // P1-25：打开结果同步到可观察属性（OpenAsync 成功是 CanExecute 缺失的刷新时点）
            IsUdsStackOpen = opened;
            if (opened)
            {
                // U-10 修复：OpenAsync 成功后应用配置的 S3 超时时间（默认 5s，可由配置覆盖）
                try
                {
                    _udsStack.SetS3Timeout(TimeSpan.FromSeconds(_configuredS3TimeoutSeconds));
                }
                catch (Exception ex)
                {
                    LogWarn($"[UDS] 设置 S3 超时失败（{_configuredS3TimeoutSeconds}s），使用协议栈默认值: {ex.Message}");
                }

                LogInfo($"[UDS] 协议栈已自动打开 TX=0x{txId:X} RX=0x{rxId:X} Func=0x{funcId:X} S3={_configuredS3TimeoutSeconds}s");
            }
            return opened;
        }

        /// <summary>
        /// 刷新 CAN 状态（驱动类型、通道、连接状态），通知 UI 更新。
        /// 由 CAN 观察者回调自动调用，也可手动触发。
        /// 安全性：状态经 <see cref="Abstractions.ICanServiceManager.GetConnectionSnapshot"/> 快照获取，
        /// 驱动不可用/查询失败时返回安全默认值，本方法保证不抛异常。
        /// </summary>
        public void RefreshCanStatus()
        {
            var snapshot = _canManager.GetConnectionSnapshot();
            CanDriverType = snapshot.DriverType;
            IsCanConnected = snapshot.IsConnected;
            ConnectedChannelName = snapshot.IsConnected ? snapshot.ChannelName : "—";

            RaisePropertyChanged(nameof(IsCanAvailable));
        }

        /// <summary>
        /// CAN 驱动状态显示文本：
        ///   未连接: 未连接
        ///   已连接: CanDriverType-ConnectedChannelName (如 Kvaser-CH0)
        /// </summary>
        public string CanStatusDisplay => IsCanConnected
            ? $"{CanDriverType}-{ConnectedChannelName}"
            : "未连接";

        #endregion

        #region ICanMessageObserver 实现

        string ICanMessageObserver.ObserverId => nameof(UdsToolViewModel);

        void ICanMessageObserver.OnMessageReceived(object sender, CanMessage message)
        {
            // 不处理 CAN 报文，仅关注通道状态变化
        }

        void ICanMessageObserver.OnChannelStatusChanged(object sender, ChannelStatusInfo status)
        {
            // 通道状态变化时立即刷新
            UiDispatcher.TryBeginInvoke(() => RefreshCanStatus(), System.Windows.Threading.DispatcherPriority.Normal);
        }

        #endregion

        #region UDS 服务选择

        private UdsServiceDescriptor? _selectedService;
        public UdsServiceDescriptor? SelectedService
        {
            get => _selectedService;
            set
            {
                if (_selectedService != value)
                {
                    if (SetProperty(ref _selectedService, value))
                    {
                        OnServiceChanged();
                    }
                }
            }
        }
        public ObservableCollection<UdsServiceDescriptor> ServiceDescriptors { get; }

        /// <summary>当前选中服务对应的 UDS 请求数据格式提示</summary>
        public string RequestFormatHint => _selectedService?.Sid switch
        {
            0x10 => "格式: 0x10 [SubFunction]",
            0x11 => "格式: 0x11 [SubFunction]",
            0x27 => "格式: 0x27 [SubFunction]",
            0x22 => "格式: 0x22 [DataIdentifier]",
            0x2E => "格式: 0x2E [DataIdentifier] [Data]",
            0x2F => "格式: 0x2F [DataIdentifier] [SF] [ControlState]",
            0x31 => "格式: 0x31 [SF] [DID] [RoutineControlOptionRecord]",
            0x14 => "格式: 0x14 [GroupOfDTC: 3Byte, FFFFFF 清除全部]",
            0x19 => "格式: 0x19 [SF] [StatusMask: 1Byte, 00 报告所有状态DTC]",
            0x28 => "格式: 0x28 [SF]",
            0x85 => "格式: 0x85 [SF]",
            0x23 => "格式: 0x23 [AddressAndLengthFormatIdentifier] [Addr] [Size]",
            _ => string.Empty
        };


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
        /// <summary>
        /// 当前选中的 DID 预设。
        /// 设置非空值时：通过 <see cref="_isDidInternalUpdate"/> 内部清空 CustomDid/CustomDidInput，
        /// 避免 CustomDid setter 再次清空 DataPayload（防双清）。设为 null 时不触发任何副作用。
        /// </summary>
        public UdsDidDefinition? SelectedDidPreset
        {
            get => _selectedDidPreset;
            set
            {
                if (SetProperty(ref _selectedDidPreset, value))
                {
                    if (value != null)
                    {
                        // 内部链路联动清空自定义 DID（不触发双清 DataPayload）
                        _isDidInternalUpdate = true;
                        CustomDid = string.Empty;
                        CustomDidInput = string.Empty;
                        _isDidInternalUpdate = false;

                        // S3 修复：服务切换期间跳过 DataPayload 清空，由 OnServiceChanged 末尾统一清空
                        if (!_isServiceChanging)
                        {
                            // 如果有默认值且是有效的十六进制则加载，否则清空
                            // 0x2F 服务的 DefaultValue 仅在子功能为 0x03（短期调整）时使用
                            bool shouldApplyDefault = !(_selectedService?.Sid == 0x2F && 
                                SelectedSubFunction?.Value != (byte)InputOutputControlType.ShortTermAdjustment);
                            DataPayload = shouldApplyDefault && !string.IsNullOrEmpty(value.DefaultValue) && HexDisplayToBytes(value.DefaultValue).Length > 0
                                ? value.DefaultValue
                                : string.Empty;
                        }
                    }
                    UpdateRequestPreview();
                }
            }
        }
        public ObservableCollection<UdsDidDefinition> DidPresetOptions { get; } = new();

        /// <summary>
        /// 命令序列预设下拉选项（来自配置文件 CmdPresets，格式 $Cmd:...）。
        /// </summary>
        public ObservableCollection<UdsCmdPreset> CmdCommandOptions { get; } = new();

        private UdsCmdPreset? _selectedCmdCommand;
        public UdsCmdPreset? SelectedCmdCommand
        {
            get => _selectedCmdCommand;
            set => SetProperty(ref _selectedCmdCommand, value);
        }

        /// <summary>
        /// 防止 SelectedDidPreset ↔ CustomDid 相互通知导致的无限递归/双清 DataPayload。
        /// true 时 CustomDid setter 仅更新值并跳过联动 SelectedDidPreset；
        /// true 时 SelectedDidPreset setter 仅更新值并跳过联动 CustomDid。
        /// </summary>
        private bool _isDidInternalUpdate;

        /// <summary>
        /// 自定义 DID 输入框的原始文本（每次按键实时更新），回车后提交到 CustomDid
        /// </summary>
        private string _customDidInput = string.Empty;
        public string CustomDidInput
        {
            get => _customDidInput;
            set => SetProperty(ref _customDidInput, value);
        }

        private string _customDid = string.Empty;
        public string CustomDid
        {
            get => _customDid;
            set
            {
                // 内部更新时跳过 SetProperty 的联动逻辑，只更新值
                if (_isDidInternalUpdate)
                {
                    _customDid = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(DidDisplayText));
                    return;
                }
                if (SetProperty(ref _customDid, value))
                {
                    RaisePropertyChanged(nameof(DidDisplayText));
                    // 用户手动输入自定义 DID 时，清除预设选择并启用自定义模式
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        _isDidInternalUpdate = true;
                        SelectedDidPreset = null;
                        _isDidInternalUpdate = false;
                    }
                    // S3 修复：服务切换期间跳过 DataPayload 清空，由 OnServiceChanged 末尾统一清空。
                    // 非服务切换期间清空 DataPayload：DID 变更意味着目标已变，旧数据负载已无效。
                    // 注意：DataPayload setter 不清空 CustomDid 是有意设计 — 数据负载变化不影响 DID 目标。
                    if (!_isServiceChanging)
                    {
                        DataPayload = string.Empty;
                    }
                    UpdateRequestPreview();
                }
            }
        }

        /// <summary>
        /// ComboBox 显示文本：优先显示自定义输入，为空时显示选中预设的 DisplayName
        /// </summary>
        public string DidDisplayText
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(CustomDid))
                    return CustomDid;
                if (SelectedDidPreset != null)
                    return SelectedDidPreset.DisplayWithDid;
                return string.Empty;
            }
        }

        private bool _isDidDropDownOpen;
        public bool IsDidDropDownOpen
        {
            get => _isDidDropDownOpen;
            set => SetProperty(ref _isDidDropDownOpen, value);
        }

        /// <summary>将十六进制字符串解析为 uint（用于 CAN ID 解析）</summary>
        private static uint ParseHexToUInt(string? hex) => UdsMessageFormatter.ParseHexToUInt(hex);

        /// <summary>
        /// 校验 CAN ID 是否合法：
        /// 1. 必须以 0x/0X 前缀开头（与项目配置/UI 显示格式一致）
        /// 2. 有效十六进制且值 > 0
        /// 3. 值 ≤ 0x1FFFFFFF（29 位扩展帧上限）
        /// </summary>
        private static bool IsValidCanId(string? hex)
        {
            if (string.IsNullOrWhiteSpace(hex))
                return false;
            if (!hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return false;
            var val = ParseHexToUInt(hex);
            return val > 0 && val <= 0x1FFFFFFF;
        }

        public class CanIdSet
        {
            public string RequestCanId { get; set; } = string.Empty;
            public string ResponseCanId { get; set; } = string.Empty;
            public string FunctionCanId { get; set; } = string.Empty;
            public string DisplayName => $"TX={RequestCanId} / RX={ResponseCanId} / FN={FunctionCanId}";
        }

        private CanIdSet? _selectedCanIdSet;
        public CanIdSet? SelectedCanIdSet
        {
            get => _selectedCanIdSet;
            set
            {
                if (!SetProperty(ref _selectedCanIdSet, value)) return;

                // C3 修复：value 为 null 时（如 CanIdSets 清空或超过上限），
                // CAN ID 属性保持当前值不变，记录 Warn 提示 UI 与实际状态可能不一致
                if (value == null)
                {
                    LogWarn("[UDS] SelectedCanIdSet 被设为 null，CAN ID 属性保持当前值不变");
                    return;
                }

                // C5 修复：_isBatchUpdatingCanIds 在 C1 修复后仅用于 LoadConfiguration 期间
                // 防止本 setter 走非批量分支（避免在此期间触发热更新），由 LoadConfiguration
                // finally 统一调用 UpdateStackAddressesIfOpen。
                // 非批量模式下（用户从 ComboBox 切换预设），本 setter 负责批量赋值三个
                // CAN ID 后统一触发热更新。
                if (_isBatchUpdatingCanIds)
                {
                    RequestCanId = value.RequestCanId;
                    ResponseCanId = value.ResponseCanId;
                    FunctionCanId = value.FunctionCanId;
                }
                else
                {
                    _isBatchUpdatingCanIds = true;
                    try
                    {
                        RequestCanId = value.RequestCanId;
                        ResponseCanId = value.ResponseCanId;
                        FunctionCanId = value.FunctionCanId;
                    }
                    finally
                    {
                        _isBatchUpdatingCanIds = false;
                        UpdateStackAddressesIfOpen();
                    }
                }
            }
        }

        public ObservableCollection<CanIdSet> CanIdSets { get; } = new()
        {            
            new CanIdSet { RequestCanId = "0x725", ResponseCanId = "0x7A5", FunctionCanId = "0x7DF" },
			new CanIdSet { RequestCanId = "0x7E4", ResponseCanId = "0x7EC", FunctionCanId = "0x7DF" },
        };

        // ────────────────────────────────────────────────────────────
        // CAN ID 属性 setter 设计说明（C1 修复）:
        //   单独修改某一个 CAN ID（如仅 RequestCanId）不会立即触发热更新，
        //   避免协议栈在 txId 新 / rxId 旧 的不一致中间地址组合下工作。
        //
        //   地址热更新统一由以下入口触发:
        //   ① SelectedCanIdSet setter（非批量分支）— 用户从 ComboBox 切换预设
        //   ② LoadConfiguration finally — 配置加载完成后统一触发
        //   ③ UpdateStackAddressesIfOpen() — 供需要单独修改后手动调用的入口
        //
        //   _isBatchUpdatingCanIds 仍保留，用于在这些入口内部批量赋值三个属性时
        //   跳过重复触发热更新。
        // ────────────────────────────────────────────────────────────

        private string _requestCanId = "0x7E4";//0x725, 0x7E4
        public string RequestCanId
        {
            get => _requestCanId;
            set => SetProperty(ref _requestCanId, value);
        }

        private string _responseCanId = "0x7EC";//0x7A5, 0x7EC
        public string ResponseCanId
        {
            get => _responseCanId;
            set => SetProperty(ref _responseCanId, value);
        }

        private string _functionCanId = "0x7DF";
        public string FunctionCanId
        {
            get => _functionCanId;
            set => SetProperty(ref _functionCanId, value);
        }

        /// <summary>
        /// 协议栈已打开时，CAN ID 修改后热更新协议栈内部地址，使新 ID 即时生效。
        /// 不重置会话、不中断 TesterPresent、不重注册 CAN 观察者。
        /// 协议栈未打开时不执行任何操作（等待 CAN 连接时通过 OpenAsync 使用新 ID）。
        /// </summary>
        private void UpdateStackAddressesIfOpen()
        {
            // 批量更新期间跳过，由调用方在批量结束后手动触发一次
            if (_isBatchUpdatingCanIds) return;
            if (_udsStack?.IsOpen != true) return;

            var txId = ParseHexToUInt(RequestCanId);
            var rxId = ParseHexToUInt(ResponseCanId);
            var funcId = ParseHexToUInt(FunctionCanId);

            // C4 修复：CAN ID 有效性校验，解析失败（返回 0）时跳过更新并记录 Warn
            if (txId == 0 || rxId == 0 || funcId == 0)
            {
                LogWarn($"[UDS] CAN ID 无效，跳过热更新 — TX={RequestCanId} RX={ResponseCanId} FN={FunctionCanId}");
                return;
            }

            try
            {
                _udsStack.UpdateAddresses(txId, rxId, funcId);
            }
            catch (Exception ex)
            {
                LogError(ex, "[UDS] 热更新 CAN ID 失败");
            }
        }

        private string _dataPayload = string.Empty;
        /// <summary>
        /// 净载荷数据（十六进制字符串）。由可编辑 TextBox 直接绑定。
        /// 变化时刷新前缀预览，以处理 0x14/0x19 服务在 payload 为空时自动补默认字节（FF FF FF / 00）的前缀逻辑。
        /// </summary>
        public string DataPayload
        {
            get => _dataPayload;
            set
            {
                if (SetProperty(ref _dataPayload, value))
                {
                    UpdateRequestPreview();
                }
            }
        }

        /// <summary>UDS 请求固定前缀预览（SID + 子功能 + DID，由 ComboBox 选择决定，只读不可编辑）。</summary>
        private string _udsRequestPrefix = string.Empty;
        public string UdsRequestPrefix
        {
            get => _udsRequestPrefix;
            private set => SetProperty(ref _udsRequestPrefix, value);
        }

        private int _caretIndex;
        public int CaretIndex
        {
            get => _caretIndex;
            set
            {
                if (SetProperty(ref _caretIndex, value))
                    RaisePropertyChanged(nameof(CaretBytePosition));
            }
        }

        public string CaretBytePosition
        {
            get
            {
                if (string.IsNullOrEmpty(_dataPayload) || _caretIndex < 0)
                    return string.Empty;
                
                int safeCaretIndex = Math.Min(_caretIndex, _dataPayload.Length);
                string textBeforeCaret = _dataPayload.Substring(0, safeCaretIndex);
                int bytePos = textBeforeCaret.Count(c => c == ' ');
                return bytePos.ToString();
            }
        }

        private OemType _selectedSecurityAlgorithm = OemType.B70KSVIU;
        public OemType SelectedSecurityAlgorithm
        {
            get => _selectedSecurityAlgorithm;
            set => SetProperty(ref _selectedSecurityAlgorithm, value);
        }
        public ObservableCollection<OemType> SecurityAlgorithmOptions { get; } = new()
        {
            OemType.Avatr,
            OemType.Supplier,
            OemType.B70KSVDC,
            OemType.B70KSVIU
        };

        #endregion

        // ════════════════════════════════════════════════════════════════
        //   设备在线（TesterPresent, SID 0x3E）
        //
        //   功能概述：
        //     通过功能寻址 (默认 0x7DF) 周期性发送 0x3E 0x80（抑制正响应），
        //     维持总线上所有 ECU 的会话在线，防止 S3Server 超时导致自动回退
        //     Default Session。
        //
        //   完整数据流：
        //     CheckBox (TwoWay) → IsTesterPresentRunning.setter
        //       → HandleTesterPresentChangeAsync(bool)
        //         ├─ 协议栈未打开 → RollbackTesterPresentState → UI 回退
        //         ├─ shouldRun=true  → StartTesterPresentAsync(3s)
        //         │    → StopTesterPresentAsync (清理旧循环)
        //         │    → new CTS → Task.Run(TesterPresentLoopAsync)
        //         │         while: SendFramesWithoutWaitAsync(0x7DF, [3E 80])
        //         │                → Touch 会话心跳 → Delay(3s)
        //         └─ shouldRun=false → StopTesterPresentAsync
        //              → Cancel CTS → 循环捕获 OCE 退出
        //
        //   覆盖场景：
        //     [S1] 用户手动启停 — CheckBox TwoWay 自动同步 + 失败回退
        //     [S2] CAN 断开 — CloseAsync 内部停止 TP，CheckBox 复位 ✗
        //     [S3] 协议栈未打开时点击 — Rollback 回退，CheckBox 恢复 ✗
        //     [S4] TP 启停异常 — catch → Rollback 回退到协议栈真实状态
        //     [S5] VM 销毁 (Destroy) — 同步停止 TP 循环
        //     [S6] CloseAsync 内部 — StopTesterPresentAsync 作为关闭流程首步
        //     [S7] 功能寻址隔离 — 使用 _functionalCanId 发送，不注册接收器，
        //          不干扰用户诊断命令的 _rxId 响应队列
        // ════════════════════════════════════════════════════════════════

        private bool _isTesterPresentRunning;
        /// <summary>
        /// TwoWay 绑定到 CheckBox.IsChecked。用户点击 CheckBox 时 WPF 自动写入此属性，
        /// setter 触发异步启停 TesterPresent 循环；操作失败时自动回退状态。
        /// </summary>
        public bool IsTesterPresentRunning
        {
            get => _isTesterPresentRunning;
            set
            {
                if (!SetProperty(ref _isTesterPresentRunning, value)) return;
                _ = HandleTesterPresentChangeAsync(value);
            }
        }

        // P1-4：诊断日志有界化——BatchObservableCollection（批量通知 + 跨线程安全调度）
        // + 上限裁剪（RemoveRangeBatch 批量移除头部，仅一次 Reset 通知，避免通知风暴）
        public const int MaxDiagnosticLogEntries = 2000;

        public BatchObservableCollection<UdsLogEntry> DiagnosticLog { get; } = new();

        /// <summary>
        /// <summary>
        /// P1-4：诊断日志统一添加入口——逐行实时写入（用户要求逐行通知 UI）：
        /// 每条日志立即 Add 到 DiagnosticLog（单条 Add 通知，DataGrid 增量追加），
        /// 超上限时批量裁剪最旧条目（内存有界）。
        /// UI 响应优化依赖：滚动节流 + 智能滚动（DataGridAutoScrollBehavior）、
        /// CanIdDisplay 物化（UdsLogEntry）、固定行高 + 省略号（UdsToolView.xaml）。
        /// 线程安全：BatchObservableCollection 的修改操作自动调度到 UI 线程。
        /// </summary>
        private void AddDiagnosticLog(UdsLogEntry entry)
        {
            if (entry == null) return;
            DiagnosticLog.Add(entry);
            int overflow = DiagnosticLog.Count - MaxDiagnosticLogEntries;
            if (overflow > 0)
            {
                DiagnosticLog.RemoveRangeBatch(overflow);
            }
        }

        /// <summary>右侧详细信息面板是否可见（默认隐藏，右键菜单切换）</summary>
        private bool _isDetailPanelVisible;
        public bool IsDetailPanelVisible
        {
            get => _isDetailPanelVisible;
            set => SetProperty(ref _isDetailPanelVisible, value);
        }

        /// <summary>是否启用诊断回读（0x2E写DID成功后自动执行0x22读DID）</summary>
        private bool _isAutoReadbackEnabled;
        public bool IsAutoReadbackEnabled
        {
            get => _isAutoReadbackEnabled;
            set => SetProperty(ref _isAutoReadbackEnabled, value);
        }

        /// <summary>当前选中的诊断日志条目（绑定到 DataGrid.SelectedItem）</summary>
        private UdsLogEntry? _selectedLogEntry;
        public UdsLogEntry? SelectedLogEntry
        {
            get => _selectedLogEntry;
            set
            {
                if (SetProperty(ref _selectedLogEntry, value))
                    RefreshLogDetailItems();
            }
        }

        /// <summary>右侧详细信息 ListBox 数据源（键值对列表）</summary>
        public ObservableCollection<LogDetailItem> LogDetailItems { get; } = new();

        /// <summary>
        /// 根据 SelectedLogEntry 刷新详细信息列表。
        /// </summary>
        private void RefreshLogDetailItems()
        {
            LogDetailItems.Clear();
            if (_selectedLogEntry == null) return;

            LogDetailItems.Add(new LogDetailItem { Label = "方向", Value = _selectedLogEntry.Direction });
            LogDetailItems.Add(new LogDetailItem { Label = "服务", Value = _selectedLogEntry.Service });
            LogDetailItems.Add(new LogDetailItem { Label = "状态", Value = _selectedLogEntry.StatusDisplay });

            var errorMessage = _errorPresenterRegistry.BuildErrorMessage(_selectedLogEntry);
            if (!string.IsNullOrEmpty(errorMessage))
                LogDetailItems.Add(new LogDetailItem { Label = "错误", Value = errorMessage });
            var dtcStatusMaskInfo = BuildDtcStatusMaskInfo(_selectedLogEntry);
            if (!string.IsNullOrEmpty(dtcStatusMaskInfo))
                LogDetailItems.Add(new LogDetailItem { Label = "StatusMask", Value = dtcStatusMaskInfo });

            if (_selectedLogEntry.FrameLogs != null && _selectedLogEntry.FrameLogs.Count > 0)
            {
                var frameLogsSb = new System.Text.StringBuilder();
                bool first = true;
                foreach (var frameLog in _selectedLogEntry.FrameLogs)
                {
                    if (!first)
                    {
                        frameLogsSb.AppendLine();
                    }
                    first = false;
                    
                    var rawData = frameLog.RawData;
                    int actualLen = UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(frameLog.Kind, rawData);

                    var dataSb = new System.Text.StringBuilder();
                    for (int i = 0; i < actualLen; i++)
                    {
                        if (i > 0)
                            dataSb.Append(' ');
                        dataSb.Append($"{rawData[i]:X2}");
                    }

                    int remaining = actualLen % 8;
                    if (remaining > 0)
                    {
                        byte padByte = frameLog.Direction == Services.Uds.Core.IsoTpFrameDirection.Send ? (byte)0xAA : (byte)0xCC;
                        for (int i = 0; i < 8 - remaining; i++)
                        {
                            dataSb.Append($" {padByte:X2}");
                        }
                    }
                    frameLogsSb.Append($"0x{frameLog.CanId:X} [{frameLog.KindDisplay}] {dataSb}");
                }
                LogDetailItems.Add(new LogDetailItem { Label = "ISO-TP Frames", Value = frameLogsSb.ToString() });
            }

            var responsePayloadLength = BuildResponsePayloadLength(_selectedLogEntry);
            var responsePayloadHex = BuildResponsePayloadHex(_selectedLogEntry);
            if (!string.IsNullOrEmpty(responsePayloadHex) || responsePayloadLength >= 0)
            {
                var payloadValue = new System.Text.StringBuilder();
                if (responsePayloadLength >= 0)
                {
                    payloadValue.Append($"Length:{responsePayloadLength} Byte");
                    payloadValue.AppendLine();
                }
                if (!string.IsNullOrEmpty(responsePayloadHex))
                {
                    payloadValue.Append(responsePayloadHex);
                }
                LogDetailItems.Add(new LogDetailItem { Label = "Payload", Value = payloadValue.ToString() });
            }

            var dtcInfo = BuildDtcInfo(_selectedLogEntry);
            if (!string.IsNullOrEmpty(dtcInfo))
                LogDetailItems.Add(new LogDetailItem { Label = "DTC", Value = dtcInfo });

            var responseAscii = BuildResponsePayloadAscii(_selectedLogEntry);
            if (!string.IsNullOrEmpty(responseAscii))
                LogDetailItems.Add(new LogDetailItem { Label = "ASCII", Value = responseAscii });
        }

        /// <summary>
        /// 从日志条目中提取响应有效净荷并转换为十六进制显示。
        /// </summary>
        private static string BuildResponsePayloadHex(UdsLogEntry entry)
        {
            var reqUds = StripIsoTpPci(HexDisplayToBytes(entry.RequestData));
            if (reqUds.Length == 0) return string.Empty;
            byte requestSid = reqUds[0];

            if (string.IsNullOrEmpty(entry.ResponsePayload)) return string.Empty;
            var respUds = HexDisplayToBytes(entry.ResponsePayload);
            if (respUds.Length == 0) return string.Empty;

            if (respUds[0] == 0x7F) return string.Empty;

            int echoLen = GetResponseEchoLength(requestSid);
            int headerLen = 1 + echoLen;
            if (respUds.Length <= headerLen) return string.Empty;

            var payload = new byte[respUds.Length - headerLen];
            Array.Copy(respUds, headerLen, payload, 0, payload.Length);
            return BytesToHex(payload);
        }

        /// <summary>
        /// 从日志条目中提取响应有效净荷并转换为 ASCII 显示。
        ///
        /// 解析步骤:
        ///   1. 从请求帧剥离 ISO-TP PCI → 取得请求 SID
        ///   2. 从响应帧剥离 ISO-TP PCI → 取得 UDS 响应净荷（去掉填充字节 0xCC）
        ///   3. 负响应 (0x7F) 无有效数据，返回空
        ///   4. 按服务类型剥离响应 SID + DID/子功能回显字节
        ///   5. 剩余字节即为有效 payload，转 ASCII 显示
        ///
        /// 示例:
        ///   请求 03 22 F1 95          → PCI=03, UDS=22 F1 95, SID=0x22
        ///   响应 00 0C 62 F1 95 53 30 30 31 2E 30 30 33 00 CC CC
        ///        → PCI=00 0C, UDS=62 F1 95 53 30 30 31 2E 30 30 33 00
        ///        → 剥离 SID(62)+DID(F1 95) → 有效 payload = 53 30 30 31 2E 30 30 33 00
        ///        → ASCII = S001.003.
        /// </summary>
        private static string BuildResponsePayloadAscii(UdsLogEntry entry)
        {
            // Step 1: 从请求帧提取 SID
            var reqUds = StripIsoTpPci(HexDisplayToBytes(entry.RequestData));
            if (reqUds.Length == 0) return string.Empty;
            byte requestSid = reqUds[0];

            // Step 2: 从响应帧提取 UDS 净荷
            if (string.IsNullOrEmpty(entry.ResponsePayload)) return string.Empty;
            var respUds = HexDisplayToBytes(entry.ResponsePayload);
            if (respUds.Length == 0) return string.Empty;

            // Step 3: 负响应 (0x7F) 无有效 payload
            if (respUds[0] == 0x7F) return string.Empty;

            // Step 4: 剥离响应 SID (1B) + DID/子功能回显字节
            int echoLen = GetResponseEchoLength(requestSid);
            int headerLen = 1 + echoLen;
            if (respUds.Length <= headerLen) return string.Empty;

            // Step 5: 剩余字节转 ASCII
            var payload = new byte[respUds.Length - headerLen];
            Array.Copy(respUds, headerLen, payload, 0, payload.Length);
            return BytesToAscii(payload);
        }

        /// <summary>
        /// 从日志条目中提取响应有效净荷长度。
        /// </summary>
        private static int BuildResponsePayloadLength(UdsLogEntry entry)
        {
            var reqUds = StripIsoTpPci(HexDisplayToBytes(entry.RequestData));
            if (reqUds.Length == 0) return -1;
            byte requestSid = reqUds[0];

            if (string.IsNullOrEmpty(entry.ResponsePayload)) return -1;
            var respUds = HexDisplayToBytes(entry.ResponsePayload);
            if (respUds.Length == 0) return -1;

            if (respUds[0] == 0x7F) return 0;

            int echoLen = GetResponseEchoLength(requestSid);
            int headerLen = 1 + echoLen;
            if (respUds.Length <= headerLen) return 0;

            return respUds.Length - headerLen;
        }

        private static string BuildDtcStatusMaskInfo(UdsLogEntry entry)
        {
            var reqUds = StripIsoTpPci(HexDisplayToBytes(entry.RequestData));
            if (reqUds.Length < 3 || reqUds[0] != 0x19) return string.Empty;

            byte subFn = reqUds[1];
            if (subFn == 0x0A) return string.Empty;

            byte statusMask = reqUds[2];

            var maskDesc = new List<string>();
            if ((statusMask & 0x01) != 0) maskDesc.Add("Bit0: TestFailed(当前确认故障)");
            if ((statusMask & 0x02) != 0) maskDesc.Add("Bit1: TestFailedThisOperationCycle(本循环测试失败)");
            if ((statusMask & 0x04) != 0) maskDesc.Add("Bit2: PendingDTC(待定故障)");
            if ((statusMask & 0x08) != 0) maskDesc.Add("Bit3: ConfirmedDTC(已确认故障/历史故障)");
            if ((statusMask & 0x10) != 0) maskDesc.Add("Bit4: TestNotCompletedSinceLastClear(清除后未完成测试)");
            if ((statusMask & 0x20) != 0) maskDesc.Add("Bit5: TestFailedSinceLastClear(清除后测试失败)");
            if ((statusMask & 0x40) != 0) maskDesc.Add("Bit6: TestNotCompletedThisOperationCycle(本循环未完成测试)");
            if ((statusMask & 0x80) != 0) maskDesc.Add("Bit7: WarningIndicatorRequested(请求警告指示)");

            if (maskDesc.Count == 0)
                maskDesc.Add("无匹配状态统计所有DTC");

            return $"0x{statusMask:X2} ({string.Join(" | ", maskDesc)})";
        }

        private static string BuildDtcInfo(UdsLogEntry entry)
        {
            var reqUds = StripIsoTpPci(HexDisplayToBytes(entry.RequestData));
            if (reqUds.Length < 2 || reqUds[0] != 0x19) return string.Empty;

            if (string.IsNullOrEmpty(entry.ResponsePayload)) return string.Empty;
            var respUds = HexDisplayToBytes(entry.ResponsePayload);
            if (respUds.Length == 0 || respUds[0] == 0x7F) return string.Empty;

            return ReadDtcInfoHandler.ParseDtcInfoForDisplay(respUds);
        }

        /// <summary>
        /// 将日志显示的 HEX 字符串（含空格、换行）解析为字节数组。
        /// </summary>
        private static byte[] HexDisplayToBytes(string hexDisplay) => UdsMessageFormatter.HexDisplayToBytes(hexDisplay);

        /// <summary>
        /// 判断是否为有效的 UDS 服务ID。
        /// 正响应 SID: 0x40-0x7F，负响应 SID: 0x7F，请求 SID: 0x00-0x3F
        /// </summary>
        private static bool IsValidUdsSid(byte sid) => UdsMessageFormatter.IsValidUdsSid(sid);

        /// <summary>
        /// 剥离 ISO-TP PCI，提取 UDS 净荷数据（不含填充字节）。
        /// 支持经典 SF (0x01-0x07) 和 CAN FD SF escape (0x00 + len)。
        /// </summary>
        private static byte[] StripIsoTpPci(byte[] rawFrame) => UdsMessageFormatter.StripIsoTpPci(rawFrame);

        /// <summary>
        /// 根据请求 SID 返回正响应中 SID 之后的回显字节数（DID 或子功能）。
        /// 响应格式: [ResponseSID] [echo...] [payload...]
        /// </summary>
        private static int GetResponseEchoLength(byte requestSid) => UdsMessageFormatter.GetResponseEchoLength(requestSid);

        /// <summary>
        /// 将字节数组转换为 ASCII 显示。
        /// 可打印字符 (0x20-0x7E) 原样显示，不可打印字符用 '.' 替代。
        /// </summary>
        private static string BytesToAscii(byte[] bytes) => UdsMessageFormatter.BytesToAscii(bytes);

        private static string BytesToHex(byte[] bytes) => UdsMessageFormatter.BytesToHex(bytes);

        private UdsSessionInfo _sessionInfo = new() { CurrentSession = null };
        public UdsSessionInfo SessionInfo
        {
            get => _sessionInfo;
            set => SetProperty(ref _sessionInfo, value);
        }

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

        /// <summary>P1-5：导出标准配置模板（原"保存配置"——语义更名，避免误导为保存当前配置）</summary>
        public ICommand ExportTemplateCommand { get; private set; } = default!;

        public ICommand ClearLogCommand { get; private set; } = default!;
        public ICommand CommitCustomDidCommand { get; private set; } = default!;
        public ICommand BatchSendDidsCommand { get; private set; } = default!;
        public ICommand ExecuteCmdCommand { get; private set; } = default!;

        /// <summary>发送中标志，用于防止 SendUdsCommand 重入</summary>
        private bool _isSending;
        public bool IsSending
        {
            get => _isSending;
            set
            {
                if (SetProperty(ref _isSending, value))
                {
                    if (SendUdsCommand != null)
                    {
                        ((DelegateCommand)SendUdsCommand).RaiseCanExecuteChanged();
                    }
                }
            }
        }

        /// <summary>批量执行标志，为 true 时遍历所有 DID 预设自动发送请求</summary>
        private bool _isBatchSending;
        public bool IsBatchSending
        {
            get => _isBatchSending;
            set
            {
                if (SetProperty(ref _isBatchSending, value))
                {
                    RaisePropertyChanged(nameof(BatchSendButtonText));
                    if (BatchSendDidsCommand != null)
                        ((DelegateCommand)BatchSendDidsCommand).RaiseCanExecuteChanged();
                    if (SendUdsCommand != null)
                        ((DelegateCommand)SendUdsCommand).RaiseCanExecuteChanged();
                }
            }
        }

        private string _batchProgressText = "0 / 0 / 0";
        /// <summary>批量执行进度文本（如 "0 / 15 / 15"，即失败 / 成功 / 总数）</summary>
        public string BatchProgressText
        {
            get => _batchProgressText;
            set => SetProperty(ref _batchProgressText, value);
        }

        private int _batchProgressValue;
        /// <summary>批量执行已处理数量（含成功/失败/跳过），绑定进度条 Value</summary>
        public int BatchProgressValue
        {
            get => _batchProgressValue;
            set => SetProperty(ref _batchProgressValue, value);
        }

        private int _batchProgressMaximum = 1;
        /// <summary>批量执行总数量，绑定进度条 Maximum（空闲时为 1，避免进度条 indeterminate 动画）</summary>
        public int BatchProgressMaximum
        {
            get => _batchProgressMaximum;
            set => SetProperty(ref _batchProgressMaximum, value);
        }

        private int _batchFailedCount;
        /// <summary>批量执行失败次数（进度文字失败部分，红色显示）</summary>
        public int BatchFailedCount
        {
            get => _batchFailedCount;
            set => SetProperty(ref _batchFailedCount, value);
        }

        private int _batchSucceededCount;
        /// <summary>批量执行成功次数（进度文字成功部分，绿色显示）</summary>
        public int BatchSucceededCount
        {
            get => _batchSucceededCount;
            set => SetProperty(ref _batchSucceededCount, value);
        }

        private int _batchTotalCount;
        /// <summary>批量执行总个数（进度文字总数部分，白色显示）</summary>
        public int BatchTotalCount
        {
            get => _batchTotalCount;
            set => SetProperty(ref _batchTotalCount, value);
        }

        /// <summary>批量按钮显示文字（批量执行 / 停止执行）</summary>
        public string BatchSendButtonText => IsBatchSending ? "停止执行" : "批量执行";

        #endregion

        #region 服务切换逻辑

        private void OnServiceChanged()
        {
            if (_selectedService == null) return;

            // 服务切换时取消正在执行的批量任务
            CancelBatchIfRunning();

            // S3 修复：服务切换期间设置标志，阻止 OnSubFunctionChanged 和 CustomDid setter
            // 的 DataPayload 清空副作用，由本方法末尾统一清空一次，避免 3 次冗余清空
            _isServiceChanging = true;
            try
            {
                PopulateSubFunctionOptions(_selectedService.Sid);

                if (_selectedService.NeedsDataIdentifier)
                {
                    PopulateDidPresets(_selectedService.Sid);
                }
                else
                {
                    // 非 DID 服务（非 22/2E/2F/31）：清空 DID 列表和选中项
                    DidPresetOptions.Clear();
                    SelectedDidPreset = null;
                }

                // 切换服务时清空自定义 DID 输入
                CustomDidInput = string.Empty;
                CustomDid = string.Empty;
            }
            finally
            {
                _isServiceChanging = false;
            }

            // 如果有默认选中的 DID 预设且包含有效默认值，则加载；否则清空
            //   - 0x2F 服务：仅在子功能 0x03（短期调整）时使用默认值
            //   - 0x31 服务：仅在子功能 0x01（启动例程）时使用默认值
            bool shouldApplyDefault = false;
            if (_selectedService?.Sid == 0x2F)
                shouldApplyDefault = SelectedSubFunction?.Value == (byte)InputOutputControlType.ShortTermAdjustment;
            else if (_selectedService?.Sid == 0x31)
                shouldApplyDefault = SelectedSubFunction?.Value == (byte)RoutineControlType.StartRoutine;
            else if (_selectedService?.NeedsDataIdentifier == true)
                shouldApplyDefault = true;

            if (shouldApplyDefault && SelectedDidPreset != null && 
                !string.IsNullOrEmpty(SelectedDidPreset.DefaultValue) && 
                HexDisplayToBytes(SelectedDidPreset.DefaultValue).Length > 0)
            {
                DataPayload = SelectedDidPreset.DefaultValue;
            }
            else
            {
                DataPayload = string.Empty;
            }
            
            // 安全访问服务 (0x27) 不需要 DataPayload，确保清空
            if (_selectedService?.Sid == 0x27)
            {
                DataPayload = string.Empty;
            }
            UpdateRequestPreview();

            RaisePropertyChanged(nameof(RequestFormatHint));

            // 服务切换后重置批量进度显示为空闲状态（0 / 当前 DID 预设总数）
            ResetBatchProgressDisplay();
        }

        private void OnSubFunctionChanged()
        {
            // S2 修复：无论子功能是否为 null 都刷新预览，避免 0x22 等无子功能服务预览不更新
            // S3 修复：服务切换期间跳过 DataPayload 清空，由 OnServiceChanged 末尾统一清空
            if (_selectedSubFunction != null && !_isServiceChanging)
            {
                // 用户单独切换子功能时清空 payload（用户需重新输入），再刷新预览避免旧数据残留
                DataPayload = string.Empty;

                // 应用 DID 预设的默认值：
                //   - 0x2F 服务：仅在子功能 0x03（短期调整）时使用默认值
                //   - 0x31 服务：仅在子功能 0x01（启动例程）时使用默认值
                //   - 其他需要 DID 的服务（如 0x2E）：始终应用默认值
                bool shouldApplyDefault = false;

                if (_selectedService?.Sid == 0x2F)
                    shouldApplyDefault = _selectedSubFunction.Value == (byte)InputOutputControlType.ShortTermAdjustment;
                else if (_selectedService?.Sid == 0x31)
                    shouldApplyDefault = _selectedSubFunction.Value == (byte)RoutineControlType.StartRoutine;
                else if (_selectedService?.NeedsDataIdentifier == true)
                    shouldApplyDefault = true;

                if (shouldApplyDefault &&
                    SelectedDidPreset != null &&
                    !string.IsNullOrEmpty(SelectedDidPreset.DefaultValue) &&
                    HexDisplayToBytes(SelectedDidPreset.DefaultValue).Length > 0)
                {
                    DataPayload = SelectedDidPreset.DefaultValue;
                }
            }
            UpdateRequestPreview();
        }

        /// <summary>
        /// 构建 UDS 请求前缀：SID [SubFunction] [DID_HIGH DID_LOW]
        ///   注：0x2F 格式为 SID [DID] [SF]
        ///   - 6 个仅含子功能的服务 (0x10/0x11/0x27/0x19/0x28/0x85)
        ///   - 2 个仅含 DID 的服务(0x22 / 0x2E)
        ///   - 1 个 SubFunc+DID 顺序服务(0x31)
        ///   - 1 个 DID+SubFunc 逆序服务(0x2F 特殊分支)
        ///   - 0x14: SID + GroupOfDTC（默认 FFFFFF 清除所有 DTC 组，用户可在 payload 覆盖）
        ///   - 0x23: 仅 SID，其余数据由用户在 payload 输入
        /// </summary>
        private string BuildUdsRequestPrefix()
        {
            if (_selectedService == null) { return string.Empty; }

            var parts = new List<string> { _selectedService.Sid.ToString("X2") };

            // 0x14: SID + GroupOfDTC（默认 FFFFFF 清除所有 DTC 组）
            // 0x23: 仅 SID，其余数据由用户在 payload 输入
            if (_selectedService.Sid == 0x14 || _selectedService.Sid == 0x23)
            {
                if (_selectedService.Sid == 0x14 && string.IsNullOrWhiteSpace(DataPayload))
                {
                    parts.Add("FF");
                    parts.Add("FF");
                    parts.Add("FF");
                }
                return string.Join(" ", parts);
            }

            // 0x19: 读取 DTC 信息，需要状态掩码（1字节，默认 0x00）
            // 子功能 0x0A (ReportSupportedDtc) 不需要状态掩码
            if (_selectedService.Sid == 0x19)
            {
                if (SelectedSubFunction != null)
                {
                    parts.Add(SelectedSubFunction.Value.ToString("X2"));
                }
                if (SelectedSubFunction?.Value != 0x0A && string.IsNullOrWhiteSpace(DataPayload))
                {
                    parts.Add("00");
                }
                return string.Join(" ", parts);
            }

            if (_selectedService.Sid == 0x2F)
            {
                AppendDidPart(parts);
                if (SelectedSubFunction != null)
                {
                    parts.Add(SelectedSubFunction.Value.ToString("X2"));
                }
            }
            else
            {
                if (SelectedSubFunction != null)
                {
                    parts.Add(SelectedSubFunction.Value.ToString("X2"));
                }

                if (_selectedService.NeedsDataIdentifier)
                {
                    AppendDidPart(parts);
                }
            }

            return string.Join(" ", parts);
        }

        /// <summary>拼接 DataIdentifier 标识符（2 字节，高位在前）。DID 未解析时添加 "00 00" 占位。</summary>
        private void AppendDidPart(List<string> parts)
        {
            ushort didValue = ResolveDidValue() ?? 0;
            parts.Add(((byte)(didValue >> 8)).ToString("X2"));
            parts.Add(((byte)(didValue & 0xFF)).ToString("X2"));
        }

        /// <summary>
        /// 统一的 DID 解析逻辑：
        ///   1. 有自定义输入且能解析 → 用自定义值
        ///   2. 有预设选中 → 用预设值
        ///   3. 都没有 → 返回 null
        /// 调用方需自行处理 null（如跳过前缀拼接或阻止发送）。
        /// </summary>
        private ushort? ResolveDidValue()
        {
            if (!string.IsNullOrWhiteSpace(CustomDid))
            {
                var hex = CustomDid.Replace("0x", "").Replace("0X", "");
                if (ushort.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var customVal))
                    return customVal;
                // 自定义 DID 格式无效，fall through 到预设
            }
            if (SelectedDidPreset != null)
                return SelectedDidPreset.DataIdentifier;
            return null;
        }

        /// <summary>
        /// 更新固定前缀预览（SID + 子功能 + DID）。净载荷 DataPayload 由独立可编辑框直接呈现，不在此拼接。
        /// </summary>
        private void UpdateRequestPreview()
        {
            UdsRequestPrefix = BuildUdsRequestPrefix();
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
                // 0x27 安全访问：仅展示 RequestSeed 等级（奇数 0x01/0x03/0x05），隐藏 SendKey 等级（偶数 0x02/0x04/0x06）。
                // 原因：SendUdsRequestCoreAsync 中 0x27 走 RequestSecurityAccessAsync 自动 Seed→Key 全流程，
                // 用户只需选择起始安全等级，协议栈内部自动完成 SendKey（密钥计算+发送），无需用户干预。
                // 若暴露 SendKey 子功能会导致用户误选后请求语义错乱（ECU 期望先收 Seed 请求）。
                // 参考：ISO 14229-1 §11.4，SecurityAccessLevelType 枚举定义见 UdsEnums.cs。
                0x27 => new[]
                {
                    new EnumOption { Value = (byte)SecurityAccessLevelType.RequestSeedLevel1, Name = "安全访问等级1" },
                    new EnumOption { Value = (byte)SecurityAccessLevelType.RequestSeedLevel3, Name = "安全访问等级3" },
                    new EnumOption { Value = (byte)SecurityAccessLevelType.RequestSeedLevel5, Name = "安全访问等级5" },
                },
                _ => Array.Empty<EnumOption>()
            };

            foreach (var opt in options)
                SubFunctionOptions.Add(opt);

            // 默认子功能选择：0x10 → 扩展会话(0x03)，0x2F → 短期调整(0x03)，其他服务 → 首个选项
            if (sid == 0x10)
                SelectedSubFunction = SubFunctionOptions.FirstOrDefault(o => o.Value == (byte)SessionType.Extended);
            else if (sid == 0x2F)
                SelectedSubFunction = SubFunctionOptions.FirstOrDefault(o => o.Value == (byte)InputOutputControlType.ShortTermAdjustment);
            else
                SelectedSubFunction = SubFunctionOptions.FirstOrDefault();
        }

        private static string SessionTypeName(SessionType t) => t switch
        {
            SessionType.Default => "默认会话",
            SessionType.Programming => "编程会话",
            SessionType.Extended => "扩展会话",
            SessionType.SafetySystem => "安全系统会话",
            _ => t.ToString()
        };

        private static string EcuResetTypeName(EcuResetType t) => t switch
        {
            EcuResetType.HardReset => "硬复位",
            EcuResetType.KeyOffOnReset => "开关键复位",
            EcuResetType.SoftReset => "软复位",
            _ => t.ToString()
        };

        private static string DtcReportTypeName(DtcReportType t) => t switch
        {
            DtcReportType.ReportNumberOfDtcByStatusMask => "通过状态掩码报告DTC数量",
            DtcReportType.ReportDtcByStatusMask => "通过状态掩码报告DTC",
            DtcReportType.ReportDtcSnapshotIdentification => "获取DTC快照标志",
            DtcReportType.ReportDtcSnapshotRecordByDtcNumber => "通过DTC报告Snapshot记录",
            DtcReportType.ReportDtcExtendedDataRecordByDtcNumber => "通过DTC报告扩展数据记录",
            DtcReportType.ReportSupportedDtc => "报告支持的DTC",
            _ => t.ToString()
        };

        private static string CommunicationControlTypeName(CommunicationControlType t) => t switch
        {
            CommunicationControlType.EnableRxAndTx => "使能收发",
            CommunicationControlType.EnableRxAndDisableTx => "使能收/禁止发",
            CommunicationControlType.DisableRxAndEnableTx => "禁止收/使能发",
            CommunicationControlType.DisableRxAndTx => "禁止收发",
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
            DtcControlType.EnableDtcSetting => "打开DTC设置",
            DtcControlType.DisableDtcSetting => "关闭DTC设置",
            _ => t.ToString()
        };

        private static string InputOutputControlTypeName(InputOutputControlType t) => t switch
        {
            InputOutputControlType.ReturnControlToEcu => "归还控制权给ECU",
            InputOutputControlType.ResetToDefault => "重置默认值",
            InputOutputControlType.FreezeCurrentState => "冻结当前状态",
            InputOutputControlType.ShortTermAdjustment => "短期调整",
            _ => t.ToString()
        };

        #endregion

        /// <summary>
        /// 提交自定义 DID 输入框的文本到 CustomDid 属性。
        /// 由 ComboBox 下拉弹层中自定义 DID 输入框的回车键触发。
        /// 提交后 DidDisplayText 同步更新，ComboBox 显示区即时显示自定义 DID。
        /// </summary>
        private void CommitCustomDid()
        {
            var input = CustomDidInput?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(input))
            {
                // 空输入清空自定义 DID，回到预设选择模式
                CustomDid = string.Empty;
            }
            else
            {
                // 规范化十六进制格式（去除 0x 前缀后重新拼接，确保显示一致）
                var hex = input.Replace("0x", "").Replace("0X", "");
                if (hex.Length == 3) hex = "0" + hex; // 补齐为 4 位
                CustomDid = hex.Length > 0 ? $"0x{hex.ToUpper()}" : string.Empty;
            }

            // 提交后关闭下拉弹层
            IsDidDropDownOpen = false;
        }

        private void PopulateDidPresets(byte sid)
        {
            DidPresetOptions.Clear();
            var presets = _configService.GetPresetsForService(sid);

            foreach (var p in presets)
            {
                var di = p.DataIdentifier;
                var hex = di.DataIdentifier.Replace("0x", "").Replace("0X", "");
                var did = new UdsDidDefinition
                {
                    DidDescription = di.DidDescription,
                    IsDefault = p.IsDefault,
                    DefaultValue = p is UdsWriteParameterPresetJson writePreset ? writePreset.DefaultValue : string.Empty
                };

                if (ushort.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var didVal))
                {
                    did.DataIdentifier = didVal;
                }
                else
                {
                    LogWarn($"[UDS] 服务 0x{sid:X2} 的预设 DID '{di.DataIdentifier}' 解析失败，DataIdentifier 保持 0");
                }

                DidPresetOptions.Add(did);
            }

            SelectedDidPreset = DidPresetOptions.FirstOrDefault(p => p.IsDefault)
                                ?? DidPresetOptions.FirstOrDefault();
        }

        #region UDS 发送

        /// <summary>
        /// 修复 P0：完整传递诊断请求参数（DID、数据负载、功能寻址）。
        /// </summary>
        // P2-19：保护范围注释——手动发送 / 批量 DID / 命令序列三者互斥
        //（WaitAsync(0) 非阻塞尝试——被占用即放弃，避免死等）
        private readonly SemaphoreSlim _sendLock = new(1, 1);

        // P1-5：配置文件操作互斥锁——Load 与模板导出串行化，防止交错写回/读取
        private readonly SemaphoreSlim _configLock = new(1, 1);

        private CancellationTokenSource? _batchCts;

        // P1-2 修复：页面级请求取消令牌——页面生命周期（导航/销毁/CAN 断开）即取消作用域，
        // 所有 UDS 请求链路显式传递，使在途请求可被真正中断。
        private CancellationTokenSource _requestCts = new();

        /// <summary>页面级请求取消令牌（取消点：导航离开 / 销毁 / CAN 断开）。</summary>
        private CancellationToken RequestToken => _requestCts.Token;

        /// <summary>
        /// P1-2：取消页面级在途请求并重建令牌（导航离开 / 销毁 / CAN 断开时调用）。
        /// 重建是必须的——Cancel 后旧令牌永久失效，后续请求需要新令牌。
        /// </summary>
        private void CancelAndResetRequestToken()
        {
            try { _requestCts.Cancel(); } catch { }
            _requestCts.Dispose();
            _requestCts = new CancellationTokenSource();
        }
        private async Task SendUdsRequestAsync()
        {
            if (!await _sendLock.WaitAsync(0)) { return; } // 非阻塞异步等待
            try
            {
                if (_selectedService == null) { return; }
                if (_udsStack == null)
                {
                    LogWarn("[UDS] 协议栈未初始化，无法发送请求");
                    return;
                }

                IsSending = true;
                
                await SendUdsRequestCoreAsync();
            }
            catch (OperationCanceledException)
            {
                // P1-2：取消是用户/生命周期行为，不是故障——记录 Info 而非 Error
                LogInfo("[UDS] 发送诊断请求已取消");
            }
            catch (Exception ex)
            {
                LogError(ex, "[UDS] 发送诊断请求异常");
                AddDiagnosticLog(new UdsLogEntry
                {
                    Timestamp = DateTime.Now.ToString("HH:mm:ss.fff"),
                    Direction = "ERR",
                    Service = $"0x{_selectedService?.Sid ?? 0:X2}",
                    RequestData = "",
                    StatusDetail = ex.Message,
                    Status = UdsResponseStatus.Exception,
                    IsPositive = false
                });
            }
            finally
            {
                IsSending = false;
                _sendLock.Release();
            }
        }

        /// <summary>
        /// 发送诊断请求核心逻辑（由 SendUdsRequestAsync 包装防重入后调用）。
        /// 从 UI 属性中提取参数后委托给 <see cref="ExecuteSingleUdsRequestAsync"/>。
        /// </summary>
        private async Task SendUdsRequestCoreAsync()
        {
            if (_udsStack == null) { return; }
            var svc = _selectedService;
            if (svc == null) { return; }

            // P1-25：与命令使能状态一致（协议栈未打开 → 说明 CAN 未连接或自动打开失败）
            if (!IsUdsStackOpen)
            {
                LogWarn("[UDS] 协议栈未打开，请先连接 CAN 总线");
                AddDiagnosticLog(new UdsLogEntry
                {
                    Timestamp = DateTime.Now.ToString("HH:mm:ss.fff"),
                    Direction = "ERR",
                    Service = $"0x{svc.Sid:X2}",
                    RequestData = "",
                    Status = UdsResponseStatus.CanNotConnected,
                    IsPositive = false
                });
                return;
            }

            // 获取子功能值
            byte? subFunction = SelectedSubFunction != null
                ? (byte)SelectedSubFunction.Value : null;

            // 构建 DID 数据标识符（统一逻辑：CustomDid 优先，解析失败回退预设）
            byte[]? didBytes = null;
            if (svc !=null && svc.NeedsDataIdentifier)
            {
                ushort? didValue = ResolveDidValue();
                if (!didValue.HasValue)
                {
                    LogWarn($"[UDS] 0x{svc.Sid:X2} 需要 DataIdentifier，但未选择 DID 预设且未自定义输入有效 DID，请求已取消");
                    AddDiagnosticLog(new UdsLogEntry
                    {
                        Timestamp = DateTime.Now.ToString("HH:mm:ss.fff"),
                        Direction = "ERR",
                        Service = $"0x{svc.Sid:X2}",
                        RequestData = UdsMessageFormatter.FormatIsoTpFrames(new byte[] { svc.Sid }, 0xAA, true, true),
                        StatusDetail = "DID标识符未指定",
                        Status = UdsResponseStatus.Validation,
                        IsPositive = false
                    });
                    return;
                }

                // DID=0x0000 为 ISO 14229-1 保留值，视为无效 DID（区别于"未指定"）
                if (didValue.Value == 0)
                {
                    LogWarn($"[UDS] 0x{svc.Sid:X2} 的 DID=0x0000 无效，请求已取消");
                    AddDiagnosticLog(new UdsLogEntry
                    {
                        Timestamp = DateTime.Now.ToString("HH:mm:ss.fff"),
                        Direction = "ERR",
                        Service = $"0x{svc.Sid:X2}",
                        RequestData = UdsMessageFormatter.FormatIsoTpFrames(new byte[] { svc.Sid, 0x00, 0x00 }, 0xAA, true, true),
                        StatusDetail = "DID=0x0000为保留值，校验无效",
                        Status = UdsResponseStatus.Validation,
                        IsPositive = false
                    });
                    return;
                }

                didBytes = new[] { (byte)(didValue.Value >> 8), (byte)(didValue.Value & 0xFF) };
            }

            // 构建数据负载
            byte[]? payload = null;
            if (!string.IsNullOrWhiteSpace(DataPayload))
            {
                payload = ParseDataPayloadToBytes(DataPayload);
            }

            // 安全访问 (0x27) 特殊处理：自动完成 请求种子 → 计算密钥 → 发送密钥 全流程
            if (svc != null && svc.Sid == 0x27 && subFunction.HasValue)
            {
                DataPayload = string.Empty;
                var level = (SecurityAccessLevelType)subFunction.Value;
                var oem = SelectedSecurityAlgorithm;
                await _udsStack.RequestSecurityAccessAsync(level, oem, RequestToken);
                return;
            }

            await ExecuteSingleUdsRequestAsync(svc!.Sid, subFunction, didBytes, payload, RequestToken);
        }

        /// <summary>
        /// 将 DataPayload 十六进制字符串解析为字节数组。无效 token 记录 Warn 后置 0x00。
        /// </summary>
        private byte[] ParseDataPayloadToBytes(string payloadHex)
        {
            var hexParts = payloadHex.Split(new[] { ' ', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            var result = new byte[hexParts.Length];
            var invalidTokens = new System.Collections.Generic.List<string>();
            for (int i = 0; i < hexParts.Length; i++)
            {
                if (byte.TryParse(hexParts[i], System.Globalization.NumberStyles.HexNumber, null, out var b))
                {
                    result[i] = b;
                }
                else
                {
                    result[i] = 0;
                    invalidTokens.Add($"#{i}:'{hexParts[i]}'");
                }
            }
            if (invalidTokens.Count > 0)
            {
                LogWarn($"[UDS] DataPayload 包含 {invalidTokens.Count} 个无效 HEX token（已置 0x00）: {string.Join(", ", invalidTokens)}");
            }
            return result;
        }

        /// <summary>
        /// 执行单个 UDS 请求（参数化入口，供 UI 手动发送和批量自动执行共用）。
        /// </summary>
        /// <param name="sid">服务 ID</param>
        /// <param name="subFunction">子功能（可为 null）</param>
        /// <param name="didBytes">2 字节 DID（可为 null）</param>
        /// <param name="payload">数据负载（可为 null）</param>
        /// <param name="ct">取消令牌（P1-2：调用方传入页面级/批量级令牌，使在途请求可被中断）</param>
        /// <returns>true 表示收到正响应（Success），false 表示 NRC 否定响应 / 校验失败 / 传输失败或协议栈不可用。</returns>
        private async Task<bool> ExecuteSingleUdsRequestAsync(byte sid, byte? subFunction, byte[]? didBytes, byte[]? payload, CancellationToken ct = default)
        {
            if (_udsStack == null) return false;

            var execResult = await _udsStack.ExecuteAsync(sid, subFunction, dataIdentifier: didBytes, dataPayload: payload, ct: ct);

            // 如果启用了诊断回读且当前服务是 0x2E 写 DID 且执行成功，则自动执行 0x22 读 DID
            if (IsAutoReadbackEnabled && sid == 0x2E && execResult != null && execResult.Success && didBytes != null)
            {
                await Task.Delay(100, ct);
                await _udsStack.ExecuteAsync(0x22, null, dataIdentifier: didBytes, dataPayload: null, ct: ct);
            }

            return execResult?.Success == true;
        }

        /// <summary>
        /// 执行当前选中的命令序列（$Cmd: 预设）。逐条使用原始请求通道发送，
        /// 每条命令的 expectedSid 取命令首字节，由协议栈自动发布诊断事件记录到日志。
        /// </summary>
        private async Task ExecuteCmdCommandAsync()
        {
            if (!await _sendLock.WaitAsync(0)) { return; }
            try
            {
                if (_udsStack == null)
                {
                    LogWarn("[UDS] 协议栈未初始化，无法执行命令序列");
                    return;
                }
                // P1-25：与命令使能状态一致（IsUdsStackOpen 由连接流程同步）
                if (!IsUdsStackOpen)
                {
                    LogWarn("[UDS] 协议栈未打开，请先连接 CAN 总线");
                    return;
                }

                var preset = SelectedCmdCommand;
                if (preset == null || preset.Commands.Count == 0)
                {
                    LogWarn("[UDS] 未选择命令序列或命令序列为空");
                    return;
                }

                LogInfo($"[UDS] 开始执行命令序列: {preset.DisplayName}（共 {preset.Commands.Count} 条）");

                IsSending = true;
                int cmdIndex = 0;
                bool aborted = false;
                foreach (var cmd in preset.Commands)
                {
                    cmdIndex++;
                    // P1-2：页面级令牌贯穿命令序列——导航离开/销毁/CAN 断开时中断整条序列
                    RequestToken.ThrowIfCancellationRequested();

                    if (cmd.Length == 0) continue;

                    UdsServiceResult? result;

                    // 会话控制 (0x10)：走 ChangeSessionAsync 更新会话状态机，
                    // 避免后续安全访问等服务的 Phase 2 因状态未同步而重复切换会话。
                    if (cmd[0] == 0x10 && cmd.Length >= 2)
                    {
                        result = await _udsStack.ChangeSessionAsync((SessionType)cmd[1], RequestToken);
                    }
                    // ECU 复位 (0x11)：走 ExecuteAsync 更新状态机（复位后回 Default + 未解锁），
                    // 并自动等待 P3 服务器恢复时间，避免与后续命令状态不同步。
                    else if (cmd[0] == 0x11 && cmd.Length >= 2)
                    {
                        result = await _udsStack.ExecuteAsync(0x11, subFunction: cmd[1], ct: RequestToken);
                    }
                    // 安全访问 (0x27)：走完整流程（请求种子 → 计算密钥 → 发送密钥），
                    // 例如 2701 会自动续发 2702 发送密钥，而非仅发送一条原始请求。
                    else if (cmd[0] == 0x27 && cmd.Length >= 2)
                    {
                        result = await _udsStack.RequestSecurityAccessAsync(
                            (SecurityAccessLevelType)cmd[1], SelectedSecurityAlgorithm, RequestToken);
                    }
                    // 其余服务：首字节即 SID，正响应 SID = SID | 0x40
                    else
                    {
                        result = await _udsStack.ExecuteRawAsync(cmd, cmd[0], RequestToken);
                    }

                    // P1-25：单条命令失败即中止整条序列——在错误状态（如安全未解锁）下
                    // 继续执行后续命令会造成连锁失败/误导性结果
                    if (result == null || !result.Success)
                    {
                        var reason = result?.ErrorMessage ?? "无返回结果";
                        LogWarn($"[UDS] 命令序列第 {cmdIndex}/{preset.Commands.Count} 条失败（{reason}），序列中止");
                        AddDiagnosticLog(new UdsLogEntry
                        {
                            Timestamp = DateTime.Now.ToString("HH:mm:ss.fff"),
                            Direction = "ERR",
                            Service = "CmdSequence",
                            RequestData = BitConverter.ToString(cmd).Replace("-", " "),
                            StatusDetail = $"第 {cmdIndex} 条失败: {reason}",
                            Status = UdsResponseStatus.Exception,
                            IsPositive = false
                        });
                        aborted = true;
                        break;
                    }
                }

                if (aborted)
                {
                    LogWarn($"[UDS] 命令序列未完成: {preset.DisplayName}（失败中止，第 {cmdIndex} 条）");
                }
                else
                {
                    LogInfo($"[UDS] 命令序列执行完成: {preset.DisplayName}（{preset.Commands.Count} 条）");
                }
            }
            catch (OperationCanceledException)
            {
                // P1-2：取消是用户/生命周期行为，不是故障——记录 Info 而非 Error
                LogInfo("[UDS] 命令序列已取消");
            }
            catch (Exception ex)
            {
                LogError(ex, "[UDS] 执行命令序列异常");
                AddDiagnosticLog(new UdsLogEntry
                {
                    Timestamp = DateTime.Now.ToString("HH:mm:ss.fff"),
                    Direction = "ERR",
                    Service = "CmdSequence",
                    RequestData = "",
                    StatusDetail = ex.Message,
                    Status = UdsResponseStatus.Exception,
                    IsPositive = false
                });
            }
            finally
            {
                IsSending = false;
                _sendLock.Release();
            }
        }

        /// <summary>
        /// 从当前配置的 CmdPresets 解析并填充命令序列下拉选项。
        /// </summary>
        private void PopulateCmdCommandOptions()
        {
            CmdCommandOptions.Clear();
            SelectedCmdCommand = null;

            foreach (var raw in _configService.GetCmdPresets())
            {
                var preset = UdsCmdPreset.TryParse(raw);
                if (preset != null)
                    CmdCommandOptions.Add(preset);
            }

            SelectedCmdCommand = CmdCommandOptions.FirstOrDefault();
        }

        /// <summary>
        /// 异步处理 CheckBox TwoWay 绑定触发的 TesterPresent 启停。
        /// 用户点击开关 → WPF 自动写入 IsTesterPresentRunning → setter 调用此方法。
        /// 操作失败或协议栈未打开时自动回退 CheckBox 状态。
        /// </summary>
        private async Task HandleTesterPresentChangeAsync(bool shouldRun)
        {
            try
            {
                if (_udsStack?.IsOpen != true)
                {
                    LogWarn("[UDS] 协议栈未打开，请先连接 CAN 总线");
                    RollbackTesterPresentState();
                    return;
                }

                if (shouldRun)
                {
                    await _udsStack.StartTesterPresentAsync(UdsTiming.DefaultTesterPresentInterval);
                    LogInfo("[UDS] Tester Present 已启动（周期 3s）");
                }
                else
                {
                    await _udsStack.StopTesterPresentAsync();
                    LogInfo("[UDS] Tester Present 已停止");
                }
            }
            catch (Exception ex)
            {
                LogError(ex, $"[UDS] TesterPresent {(shouldRun ? "启动" : "停止")}失败");
                RollbackTesterPresentState();
            }
        }

        /// <summary>回退 IsTesterPresentRunning 到真实状态（协议栈 CTS 状态）</summary>
        private void RollbackTesterPresentState()
        {
            var actual = _udsStack?.IsTesterPresentRunning ?? false;
            _isTesterPresentRunning = actual;
            RaisePropertyChanged(nameof(IsTesterPresentRunning));
        }

        #endregion

        #region 批量执行 DID

        /// <summary>
        /// 按顺序遍历所有 DID 预设，自动发送 UDS 请求。
        /// 适用于 0x22（读取）/ 0x2E（写入）/ 0x2F（I/O 控制）/ 0x31（例程控制）。
        /// 写入类服务（0x2E/0x2F/0x31）使用预设的 DefaultValue 作为数据负载；
        /// 读取类服务（0x22）不发送数据负载。
        /// </summary>
        private async Task BatchSendDidsAsync()
        {
            if (_selectedService == null || !_selectedService.NeedsDataIdentifier) return;
            if (DidPresetOptions.Count == 0) return;

            // 持有 _sendLock（超时0=非阻塞尝试）确保串行执行，与 UI 手动发送互斥
            // 若锁已被持有（如正在手动发送），则直接放弃，避免死等
            if (!await _sendLock.WaitAsync(0)) { return; }
            try
            {
                if (_udsStack?.IsOpen != true)
                {
                    LogWarn("[UDS] 协议栈未打开，无法开始批量执行");
                    return;
                }

                var sid = _selectedService.Sid;
                byte? subFunction = SelectedSubFunction != null ? (byte)SelectedSubFunction.Value : null;

                _batchCts = new CancellationTokenSource();
                var ct = _batchCts.Token;
                IsBatchSending = true;
                BatchProgressMaximum = DidPresetOptions.Count;
                BatchProgressValue = 0;
                BatchFailedCount = 0;
                BatchSucceededCount = 0;
                BatchTotalCount = DidPresetOptions.Count;
                BatchProgressText = $"0 / 0 / {DidPresetOptions.Count}";

                var presets = DidPresetOptions.ToList(); // 执行前快照，防止执行期间用户切换服务导致列表变更
                int succeeded = 0;    // ExecuteSingleUdsRequestAsync 未抛异常
                int failed = 0;       // ExecuteSingleUdsRequestAsync 抛出了非取消异常
                int skipped = 0;      // DataIdentifier == 0 的无效预设
                int total = presets.Count;

                LogInfo($"[UDS] 批量执行开始 — 服务=0x{sid:X2} 共 {total} 个 DID");

                // 日志逐行实时写入（用户要求逐行通知 UI）；UI 响应优化依赖
                // 滚动节流 + 智能滚动（DataGridAutoScrollBehavior）与 CanIdDisplay 物化、固定行高。
                for (int i = 0; i < total; i++)
                {
                    ct.ThrowIfCancellationRequested();

                    if (_udsStack?.IsOpen != true)
                    {
                        LogWarn("[UDS] 批量执行中止 — 协议栈已关闭");
                        break;
                    }

                    var preset = presets[i];
                    if (preset.DataIdentifier == 0)
                    {
                        LogWarn($"[UDS] 批量跳过无效 DID — #{i + 1} '{preset.DidDescription}' DataIdentifier=0");
                        skipped++;
                        BatchProgressValue = succeeded + failed + skipped;
                        BatchFailedCount = failed;
                        BatchSucceededCount = succeeded;
                        BatchTotalCount = total;
                        BatchProgressText = BuildBatchProgressText(total, succeeded, failed);
                        continue;
                    }

                    // 构建 DID 字节
                    var didBytes = new[] { (byte)(preset.DataIdentifier >> 8), (byte)(preset.DataIdentifier & 0xFF) };

                    // 构建数据负载（写入类服务使用 DefaultValue，读取类为 null）
                    // 0x2F 仅子功能 0x03(短期调整) 需要控制状态数据；0x31 仅子功能 0x01(启动例程) 需要选项记录。
                    // 其余子功能（如 0x2F 归还控制权 0x00）不附加数据负载，保持净荷仅 SID+DID+子功能。
                    byte[]? payload = null;
                    bool shouldApplyDefaultValue = sid switch
                    {
                        0x2E => true,
                        0x2F => subFunction == (byte)InputOutputControlType.ShortTermAdjustment,
                        0x31 => subFunction == (byte)RoutineControlType.StartRoutine,
                        _ => false
                    };
                    if (shouldApplyDefaultValue && !string.IsNullOrEmpty(preset.DefaultValue))
                    {
                        payload = ParseDataPayloadToBytes(preset.DefaultValue);
                    }

                    // 临时更新 UI 选中项（通过字段直写避免触发副作用的 setter），
                    // 并同步数据预览（DataPayload + 固定前缀）随 DID 变化。
                    _isDidInternalUpdate = true;
                    _selectedDidPreset = preset;
                    RaisePropertyChanged(nameof(SelectedDidPreset));
                    _isDidInternalUpdate = false;

                    DataPayload = shouldApplyDefaultValue && !string.IsNullOrEmpty(preset.DefaultValue)
                        ? preset.DefaultValue
                        : string.Empty;
                    UpdateRequestPreview();

                    var swPerDid = Stopwatch.StartNew();
                    bool ok;
                    try
                    {
                        // 以返回值（UdsServiceResult.Success）为准判断成功/失败，
                        // NRC 否定响应不抛异常，而是通过 Success=false 表示。
                        // P1-2：批量级令牌贯穿单条请求（页面级取消经 CancelBatchIfRunning 级联）
                        ok = await ExecuteSingleUdsRequestAsync(sid, subFunction, didBytes, payload, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        // 用户主动停止 → 向上传播，触发 finally 清理
                        throw;
                    }
                    catch (Exception ex)
                    {
                        // 单个 DID 抛出异常不中断流程，记录错误后继续下一个
                        LogError(ex, $"[UDS] 批量执行 #{i + 1} DID=0x{preset.DataIdentifier:X4} 异常，继续下一个");
                        ok = false;
                    }
                    swPerDid.Stop();

                    if (ok)
                    {
                        succeeded++;
                    }
                    else
                    {
                        // 含 NRC 否定响应 / 校验失败 / 传输失败等业务失败
                        failed++;
                    }

                    // 记录单个 DID 耗时，耗时 > P2(50ms) 通常意味着超时重发或 NRC 0x78 等待
                    LogInfo($"[UDS] 批量 #{i + 1}/{total} DID=0x{preset.DataIdentifier:X4} {(ok ? "成功" : "失败")} 耗时={swPerDid.ElapsedMilliseconds}ms");

                    BatchProgressValue = succeeded + failed + skipped;
                    BatchFailedCount = failed;
                    BatchSucceededCount = succeeded;
                    BatchTotalCount = total;
                    BatchProgressText = BuildBatchProgressText(total, succeeded, failed);

                    // 请求间短暂延迟，避免总线拥塞
                    if (i < total - 1)
                    {
                        try { await Task.Delay(50, ct); } catch (OperationCanceledException) { throw; }
                    }
                }

                LogInfo($"[UDS] 批量执行完成 — √{succeeded} ✗{failed} ⊘{skipped} / {total}");
            }
            catch (OperationCanceledException)
            {
                LogInfo("[UDS] 批量执行已取消");
            }
            catch (Exception ex)
            {
                LogError(ex, "[UDS] 批量执行异常");
            }
            finally
            {
                // 无论正常结束、用户取消还是异常崩溃，统一清理状态。
                // 进度条与文字保持当前值（完成时 100%，取消时停在中断处），
                // 仅在切换服务时由 OnServiceChanged 调用 ResetBatchProgressDisplay 归零。
                IsBatchSending = false;
                _batchCts?.Dispose();
                _batchCts = null;
                _sendLock.Release();
            }
        }

        /// <summary>取消正在执行的批量任务（服务切换 / CAN 断开 / 销毁时调用）</summary>
        private void CancelBatchIfRunning()
        {
            if (_batchCts != null && !_batchCts.IsCancellationRequested)
            {
                try { _batchCts.Cancel(); } catch { }
            }
        }

        /// <summary>重置批量执行进度显示为空闲状态：进度归零，文本显示「失败 0 / 成功 0 / 当前 DID 预设总数」。</summary>
        private void ResetBatchProgressDisplay()
        {
            BatchProgressValue = 0;
            BatchProgressMaximum = Math.Max(1, DidPresetOptions.Count);
            BatchFailedCount = 0;
            BatchSucceededCount = 0;
            BatchTotalCount = DidPresetOptions.Count;
            BatchProgressText = $"0 / 0 / {DidPresetOptions.Count}";
        }

        /// <summary>构建批量执行进度文本，呈现为「失败次数 / 成功次数 / 总个数」。</summary>
        private static string BuildBatchProgressText(int total, int succeeded, int failed)
        {
            return $"{failed} / {succeeded} / {total}";
        }

        #endregion

        #region JSON 配置

        /// <summary>
        /// 弹出文件选择对话框，从用户指定的 JSON 配置文件加载完整配置并恢复 UI 状态：
        ///   ① CAN ID（批量更新，协议栈打开时仅热更新一次）
        ///   ② SelectedService（从配置 Services 列表恢复）
        ///   ③ SelectedSubFunction / CustomDid / DataPayload
        /// 用户取消选择则不做任何操作。
        /// </summary>
        private async Task LoadConfigurationAsync()
        {
            var dlg = new OpenFileDialog
            {
                Filter = "JSON 配置文件 (*.json)|*.json|所有文件 (*.*)|*.*",
                Title = "选择 UDS 配置文件",
                Multiselect = false,
                InitialDirectory = System.IO.Path.GetDirectoryName(_configService.ConfigFilePath) ?? string.Empty
            };

            if (dlg.ShowDialog() != true)
                return;  // 用户取消

            var filePath = dlg.FileName;

            // P1-5：配置文件操作串行化（与模板导出互斥，防止交错读写）
            await _configLock.WaitAsync();
            try
            {
                // 先尝试加载 JSON 文件，成功后再设置批量更新标志并恢复 UI
                // （避免加载失败后 finally 执行无意义的 UpdateStackAddressesIfOpen）
                if (!await _configService.LoadConfigAsync(filePath))
                {
                    LogWarn($"[UDS] 配置文件加载失败（JSON 格式错误或文件不存在）— 文件={filePath}");
                    return;
                }

                _isBatchUpdatingCanIds = true;

                // ① 恢复 CAN ID（批量：setter 更新 UI 但跳过 UpdateStackAddressesIfOpen）
                // 非法 CAN ID 不加载到 UI，保留当前值并告警
                var conn = _configService.CurrentConfig.Connection;
                if (IsValidCanId(conn.RequestCanId))
                    RequestCanId = conn.RequestCanId;
                else
                    LogWarn($"[UDS] 配置中的 RequestCanId='{conn.RequestCanId}' 非法，保留当前值 '{RequestCanId}'");
                if (IsValidCanId(conn.ResponseCanId))
                    ResponseCanId = conn.ResponseCanId;
                else
                    LogWarn($"[UDS] 配置中的 ResponseCanId='{conn.ResponseCanId}' 非法，保留当前值 '{ResponseCanId}'");
                if (IsValidCanId(conn.FunctionCanId))
                    FunctionCanId = conn.FunctionCanId;
                else
                    LogWarn($"[UDS] 配置中的 FunctionCanId='{conn.FunctionCanId}' 非法，保留当前值 '{FunctionCanId}'");

                // 同步 SelectedCanIdSet：使用实际赋值后的值（可能包含保留的旧值）
                SyncSelectedCanIdSet(RequestCanId, ResponseCanId, FunctionCanId);

                // 恢复安全算法
                if (!string.IsNullOrWhiteSpace(conn.SecurityAlgorithm)
                    && Enum.TryParse<OemType>(conn.SecurityAlgorithm, out var oem))
                    SelectedSecurityAlgorithm = oem;

                // U-10 修复：读取 S3 会话超时时间（仅在配置文件显式指定且 > 0 时覆盖默认 5s）
                // 实际应用到协议栈在 TryOpenUdsStackAsync 中完成
                if (conn.SessionTimeoutSeconds > 0)
                    _configuredS3TimeoutSeconds = conn.SessionTimeoutSeconds;
                else
                    _configuredS3TimeoutSeconds = 5;

                _configuredFdFrame = conn.FdFrame;
                _configuredFdBrs = conn.FdBrs;

                // ② ③ 恢复服务状态（SelectedService / SubFunction / DID / DataPayload）
                RestoreServiceStateFromConfig();

                // ④ 恢复命令序列下拉选项（CmdPresets → CmdCommandOptions）
                PopulateCmdCommandOptions();

                // ⑤ 日志输出（文件日志）
                LogInfo($"[UDS] 配置文件加载成功 — 文件={filePath} TX={RequestCanId} RX={ResponseCanId} FN={FunctionCanId} 算法={SelectedSecurityAlgorithm} 服务=0x{_selectedService?.Sid:X2}");
            }
            catch (Exception ex)
            {
                LogError(ex, $"[UDS] 配置恢复 UI 状态时发生异常 — 文件={filePath}");
            }
            finally
            {
                _isBatchUpdatingCanIds = false;
                // 批量结束后一次性热更新协议栈 CAN ID
                UpdateStackAddressesIfOpen();
                // P1-5：释放配置文件互斥锁（含异常路径）
                _configLock.Release();
            }
        }

        /// <summary>
        /// 从配置对象恢复服务相关 UI 状态（SelectedService / SubFunction / DID / DataPayload）。
        /// 恢复顺序约束：SelectedService → SubFunction → DID → DataPayload
        /// （OnServiceChanged 会清空 DID/DataPayload；CustomDid setter 会清空 DataPayload）
        /// </summary>
        private void RestoreServiceStateFromConfig()
        {
            // ① 同步 DisplayName + 补全缺失服务：
            //    遍历配置中所有服务 → 已存在则更新 DisplayName，不存在则动态添加到列表末尾
            //    统一格式：0x{SID} - {DisplayName}（与构造函数默认格式一致）
            foreach (var cfg in _configService.CurrentConfig.Services)
            {
                if (string.IsNullOrWhiteSpace(cfg.Sid)) continue;

                var sidHex = cfg.Sid.Replace("0x", "").Replace("0X", "");
                if (!byte.TryParse(sidHex, System.Globalization.NumberStyles.HexNumber, null, out var sid))
                    continue;

                // 去除已有 SID 前缀，再统一构造 "0x10 - 诊断会话控制" 格式
                // （JSON 中 DisplayName 可能已是 "0x10 - 诊断会话控制"，不处理会产生 "0x10 - 0x10 - ..."）
                var rawName = cfg.DisplayName ?? "";
                if (rawName.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && rawName.Length > 4)
                {
                    var dashIdx = rawName.IndexOf('-');
                    if (dashIdx > 0)
                        rawName = rawName.Substring(dashIdx + 1).Trim();
                }
                if (string.IsNullOrWhiteSpace(rawName))
                    rawName = $"0x{sid:X2}";
                var formattedName = $"0x{sid:X2} - {rawName}";

                var existing = ServiceDescriptors.FirstOrDefault(d => d.Sid == sid);
                if (existing != null)
                {
                    existing.DisplayName = formattedName;
                }
                else
                {
                    ServiceDescriptors.Add(new UdsServiceDescriptor
                    {
                        Sid = sid,
                        DisplayName = formattedName
                    });
                }
            }

            // ② 恢复当前选中服务（固定为 0x27 安全访问）
            var descriptor = ServiceDescriptors.FirstOrDefault(s => s.Sid == 0x27);
            if (descriptor == null)
            {
                if (_selectedService?.NeedsDataIdentifier == true)
                    PopulateDidPresets(_selectedService.Sid);
                return;
            }

            // 恢复 SelectedService（触发 OnServiceChanged → PopulateDidPresets → 自动选中默认 DID → 清空 CustomDid/DataPayload）。
            // 这是第一步副作用，后续恢复会覆盖自动选择的默认值。
            // WARNING: 以下恢复顺序严格依赖此副作用：SubFunction → CustomDid → DataPayload（CustomDid setter 清空 DataPayload，最后必须恢复 DataPayload）
            SelectedService = descriptor;

            var svcConfig = _configService.CurrentConfig.Services
                .FirstOrDefault(s =>
                {
                    if (string.IsNullOrWhiteSpace(s.Sid)) return false;
                    var hex = s.Sid.Replace("0x", "").Replace("0X", "");
                    return byte.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var sid)
                           && sid == 0x27;
                });

            // 恢复 SubFunction / DID / DataPayload（仅当配置中存在 0x27 服务时）
            if (svcConfig != null)
            {
                // 恢复 SelectedSubFunction（不触及 DID 或 DataPayload）
                if (!string.IsNullOrWhiteSpace(svcConfig.SubFunctionId))
                {
                    var sfHex = svcConfig.SubFunctionId.Replace("0x", "").Replace("0X", "");
                    if (byte.TryParse(sfHex, System.Globalization.NumberStyles.HexNumber, null, out var sfVal))
                    {
                        var sfMatch = SubFunctionOptions.FirstOrDefault(o => o.Value == sfVal);
                        if (sfMatch != null)
                            SelectedSubFunction = sfMatch;
                        else
                            LogWarn($"[UDS] 配置中的子功能 0x{sfVal:X2} 不在当前服务(0x{descriptor.Sid:X2})的可选项中，使用默认值");
                    }
                    else
                    {
                        LogWarn($"[UDS] 配置中的子功能 '{svcConfig.SubFunctionId}' 解析失败，使用默认值");
                    }
                }

                // 恢复 CustomDid（setter 内部清空 DataPayload + 刷新预览）
                // 必须在 DataPayload 之前：CustomDid setter 无条件清空 DataPayload
                if (!string.IsNullOrWhiteSpace(svcConfig.Did))
                    CustomDid = svcConfig.Did;

                // 恢复 DataPayload（必须在 CustomDid 之后，否则会被 CustomDid setter 清空）
                if (!string.IsNullOrWhiteSpace(svcConfig.DataPayload))
                    DataPayload = svcConfig.DataPayload;
            }

            UpdateRequestPreview();
        }

        /// <summary>
        /// 同步 SelectedCanIdSet：在 CanIdSets 预设列表中查找与给定 CAN ID 匹配的项并选中；
        /// 未匹配则动态添加新项并选中。确保 ComboBox 显示与当前 CAN ID 一致。
        /// </summary>
        private const int MaxCanIdSetPresets = 20;

        private void SyncSelectedCanIdSet(string txId, string rxId, string funcId)
        {
            var match = CanIdSets.FirstOrDefault(c =>
                c.RequestCanId == txId && c.ResponseCanId == rxId && c.FunctionCanId == funcId);

            if (match != null)
            {
                SelectedCanIdSet = match;
                return;
            }

            // C2 修复：超过预设上限时不再添加新项，仅记录 Warn。
            // 不设置 SelectedCanIdSet = null：CAN ID 属性已持有有效值，
            // 设为 null 会导致 ComboBox 显示空白，与实际通信状态不一致。
            if (CanIdSets.Count >= MaxCanIdSetPresets)
            {
                LogWarn($"[UDS] CanIdSets 预设已达上限({MaxCanIdSetPresets})，未添加新项 — TX={txId} RX={rxId} FN={funcId}，当前 CAN ID 仍有效");
                return;
            }

            // 配置中的 CAN ID 不在预设列表中，动态添加新项
            var newItem = new CanIdSet
            {
                RequestCanId = txId,
                ResponseCanId = rxId,
                FunctionCanId = funcId
            };
            CanIdSets.Add(newItem);
            SelectedCanIdSet = newItem;
        }

        /// <summary>
        /// 弹出保存文件对话框，将当前配置保存到用户指定的 JSON 文件。
        /// 无条件使用 ApplyDefaultTemplate 生成默认模板并保存，
        /// 不合并当前 UI 的修改（用于导出标准模板，而非保存用户当前状态）。
        /// 默认文件名格式：Uds_Config_Template.json
        /// </summary>
        /// <summary>
        /// P1-5：导出标准配置模板（原"保存配置"——语义更名）。
        /// 导出是只读操作：模板由服务层构建并写入用户选择的文件，<b>不影响当前内存配置</b>
        /// （已加载/编辑的配置不会被覆盖）；与加载互斥（_configLock 串行化）。
        /// </summary>
        private async Task ExportTemplateAsync()
        {
            // 弹出导出对话框
            const string defaultFileName = "Uds_Config_Template.json";

            var dlg = new SaveFileDialog
            {
                Filter = "JSON 配置文件 (*.json)|*.json|所有文件 (*.*)|*.*",
                Title = "导出 UDS 配置模板",
                FileName = defaultFileName,
                InitialDirectory = System.IO.Path.GetDirectoryName(_configService.ConfigFilePath) ?? string.Empty
            };

            if (dlg.ShowDialog() != true)
                return;  // 用户取消

            var filePath = dlg.FileName;
            await ExportTemplateCoreAsync(filePath);
        }

        /// <summary>
        /// P1-5：导出模板核心逻辑（无对话框，可单测）。
        /// 持 _configLock 与加载互斥；调用服务层 ExportTemplateAsync（不触碰内存配置）。
        /// </summary>
        /// <returns>导出成功返回 true；失败返回 false</returns>
        private async Task<bool> ExportTemplateCoreAsync(string filePath)
        {
            await _configLock.WaitAsync();
            try
            {
                var success = await _configService.ExportTemplateAsync(filePath);
                if (success)
                    LogInfo($"[UDS] 配置模板导出成功 — 文件={filePath}");
                else
                    LogWarn($"[UDS] 配置模板导出失败 — 文件={filePath}");
                return success;
            }
            finally
            {
                _configLock.Release();
            }
        }

        #endregion

        #region INavigationAware

        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            LogInfo($"[{nameof(UdsToolViewModel)}] 页面激活");
        }

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;

        /// <summary>IRegionMemberLifetime：页面是否持久化缓存</summary>
        public bool KeepAlive => true;

        public void OnNavigatedFrom(NavigationContext navigationContext)
        {
            // P1-2：导航离开即取消在途请求（并重建令牌，页面 KeepAlive 常驻，下次进入需可用令牌）
            CancelAndResetRequestToken();
            CancelBatchIfRunning();

            LogInfo($"[{nameof(UdsToolViewModel)}] 页面失活");
        }

        #endregion

        #region IDestructible

        public void Destroy()
        {
            LogWarn($"[{nameof(UdsToolViewModel)}] Destroy — ViewModel 被销毁");

            // P1-2：销毁即取消在途请求（页面级令牌作废；VM 销毁无需重建）
            CancelAndResetRequestToken();
            CancelBatchIfRunning(); // 销毁时取消批量任务

            // P2-14：销毁时释放互斥信号量（SemaphoreSlim 实现 IDisposable——
            // 原实现仅依赖 GC，WaitHandle 惰性分配泄漏极轻微但应显式释放）
            try { _sendLock.Dispose(); } catch { }
            try { _configLock.Dispose(); } catch { }

            // 注销 CAN 观察者（必须先注销，防止后续事件触发）
            try { _canManager.DetachObserver(this); }
            catch (Exception ex) { LogError(ex, "[UDS] 注销 CAN 观察者失败"); }

            // 退订协议栈事件（先退订，防止异步关闭过程中事件回调）
            if (_udsStack != null)
            {
                try
                {
                    _udsStack.DiagnosticEvent -= OnDiagnosticEvent;
                    _udsStack.SessionChanged -= OnSessionChanged;
                    _udsStack.StackError -= OnStackError;
                }
                catch (Exception ex)
                {
                    LogError(ex, "[UDS] Destroy 时退订协议栈事件失败");
                }
            }

            // 异步停止 TesterPresent + 关闭协议栈
            // M-2 修复：避免在 UI 线程上 sync-over-async（GetAwaiter().GetResult()）导致死锁
            // M-22 修复：确保先停止 TesterPresent 再关闭协议栈，避免发送时适配器已关闭
            if (_udsStack != null)
            {
                var stack = _udsStack;
                var needStopTester = IsTesterPresentRunning;
                var needClose = stack.IsOpen;
                IsTesterPresentRunning = false;

                _ = Task.Run(async () =>
                {
                    try
                    {
                        if (needStopTester)
                            await stack.StopTesterPresentAsync();
                    }
                    catch (Exception ex)
                    {
                        LogError(ex, "[UDS] Destroy 时停止 TesterPresent 失败");
                    }

                    try
                    {
                        if (needClose)
                            await stack.CloseAsync();
                    }
                    catch (Exception ex)
                    {
                        LogError(ex, "[UDS] Destroy 时关闭协议栈失败");
                    }
                });
            }
        }

        #endregion
    }

    /// <summary>通用枚举选项模型，用于 ComboBox 绑定。
    /// 注意：Value 为 byte 类型，承载多种不同枚举（SessionType、EcuResetType、InputOutputControlType 等）的值。
    /// 多个枚举的值在此复用同一 byte 通道，调用方需根据当前 SID 上下文解释其语义。</summary>
    public class EnumOption
    {
        public byte Value { get; set; }
        public string Name { get; set; } = string.Empty;
        public string DisplayName => $"0x{Value:X2} - {Name}";
    }
}
