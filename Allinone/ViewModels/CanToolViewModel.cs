using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows.Threading;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Navigation.Regions;
using Allinone.Models;
using Allinone.Services;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Manager;
using Allinone.Services.Can.Observer;


using Allinone.Globals;

namespace Allinone.ViewModels
{
    public class CanToolViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime
    {
        private readonly ILogService _log;
        private readonly ICanServiceManager _canManager;
        private readonly IHardwareDeviceMonitor? _deviceMonitor;

        [Conditional("ENABLE_LOG_CANTOOL")]
        private void LogDebug(string message) => _log.Debug(message);
        [Conditional("ENABLE_LOG_CANTOOL")]
        private void LogInfo(string message) => _log.Info(message);
        [Conditional("ENABLE_LOG_CANTOOL")]
        private void LogWarn(string message) => _log.Warn(message);
        private void LogError(string message) => _log.Error(message);
        private void LogError(Exception ex, string message) => _log.Error(ex, message);

        #region 字段

        // 默认选中 KVASER——与 CanServiceManager 构造期默认硬件（_currentType=KVASER）保持一致，
        // 否则下拉框显示"未选中"而底层已是 KVASER，首扫会加载 KVASER 通道造成 UI 状态不一致。
        private string _selectedDriverType = nameof(CanHardwareType.KVASER);
        private CanChannelInfo? _selectedCanChannel;
        private CanBaudrateInfo? _selectedCanBaudrate;
        private CanBaudrateInfo? _selectedCanfdBaudrate;
        private bool _canfdSupported;
        private bool _brsEnabled;
        private bool _isBusOn;
        private int _filterCount;
        private double _messageRate;
        private bool _isConnecting;
        private bool _isSendPanelExpanded = true;
        private bool _isFilterPanelExpanded;

        // 热插拔重扫描守卫：设备插拔事件可能在短时间内连发（ARRIVAL + 多次通知），
        // 0=空闲，1=重扫描在途；Interlocked 保证只跑一次，在途期间的后续事件跳过
        private int _channelsRescanning;

        // 报文发送属性
        private string _sendId = "0x400";
        private string _sendDlc = "8";
        private int? _sendChannel = 0;
        private string _sendPeriod = "100";
        private TriggerMode _sendTriggerMode = TriggerMode.Cycle;
        private CanFrameType _sendFrameType = CanFrameType.STD;
        private string _sendData = "00 00 00 00 00 00 00 00";

        // 报文筛选属性
        private string _filterIdStart = "0x0";
        private string _filterIdEnd = "0x1FFFFFFF";  // Fix: 覆盖 29 位扩展帧全范围
        private int? _filterChannel;
        private CanDirectionType _filterDirection = CanDirectionType.Both;

        // 服务运行时
        private ICanMessageObserver? _observer;
        private CancellationTokenSource? _receiveCts;
        // P0-2 修复：周期发送状态内聚到 PeriodicLoopRunner（timer/cts/task 生命周期由其封装），
        // 根除"Stop 置 null 后循环 NRE"与"任务未观察异常"两类缺陷。
        private PeriodicLoopRunner? _periodicRunner;
        // 硬件切换取消令牌：快速切换时取消上一次未完成的操作，避免竞态
        private CancellationTokenSource? _switchHardwareCts;
        private readonly ConcurrentQueue<CanMessageModel> _messageQueue = new();
        /// <summary>C-3 修复：消息队列软上限，防止高负载。超过时丢弃最旧消息。</summary>
        private const int MaxQueueSize = 10000;
        private long _droppedCount;
        private readonly ConcurrentDictionary<string, CanMessageModel> _mergeDict = new();
        // 时间戳统一基准：全进程共享 Stopwatch 纪元（static）——接收侧（Kvaser/TOSUN 首帧校准）
        // 与发送侧（CurrentTimestampUs）的 CanMessage.TimestampUs 均为"进程相对微秒"，同一基准。
        // s_epochWall 与 s_epochTicks 按声明顺序相邻取样（间隔 ns~μs 级），
        // 用于 MapToViewModel 把相对微秒还原为硬件级精度的墙钟时间。
        // Stopwatch.Frequency 是 1 秒内的 tick 数，转微秒公式 = (elapsedTicks * 1_000_000) / Frequency。
        private static readonly double s_ticksToUs = 1_000_000.0 / Stopwatch.Frequency;
        private static readonly long s_epochTicks = Stopwatch.GetTimestamp();
        private static readonly DateTime s_epochWall = DateTime.Now;
        private static long CurrentTimestampUs() =>
            (long)((Stopwatch.GetTimestamp() - s_epochTicks) * s_ticksToUs);
        private readonly object _mergeLock = new();
        private long _totalMessageCount;
        private Timer? _rateTimer;
        private long _lastTickCount;
        private long _lastMessageCount;  // Fix: 改为 long，避免高频场景 int 溢出
        private int _isFlushing;
        /// <summary>OpenTMaster 按钮消抖：上次点击时间戳（ms）</summary>
        private long _lastOpenGuiClickMs;
        private DispatcherTimer? _batchTimer;
        private System.ComponentModel.ICollectionView? _messageView;
        // 点击"应用筛选"时快照的筛选条件，PassFilter 使用这些值而非实时 UI 属性
        private int _filteredChannel = -1;
        private uint _filteredIdStart;
        private uint _filteredIdEnd = 0x1FFFFFFF;
        private CanDirectionType _filteredDirection = CanDirectionType.Both;
        private const int MaxMessages = 10000;
        private const int BatchIntervalMs = 50;
        private const int StaleTimeoutMs = 60000;
        private DispatcherTimer? _staleCleanupTimer;

        #endregion

        public CanToolViewModel(ILogService log, ICanServiceManager canManager,
            IHardwareDeviceMonitor? deviceMonitor = null)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _canManager = canManager ?? throw new ArgumentNullException(nameof(canManager));
            _deviceMonitor = deviceMonitor;

            LogDebug($"[{nameof(CanToolViewModel)}] 构造函数");

            // 热插拔订阅：设备插入/拔出时强制重扫描通道（监视器为单例，VM 存活期间订阅，Destroy 退订）
            if (_deviceMonitor != null)
                _deviceMonitor.DeviceChanged += OnHardwareDeviceChanged;

            // 初始化命令
            ToggleBusCommand = new DelegateCommand(async () => await ToggleBusAsync(),
                () => !string.IsNullOrWhiteSpace(SelectedDriverType)
                    && SelectedCanChannel != null
                    && SelectedCanBaudrate != null
                    && (!CanfdSupported || SelectedCanfdBaudrate != null)
                    && !IsConnecting);
            ToggleSendCommand = new DelegateCommand(async () => await ToggleSendAsync(), CanSend);
            ApplyFilterCommand = new DelegateCommand(ApplyFilter, CanApplyFilter)
                .ObservesProperty(() => FilterChannel)
                .ObservesProperty(() => IsBusOn);
            ToggleSendPanelCommand = new DelegateCommand(() => IsSendPanelExpanded = !IsSendPanelExpanded);
            OpenTMasterCommand = new DelegateCommand(async () => await OpenTMasterAsync());
            // 修复：Command 的 CanExecute 依赖 IsTosunSelected，但 Prism DelegateCommand 不会自动监听属性变化。
            // 必须显式订阅 PropertyChanged，在 IsTosunSelected 变化时 RaiseCanExecuteChanged。
            RefreshTosunMappingsCommand = new DelegateCommand(
                async () => await RefreshTosunMappingsAsync(), // P1-15：硬件 IO 后台化，不冻结 UI
                () => IsTosunSelected)
                .ObservesProperty(() => IsTosunSelected);
            ToggleFilterPanelCommand = new DelegateCommand(() => IsFilterPanelExpanded = !IsFilterPanelExpanded);
            // 初始化 DataGrid 筛选视图（仅获取引用，不设 Filter——点击"应用筛选"后才生效）
            _messageView = System.Windows.Data.CollectionViewSource.GetDefaultView(Messages);
        }

        #region 工具栏属性

        /// <summary>驱动类型选项列表</summary>
        public ObservableCollection<string> DriverTypes { get; } = new(Enum.GetNames<CanHardwareType>());

        /// <summary>当前选中的驱动类型</summary>
        public string SelectedDriverType
        {
            get => _selectedDriverType;
            set
            {
                if (SetProperty(ref _selectedDriverType, value))
                {
                    var hwType = ParseHardwareType(value);
                    if (hwType != null)
                        _ = SafeSwitchHardwareAsync(hwType.Value);
                    NotifyCommandState();
                    // 驱动类型变化时同步刷新 TSMaster 按钮可见性
                    RaisePropertyChanged(nameof(IsTosunSelected));
                }
            }
        }
        /// <summary>CAN 通道选项列表（Bus 连接用）</summary>
        public ObservableCollection<CanChannelInfo> CanChannels { get; } = new();

        /// <summary>发送通道选项列表，从驱动通道映射填充（与 CanChannels 的 ChannelValue 同步）</summary>
        public ObservableCollection<int> SendChannelOptions { get; } = new();

        /// <summary>发送周期预设选项（ms）</summary>
        public ObservableCollection<string> PeriodOptions { get; } = new() { "1", "10", "20", "100", "1000" };

        /// <summary>当前选中的 CAN 通道</summary>
        public CanChannelInfo? SelectedCanChannel
        {
            get => _selectedCanChannel;
            set
            {
                if (SetProperty(ref _selectedCanChannel, value))
                {
                    NotifyCommandState();
                    TrySelectDefaultBaudrates();
                }
            }
        }

