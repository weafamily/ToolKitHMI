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
using ToolKitHMI.Models;
using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Common;
using ToolKitHMI.Services.Uds;
using ToolKitHMI.Services.Uds.Core;
using ToolKitHMI.Services.Uds.Interfaces;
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

        [Conditional("ENABLE_LOG_UDSTOOL")]
        private void LogDebug(string message) => _log.Debug(message);
        [Conditional("ENABLE_LOG_UDSTOOL")]
        private void LogInfo(string message) => _log.Info(message);
        [Conditional("ENABLE_LOG_UDSTOOL")]
        private void LogWarn(string message) => _log.Warn(message);
        private void LogError(string message) => _log.Error(message);
        private void LogError(Exception ex, string message) => _log.Error(ex, message);

        /// <summary>CAN ID 批量更新标志：为 true 时 UpdateStackAddressesIfOpen 跳过，由调用方在批量结束后手动触发一次。</summary>
        private bool _isBatchUpdatingCanIds;

        /// <summary>配置加载标志：为 true 时 SyncCurrentServiceToConfig 跳过，避免加载期间把旧 UI 状态覆盖刚读入的配置。</summary>
        private bool _isLoadingConfiguration;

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
            IUdsProtocolStack udsStack, IUdsConfigService configService)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _canManager = canManager ?? throw new ArgumentNullException(nameof(canManager));
            _udsStack = udsStack ?? throw new ArgumentNullException(nameof(udsStack));
            _configService = configService ?? throw new ArgumentNullException(nameof(configService));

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

            // 默认选中 0x10 诊断会话控制
            SelectedService = ServiceDescriptors.FirstOrDefault(s => s.Sid == 0x10);

            // 初始化 CAN 状态（必须在命令初始化之后，避免 RaiseCanExecuteChanged 空引用）
            RefreshCanStatus();

            LogDebug($"[{nameof(UdsToolViewModel)}] 构造函数");
        }

        private void InitializeCommands()
        {
            SendUdsCommand = new DelegateCommand(
                async () => await SendUdsRequestAsync(),
                () => !IsSending && IsCanConnected && _selectedService != null && _udsStack != null && _udsStack.IsOpen)
                .ObservesProperty(() => IsSending)
                .ObservesProperty(() => IsCanConnected)
                .ObservesProperty(() => SelectedService);
            LoadConfigCommand = new DelegateCommand(() => LoadConfiguration(), () => _configService != null);
            SaveConfigCommand = new DelegateCommand(() => SaveConfiguration());
            ClearLogCommand = new DelegateCommand(() => DiagnosticLog.Clear());
            CommitCustomDidCommand = new DelegateCommand(CommitCustomDid);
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
            Application.Current?.Dispatcher.BeginInvoke(() =>
                DiagnosticLog.Add(entry));
        }

        private void OnSessionChanged(object? sender, UdsSessionInfo info)
        {
            LogInfo($"[UDS] 会话变更: {info.CurrentSessionDisplay} 安全等级={info.SecurityLevelDisplay}");
            Application.Current?.Dispatcher.BeginInvoke(() =>
                SessionInfo = info);
        }

        private void OnStackError(object? sender, UdsStackError error)
        {
            if (error.Exception != null)
                LogError(error.Exception, $"[UDS Stack Error] {error.Message}");
            else
                LogError($"[UDS Stack Error] {error.Message}");

            Application.Current?.Dispatcher.BeginInvoke(() =>
                DiagnosticLog.Add(new UdsLogEntry
                {
                    Timestamp = error.Timestamp.ToString("HH:mm:ss.fff"),
                    Direction = "ERR",
                    Service = "Stack Error",
                    RequestData = error.Message,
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
                    if (_udsStack.IsOpen) return;
                    if (!await TryOpenUdsStackAsync())
                    {
                        LogWarn("[UDS] CAN 已连接但协议栈自动打开失败");
                    }
                }
                else
                {
                    if (_udsStack.IsOpen)
                    {
                        await _udsStack.CloseAsync();
                        IsTesterPresentRunning = false;
                        LogInfo("[UDS] CAN 断开，协议栈已自动关闭");
                    }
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
                if (_selectedService != value)
                {
                    // 切换服务前先同步旧服务的配置到配置对象，避免丢失
                    if (_selectedService != null)
                        SyncCurrentServiceToConfig();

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
            0x10 => " 格式: 10 [SubFunction]",
            0x11 => " 格式: 11 [SubFunction]",
            0x27 => " 格式: 27 [SubFunction]",
            0x22 => " 格式: 22 [DataIdentifier]",
            0x2E => " 格式: 2E [DataIdentifier] [Data]",
            0x2F => " 格式: 2F [DataIdentifier] [SF] [ControlState]",
            0x31 => " 格式: 31 [SF] [DID] [RoutineControlOptionRecord]",
            0x14 => " 格式: 14",
            0x19 => " 格式: 19 [SF]",
            0x28 => " 格式: 28 [SF]",
            0x85 => " 格式: 85 [SF]",
            0x23 => " 格式: 23 [AddressAndLengthFormatIdentifier] [Addr] [Size]",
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
                    // S3 修复：服务切换期间跳过 DataPayload 清空，由 OnServiceChanged 末尾统一清空
                    if (!_isServiceChanging)
                    {
                        // 切换 DID 时清空负载，避免旧数据残留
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
        private static uint ParseHexToUInt(string? hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return 0;
            var clean = hex.Replace("0x", "").Replace("0X", "").Replace(" ", "");
            return uint.TryParse(clean, System.Globalization.NumberStyles.HexNumber, null, out var val) ? val : 0;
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
            new CanIdSet { RequestCanId = "0x7E4", ResponseCanId = "0x7EC", FunctionCanId = "0x7DF" },
            new CanIdSet { RequestCanId = "0x725", ResponseCanId = "0x7A5", FunctionCanId = "0x7DF" },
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
        public string DataPayload
        {
            get => _dataPayload;
            set => SetProperty(ref _dataPayload, value);
        }

        /// <summary>UDS 协议请求数据预览（自动组合 SID + 子功能 + DID，支持用户编辑追加数据）</summary>
        private string _udsRequestPreview = string.Empty;
        public string UdsRequestPreview
        {
            get => _udsRequestPreview;
            set
            {
                if (SetProperty(ref _udsRequestPreview, value))
                {
                    var prefix = BuildUdsRequestPrefix();
                    if (!string.IsNullOrEmpty(prefix) && value.TrimStart().StartsWith(prefix))
                        DataPayload = value.TrimStart().Substring(prefix.Length).Trim();
                    else
                        DataPayload = value.Trim();
                    RaisePropertyChanged(nameof(CaretBytePosition));
                }
            }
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
                if (string.IsNullOrEmpty(_udsRequestPreview) || _caretIndex <= 0)
                    return string.Empty;
                
                int safeCaretIndex = Math.Min(_caretIndex, _udsRequestPreview.Length);
                string textBeforeCaret = _udsRequestPreview.Substring(0, safeCaretIndex);
                string hexChars = new string(textBeforeCaret.Where(c => char.IsLetterOrDigit(c)).ToArray());
                int bytePos = (hexChars.Length + 1) / 2;
                return $"@{bytePos}";
            }
        }

        private OemType _selectedSecurityAlgorithm = OemType.B70KSVDC;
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

        public ObservableCollection<UdsLogEntry> DiagnosticLog { get; } = new();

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
            if (_selectedLogEntry.NrcCode.HasValue)
            {
                byte nrc = _selectedLogEntry.NrcCode.Value;
                LogDetailItems.Add(new LogDetailItem { Label = "NRC", Value = $"{UdsResponse.GetNrcDescriptionStatic(nrc)}" });
            }
            var dtcStatusMaskInfo = BuildDtcStatusMaskInfo(_selectedLogEntry);
            if (!string.IsNullOrEmpty(dtcStatusMaskInfo))
                LogDetailItems.Add(new LogDetailItem { Label = "StatusMask", Value = dtcStatusMaskInfo });

            if (_selectedLogEntry.FrameLogs != null && _selectedLogEntry.FrameLogs.Count > 0)
            {
                var frameLogsSb = new System.Text.StringBuilder();
                bool first = true;
                foreach (var frameLog in _selectedLogEntry.FrameLogs)
                {
                    if (frameLog.Kind == Services.Uds.Core.IsoTpFrameKind.FlowControl)
                        continue;

                    if (!first)
                    {
                        frameLogsSb.AppendLine();
                    }
                    first = false;
                    
                    var rawData = frameLog.RawData;
                    int actualLen = rawData.Length;
                    for (int i = rawData.Length - 1; i >= 0; i--)
                    {
                        if (rawData[i] != 0)
                            break;
                        actualLen--;
                    }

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
        private static byte[] HexDisplayToBytes(string hexDisplay)
        {
            if (string.IsNullOrWhiteSpace(hexDisplay)) return Array.Empty<byte>();
            var cleaned = hexDisplay.Replace('\n', ' ').Replace('\r', ' ');
            var parts = cleaned.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var bytes = new byte[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                if (!byte.TryParse(parts[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bytes[i]))
                    return Array.Empty<byte>();
            }
            return bytes;
        }

        /// <summary>
        /// 判断是否为有效的 UDS 服务ID。
        /// 正响应 SID: 0x40-0x7F，负响应 SID: 0x7F，请求 SID: 0x00-0x3F
        /// </summary>
        private static bool IsValidUdsSid(byte sid)
        {
            return sid >= 0x40 && sid <= 0x7F;
        }

        /// <summary>
        /// 剥离 ISO-TP PCI，提取 UDS 净荷数据（不含填充字节）。
        /// 支持经典 SF (0x01-0x07) 和 CAN FD SF escape (0x00 + len)。
        /// </summary>
        private static byte[] StripIsoTpPci(byte[] rawFrame)
        {
            if (rawFrame == null || rawFrame.Length < 1) return Array.Empty<byte>();
            byte pci = rawFrame[0];

            // CAN FD SF escape: PCI = [0x00, dataLen]
            // 验证: 声明的长度不能大于实际可用字节数，避免提取大量填充字节
            // 异常帧示例: 00 12 67 01 CC CC CC CC CC (9字节)
            // - dataLen=18, available=7, 声明长度大于实际可用数据 → 格式错误
            if (pci == 0x00 && rawFrame.Length >= 3)
            {
                int dataLen = rawFrame[1];
                int available = rawFrame.Length - 2;
                
                if (dataLen <= available)
                {
                    var result = new byte[dataLen];
                    Array.Copy(rawFrame, 2, result, 0, dataLen);
                    return result;
                }
            }

            // 经典 SF: PCI = 0x0L (低 4 位 = 数据长度)
            if (pci >= 0x01 && pci <= 0x07)
            {
                int dataLen = pci & 0x0F;
                int available = rawFrame.Length - 1;
                int take = Math.Min(dataLen, available);
                var result = new byte[take];
                Array.Copy(rawFrame, 1, result, 0, take);
                return result;
            }

            // FF (First Frame): PCI = [0x1X, 0xXX] — 日志可能只含首帧
            if ((pci & 0xF0) == 0x10 && rawFrame.Length >= 2)
            {
                int totalLen = ((pci & 0x0F) << 8) | rawFrame[1];
                int available = rawFrame.Length - 2;
                int take = Math.Min(totalLen, available);
                var result = new byte[take];
                Array.Copy(rawFrame, 2, result, 0, take);
                return result;
            }

            // CF / FC — 不应作为独立响应出现在日志中

            // Fallback: 当无法匹配任何标准格式时，尝试提取有效的 UDS 数据
            // 异常帧示例: 00 12 67 01 CC CC CC CC CC
            // - PCI=0x00，但声明长度远大于实际数据，跳过 CAN FD SF escape
            // - 从第3字节开始提取有效数据（只去除尾部 0xCC 填充）
            if (rawFrame.Length >= 3 && IsValidUdsSid(rawFrame[2]))
            {
                int startIndex = 2;
                int endIndex = rawFrame.Length;
                
                // 只去除尾部的0xCC填充（从末尾向前扫描）
                while (endIndex > startIndex && rawFrame[endIndex - 1] == 0xCC)
                {
                    endIndex--;
                }
                
                if (endIndex > startIndex)
                {
                    int length = endIndex - startIndex;
                    var result = new byte[length];
                    Array.Copy(rawFrame, startIndex, result, 0, length);
                    return result;
                }
            }
            
            return Array.Empty<byte>();
        }

        /// <summary>
        /// 根据请求 SID 返回正响应中 SID 之后的回显字节数（DID 或子功能）。
        /// 响应格式: [ResponseSID] [echo...] [payload...]
        /// </summary>
        private static int GetResponseEchoLength(byte requestSid)
        {
            return requestSid switch
            {
                0x22 or 0x2E => 2,    // DID (2 字节)
                0x2F => 3,             // DID (2B) + controlOption (1B)
                0x31 => 3,             // subFunction (1B) + routineId (2B)
                0x27 or 0x10 or 0x11 or 0x19 or 0x28 or 0x85 => 1, // subFunction
                0x14 or 0x3E => 0,     // 无回显
                0x23 => 1,             // addressAndLengthFormatIdentifier
                _ => 1                 // 默认: subFunction
            };
        }

        /// <summary>
        /// 将字节数组转换为 ASCII 显示。
        /// 可打印字符 (0x20-0x7E) 原样显示，不可打印字符用 '.' 替代。
        /// </summary>
        private static string BytesToAscii(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return string.Empty;
            var sb = new StringBuilder(bytes.Length);
            foreach (var b in bytes)
                sb.Append(b >= 0x20 && b <= 0x7E ? (char)b : '.');
            return sb.ToString();
        }

        private static string BytesToHex(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return string.Empty;
            return string.Join(" ", bytes.Select(b => $"{b:X2}"));
        }

        private UdsSessionInfo? _sessionInfo;
        public UdsSessionInfo? SessionInfo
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
        public ICommand SaveConfigCommand { get; private set; } = default!;
        public ICommand ClearLogCommand { get; private set; } = default!;
        public ICommand CommitCustomDidCommand { get; private set; } = default!;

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

        #endregion

        #region 服务切换逻辑

        private void OnServiceChanged()
        {
            if (_selectedService == null) return;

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
        ///   - 2 个无前缀服务(0x14/0x23，由用户在 payload 输入完整数据)
        /// </summary>
        private string BuildUdsRequestPrefix()
        {
            if (_selectedService == null) { return string.Empty; }

            var parts = new List<string> { _selectedService.Sid.ToString("X2") };

            // 0x14 / 0x23: 只有 SID，其余数据由用户在 payload 输入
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

        /// <summary>拼接 DataIdentifier 标识符（2 字节，高位在前）</summary>
        private void AppendDidPart(List<string> parts)
        {
            ushort didValue = ResolveDidValue();
            parts.Add(((byte)(didValue >> 8)).ToString("X2"));
            parts.Add(((byte)(didValue & 0xFF)).ToString("X2"));
        }

        /// <summary>
        /// 统一的 DID 解析逻辑：
        ///   1. 有自定义输入且能解析 → 用自定义值
        ///   2. 有预设选中 → 用预设值
        ///   3. 都没有 → 返回 0
        /// </summary>
        private ushort ResolveDidValue()
        {
            if (!string.IsNullOrWhiteSpace(CustomDid))
            {
                var hex = CustomDid.Replace("0x", "").Replace("0X", "");
                if (ushort.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var customVal))
                    return customVal;
            }
            return SelectedDidPreset?.DataIdentifier ?? 0;
        }

        /// <summary>
        /// 更新 UdsRequestPreview：前缀 + 用户数据负载
        /// </summary>
        private void UpdateRequestPreview()
        {
            var prefix = BuildUdsRequestPrefix();
            if (string.IsNullOrEmpty(prefix))
            {
                _udsRequestPreview = string.Empty;
            }
            else
            {
                _udsRequestPreview = string.IsNullOrWhiteSpace(DataPayload)
                    ? prefix
                    : prefix + " " + DataPayload;
            }
            RaisePropertyChanged(nameof(UdsRequestPreview));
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

                DidPresetOptions.Add(did);
            }

            SelectedDidPreset = DidPresetOptions.FirstOrDefault(p => p.IsDefault)
                                ?? DidPresetOptions.FirstOrDefault();
        }

        #region UDS 发送

        /// <summary>
        /// 修复 P0：完整传递诊断请求参数（DID、数据负载、功能寻址）。
        /// </summary>
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        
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
            catch (Exception ex)
            {
                LogError(ex, "[UDS] 发送诊断请求异常");
                DiagnosticLog.Add(new UdsLogEntry
                {
                    Timestamp = DateTime.Now.ToString("HH:mm:ss.fff"),
                    Direction = "ERR",
                    Service = $"0x{_selectedService.Sid:X2}",
                    RequestData = ex.Message,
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
        /// 发送诊断请求核心逻辑（由 SendUdsRequestAsync 包装防重入后调用）
        /// </summary>
        private async Task SendUdsRequestCoreAsync()
        {
            if (_udsStack == null) { return; }
            var svc = _selectedService;
            if (svc == null) { return; }

            // 协议栈未打开 → 说明 CAN 未连接或自动打开失败
            if (!_udsStack.IsOpen)
            {
                LogWarn("[UDS] 协议栈未打开，请先连接 CAN 总线");
                DiagnosticLog.Add(new UdsLogEntry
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
                ushort didValue = ResolveDidValue();
                didBytes = new[] { (byte)(didValue >> 8), (byte)(didValue & 0xFF) };
            }

            // 构建数据负载
            byte[]? payload = null;
            if (!string.IsNullOrWhiteSpace(DataPayload))
            {
                var hexParts = DataPayload.Split(new[] { ' ', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                payload = new byte[hexParts.Length];
                for (int i = 0; i < hexParts.Length; i++)
                {
                    if (byte.TryParse(hexParts[i], System.Globalization.NumberStyles.HexNumber, null, out var b))
                        payload[i] = b;
                    else
                        payload[i] = 0;
                }
            }

            // 安全访问 (0x27) 特殊处理：自动完成 请求种子 → 计算密钥 → 发送密钥 全流程
            if (svc != null && svc.Sid == 0x27 && subFunction.HasValue)
            {
                // 安全访问不需要 DataPayload，确保清空
                DataPayload = string.Empty;
                payload = null;
                
                var level = (SecurityAccessLevelType)subFunction.Value;
                var oem = SelectedSecurityAlgorithm;
                var result = await _udsStack.RequestSecurityAccessAsync(level, oem);
                // 通过事件订阅已自动添加到日志，此处无需手动添加
                return;
            }

            var execResult = await _udsStack.ExecuteAsync(
                svc!.Sid,
                subFunction,
                dataIdentifier: didBytes,
                dataPayload: payload);

            // 如果启用了诊断回读且当前服务是0x2E写DID且执行成功，则自动执行0x22读DID
            if (IsAutoReadbackEnabled && svc.Sid == 0x2E && execResult != null && execResult.Success && didBytes != null)
            {
                await Task.Delay(100);
                await _udsStack.ExecuteAsync(0x22, null, dataIdentifier: didBytes, dataPayload: null);
            }

            // 通过事件订阅已自动添加到日志，此处无需手动添加
        }

        /// <summary>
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

        #region JSON 配置

        /// <summary>
        /// 弹出文件选择对话框，从用户指定的 JSON 配置文件加载完整配置并恢复 UI 状态：
        ///   ① CAN ID（批量更新，协议栈打开时仅热更新一次）
        ///   ② SelectedService（从配置 Services 列表恢复，跳过 SyncCurrentServiceToConfig）
        ///   ③ SelectedSubFunction / CustomDid / DataPayload
        /// 用户取消选择则不做任何操作。
        /// </summary>
        private void LoadConfiguration()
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

            // 先尝试加载 JSON 文件，成功后再设置批量更新标志并恢复 UI
            // （避免加载失败后 finally 执行无意义的 UpdateStackAddressesIfOpen）
            if (!_configService.LoadConfig(filePath))
            {
                LogWarn($"[UDS] 配置文件加载失败（JSON 格式错误或文件不存在）— 文件={filePath}");
                return;
            }

            _isLoadingConfiguration = true;
            _isBatchUpdatingCanIds = true;
            try
            {
                // ① 恢复 CAN ID（批量：setter 更新 UI 但跳过 UpdateStackAddressesIfOpen）
                var conn = _configService.CurrentConfig.Connection;
                RequestCanId = conn.RequestCanId;
                ResponseCanId = conn.ResponseCanId;
                FunctionCanId = conn.FunctionCanId;

                // 同步 SelectedCanIdSet：在预设列表中查找匹配项，未匹配则动态添加
                SyncSelectedCanIdSet(conn.RequestCanId, conn.ResponseCanId, conn.FunctionCanId);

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

                // ④ 日志输出（文件日志）
                LogInfo($"[UDS] 配置文件加载成功 — 文件={filePath} TX={RequestCanId} RX={ResponseCanId} FN={FunctionCanId} 算法={SelectedSecurityAlgorithm} 服务=0x{_selectedService?.Sid:X2}");
            }
            finally
            {
                _isBatchUpdatingCanIds = false;
                _isLoadingConfiguration = false;
                // 批量结束后一次性热更新协议栈 CAN ID
                UpdateStackAddressesIfOpen();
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

            // ② 恢复当前选中服务（取配置中第一个服务）
            var svcConfig = _configService.CurrentConfig.Services.FirstOrDefault();
            if (svcConfig == null || string.IsNullOrWhiteSpace(svcConfig.Sid))
            {
                if (_selectedService?.NeedsDataIdentifier == true)
                    PopulateDidPresets(_selectedService.Sid);
                return;
            }

            var targetSidHex = svcConfig.Sid.Replace("0x", "").Replace("0X", "");
            if (!byte.TryParse(targetSidHex, System.Globalization.NumberStyles.HexNumber, null, out var targetSid))
            {
                if (_selectedService?.NeedsDataIdentifier == true)
                    PopulateDidPresets(_selectedService.Sid);
                return;
            }

            var descriptor = ServiceDescriptors.FirstOrDefault(s => s.Sid == targetSid);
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

            // C2 修复：超过预设上限时不再添加新项，仅记录 Warn，避免列表无限增长
            if (CanIdSets.Count >= MaxCanIdSetPresets)
            {
                LogWarn($"[UDS] CanIdSets 预设已达上限({MaxCanIdSetPresets})，未添加新项 — TX={txId} RX={rxId} FN={funcId}");
                SelectedCanIdSet = null;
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
        private void SaveConfiguration()
        {
            // 弹出保存对话框
            var defaultFileName = $"Uds_Config_Template.json";

            var dlg = new SaveFileDialog
            {
                Filter = "JSON 配置文件 (*.json)|*.json|所有文件 (*.*)|*.*",
                Title = "保存 UDS 配置文件",
                FileName = defaultFileName,
                InitialDirectory = System.IO.Path.GetDirectoryName(_configService.ConfigFilePath) ?? string.Empty
            };

            if (dlg.ShowDialog() != true)
                return;  // 用户取消

            // 无条件应用默认模板（导出标准模板）
            _configService.ApplyDefaultTemplate();

            var filePath = dlg.FileName;
            var success = _configService.SaveConfig(filePath);
            if (success)
                LogInfo($"[UDS] 配置保存成功 — 文件={filePath} 算法={SelectedSecurityAlgorithm}");
            else
                LogWarn($"[UDS] 配置保存失败 — 文件={filePath}");
        }

        /// <summary>将当前选中服务的 UI 状态同步到配置对象（不写入文件）。</summary>
        private void SyncCurrentServiceToConfig()
        {
            // 配置加载期间跳过：避免 SelectedService setter 在加载时触发同步，
            // 把尚未恢复的旧 UI 状态覆盖刚从文件读入的配置
            if (_isLoadingConfiguration) return;
            if (_selectedService == null) return;

            // 同步 CAN ID 到配置
            _configService.CurrentConfig.Connection.RequestCanId = RequestCanId;
            _configService.CurrentConfig.Connection.ResponseCanId = ResponseCanId;
            _configService.CurrentConfig.Connection.FunctionCanId = FunctionCanId;

            // 同步安全算法到配置
            _configService.CurrentConfig.Connection.SecurityAlgorithm = SelectedSecurityAlgorithm.ToString();

            var svc = _configService.CurrentConfig.Services
                .FirstOrDefault(s => s.Sid == $"0x{_selectedService.Sid:X2}");
            if (svc == null)
            {
                svc = new UdsServiceConfig { Sid = $"0x{_selectedService.Sid:X2}" };
                _configService.CurrentConfig.Services.Add(svc);
            }

            // 保存到配置时不带 SID 前缀（前缀仅用于 UI 显示，配置文件保持纯名称）
            var displayName = _selectedService.DisplayName ?? "";
            var dashIdx = displayName.IndexOf(" - ");
            svc.DisplayName = dashIdx > 0 ? displayName.Substring(dashIdx + 3).Trim() : displayName;
            svc.SubFunctionId = SelectedSubFunction != null
                ? $"0x{SelectedSubFunction.Value:X2}" : null;
            svc.Did = !string.IsNullOrWhiteSpace(CustomDid) ? CustomDid
                : SelectedDidPreset != null ? $"0x{SelectedDidPreset.DataIdentifier:X4}" : null;
            svc.DataPayload = DataPayload;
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
            LogInfo($"[{nameof(UdsToolViewModel)}] 页面失活");
        }

        #endregion

        #region IDestructible

        public void Destroy()
        {
            LogWarn($"[{nameof(UdsToolViewModel)}] Destroy — ViewModel 被销毁");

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

    /// <summary>通用枚举选项模型，用于 ComboBox 绑定</summary>
    public class EnumOption
    {
        public byte Value { get; set; }
        public string Name { get; set; } = string.Empty;
        public string DisplayName => $"0x{Value:X2} - {Name}";
    }
}
