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
            IUdsProtocolStack udsStack, IUdsConfigService configService)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _canManager = canManager ?? throw new ArgumentNullException(nameof(canManager));
            _udsStack = udsStack ?? throw new ArgumentNullException(nameof(udsStack));
            _configService = configService ?? throw new ArgumentNullException(nameof(configService));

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
            SubscribeToEvents();

            // 默认选中 0x10 诊断会话控制
            SelectedService = ServiceDescriptors.FirstOrDefault(s => s.Sid == 0x10);

            _log.Debug($"[{nameof(LinToolViewModel)}] 构造函数");
        }

        private void InitializeCommands()
        {
            SendUdsCommand = new DelegateCommand(async () => await SendUdsRequestAsync(), () => !IsSending && IsCanConnected)
                .ObservesProperty(() => IsSending)
                .ObservesProperty(() => IsCanConnected);
            LoadConfigCommand = new DelegateCommand(() => LoadConfiguration());
            SaveConfigCommand = new DelegateCommand(() => SaveConfiguration());
            ClearLogCommand = new DelegateCommand(() => DiagnosticLog.Clear());
            CycleTesterPresentCommand = new DelegateCommand(async () => await ToggleTesterPresentAsync());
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
            Application.Current?.Dispatcher.Invoke(() =>
                DiagnosticLog.Add(entry));
        }

        private void OnSessionChanged(object? sender, UdsSessionInfo info)
        {
            _log.Info($"[UDS] 会话变更: {info.CurrentSessionDisplay} 安全等级={info.SecurityLevelDisplay}");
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
            set
            {
                if (SetProperty(ref _isCanConnected, value))
                {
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

            if (connected)
            {
                if (_udsStack.IsOpen) return;
                if (!await TryOpenUdsStackAsync())
                {
                    _log.Warn("[UDS] CAN 已连接但协议栈自动打开失败");
                }
            }
            else
            {
                if (_udsStack.IsTesterPresentRunning)
                {
                    await _udsStack.StopTesterPresentAsync();
                    IsTesterPresentRunning = false;
                }
                if (_udsStack.IsOpen)
                {
                    await _udsStack.CloseAsync();
                    _log.Info("[UDS] CAN 断开，协议栈已自动关闭");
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
                _log.Warn("[UDS] 无法获取已连接的 CAN 通道");
                return false;
            }

            var opened = await _udsStack.OpenAsync(channel, txId, rxId,
                useCanFd: false, bitRateSwitch: false, functionCanId: funcId);
            if (opened)
            {
                _log.Info($"[UDS] 协议栈已自动打开 TX=0x{txId:X} RX=0x{rxId:X} Func=0x{funcId:X}");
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
            RaisePropertyChanged(nameof(CanStatusDisplay));
        }

        /// <summary>
        /// CAN 驱动状态显示文本：
        ///   未连接: —-—
        ///   已连接: CanDriverType-ConnectedChannelName (如 Kvaser-CH0)
        /// </summary>
        public string CanStatusDisplay => IsCanConnected
            ? $"{CanDriverType}-{ConnectedChannelName}"
            : "—-—";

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

        /// <summary>当前选中服务是否需要安全算法选择（0x27）</summary>
        public bool IsServiceNeedsSecurityAccess => _selectedService?.NeedsSecurityAccess == true;

        /// <summary>当前选中服务是否需要内存地址输入（0x23）</summary>
        public bool IsServiceNeedsMemoryAddress => _selectedService?.NeedsMemoryAddress == true;

        /// <summary>当前选中服务对应的 UDS 请求数据格式提示</summary>
        public string RequestFormatHint => _selectedService?.Sid switch
        {
            0x10 => " — 格式: 10 [SF]",
            0x11 => " — 格式: 11 [SF]",
            0x27 => " — 格式: 27 [SF]",
            0x22 => " — 格式: 22 [DID]",
            0x2E => " — 格式: 2E [DID] [Data]",
            0x2F => " — 格式: 2F [DID] [SF] [ControlState]",
            0x31 => " — 格式: 31 [SF] [DID] [RoutineControlOptionRecord]",
            0x14 => " — 格式: 14",
            0x19 => " — 格式: 19 [SF]",
            0x28 => " — 格式: 28 [SF]",
            0x85 => " — 格式: 85 [SF]",
            0x23 => " — 格式: 23 [AddressAndLengthFormatIdentifier] [Addr] [Size]",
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
        public UdsDidDefinition? SelectedDidPreset
        {
            get => _selectedDidPreset;
            set
            {
                if (SetProperty(ref _selectedDidPreset, value))
                {
                    // 仅在用户选中新预设时清空自定义输入，设为 null 时不清
                    if (value != null)
                    {
                        _isDidInternalUpdate = true;
                        CustomDid = string.Empty;
                        CustomDidInput = string.Empty;
                        _isDidInternalUpdate = false;
                    }
                    // 切换 DID 时清空负载，避免旧数据残留
                    DataPayload = string.Empty;
                    UpdateRequestPreview();
                }
            }
        }
        public ObservableCollection<UdsDidDefinition> DidPresetOptions { get; } = new();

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
                    // 切换 DID 时清空负载，避免旧数据残留
                    DataPayload = string.Empty;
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

        private string _memoryAddress = string.Empty;
        public string MemoryAddress
        {
            get => _memoryAddress;
            set
            {
                if (SetProperty(ref _memoryAddress, value))
                {
                    RaisePropertyChanged(nameof(AddressAndLengthFormatIdentifier));
                    UpdateDataPayload();
                }
            }
        }
        public ObservableCollection<string> MemoryAddressOptions { get; } = new()
        {
            "F190", "F1A0", "F1B0", "F1F0",
            "F00000", "800000", "000000"
        };

        private string _memorySize = string.Empty;
        public string MemorySize
        {
            get => _memorySize;
            set
            {
                if (SetProperty(ref _memorySize, value))
                {
                    RaisePropertyChanged(nameof(AddressAndLengthFormatIdentifier));
                    UpdateDataPayload();
                }
            }
        }
        public ObservableCollection<string> MemorySizeOptions { get; } = new()
        {
            "01", "02", "04", "08", "10", "20", "40", "80", "FF"
        };

        /// <summary>
        /// AddressAndLengthFormatIdentifier 字节：
        ///   Hi nibble (bit 7-4) = MemorySize 字节数，Lo nibble (bit 3-0) = MemoryAddress 字节数
        ///   例：0x22 表示地址和大小各占 2 字节
        /// </summary>
        public byte AddressAndLengthFormatIdentifier
        {
            get
            {
                int addrLen = GetHexByteCount(MemoryAddress);
                int sizeLen = GetHexByteCount(MemorySize);
                return (byte)((sizeLen << 4) | addrLen);
            }
        }

        private static int GetHexByteCount(string hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return 0;
            var clean = hex.Replace("0x", "").Replace("0X", "").Replace(" ", "");
            return (clean.Length + 1) / 2;
        }

        /// <summary>将十六进制字符串解析为 uint（用于 CAN ID 解析）</summary>
        private static uint ParseHexToUInt(string? hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return 0;
            var clean = hex.Replace("0x", "").Replace("0X", "").Replace(" ", "");
            return uint.TryParse(clean, System.Globalization.NumberStyles.HexNumber, null, out var val) ? val : 0;
        }

        /// <summary>将十六进制字符串解析为字节数组（用于内存地址/大小解析）</summary>
        private static byte[] ParseHexToBytes(string? hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return Array.Empty<byte>();
            var clean = hex.Replace("0x", "").Replace("0X", "").Replace(" ", "");
            if (clean.Length % 2 != 0) clean = "0" + clean;
            var bytes = new byte[clean.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = byte.TryParse(clean.Substring(i * 2, 2),
                    System.Globalization.NumberStyles.HexNumber, null, out var b) ? b : (byte)0;
            }
            return bytes;
        }

        private string _requestCanId = "0x7E4";//0x725, 0x7E4
        public string RequestCanId
        {
            get => _requestCanId;
            set
            {
                if (SetProperty(ref _requestCanId, value))
                    UpdateStackAddressesIfOpen();
            }
        }

        private string _responseCanId = "0x7EC";//0x7A5, 0x7EC
        public string ResponseCanId
        {
            get => _responseCanId;
            set
            {
                if (SetProperty(ref _responseCanId, value))
                    UpdateStackAddressesIfOpen();
            }
        }

        private string _functionCanId = "0x7DF";
        public string FunctionCanId
        {
            get => _functionCanId;
            set
            {
                if (SetProperty(ref _functionCanId, value))
                    UpdateStackAddressesIfOpen();
            }
        }

        /// <summary>
        /// 协议栈已打开时，CAN ID 修改后热更新协议栈内部地址，使新 ID 即时生效。
        /// 不重置会话、不中断 TesterPresent、不重注册 CAN 观察者。
        /// 协议栈未打开时不执行任何操作（等待 CAN 连接时通过 OpenAsync 使用新 ID）。
        /// </summary>
        private void UpdateStackAddressesIfOpen()
        {
            if (_udsStack?.IsOpen != true) return;
            try
            {
                var txId = ParseHexToUInt(RequestCanId);
                var rxId = ParseHexToUInt(ResponseCanId);
                var funcId = ParseHexToUInt(FunctionCanId);
                _udsStack.UpdateAddresses(txId, rxId, funcId);
            }
            catch (Exception ex)
            {
                _log?.Error($"[UDS] 热更新 CAN ID 失败: {ex.Message}");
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
                }
            }
        }

        private OemType _selectedSecurityAlgorithm = OemType.General;
        public OemType SelectedSecurityAlgorithm
        {
            get => _selectedSecurityAlgorithm;
            set => SetProperty(ref _selectedSecurityAlgorithm, value);
        }
        public ObservableCollection<OemType> SecurityAlgorithmOptions { get; } = new()
        {
            OemType.Avatr,
            OemType.Supplier,
            OemType.General
        };

        #endregion

        private bool _isTesterPresentRunning;
        public bool IsTesterPresentRunning
        {
            get => _isTesterPresentRunning;
            set => SetProperty(ref _isTesterPresentRunning, value);
        }

        public ObservableCollection<UdsLogEntry> DiagnosticLog { get; } = new();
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
        public ICommand CycleTesterPresentCommand { get; private set; } = default!;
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
                    ((DelegateCommand)SendUdsCommand).RaiseCanExecuteChanged();
                }
            }
        }

        #endregion

        #region 服务切换逻辑

        private void OnServiceChanged()
        {
            if (_selectedService == null) return;

            PopulateSubFunctionOptions(_selectedService.Sid);

            if (_selectedService.NeedsDataIdentifier)
                PopulateDidPresets(_selectedService.Sid);

            // 切换服务时清空自定义 DID 输入
            CustomDidInput = string.Empty;
            CustomDid = string.Empty;

            // 切换服务时清空内存地址/大小
            MemoryAddress = string.Empty;
            MemorySize = string.Empty;

            // 先清空 DataPayload，再刷新预览，避免旧负载数据残留
            DataPayload = string.Empty;
            UpdateRequestPreview();

            RaisePropertyChanged(nameof(IsServiceNeedsSecurityAccess));
            RaisePropertyChanged(nameof(IsServiceNeedsMemoryAddress));
            RaisePropertyChanged(nameof(RequestFormatHint));
        }

        private void OnSubFunctionChanged()
        {
            if (_selectedSubFunction == null) return;

            // 切换子功能时清空 payload (用户需重新输入)，再刷新预览避免旧数据残留
            DataPayload = string.Empty;
            UpdateRequestPreview();
        }

        /// <summary>
        /// 构建 UDS 请求前缀：SID [SubFunction] [DID_HIGH DID_LOW]
        ///   注：0x2F 格式为 SID [DID] [SF]
        ///   注：0x23 格式为 SID AddressAndLengthFormatIdentifier [MemoryAddress][MemorySize]
        ///   AddressAndLengthFormatIdentifier=1byte,(bit 7-4)：memorySize 的字节数,(bit 3-0)：memoryAddress 的字节数
        ///   - 6 个仅含子功能的服务 (0x10/0x11/0x27/0x19/0x28/0x85)
        ///   - 2 个仅含 DID 的服务(0x22 / 0x2E)
        ///   - 1 个 SubFunc+DID 顺序服务(0x31)
        ///   - 1 个 DID+SubFunc 逆序服务(0x2F 特殊分支)
        ///   - 1 个特殊地址格式服务(0x23)
        ///   - 1 个无前缀服务(0x14，groupOfDTC 由用户在 payload 输入)
        /// </summary>
        private string BuildUdsRequestPrefix()
        {
            if (_selectedService == null) { return string.Empty; }

            var parts = new List<string> { _selectedService.Sid.ToString("X2") };

            
            if (_selectedService.Sid == 0x2F)
            {
                AppendDidPart(parts);
                if (SelectedSubFunction != null)
                {
                    parts.Add(SelectedSubFunction.Value.ToString("X2"));
                }
            }            
            else if (_selectedService.Sid == 0x23)
            {
                parts.Add(AddressAndLengthFormatIdentifier.ToString("X2"));
                AppendHexPart(parts, MemoryAddress);
                AppendHexPart(parts, MemorySize);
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
            ushort didValue = 0;
            if (SelectedDidPreset != null)
            {
                didValue = SelectedDidPreset.DataIdentifier;
            }
            else if (!string.IsNullOrWhiteSpace(CustomDid))
            {
                var hex = CustomDid.Replace("0x", "").Replace("0X", "");
                ushort.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out didValue);
            }
            parts.Add(((byte)(didValue >> 8)).ToString("X2"));
            parts.Add(((byte)(didValue & 0xFF)).ToString("X2"));
        }

        /// <summary>拼接十六进制字符串（逐字节，高位在前），支持不定长地址</summary>
        private void AppendHexPart(List<string> parts, string hexString)
        {
            if (string.IsNullOrWhiteSpace(hexString)) return;
            var clean = hexString.Replace("0x", "").Replace("0X", "").Replace(" ", "");
            if (clean.Length % 2 != 0) clean = "0" + clean; // 奇数位补零
            for (int i = 0; i < clean.Length; i += 2)
                parts.Add(clean.Substring(i, 2).ToUpper());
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

        /// <summary>
        /// 服务/子功能/DID 变更时更新请求预览
        /// </summary>
        private void UpdateDataPayload()
        {
            UpdateRequestPreview();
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
                },
                _ => Array.Empty<EnumOption>()
            };

            foreach (var opt in options)
                SubFunctionOptions.Add(opt);

            // 默认子功能选择：0x10 → 扩展会话(0x03)，其他服务 → 首个选项
            if (sid == 0x10)
                SelectedSubFunction = SubFunctionOptions.FirstOrDefault(o => o.Value == (byte)SessionType.Extended);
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
                var hex = di.DataIdentifier.Replace("0x", "");
                var did = new UdsDidDefinition
                {
                    DidDescription = di.DidDescription,
                    IsDefault = p.IsDefault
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
        private async Task SendUdsRequestAsync()
        {
            if (IsSending) { return; } // 防重入
            if (_selectedService == null) { return; }
            if (_udsStack == null)
            {
                _log.Warn("[UDS] 协议栈未初始化，无法发送请求");
                return;
            }

            IsSending = true;
            try
            {
                await SendUdsRequestCoreAsync();
            }
            catch (Exception ex)
            {
                _log.Error(ex, "[UDS] 发送诊断请求异常");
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
            }
        }

        /// <summary>
        /// 发送诊断请求核心逻辑（由 SendUdsRequestAsync 包装防重入后调用）
        /// </summary>
        private async Task SendUdsRequestCoreAsync()
        {
            if (_udsStack == null) { return; }

            // 协议栈未打开 → 说明 CAN 未连接或自动打开失败
            if (!_udsStack.IsOpen)
            {
                _log.Warn("[UDS] 协议栈未打开，请先连接 CAN 总线");
                if (_selectedService == null) { return; }
                DiagnosticLog.Add(new UdsLogEntry
                {
                    Timestamp = DateTime.Now.ToString("HH:mm:ss.fff"),
                    Direction = "ERR",
                    Service = $"0x{_selectedService.Sid:X2}",
                    RequestData = "",
                    Status = UdsResponseStatus.CanNotConnected,
                    IsPositive = false
                });
                return;
            }

            // 获取诊断服务
            var svc = _selectedService;

            // 获取子功能值
            byte? subFunction = SelectedSubFunction != null
                ? (byte)SelectedSubFunction.Value : null;

            // 构建 DID 数据标识符
            byte[]? didBytes = null;
            if (svc !=null && svc.NeedsDataIdentifier)
            {
                ushort didValue;
                if (svc.Sid == 0x22)
                {
                    // 0x22: 可编辑 ComboBox，优先使用预设选择，否则使用自定义输入
                    if (SelectedDidPreset != null)
                    {
                        didValue = SelectedDidPreset.DataIdentifier;
                    }
                    else if (!string.IsNullOrWhiteSpace(CustomDid))
                    {
                        var hex = CustomDid.Replace("0x", "").Replace("0X", "");
                        if (!ushort.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out didValue))
                        {
                            didValue = 0;
                        }
                    }
                    else
                    {
                        didValue = 0;
                    }
                }
                else if (!string.IsNullOrWhiteSpace(CustomDid))
                {
                    var hex = CustomDid.Replace("0x", "").Replace("0X", "");
                    if (ushort.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var customDidVal))
                    {
                        didValue = customDidVal;
                    }
                    else
                    {
                        didValue = SelectedDidPreset?.DataIdentifier ?? 0;
                    }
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

            // 0x23 ReadMemoryByAddress: 将 MemoryAddress 作为 dataIdentifier，MemorySize 作为 dataPayload
            if (svc.Sid == 0x23)
            {
                didBytes = ParseHexToBytes(MemoryAddress);
                payload = ParseHexToBytes(MemorySize);
            }

            // 安全访问 (0x27) 特殊处理：自动完成 请求种子 → 计算密钥 → 发送密钥 全流程
            if (svc.Sid == 0x27 && subFunction.HasValue)
            {
                var level = (SecurityAccessLevelType)subFunction.Value;
                var oem = SelectedSecurityAlgorithm;
                var result = await _udsStack.RequestSecurityAccessAsync(level, oem);
                // 通过事件订阅已自动添加到日志，此处无需手动添加
                return;
            }

            var execResult = await _udsStack.ExecuteAsync(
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

            // 协议栈由 IsCanConnected 联动自动打开，未打开说明 CAN 未连接
            if (!_udsStack.IsOpen)
            {
                _log.Warn("[UDS] 协议栈未打开，请先连接 CAN 总线");
                return;
            }

            // 直接读取协议栈的真实运行状态，避免本地状态与协议栈不同步
            if (_udsStack.IsTesterPresentRunning)
            {
                await _udsStack.StopTesterPresentAsync();
                IsTesterPresentRunning = false;
                _log.Info("[UDS] Tester Present 已停止");
            }
            else
            {
                await _udsStack.StartTesterPresentAsync(UdsTiming.DefaultTesterPresentInterval);
                IsTesterPresentRunning = true;
                _log.Info("[UDS] Tester Present 已启动（周期 3s）");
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

            // 从配置加载 CAN ID（Request/Response/Function）
            var conn = _configService.CurrentConfig.Connection;
            _requestCanId = conn.RequestCanId;
            _responseCanId = conn.ResponseCanId;
            _functionCanId = conn.FunctionCanId;
            RaisePropertyChanged(nameof(RequestCanId));
            RaisePropertyChanged(nameof(ResponseCanId));
            RaisePropertyChanged(nameof(FunctionCanId));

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

            // 同步 CAN ID 到配置
            _configService.CurrentConfig.Connection.RequestCanId = RequestCanId;
            _configService.CurrentConfig.Connection.ResponseCanId = ResponseCanId;
            _configService.CurrentConfig.Connection.FunctionCanId = FunctionCanId;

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
            svc.Did = !string.IsNullOrWhiteSpace(CustomDid) ? CustomDid
                : SelectedDidPreset != null ? $"0x{SelectedDidPreset.DataIdentifier:X4}" : null;
            svc.DataPayload = DataPayload;
        }

        #endregion

        #region INavigationAware

        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            _log.Info($"[{nameof(LinToolViewModel)}] 页面激活");
            // 协议栈开启时保留当前 CAN ID 不加载配置（避免覆盖用户当次会话修改）；
            // 协议栈关闭时从配置重新加载 Request/Response/FunctionCanId
            if (_udsStack?.IsOpen != true)
            {
                LoadConfiguration();
            }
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