        /// <summary>CAN 波特率选项列表</summary>
        public ObservableCollection<CanBaudrateInfo> CanBaudrates { get; } = new();

        /// <summary>当前选中的 CAN 波特率</summary>
        public CanBaudrateInfo? SelectedCanBaudrate
        {
            get => _selectedCanBaudrate;
            set { if (SetProperty(ref _selectedCanBaudrate, value)) NotifyCommandState(); }
        }

        /// <summary>CAN FD 波特率选项列表</summary>
        public ObservableCollection<CanBaudrateInfo> CanfdBaudrates { get; } = new();

        /// <summary>当前选中的 CAN FD 波特率</summary>
        public CanBaudrateInfo? SelectedCanfdBaudrate
        {
            get => _selectedCanfdBaudrate;
            set
            {
                if (SetProperty(ref _selectedCanfdBaudrate, value))
                {
                    // 联动: 选中 FD 波特率后自动开启 CAN FD 支持；清空时自动关闭
                    if (value != null && !CanfdSupported)
                        CanfdSupported = true;
                    else if (value == null && CanfdSupported)
                        CanfdSupported = false;
                    NotifyCommandState();
                }
            }
        }

        /// <summary>
        /// CAN FD 支持开关，控制三向联动：
        /// <list type="bullet">
        /// <item><description>ON  → 自动选中默认 FD 波特率(2M) + 自动开启 BRS</description></item>
        /// <item><description>OFF → 清空 FD 波特率 + 强制关闭 BRS（BRS 是 FD 子特性，FD 关闭后无意义）</description></item>
        /// <item><description>从 FD Baudrate ComboBox 选中/清空也会反向联动此属性（见 SelectedCanfdBaudrate setter）</description></item>
        /// </list>
        /// 注意：手动选中的波特率在 OFF→ON 循环后会丢失，回退到默认 2M，这是预期行为（开关切换 = 重置）。
        /// </summary>
        public bool IsTosunSelected => SelectedDriverType?.ToUpperInvariant() == "TOSUN";

        public bool CanfdSupported
        {
            get => _canfdSupported;
            set
            {
                if (SetProperty(ref _canfdSupported, value))
                {
                    if (value)
                    {
                        // 联动：开启 CAN FD 时自动选中默认 FD 波特率（2M）并开启 BRS
                        if (_selectedCanfdBaudrate == null)
                        {
                            var defaultFdBaud = CanfdBaudrates.FirstOrDefault(r => r.DisplayName == "2M");
                            if (defaultFdBaud != null)
                                SelectedCanfdBaudrate = defaultFdBaud;
                        }
                        if (!_brsEnabled)
                            BrsEnabled = true;
                    }
                    else
                    {
                        // 联动：关闭 CAN FD 时同步清空 FD 波特率并关闭 BRS
                        if (_selectedCanfdBaudrate != null)
                            SelectedCanfdBaudrate = null;
                        if (_brsEnabled)
                            BrsEnabled = false;
                    }

                    NotifyCommandState();
                    RaisePropertyChanged(nameof(IsBrsEnabled));
                }
            }
        }

        /// <summary>是否启用 BRS（Bit Rate Switch）</summary>
        public bool BrsEnabled
        {
            get => _brsEnabled;
            set => SetProperty(ref _brsEnabled, value);
        }

        /// <summary>BRS 可用条件：CAN FD 已开启 且 总线未运行</summary>
        public bool IsBrsEnabled => CanfdSupported && !IsBusOn;

        /// <summary>总线是否已开启</summary>
        public bool IsBusOn
        {
            get => _isBusOn;
            set
            {
                if (SetProperty(ref _isBusOn, value))
                {
                    // 切换图标
                    CanBusRunStopIcon = value
                        ? new Uri("pack://application:,,,/Assets/pause.png", UriKind.Absolute)
                        : new Uri("pack://application:,,,/Assets/play.png", UriKind.Absolute);

                    // 关闭总线时停止周期发送（仅在正在运行时才执行）
                    if (!value && IsPeriodicRunning)
                        StopPeriodic();

                    // Fix: Bus 状态变化时同步刷新发送按钮的可用状态
                    ((DelegateCommand)ToggleSendCommand).RaiseCanExecuteChanged();
                    RaisePropertyChanged(nameof(IsNotBusOn));
                    RaisePropertyChanged(nameof(IsBrsEnabled));
                }
            }
        }

        /// <summary>总线未运行时工具栏配置控件可用（驱动/通道/波特率/Canfd/BRS）</summary>
        public bool IsNotBusOn => !IsBusOn;

        /// <summary>总线运行/停止图标（play.png / pause.png）</summary>
        private Uri _canBusRunStopIcon = new("pack://application:,,,/Assets/play.png", UriKind.Absolute);
        public Uri CanBusRunStopIcon
        {
            get => _canBusRunStopIcon;
            set => SetProperty(ref _canBusRunStopIcon, value);
        }

        #endregion

        #region 报文监控

        /// <summary>CAN 报文列表（数据源），使用批量通知集合减少 UI 刷新频率</summary>
        public BatchObservableCollection<CanMessageModel> Messages { get; } = new();

        /// <summary>筛选数量</summary>
        public int FilterCount
        {
            get => _filterCount;
            set => SetProperty(ref _filterCount, value);
        }

        /// <summary>消息速率（条/秒）</summary>
        public double MessageRate
        {
            get => _messageRate;
            set => SetProperty(ref _messageRate, value);
        }

        #endregion

        #region 右侧面板

        /// <summary>正在连接中（防止重复点击）</summary>
        public bool IsConnecting
        {
            get => _isConnecting;
            set => SetProperty(ref _isConnecting, value);
        }

        /// <summary>报文发送面板是否展开</summary>
        public bool IsSendPanelExpanded
        {
            get => _isSendPanelExpanded;
            set => SetProperty(ref _isSendPanelExpanded, value);
        }

        /// <summary>报文筛选面板是否展开</summary>
        public bool IsFilterPanelExpanded
        {
            get => _isFilterPanelExpanded;
            set => SetProperty(ref _isFilterPanelExpanded, value);
        }

        #endregion

        #region 报文发送属性

        /// <summary>发送报文 ID</summary>
        public string SendId
        {
            get => _sendId;
            set => SetProperty(ref _sendId, value);
        }

        /// <summary>发送报文 DLC</summary>
        public string SendDlc
        {
            get => _sendDlc;
            set
            {
                if (SetProperty(ref _sendDlc, value))
                {
                    RaisePropertyChanged(nameof(SendDataMaxBytes));
                    RefreshDefaultData();
                    ((DelegateCommand)ToggleSendCommand).RaiseCanExecuteChanged();
                }
            }
        }

        /// <summary>
        /// SendData 允许的最大字节数，根据 DLC 和帧类型动态计算。
        /// 用于 HexByteInputBehavior.MaxBytes 绑定，实现 DLC 感知的输入限制。
        /// <para>STD: DLC 0-8 → 0-8 字节；FD: DLC 0-8 → 0-8 字节，DLC 9-15 → DlcToByteLength 映射值。</para>
        /// </summary>
        public int SendDataMaxBytes
        {
            get
            {
                if (int.TryParse(_sendDlc, out int dlc) && dlc >= 0)
                    return DlcToByteLength(dlc);
                return 8;
            }
        }

        /// <summary>发送通道（null 表示无可用通道）</summary>
        public int? SendChannel
        {
            get => _sendChannel;
            set => SetProperty(ref _sendChannel, value);
        }

        /// <summary>发送周期(ms)</summary>
        public string SendPeriod
        {
            get => _sendPeriod;
            set => SetProperty(ref _sendPeriod, value);
        }

        /// <summary>触发方式</summary>
        public TriggerMode SendTriggerMode
        {
            get => _sendTriggerMode;
            set
            {
                if (SetProperty(ref _sendTriggerMode, value))
                {
                    // 切换到 Manual 模式时，停止正在运行的周期发送
                    if (value == TriggerMode.Manual && IsPeriodicRunning)
                        StopPeriodic();
                }
            }
        }

        /// <summary>帧类型</summary>
        public CanFrameType SendFrameType
        {
            get => _sendFrameType;
            set
            {
                if (SetProperty(ref _sendFrameType, value))
                {
                    // 先修正越界的 DLC 值，再替换选项集合，避免 ComboBox 选中项丢失
                    // 切换到 STD 时，若当前 DLC > 8 则重置为 8
                    if (value == CanFrameType.STD && int.TryParse(_sendDlc, out int dlc) && dlc > 8)
                        SendDlc = "8";
                    RaisePropertyChanged(nameof(SendDataMaxBytes));
                    RegenerateDlcOptions();
                }
            }
        }

        /// <summary>发送数据</summary>
        public string SendData
        {
            get => _sendData;
            set => SetProperty(ref _sendData, value);
        }

        /// <summary>触发方式选项</summary>
        public ObservableCollection<TriggerMode> TriggerModes { get; } = new(Enum.GetValues<TriggerMode>());

        /// <summary>帧类型选项（来自 CanFrameType 枚举）</summary>
        public ObservableCollection<CanFrameType> FrameTypes { get; } = new(Enum.GetValues<CanFrameType>());

        /// <summary>DLC 选项（根据帧类型动态生成）</summary>
        public ObservableCollection<string> DlcOptions { get; private set; } = new() { "0", "1", "2", "3", "4", "5", "6", "7", "8" };

        #endregion

        #region 报文筛选属性

        /// <summary>筛选起始 ID</summary>
        public string FilterIdStart
        {
            get => _filterIdStart;
            set => SetProperty(ref _filterIdStart, value);
        }

        /// <summary>筛选结束 ID</summary>
        public string FilterIdEnd
        {
            get => _filterIdEnd;
            set => SetProperty(ref _filterIdEnd, value);
        }

        /// <summary>筛选通道</summary>
        public int? FilterChannel
        {
            get => _filterChannel;
            set => SetProperty(ref _filterChannel, value);
        }

        /// <summary>筛选方向</summary>
        public CanDirectionType FilterDirection
        {
            get => _filterDirection;
            set => SetProperty(ref _filterDirection, value);
        }

        /// <summary>方向选项</summary>
        public ObservableCollection<CanDirectionType> DirectionOptions { get; } = new(Enum.GetValues<CanDirectionType>());
        #endregion

        #region 命令

        /// <summary>切换总线状态（开启/关闭）</summary>
        public ICommand ToggleBusCommand { get; }

        /// <summary>应用筛选</summary>
        public ICommand ApplyFilterCommand { get; }

        /// <summary>统一发送/切换按钮（Manual=单次发送，Cycle=启停周期）</summary>
        public ICommand ToggleSendCommand { get; }

        /// <summary>是否正在周期发送（由 PeriodicLoopRunner 运行状态派生）</summary>
        public bool IsPeriodicRunning => _periodicRunner?.IsRunning ?? false;

        /// <summary>切换报文发送面板展开/折叠</summary>
        public ICommand ToggleSendPanelCommand { get; }

        /// <summary>打开 TSMaster GUI（仅 TOSUN 驱动下可用）</summary>
        public ICommand OpenTMasterCommand { get; }
        /// <summary>从 TSCAN server 重新读取真实通道映射，覆盖 CanChannels。仅 TOSUN 驱动下可用。</summary>
        public ICommand RefreshTosunMappingsCommand { get; }
        /// <summary>切换报文筛选面板展开/折叠</summary>
        public ICommand ToggleFilterPanelCommand { get; }

        #endregion

        #region 硬件切换

        private async Task SwitchHardwareAsync(CanHardwareType hardwareType, CancellationToken ct = default)
        {
            try
            {
                ct.ThrowIfCancellationRequested();

                if (IsBusOn)
                {
                    await DisconnectBusAsync();
                    ct.ThrowIfCancellationRequested();
                    IsBusOn = false;
                }

                await _canManager.SwitchHardwareAsync(hardwareType);
                ct.ThrowIfCancellationRequested();

                // P1-15：通道枚举与波特率查询（同步硬件 IO）统一后台化，不冻结 UI
                await RefreshChannelsAsync();
                var (stdBaudrates, fdBaudrates) = await Task.Run(() =>
                    (std: _canManager.GetBaudrates(false), fd: _canManager.GetBaudrates(true)));

                CanBaudrates.Clear();
                foreach (var rate in stdBaudrates)
                    CanBaudrates.Add(rate);

                CanfdBaudrates.Clear();
                foreach (var rate in fdBaudrates)
                    CanfdBaudrates.Add(rate);

                // RefreshChannels 先于波特率列表填充执行，SelectedCanChannel 的自动选中
                // 无法找到新硬件的默认波特率；此处显式补充默认选中逻辑。
                TrySelectDefaultBaudrates();

                LogInfo($"[CAN] 硬件切换成功: {hardwareType} | 通道数={CanChannels.Count}");
            }
            catch (OperationCanceledException) { throw; } // 取消异常向上传播，交由调用方处理
            catch (Exception ex)
            {
                LogError($"[CAN] 硬件切换失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 安全的硬件切换包装：快速切换时取消上一次未完成的操作，避免竞态；
        /// 异常被记录到日志，用户可通过日志查看详细信息。
        /// </summary>
        private async Task SafeSwitchHardwareAsync(CanHardwareType hardwareType)
        {
            // 取消上一次未完成的切换操作，避免快速切换产生竞态
            _switchHardwareCts?.Cancel();
            _switchHardwareCts?.Dispose();
            _switchHardwareCts = new CancellationTokenSource();
            var ct = _switchHardwareCts.Token;

            try
            {
                await SwitchHardwareAsync(hardwareType, ct);
            }
            catch (OperationCanceledException)
            {
                // 快速切换被新一次请求取消，正常忽略
                LogInfo($"[CAN] 硬件切换已取消（被新请求取代）: {hardwareType}");
            }
            catch (Exception ex)
            {
                LogError($"[CAN] 硬件切换失败: {ex.Message}");
            }
        }

        private static CanHardwareType? ParseHardwareType(string? typeName)
        {
            return typeName?.ToUpperInvariant() switch
            {
                "KVASER" => CanHardwareType.KVASER,
                "TOSUN" => CanHardwareType.TOSUN,
                _ => null
            };
        }

        /// <summary>当通道已选中时，自动将波特率设为默认值：500K / 2M，仅当列表中存在对应选项时生效。
        /// 通道被清空时，同步清空波特率选择。</summary>
        private void TrySelectDefaultBaudrates()
        {
            if (SelectedCanChannel == null)
            {
                SelectedCanBaudrate = null;
                SelectedCanfdBaudrate = null;
                return;
            }

            var defaultBaud = CanBaudrates.FirstOrDefault(r => r.DisplayName == "500K");
            if (defaultBaud != null)
                SelectedCanBaudrate = defaultBaud;

            var defaultFdBaud = CanfdBaudrates.FirstOrDefault(r => r.DisplayName == "2M");
            if (defaultFdBaud != null)
                SelectedCanfdBaudrate = defaultFdBaud;
        }

        #endregion

        #region 总线开关

        /// <summary>
        /// Bus 按钮开关，完整连接流程：
        /// <para>1. BuildChannelConfig() — 从 UI 控件收集标准 CAN / CAN FD 参数构建配置</para>
        /// <para>2. SwitchHardwareAsync() — 确保底层驱动已切换到选中类型（Kvaser/TOSUN）</para>
        /// <para>3. IsTosunMappingLoaded() — TOSUN 专用：检查通道映射是否已从 TSMaster 加载</para>
        /// <para>4. AttachMessageObserver() — 注册报文观察者 + 启动批量刷新/超时清除定时器</para>
        /// <para>5. ConnectChannelDetailedAsync() → 驱动 ConnectHardwareAsync() — 打开通道/设置波特率/启动总线</para>
        /// <para>6. StartRateCounter() — 启动 2 秒周期速率统计</para>
        /// <para>调用链验证（2026-08）：CanChannelConfig 全字段原样传递至 KvaserCanService / TosunCanService，无截断。</para>
        /// <para>按钮禁用：通过 DelegateCommand.CanExecute 中 !IsConnecting 控制，Bus 按钮在连接/断开过程中自动灰化。</para>
        /// </summary>
        private async Task ToggleBusAsync()
        {
            if (IsBusOn)
            {
                // 关闭总线
                IsConnecting = true;
                try
                {
                    await DisconnectBusAsync();
                    IsBusOn = false;
                    LogInfo("[CAN] 总线已关闭");
                }
                finally
                {
                    IsConnecting = false;
                    ((DelegateCommand)ToggleBusCommand).RaiseCanExecuteChanged();
                }
            }
            else
            {
                // 从 ComboBox 获取当前选中参数
                var driverType = ParseHardwareType(SelectedDriverType);
                if (driverType == null)
                {
                    LogWarn("[CAN] 请先选择有效驱动类型");
                    return;
                }

                IsConnecting = true;
                ((DelegateCommand)ToggleBusCommand).RaiseCanExecuteChanged();
                try
                {
                    var config = BuildChannelConfig();
                    LogInfo($"[CAN] 正在连接: {config} | 驱动={SelectedDriverType}");

                    // 确保硬件已切换（仅调用 Manager 层，不刷新页面 ComboBox）
                    await _canManager.SwitchHardwareAsync(driverType.Value);

                    // 【TOSUN驱动专用】连接前检查通道映射是否已加载
                    // 若未加载映射，提示用户先点击"刷新映射"按钮，避免使用错误的默认值导致连接失败
                    if (IsTosunSelected && !_canManager.IsTosunMappingLoaded())
                    {
                        LogWarn("[TOSUN] 通道映射未加载，请先点击\"刷新映射\"按钮获取真实通道配置");
                        DetachMessageObserver();
                        return;
                    }

                    // 注册报文观察者
                    AttachMessageObserver();

                    var connectResult = await _canManager.ConnectChannelDetailedAsync(config);
                    if (!connectResult.IsSuccess)
                    {
                        LogError($"[CAN] 连接失败: {connectResult.ErrorMessage} (Code={connectResult.ErrorCode})");
                        if (connectResult.Exception != null)
                        {
                            LogError($"[CAN] 连接异常堆栈: {connectResult.Exception}");
                        }
                        DetachMessageObserver();
                        return;
                    }

                    IsBusOn = true;
                    StartRateCounter();
                    LogInfo($"[CAN] 总线已开启 | {config}");
                }
                catch (CanServiceException ex)
                {
                    LogError($"[CAN] 开启总线失败 (错误码={ex.ErrorCode}): {ex.Message}");
                    DetachMessageObserver();
                }
                catch (Exception ex)
                {
                    LogError($"[CAN] 开启总线失败: {ex.Message}");
                    DetachMessageObserver();
                }
                finally
                {
                    IsConnecting = false;
                    ((DelegateCommand)ToggleBusCommand).RaiseCanExecuteChanged();
                }
            }
        }

        private async Task DisconnectBusAsync()
        {
            try
            {
                var ch = _canManager.GetConnectedChannel();
                if (ch >= 0)
                    await _canManager.DisconnectChannelAsync(ch);
            }
            catch (Exception ex)
            {
                LogWarn($"[CAN] 断开连接异常: {ex.Message}");
            }
            finally
            {
                DetachMessageObserver();
                StopRateCounter();
            }
        }

        /// <summary>
        /// 从 Manager 获取当前通道列表并刷新 CanChannels（ComboBox 数据源）。
        /// 对于 TOSUN 驱动：只有 OpenTosunGuiAsync / RefreshTosunMappings 成功读到 server 真实映射后才有数据；
        /// 未加载时 GetAvailableChannels 返回空列表，ComboBox 保持空白（不显示任何"理论值"或占位项）。
        /// 成功填充后自动选中第一条通道。
        /// P1-15：硬件枚举（GetAvailableChannels 为同步硬件 IO）移入后台线程——
        /// TSMaster server 无响应时不再冻结 UI；await 续体回 UI 线程更新集合。
        /// </summary>
        private async Task RefreshChannelsAsync()
        {
            try
            {
                var channels = await Task.Run(() => _canManager.GetAvailableChannels());

                // 通道即将被清空时，先重置发送通道为 null，
                // 避免 ComboBox 的 SelectedValue 不在 ItemsSource 中触发验证红色边框
                if (channels.Count == 0)
                    SendChannel = null;

                CanChannels.Clear();
                SendChannelOptions.Clear();
                if (channels.Count > 0)
                {
                    foreach (var ch in channels)
                    {
                        CanChannels.Add(ch);
                    }

                    // 同步填充发送通道下拉选项（去重）
                    foreach (var chVal in CanChannels.Select(c => c.ChannelValue).Distinct().OrderBy(v => v))
                        SendChannelOptions.Add(chVal);

                    // 自动选中第一条，方便用户直接点连接
                    if (SelectedCanChannel == null && CanChannels.Count > 0)
                    {
                        SelectedCanChannel = CanChannels[0];
                    }

                    // 发送通道若不在有效范围内，自动重置为第一条
                    if ((!SendChannel.HasValue || !SendChannelOptions.Contains(SendChannel.Value)) && SendChannelOptions.Count > 0)
                        SendChannel = SendChannelOptions[0];

                    // 筛选通道同理：若不在有效范围内，自动填充第一条
                    if ((!FilterChannel.HasValue || !SendChannelOptions.Contains(FilterChannel.Value)) && SendChannelOptions.Count > 0)
                        FilterChannel = SendChannelOptions[0];

                    LogDebug($"[CAN] 可用通道数: {channels.Count}，首条: {CanChannels[0].ChannelName}");
                }
                else
                {
                    LogDebug("[CAN] 当前无可用通道（TOSUN：尚未读取真实通道映射；其他驱动：硬件未枚举到）");
                }

                // 发送通道变化后刷新发送按钮可用状态
                ((DelegateCommand)ToggleSendCommand).RaiseCanExecuteChanged();
            }
            catch (Exception ex)
            {
                LogWarn($"[CAN] 通道探测失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 硬件热插拔事件回调（WM_DEVICECHANGE 到达/移除）。强制驱动重扫描通道。
        /// 事件来自窗口过程（UI 线程）；重扫描硬件 IO 放到后台线程，连发事件经
        /// <see cref="_channelsRescanning"/> 去重（在途期间跳过）。
        /// </summary>
        private void OnHardwareDeviceChanged(object? sender, DeviceChangeEventArgs e)
        {
            // 任意设备变更（插入/拔出/树变化）统一触发重扫描。
            // 物理在位裁剪由 TosunCanService.GetCurrentChannelMappings 基于 TSMaster 在线设备名校验完成；
            // 连接态的拔出断开由 TosunCanService 的 TSMaster 原生 USB 拔出事件（register_usb_removal_event，
            // 方案 C）精确驱动，不依赖 WM_DEVICECHANGE 的具体移除事件（WPF 上 DBT_DEVICEREMOVECOMPLETE 不可靠）。
            _ = RescanChannelsOnDeviceChangeAsync();
        }

        private async Task RescanChannelsOnDeviceChangeAsync(bool force = false)
        {
            // Interlocked 去重：一次重扫描在途时，后续插拔事件直接跳过。
            // force=true（Faulted 断开后的收尾重扫）跳过去重，且不操作去重标志——
            // 避免与在途的普通重扫竞争时提前清零标志。
            if (!force && Interlocked.Exchange(ref _channelsRescanning, 1) != 0)
                return;

            try
            {
                // 连接态（bus on）保护：已连接时收到 USB 变化<b>不重扫通道列表</b>。
                // 原因：连接态下 tsapp_enumerate_hw_devices / tsapp_get_mapping 视图滞后且抖动
                // （17:38 实测拔 USB 后三次重扫均"共 1 条"；拔<b>其它无关</b> USB 也会触发重扫
                // 覆盖 _cachedChannels + IsHardwareDeviceOnline 过滤，瞬态误判导致通道列表
                // 数量/内容/选中项异常变化）。重扫这条路径在连接态不可信，必须跳过。
                // 连接态热插拔改由<b>精确信号</b>驱动，二者各司其职：
                //   - 本设备拔出：TosunCanService 的 TSMaster 原生 USB 拔出事件（方案 C，
                //     register_usb_removal_event，Serial 精确比对）→ MarkChannelFaulted →
                //     OnChannelStatusChanged 的 Faulted 分支断开 + 此处 force 重扫刷新列表。
                //   - 无关 USB：连接与通道列表均应保持不变，不刷新。
                // 通道列表刷新推迟到断开后（force 重扫）或 bus off 态，此时 TSMaster 视图已稳定。
                int connectedBefore = _canManager.GetConnectedChannel();
                if (!force && connectedBefore >= 0)
                {
                    LogInfo($"[CAN] 已连接态（Ch{connectedBefore}）收到设备变更，跳过通道重扫描" +
                            "（本设备拔出由 TSMaster 原生 USB 事件处理，无关 USB 不影响连接与通道列表）");
                    return;
                }

                LogInfo("[CAN] 检测到硬件设备变更，重新扫描通道");
                // 延迟再重扫：TSMaster 在收到 WM_DEVICECHANGE 后会于自身消息循环内刷新硬件视图，
                // 立即重枚举往往拿到旧列表（"滞后"根因）。等待其处理完成，使 tsapp_enumerate_hw_devices
                // 返回当前真实在线设备，设备名驱动的在位校验才能准确剔除已移除通道。
                // 仅设备变更路径延迟；force 收尾重扫（断开后）TSMaster 视图已稳定，无需等待。
                if (!force)
                    await Task.Delay(500);

                // RefreshAvailableChannels 内部强制驱动重初始化/重枚举（Kvaser 重建 CANlib
                // 通道表、TOSUN 重读 server 映射），区别于 GetAvailableChannels 的缓存读取
                var channels = await Task.Run(() => _canManager.RefreshAvailableChannels());

                ApplyScannedChannels(channels);
            }
            catch (Exception ex)
            {
                LogWarn($"[CAN] 热插拔通道重扫描失败: {ex.Message}");
            }
            finally
            {
                if (!force)
                    Interlocked.Exchange(ref _channelsRescanning, 0);
            }
        }

        /// <summary>将重扫描得到的通道应用到 UI 集合（回 UI 线程执行），逻辑与 RefreshChannelsAsync 一致。</summary>
        private void ApplyScannedChannels(IReadOnlyList<CanChannelInfo> channels)
        {
            UiDispatcher.TryBeginInvoke(() =>
            {
                if (channels.Count == 0)
                    SendChannel = null;

                CanChannels.Clear();
                SendChannelOptions.Clear();
                foreach (var ch in channels)
                    CanChannels.Add(ch);

                foreach (var chVal in CanChannels.Select(c => c.ChannelValue).Distinct().OrderBy(v => v))
                    SendChannelOptions.Add(chVal);

                // 若当前选中通道已不在新列表（被拔出裁剪），复位选择，避免 UI 绑定陈旧数据
                if (SelectedCanChannel == null
                    || !CanChannels.Any(c => c.ChannelValue == SelectedCanChannel.ChannelValue
                        && string.Equals(c.HardwareDeviceName, SelectedCanChannel.HardwareDeviceName, StringComparison.OrdinalIgnoreCase)))
                {
                    SelectedCanChannel = CanChannels.Count > 0 ? CanChannels[0] : null;
                }

                if ((!SendChannel.HasValue || !SendChannelOptions.Contains(SendChannel.Value)) && SendChannelOptions.Count > 0)
                    SendChannel = SendChannelOptions[0];

                if ((!FilterChannel.HasValue || !SendChannelOptions.Contains(FilterChannel.Value)) && SendChannelOptions.Count > 0)
                    FilterChannel = SendChannelOptions[0];

                LogInfo($"[CAN] 热插拔重扫描完成，可用通道数: {channels.Count}");
                ((DelegateCommand)ToggleSendCommand).RaiseCanExecuteChanged();
            });
        }

        /// <summary>
        /// 根据当前 UI 选中值构建 <see cref="CanChannelConfig"/>，传递给驱动层。
        /// <para>调用链：ToggleBusAsync → BuildChannelConfig → CanServiceManager.ConnectChannelDetailedAsync → 驱动 ConnectAsync</para>
        /// <para>参数映射验证（2026-08 全链路审查通过）：</para>
        /// <list type="table">
        /// <listheader><term>Config 字段</term><description>来源 UI 绑定</description></listheader>
        /// <item><term>ChannelNumber</term><description> SelectedCanChannel.ChannelValue → Kvaser:canOpenChannel / TOSUN:tsapp_set_mapping</description></item>
        /// <item><term>Baudrate</term><description> SelectedCanBaudrate.RealValue →（bps，如 500000）→ Kvaser:canSetBusParams（直接 bps） / TOSUN:tsapp_configure_baudrate_can（调用点 Baudrate / 1000.0f 转 kbps）</description></item>
        /// <item><term>FdBaudrate</term><description> SelectedCanfdBaudrate.RealValue →（bps，如 2000000）→ Kvaser:canSetBusParamsFd（直接 bps） / TOSUN:tsapp_configure_baudrate_canfd（调用点 FdBaudrate / 1000.0f 转 kbps）</description></item>
        /// <item><term>IsCanFdEnabled</term><description> CanfdSupported ToggleButton → Kvaser:canOPEN_CAN_FD flag / TOSUN:FD 波特率条件调用</description></item>
        /// <item><term>EnableBitRateSwitch</term><description> CanfdSupported &amp;&amp; BrsEnabled → 不传给连接 API，BRS 是逐帧标志位（发送时 canFDMSG_BRS / FIsBRS）</description></item>
        /// <item><term>TosunHardwareIndex/Channel/DeviceSubType</term><description> SelectedCanChannel 对应字段 → TOSUN 映射 API 兜底值</description></item>
        /// </list>
        /// </summary>
        private CanChannelConfig BuildChannelConfig()
        {
            int channel = SelectedCanChannel?.ChannelValue ?? 0;
            int baud = SelectedCanBaudrate?.RealValue ?? 0;
            int fdbaud = SelectedCanfdBaudrate?.RealValue ?? 0;
            int hwIdx = SelectedCanChannel?.HardwareIndex ?? 0;
            int hwCh  = SelectedCanChannel?.HardwareChannel ?? 0;
            int devSubType = SelectedCanChannel?.TosunDeviceSubType ?? 0;

            return new CanChannelConfig(
                channelNumber: channel,
                baudrate: baud,
                fdBaudrate: fdbaud,
                isCanFdEnabled: CanfdSupported,
                enableBitRateSwitch: CanfdSupported && BrsEnabled,
                tosunDeviceSubType: (TosunDeviceSubType)devSubType,
                tosunHardwareIndex: hwIdx,
                tosunHardwareChannel: hwCh);
        }


        #endregion

        #region 报文观察者

        private void AttachMessageObserver()
        {
            if (_observer != null) return;

            _receiveCts = new CancellationTokenSource();

            _observer = ObserverExtensions.CreateMessageObserver(
                id: $"CanTool_{GetHashCode():X8}",
                onMessageReceived: OnMessageReceived,
                onChannelStatus: OnChannelStatusChanged);

            _canManager.AttachObserver(_observer);

            // 启动批量刷新定时器（参考 DebugCanViewModel 设计）
            _batchTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(BatchIntervalMs)
            };
            _batchTimer.Tick += (_, _) => FlushMessages();
            _batchTimer.Start();
        }

        private void DetachMessageObserver()
        {
            if (_observer == null) return;

            _batchTimer?.Stop();
            _batchTimer = null;

            // 注意：超时清理定时器（_staleCleanupTimer）不在此停止——它与页面生命周期绑定
            //（OnNavigatedTo 启动 / Destroy 停止），而非总线连接。总线断开或热插拔 Faulted
            // 后报文仍残留在列表中，必须继续超时清理，否则旧报文永不消失（清理失效）。

            _canManager.DetachObserver(_observer);
            _observer = null;

            _receiveCts?.Cancel();
            _receiveCts?.Dispose();
            _receiveCts = null;
        }

        private void OnMessageReceived(object sender, CanMessage message)
        {
            // 修复 P1：观察者回调加 try/catch 隔离。
            // P0 修复已将通知调度到 ThreadPool，单条消息处理失败不应导致观察者链中断。
            try
            {
                // 仅在用户点击过"应用筛选"后才执行接收时过滤，否则全部消息入队
                if (_messageView?.Filter != null && !PassFilter(message)) return;

                var model = MapToViewModel(message);
                model.MergeKey = $"{message.Channel}|{message.Id:X3}|{(int)message.Direction}";

                // TXACK echo 防御已在硬件层根治（KvaserCanService 连接时 canIOCTL_SET_TXACK 关闭回送 +
                // 接收循环对 TXACK 帧过滤，与 TOSUN 对齐），TX 方向帧只来自发送侧乐观插入，无需应用层标记

                EnqueueMessage(model);
            }
            catch (Exception ex)
            {
                // 单条消息处理失败不应中断整个观察者链
                LogError(new Exception("OnMessageReceived 处理失败"), $"[CAN] OnMessageReceived 处理失败: {ex.Message}");
            }
        }

        /// <summary>
        /// C-3 修复：入队前检查软上限，超过时丢弃最旧消息。
        /// 不使用锁，TryDequeue 与 Enqueue 都是原子操作；
        /// 偶尔的过冲（多线程同时入队）可接受，上限为软约束。
        /// </summary>
        private void EnqueueMessage(CanMessageModel model)
        {
            // 软上限检查：超过阈值时丢弃最旧消息
            while (_messageQueue.Count >= MaxQueueSize && _messageQueue.TryDequeue(out _))
            {
                Interlocked.Increment(ref _droppedCount);
            }
            _messageQueue.Enqueue(model);
            Interlocked.Increment(ref _totalMessageCount);
        }

        /// <summary>批量刷新消息到 UI（由 DispatcherTimer 在 UI 线程调用）</summary>
        private void FlushMessages()
        {
            // 后台线程正忙（上次任务未完成），跳过本轮
            if (_messageQueue.IsEmpty || Interlocked.Exchange(ref _isFlushing, 1) != 0)
                return;

            // 1. 快速出队所有待处理消息（UI 线程，μs 级）
            var batch = new List<CanMessageModel>(_messageQueue.Count);
            while (_messageQueue.TryDequeue(out var model))
            {
                batch.Add(model);
            }

            // 2. 合并去重在后台线程执行，UI 线程不阻塞
            // P1-3 修复：后台线程只做"只读合并决策"，模型属性写入归属 UI 线程——
            // 消除非 UI 线程 PropertyChanged 与 DateTime 撕裂读（与 CleanupStaleMessages 并发）
            Task.Run(() =>
            {
                try
                {
                    var toAdd = new List<CanMessageModel>();
                    var updates = new List<(CanMessageModel Existing, CanMessageModel Source)>();

                    foreach (var model in batch)
                    {
                        lock (_mergeLock)
                        {
                            if (_mergeDict.TryGetValue(model.MergeKey, out var existing))
                            {
                                // 只收集"待更新"对（现有模型已在 UI 集合中，写入必须由 UI 线程执行）
                                updates.Add((existing, model));
                            }
                            else
                            {
                                // 新模型尚未进入 UI 集合（未绑定），后台初始化安全
                                model.Count = 1;
                                model.LastUpdated = DateTime.Now;
                                _mergeDict[model.MergeKey] = model;
                                toAdd.Add(model);
                            }
                        }
                    }

                    // 3. 属性写入 + 集合变更统一调度到 UI 线程（低优先级）
                    UiDispatcher.TryBeginInvoke(() =>
                    {
                        // P1-3：已展示模型的属性更新在 UI 线程执行（属性变更通知归属 UI 线程）
                        foreach (var (existing, src) in updates)
                        {
                            existing.Count++;
                            existing.RawData = src.RawData;
                            existing.Timestamp = src.Timestamp;
                            existing.Length = src.Length;
                            existing.FrameTypeDisplay = src.FrameTypeDisplay;
                            existing.FrameType = src.FrameType;
                            existing.BrsDisplay = src.BrsDisplay;
                            existing.LastUpdated = DateTime.Now;
                        }

                        // 批量添加，仅触发一次 CollectionChanged 通知
                        if (toAdd.Count > 0)
                        {
                            Messages.AddRange(toAdd);

                            // C-11 修复：批量移除超限消息，仅触发一次 Reset 通知
                            // 避免 RemoveAt(0) 循环逐条移除产生 N 次 CollectionChanged 通知风暴
                            int overflow = Messages.Count - MaxMessages;
                            if (overflow > 0)
                            {
                                // 先从合并字典移除待删项的 MergeKey
                                lock (_mergeLock)
                                {
                                    for (int i = 0; i < overflow; i++)
                                    {
                                        if (Messages[i].MergeKey != null)
                                            _mergeDict.TryRemove(Messages[i].MergeKey, out _);
                                    }
                                }
                                Messages.RemoveRangeBatch(overflow);
                            }

                            if (_messageView?.Filter == null)
                            {
                                FilterCount = Messages.Count;
                            }
                        }
                    }, DispatcherPriority.Background);
                }
                finally
                {
                    Interlocked.Exchange(ref _isFlushing, 0);
                }
            });
        }

        private void OnChannelStatusChanged(object sender, ChannelStatusInfo status)
        {
            UiDispatcher.TryBeginInvoke(() =>
            {
                LogInfo($"[CAN] 通道 {status.ChannelNumber} 状态: {status.State}");

                if (status.State == ChannelConnectionState.Faulted)
                {
                    LogError($"[CAN] 通道故障: {status.ErrorMessage}");
                    IsBusOn = false;
                    DetachMessageObserver();
                    // P1-1 修复：Faulted 分支补齐速率计时器清理（与正常断开路径对称——
                    // 总线关闭清理三件套：IsBusOn=false + DetachObserver + StopRateCounter），
                    // 否则 _rateTimer 持续运行泄漏（KeepAlive 页面常驻）。
                    StopRateCounter();

                    // C-12 修复：Faulted 时主动断开硬件通道，停止底层接收循环，
                    // 避免错误帧持续涌入内部队列导致无法恢复。
                    // fire-and-forget：避免在 Dispatcher 线程同步等待硬件断开导致死锁
                    _ = Task.Run(async () =>
                    {
                        try { await _canManager.DisconnectChannelAsync(status.ChannelNumber); }
                        catch (Exception ex) { LogWarn($"[CAN] Faulted 后断开通道异常: {ex.Message}"); }

                        // 断开完成后强制重扫通道列表：设备拔出后驱动重枚举会过滤掉失效通道
                        // （Kvaser 重建通道表并跳过 CHANNEL_NAME 查询失败的索引、TOSUN 重读 server 映射），
                        // 否则下拉框残留以改名形式存在的失效通道。force=true 跳过插拔事件去重，
                        // 保证 Faulted 断开后列表必然刷新（即使此刻正有一次热插拔重扫在途）。
                        try { await RescanChannelsOnDeviceChangeAsync(force: true); }
                        catch (Exception ex) { LogWarn($"[CAN] Faulted 后通道重扫异常: {ex.Message}"); }
                    });
                }
                else if (status.State == ChannelConnectionState.Disconnected)
                {
                    if (IsBusOn)
                    {
                        IsBusOn = false;
                        DetachMessageObserver();
                    }
                }
            });
        }

        /// <summary>
        /// 对已在 Messages 集合中的消息执行 CollectionView 筛选。
        /// Fix: 使用点击"应用筛选"时的快照值，而非实时 UI 属性，避免未提交的修改提前生效。
        /// </summary>
        private bool PassFilterModel(CanMessageModel msg)
        {
            // ID 范围筛选（使用快照值）
            // M-7 修复：使用 TryParse 替代 Convert.ToUInt32，防止空字符串或非法字符导致 FormatException/OverflowException
            var hexStr = msg.Identifier.AsSpan().Trim().ToString()
                .Replace("0x", "", StringComparison.OrdinalIgnoreCase);
            if (!uint.TryParse(hexStr, System.Globalization.NumberStyles.HexNumber, null, out var id))
            {
                // 解析失败的消息不参与筛选（视为不匹配）
                return false;
            }
            if (id < _filteredIdStart || id > _filteredIdEnd) { return false; }

            // 通道筛选：_filteredChannel < 0 表示不限（Fix: 避免 CH0 歧义）
            if (_filteredChannel >= 0 && _filteredChannel != msg.Channel)
            {
                return false;
            }

            // 方向筛选
            if (_filteredDirection == CanDirectionType.Rx && msg.Direction != CanDirectionType.Rx) { return false; }
            if (_filteredDirection == CanDirectionType.Tx && msg.Direction != CanDirectionType.Tx) { return false; }

            return true;
        }

        private bool PassFilter(CanMessage message)
        {
            // 以下使用点击"应用筛选"时快照的值，不受实时 UI 属性变化影响
            if (_filteredChannel >= 0 && _filteredChannel != message.Channel)
                return false;
            if (message.Id < _filteredIdStart || message.Id > _filteredIdEnd)
                return false;
            if (_filteredDirection == CanDirectionType.Rx && message.Direction != CanDirectionType.Rx) return false;
            if (_filteredDirection == CanDirectionType.Tx && message.Direction != CanDirectionType.Tx) return false;
            return true;
        }

        /// <summary>格式化时间戳为 HH:mm:ss.fff</summary>
        private static string FormatTimestamp(DateTime dt) =>
            CanMessageFormatter.FormatTimestamp(dt);

        /// <summary>格式化原始数据,超过 16 字节时每 16 字节一组换行显示</summary>
        private static string FormatRawData(byte[] data) =>
            CanMessageFormatter.FormatRawData(data);

        private static CanMessageModel MapToViewModel(CanMessage message)
        {
            // 时间戳修复：用硬件时间戳（进程相对微秒 → 墙钟）而非回调时刻的 DateTime.Now，
            // 消除"驱动排队 + Subject 批量派发（批量 64）"引入的显示延迟（高负载下可达数十毫秒）；
            // 接收侧经首帧校准后保留硬件 μs 级相对精度，发送侧为发送时刻的进程相对微秒
            var ts = FormatTimestamp(s_epochWall.AddMicroseconds(message.TimestampUs));
            var dataHex = FormatRawData(message.GetDataCopy());
            // 通过 ID 范围判断是否为扩展帧(11 位 vs 29 位 ID)
            var idStr = CanMessageFormatter.FormatIdentifier(message.Id);
            var frameTypeDisplay = CanMessageFormatter.FormatFrameTypeDisplay(message.IsCanFd, message.Id);

            return new CanMessageModel
            {
                Timestamp = ts,
                Count = 0,
                Identifier = idStr,
                Channel = message.Channel,
                Direction = message.Direction switch
                {
                    CanDirectionType.Rx => CanDirectionType.Rx,
                    _ => CanDirectionType.Tx // 默认映射为 Tx（防御性处理）
                },
                FrameTypeDisplay = frameTypeDisplay,
                Length = message.DataLength,
                RawData = dataHex,
                Countdown = "",
                BrsDisplay = message.BitRateSwitch ? "1" : "—"
            };
        }

        #endregion

        #region 速率统计

        private void StartRateCounter()
        {
            _lastMessageCount = 0;
            _lastTickCount = Environment.TickCount64;

            // 性能优化§七:速率统计周期从 1000ms 调整为 2000ms,
            // 降低 Dispatcher 调度频率(每秒少一次 UI 线程封送),用户感知精度仍足够。
            _rateTimer = new Timer(_ =>
            {
                // 应用关闭时跳过此轮（Dispatcher 已不可用）
                if (!UiDispatcher.CheckAccess() && UiDispatcher.GetSafeDispatcher() == null)
                    return;

                var now = Environment.TickCount64;
                var elapsed = (now - Interlocked.Read(ref _lastTickCount)) / 1000.0;
                if (elapsed < 0.5) return;

                var currentCount = Interlocked.Read(ref _totalMessageCount);
                // Fix: _lastMessageCount 改为 long，避免强转 int 导致溢出
                var delta = currentCount - Interlocked.Exchange(ref _lastMessageCount, currentCount);
                Interlocked.Exchange(ref _lastTickCount, now);

                var rate = delta / elapsed;
                UiDispatcher.TryBeginInvoke(() =>
                {
                    MessageRate = Math.Round(rate, 1);
                }, DispatcherPriority.Background);
            }, null, 0, 2000);
        }

        private void StopRateCounter()
        {
            _rateTimer?.Dispose();
            _rateTimer = null;
            MessageRate = 0;
        }

        private void NotifyCommandState() =>
            ((DelegateCommand)ToggleBusCommand).RaiseCanExecuteChanged();

        /// <summary>发送按钮是否可用：总线已开启、DLC 非 0、有可用通道</summary>
        private bool CanSend() => IsBusOn && SendDlc != "0" && SendChannel.HasValue;
        #endregion

        #region 命令实现

        private async Task SendMessageAsync()
        {
            if (!IsBusOn)
            {
                LogWarn("[CAN] 总线未开启，无法发送");
                return;
            }

            try
            {
                var channel = SendChannel ?? 0;
                var id = ParseHexId(SendId);
                var data = ParseHexData(SendData);
                // 根据 DLC 调整数据长度：不足补 0x00，超出则截取
                if (int.TryParse(SendDlc, out int dlc) && dlc >= 0)
                    data = NormalizeDataLength(data, dlc);
                var isCanFd = data.Length > 8 || SendFrameType == CanFrameType.FD;
                // 直接使用用户选择的帧类型（STD / FD）
                var frameType = SendFrameType;

                if (data.Length == 0)
                {
                    LogWarn("[CAN] 发送数据为空，已忽略");
                    return;
                }

                // 通道未开启 FD 时，阻止发送 FD 帧，避免驱动层异常
                if (!CanfdSupported && (frameType == CanFrameType.FD || isCanFd))
                {
                    LogWarn("[CAN] 当前通道不支持 CAN FD，无法发送 FD 帧");
                    return;
                }

                var message = new CanMessage(
                    timestampUs: CurrentTimestampUs(),
                    channel: channel,
                    id: id,
                    data: data,
                    direction: CanDirectionType.Tx,
                    frameType: frameType,
                    isCanFd: isCanFd,
                    bitRateSwitch: isCanFd && BrsEnabled);

                var success = await _canManager.SendAsync(message);

                if (success)
                {
                    LogInfo($"[CAN] 发送成功 | ID=0x{message.Id:X} DataLength={message.DataLength}");

                    // 将 TX 报文加入 DataGrid 显示队列（复用 FlushMessages 合并去重逻辑）
                    var txModel = MapToViewModel(message);
                    txModel.MergeKey = $"{message.Channel}|{message.Id:X3}|{(int)message.Direction}";
                    EnqueueMessage(txModel);
                }
                else
                    LogWarn("[CAN] 发送失败");
            }
            catch (CanServiceException ex)
            {
                LogError($"[CAN] 发送异常: {ex.Message} (错误码={ex.ErrorCode})");
            }
            catch (Exception ex)
            {
                LogError($"[CAN] 发送异常: {ex.Message}");
            }
        }


        private async Task OpenTMasterAsync()
        {
            if (!IsTosunSelected)
            {
                LogWarn("[TOSUN] 仅 TOSUN 驱动支持打开 TSMaster GUI");
                return;
            }

            // 消抖：1秒内连续点击只响应第一次
            long nowMs = Environment.TickCount64;
            long lastMs = Interlocked.Read(ref _lastOpenGuiClickMs);
            if (nowMs - lastMs < 1000)
            {
                LogInfo($"[TOSUN] 按钮消抖：距上次点击 {nowMs - lastMs}ms，忽略");
                return;
            }
            Interlocked.Exchange(ref _lastOpenGuiClickMs, nowMs);

            try
            {
                var hwType = ParseHardwareType(SelectedDriverType);
                if (hwType != null && _canManager.CurrentHardwareType != hwType.Value)
                {
                    LogInfo($"[TOSUN] 硬件尚未切换到 TOSUN，先切换硬件...");
                    await _canManager.SwitchHardwareAsync(hwType.Value);
                    await RefreshChannelsAsync(); // P1-15：后台硬件枚举，不冻结 UI
                }

                bool result = await _canManager.OpenTosunGuiAsync();
                if (result)
                {
                    LogInfo("[TOSUN] TSMaster 窗口已打开");
                }
                else
                {
                    LogWarn("[TOSUN] 打开 TSMaster GUI 失败或已打开");
                }
            }
            catch (Exception ex)
            {
                LogError($"[TOSUN] 打开 TSMaster 失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 手动从 TSCAN server 重新读取真实通道映射，覆盖 CanChannels。
        /// 用法：用户在 TSMaster 的 Channel Mapping 窗口里改完并保存后，点此按钮即可刷新。
        /// 修复 P1：使用 RefreshTosunMappingsResult 结构化结果区分成功/失败/不支持，
        /// 失败时记录警告日志，不静默忽略。
        /// P1-15：RefreshTosunMappings 为同步硬件 IO（TSMaster server 通信），移入后台线程——
        /// server 无响应时不再冻结 UI；await 续体回 UI 线程处理结果。
        /// </summary>
        private async Task RefreshTosunMappingsAsync()
        {
            if (!IsTosunSelected)
            {
                LogWarn("[TOSUN] 仅 TOSUN 驱动支持刷新真实通道映射");
                return;
            }
            try
            {
                var result = await Task.Run(() => _canManager.RefreshTosunMappings());
                switch (result.Status)
                {
                    case RefreshTosunMappingsStatus.Success:
                        LogInfo($"[TOSUN] 刷新成功，共 {result.ChannelCount} 条映射");
                        await RefreshChannelsAsync();
                        break;
                    case RefreshTosunMappingsStatus.NotTosunDriver:
                        LogWarn($"[TOSUN] {result.ErrorMessage}");
                        break;
                    case RefreshTosunMappingsStatus.Failed:
                        LogError($"[TOSUN] 刷新真实映射失败: {result.ErrorMessage}");
                        break;
                }
            }
            catch (Exception ex)
            {
                LogError($"[TOSUN] 刷新真实映射异常: {ex.Message}");
            }
        }

        /// <summary>筛选按钮可用条件：总线已运行 且 筛选通道已选择</summary>
        private bool CanApplyFilter() => IsBusOn && FilterChannel.HasValue;

        private void ApplyFilter()
        {
            if (_messageView == null) return;

            // 解析当前 UI 中的筛选参数
            var idStart = ParseHexId(FilterIdStart);
            var idEnd = ParseHexId(FilterIdEnd);
            if (idEnd == 0) idEnd = 0x1FFFFFFF;

            // Fix: isDefault 判断改为基于解析后的数值范围，而非字符串字面量
            // 同时 FilterChannel == 0 时不再视为"不限"，只有明确输入过"全通道"时才清除通道筛选
            bool idRangeIsDefault  = idStart == 0 && idEnd >= 0x1FFFFFFF;
            bool channelIsDefault  = FilterChannel == 0 && _filteredChannel < 0; // 首次打开，从未改过
            bool directionIsDefault = FilterDirection == CanDirectionType.Both;
            bool isDefault = idRangeIsDefault && channelIsDefault && directionIsDefault;

            if (isDefault)
            {
                // 全部为默认值 → 清除筛选
                _messageView.Filter = null;
                _filteredChannel = -1;
                _filteredIdStart = 0;
                _filteredIdEnd = 0x1FFFFFFF;
                _filteredDirection = CanDirectionType.Both;
                FilterCount = Messages.Count;
                LogInfo($"[CAN] 清除筛选 | 显示全部 {FilterCount} 条");
            }
            else
            {
                // 快照当前筛选条件（Fix: _filteredChannel 仅在用户有意选择通道时才赋值，否则保持 -1）
                _filteredIdStart  = idStart;
                _filteredIdEnd    = idEnd;
                _filteredDirection = FilterDirection;
                // FilterChannel == 0 时解读为"显示 CH0"（用户可能确实想只看 CH0）
                // 若不想限制通道，用户需将方向/ID 也保持默认再点"应用"才会清除
                _filteredChannel  = FilterChannel ?? -1;

                // 设置筛选器 + 刷新
                _messageView.Filter = o => o is Models.CanMessageModel msg && PassFilterModel(msg);
                _messageView.Refresh();
                FilterCount = _messageView.Cast<CanMessageModel>().Count();
                LogInfo($"[CAN] 应用筛选 | ID={FilterIdStart}~{FilterIdEnd} 通道={FilterChannel} 方向={FilterDirection} | 匹配={FilterCount}/{Messages.Count}");
            }
        }

        private Task StartPeriodicAsync()
        {
            if (!IsBusOn)
            {
                LogWarn("[CAN] 总线未开启，无法启动周期发送");
                return Task.CompletedTask;
            }

            // 若已有周期在运行则先停止，避免重复启动
            if (IsPeriodicRunning)
                StopPeriodic();

            // P2-7：周期下限 100ms（AGENTS 9.2 定时器周期不低于 100ms——
            // 原实现仅拒绝 <1ms，1/10/20ms 均被允许，高频周期发送无意义且徒增总线负载）
            if (!int.TryParse(SendPeriod, out var periodMs) || periodMs < 100)
            {
                LogWarn("[CAN] 周期过短（<100ms），已重置为 100ms");
                periodMs = 100;
                SendPeriod = "100";
            }

            // P0-2 修复：周期状态与生命周期全部委托给 PeriodicLoopRunner 封装类。
            // - 循环体持有自身的局部引用，Stop 不再影响运行中的循环（无 NRE 竞态）；
            // - Start/Stop 内部成对管理任务观察与等待（无未观察异常）；
            // - 单次发送失败经 onTickFaulted 记 Warn 后循环继续（与原行为一致）。
            _periodicRunner = new PeriodicLoopRunner(
                tickAction: _ => SendMessageAsync(),
                interval: TimeSpan.FromMilliseconds(periodMs),
                onTickFaulted: ex => LogWarn($"[CAN] 周期发送单次失败: {ex.Message}"),
                onLoopFaulted: ex => LogError(ex, "[CAN] 周期发送循环异常退出"));
            _periodicRunner.Start();
            RaisePropertyChanged(nameof(IsPeriodicRunning));
            LogInfo($"[CAN] 开始周期触发 | ID={SendId} 周期={periodMs}ms");
            return Task.CompletedTask;
        }

        /// <summary>停止周期触发（幂等：由 PeriodicLoopRunner.Stop 保证重复调用安全）</summary>
        private void StopPeriodic()
        {
            _periodicRunner?.Stop();
            _periodicRunner = null;
            RaisePropertyChanged(nameof(IsPeriodicRunning));
            LogInfo("[CAN] 停止周期触发");
        }

        /// <summary>
        /// 启动超时清除定时器：每 10 秒扫描一次，移除 1 分钟内未更新的报文。
        /// </summary>
        private void StartStaleCleanupTimer()
        {
            if (Application.Current == null || Application.Current.Dispatcher.HasShutdownStarted)
                return;

            if (_staleCleanupTimer != null) return;

            _staleCleanupTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(10)
            };
            _staleCleanupTimer.Tick += (_, _) => CleanupStaleMessages();
            _staleCleanupTimer.Start();
        }

        /// <summary>停止超时清除定时器</summary>
        private void StopStaleCleanupTimer()
        {
            if (_staleCleanupTimer != null)
            {
                _staleCleanupTimer.Stop();
                _staleCleanupTimer = null;
            }
        }

        /// <summary>
        /// 清除所有超过 <see cref="StaleTimeoutMs"/> 未更新的报文。
        /// 由定时器每 10 秒触发一次。
        /// </summary>
        private void CleanupStaleMessages()
        {
            if (Messages.Count == 0) return;

            var threshold = DateTime.Now.AddMilliseconds(-StaleTimeoutMs);

            // 收集所有超时报文
            var staleMessages = Messages.Where(m => m.LastUpdated < threshold).ToList();
            if (staleMessages.Count == 0) return;

            lock (_mergeLock)
            {
                foreach (var msg in staleMessages)
                {
                    if (msg.MergeKey != null)
                        _mergeDict.TryRemove(msg.MergeKey, out _);
                }
            }

            // 从 Messages 集合中移除
            for (int i = Messages.Count - 1; i >= 0; i--)
            {
                if (Messages[i].LastUpdated < threshold)
                    Messages.RemoveAt(i);
            }

            if (_messageView?.Filter == null)
                FilterCount = Messages.Count;

            LogInfo($"[CAN] 超时清除 {staleMessages.Count} 条报文");
        }

        /// <summary>
        /// 统一发送入口：Manual → 单次发送，Cycle → 启停周期。
        /// </summary>
        private async Task ToggleSendAsync()
        {
            if (_sendTriggerMode == TriggerMode.Cycle)
            {
                if (IsPeriodicRunning)
                    StopPeriodic();
                else
                    await StartPeriodicAsync();
            }
            else
            {
                await SendMessageAsync();
            }
        }

        /// <summary>解析十六进制字符串为 uint（支持最高 29 位 CAN ID，0x1FFFFFFF）</summary>
        private static uint ParseHexId(string? hex) => CanMessageFormatter.ParseHexId(hex);

        private static byte[] ParseHexData(string? text) => CanMessageFormatter.ParseHexData(text);

        /// <summary>
        /// 将数据调整为指定 DLC 对应的实际字节长度：不足补 0x00，超出则截取。
        /// 对 CAN FD 编码值（9-15）自动映射为实际字节数。
        /// </summary>
        private static byte[] NormalizeDataLength(byte[] data, int dlc) =>
            CanMessageFormatter.NormalizeDataLength(data, dlc);

        /// <summary>
        /// 将 CAN FD DLC 编码值映射为实际字节数。
        /// DLC 0-8 直接对应 0-8 字节；DLC 9-15 对应 CAN FD 编码（12,16,20,24,32,48,64 字节）。
        /// </summary>
        private static int DlcToByteLength(int dlc) => CanMessageFormatter.DlcToByteLength(dlc);

        /// <summary>
        /// 根据当前 DLC 值自动生成默认数据（空格分隔的 "00"），
        /// DLC 变更时调用，保证数据长度与 DLC 一致。
        /// 对 CAN FD 编码值（9-15）使用映射后的实际字节数。
        /// </summary>
        private void RefreshDefaultData()
        {
            if (!int.TryParse(_sendDlc, out int dlc) || dlc < 0)
                return;

            var currentData = string.IsNullOrWhiteSpace(SendData)
                ? Array.Empty<byte>()
                : ParseHexData(SendData);

            // 已有数据 → 补齐/截断；无数据 → 全部用 00 填充
            if (currentData.Length > 0)
            {
                var normalized = NormalizeDataLength(currentData, dlc);
                SendData = string.Join(" ", normalized.Select(b => b.ToString("X2")));
            }
            else
            {
                SendData = CanMessageFormatter.GenerateDefaultData(dlc);
            }
        }

        /// <summary>
        /// 根据当前帧类型重新生成 DLC 选项列表。
        /// STD → 0-8；FD → 0-15（其中 9-15 为 CAN FD DLC 编码值，经 DlcToByteLength 映射为实际字节数）。
        /// </summary>
        private void RegenerateDlcOptions()
        {
            var newOptions = _sendFrameType == CanFrameType.FD
                ? new[] { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "11", "12", "13", "14", "15" }
                : new[] { "0", "1", "2", "3", "4", "5", "6", "7", "8" };

            DlcOptions = new ObservableCollection<string>(newOptions);
            // 通知 XAML 绑定 DlcOptions 已整体替换
            RaisePropertyChanged(nameof(DlcOptions));
        }

        #endregion

        #region INavigationAware

        private bool _channelsInitialScanDone;

        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            LogInfo($"[{nameof(CanToolViewModel)}] 页面激活");

            // 首次进入页面按"当前选中驱动"走完整硬件切换流程：既覆盖"启动前已插设备"场景，
            // 又同时加载通道与波特率（SwitchHardwareAsync 内 RefreshChannels + GetBaudrates），
            // 保证下拉驱动、通道、波特率三者状态一致。默认驱动为 KVASER，与 Manager 默认硬件对齐。
            // 热插拔（启动后插/拔设备）由 DeviceChanged 事件驱动重扫描。
            if (!_channelsInitialScanDone)
            {
                _channelsInitialScanDone = true;
                var hwType = ParseHardwareType(SelectedDriverType);
                if (hwType != null)
                    _ = SafeSwitchHardwareAsync(hwType.Value);
            }

            // 超时清理定时器与页面生命周期绑定（而非总线连接）：页面常驻期间持续清理
            // 60 秒未更新的报文，无论总线开/关。修复"断开总线或热插拔 Faulted 后定时器随
            // DetachMessageObserver 停止、残留报文永不超时清理"的失效问题。
            StartStaleCleanupTimer();
        }

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;

        /// <summary>IRegionMemberLifetime：页面是否持久化缓存</summary>
        public bool KeepAlive => true;

        public void OnNavigatedFrom(NavigationContext navigationContext)
        {
            LogInfo($"[{nameof(CanToolViewModel)}] 页面失活");

            // 性能优化§五:KeepAlive=true 页面常驻内存,未连接总线时主动清空报文缓冲,
            // 释放 _mergeDict/Messages/_messageQueue 占用的内存(可达数十 MB)。
            // 已连接(IsBusOn=true)时保留数据,用户切回页面可继续查看历史报文。
            // 遵守 AGENTS.md §4.2:OnNavigatedFrom 仅清理数据,不释放硬件资源(由 Destroy 负责)。
            if (!IsBusOn)
            {
                try
                {
                    _messageQueue.Clear();
                    _mergeDict.Clear();
                    Messages.ClearItemsBatch();
                    FilterCount = 0;
                    LogInfo($"[{nameof(CanToolViewModel)}] 未连接总线,已清空报文缓冲释放内存");
                }
                catch (Exception ex)
                {
                    LogError(ex, $"[{nameof(CanToolViewModel)}] 清空报文缓冲异常");
                }
            }
        }

        #endregion

        #region IDestructible

        public void Destroy()
        {
            LogWarn($"[{nameof(CanToolViewModel)}] Destroy — ViewModel 被销毁");

            try
            {
                // 退订硬件热插拔事件，防止 VM 销毁后回调泄漏（AGENTS.md 4.2/14.2 订阅退订配对）
                if (_deviceMonitor != null)
                    _deviceMonitor.DeviceChanged -= OnHardwareDeviceChanged;

                // 停止超时清理定时器（与 OnNavigatedTo 的 StartStaleCleanupTimer 配对，页面生命周期收尾）
                try { StopStaleCleanupTimer(); }
                catch (Exception ex) { LogError(ex, "[CAN] Destroy 停止超时清理定时器异常"); }

                // 0. 取消并释放硬件切换 CTS
                try { _switchHardwareCts?.Cancel(); } catch { }
                try { _switchHardwareCts?.Dispose(); } catch { }
                _switchHardwareCts = null;

                // 1. 停止周期发送
                try { StopPeriodic(); }
                catch (Exception ex) { LogError(ex, "[CAN] Destroy 停止周期发送异常"); }

                // 2. 关闭总线：fire-and-forget 异步断开硬件，避免阻塞 UI 线程导致死锁。
                //    DisconnectChannelAsync 内部可能触发 Dispatcher.Invoke，若在 UI 线程上
                //    同步等待（GetAwaiter().GetResult()）会死锁，因此改为不等待的异步卸载。
                if (IsBusOn)
                {
                    var ch = -1;
                    try { ch = _canManager.GetConnectedChannel(); }
                    catch (Exception ex) { LogWarn($"[CAN] Destroy 获取连接通道异常: {ex.Message}"); }

                    if (ch >= 0)
                    {
                        _ = Task.Run(async () =>
                        {
                            try { await _canManager.DisconnectChannelAsync(ch); }
                            catch (Exception ex) { LogWarn($"[CAN] Destroy 异步断开连接异常: {ex.Message}"); }
                        });
                    }
                    // 本地状态同步清理（不等待硬件断开完成，避免阻塞 UI 线程）
                    IsBusOn = false;
                }

                // 3. 注销观察者
                try { DetachMessageObserver(); }
                catch (Exception ex) { LogError(ex, "[CAN] Destroy 注销观察者异常"); }

                // 4. 停止速率统计
                try { StopRateCounter(); }
                catch (Exception ex) { LogError(ex, "[CAN] Destroy 停止速率统计异常"); }

                // 5. 清空合并字典，释放引用
                try { _mergeDict.Clear(); } catch { }
            }
            catch (Exception ex)
            {
                LogError($"[{nameof(CanToolViewModel)}] Destroy 异常: {ex.Message}");
            }

            // 销毁时批量清空报文列表
            try { Messages.ClearItemsBatch(); }
            catch (Exception ex) { LogError(ex, "[CAN] Destroy 清空报文列表异常"); }
        }

        #endregion
    }
}

