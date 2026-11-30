using System;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Win32;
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
using Allinone.Services.Can.Dbc;
using Allinone.Services.Can.J1939;
using Allinone.Services.Can.Trace;


using Allinone.Globals;
using Allinone.Services.Logging.Abstractions;
using Allinone.Models.Can;

namespace Allinone.ViewModels
{
    /// <summary>发送面板模式：单次发送 / 周期发送。</summary>
    public enum CanSendMode
    {
        Single,
        Periodic,
    }

    public class CanToolViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime
    {
        private readonly ILogService _log;
        private readonly ICanServiceManager _canManager;
        private readonly IHardwareDeviceMonitor? _deviceMonitor;
        private readonly IDbcService? _dbcService;
        private readonly ICanTraceRecorder? _traceRecorder;
        private readonly ICanTraceReplayService? _replayService;
        private readonly IJ1939TransportReassembler? _j1939Reassembler;

        private void LogDebug(string message) => _log.Debug(message);
        private void LogInfo(string message) => _log.Info(message);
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
        private bool _isListenOnly;
        private bool _isBusOn;
        private double _busLoad = -1;
        private long _errorFrameCount = -1;
        private CanBusState _busState = CanBusState.Unknown;
        private CanErrorCounters? _errorCounters;

        // ── P2-3：结构化总线错误（状态栏展示 + 限频日志） ──
        private long _busErrorTotal;
        private string _lastBusErrorText = "--";
        /// <summary>最近一次错误事件（供 UI 合并更新读取最新值）。</summary>
        private CanBusError? _lastBusError;
        /// <summary>UI 合并更新标记：0=无待处理更新，1=已排队；错误风暴下只保留一个待更新。</summary>
        private int _busErrorUiScheduled;
        private readonly HashSet<string> _loggedBusErrorKinds = new();
        private readonly object _busErrorLogLock = new();
        private bool _isConnecting;
        private bool _isSendPanelExpanded = true;

        // ── P0：DBC 解码 / Trace 录制状态 ──
        private string _dbcStatusText = "DBC: 未加载";
        private bool _isRecording;
        private string _traceStatusText = "Trace: 未录制";

        // ── P0：Trace 回放状态 ──
        private string _traceReplayStatusText = "Replay: 未加载";
        private bool _isReplayPlaying;
        private bool _isReplayPaused;
        private bool _isReplayLoop;
        private string _selectedReplaySpeed = "1x";
        private string _selectedReplayChannelFilter = "全部";
        private string _replayIdFilterText = string.Empty;
        private double _replayProgress;
        private string _replayProgressText = "0/0";
        /// <summary>本次回放是否由用户点击停止（用于回调文案区分“已停止/完成”）。</summary>
        private bool _replayStopRequested;

        // ── 离线预览（与在线回放共享调度内核，仅输出端不同） ──
        /// <summary>是否处于离线预览模式（表格显示预览集合而非实时集合）。</summary>
        private bool _isPreviewMode;
        /// <summary>离线预览是否正在播放。</summary>
        private bool _isPreviewPlaying;
        /// <summary>离线预览状态文本（与在线回放状态分开维护）。</summary>
        private string _previewStatusText = "Preview: 未加载";
        /// <summary>预览帧队列：回放后台线程入队，100ms 批量落到 UI 集合。</summary>
        private readonly ConcurrentQueue<CanMessageModel> _previewQueue = new();
        /// <summary>预览批量刷新定时器（仅在预览播放期间运行）。</summary>
        private DispatcherTimer? _previewTimer;
        /// <summary>预览时间轴原点：本次预览首个输出帧的 Unix 微秒（0 = 尚未建立）。</summary>
        private long _previewBaseUnixUs;

        // ── J1939 TP 多帧重组统计（随批量刷新节拍从重组器读取） ──
        private long _j1939CompletedCount;
        private long _j1939AbortedCount;
        private int _j1939ActiveSessionCount;
        private string _j1939StatusText = "J1939 TP: 未启用";

        // 热插拔重扫描守卫：设备插拔事件可能在短时间内连发（ARRIVAL + 多次通知），
        // 0=空闲，1=重扫描在途；Interlocked 保证只跑一次，在途期间的后续事件跳过
        private int _channelsRescanning;

        // 报文发送属性
        private string _sendId = "0x400";
        private bool _sendIsExtended;
        private string _sendDlc = "8";
        private int? _sendChannel = 0;
        private string _sendPeriod = "100";
        private bool _isPeriodicSendChecked;
        private CanSendMode _sendMode = CanSendMode.Single;
        private CanFrameFormat _sendFrameFormat = CanFrameFormat.CAN;
        // 发送数据唯一预设源（默认模板）：_sendData 初始值与其一致，
        // DLC 扩长补位时新增字节按此模板对应位置填充，超出（8 字节）用 0x00 补足。
        private static readonly byte[] PresetDefaultData = { 0x00, 0x40, 0x3F, 0x00, 0x00, 0x00, 0x00, 0x00 };
        private string _sendData = string.Join(" ", PresetDefaultData.Select(b => b.ToString("X2")));

        // 栅格编辑器防重入标志：格子→SendData 的增量回写期间置位，
        // 避免 SendData setter 触发全量 RefreshDataGrid 造成焦点丢失/偶数环。
        private bool _isSyncingData;

        // 服务运行时
        private ICanMessageObserver? _observer;
        private CancellationTokenSource? _receiveCts;

        /// <summary>
        /// 周期发送是否运行（阶段 4：调度已下沉到驱动层，VM 只保留状态镜像供 UI 绑定）。
        /// </summary>
        private bool _isPeriodicRunning;

        /// <summary>
        /// 周期启动/停止代际：异步启动完成前若用户已停止/重启，旧启动结果必须丢弃，
        /// 避免"停止后又被在途启动置回运行中"的竞态。
        /// </summary>
        private int _periodicGeneration;

        /// <summary>
        /// 周期任务实际启动的通道。停止时必须使用该通道，而不是停止瞬间的 SendChannel
        /// （否则运行期间改选发送通道会导致旧通道周期任务残留、新通道被误停）。
        /// </summary>
        private int? _periodicChannel;

        /// <summary>上次"数据超出 DLC 长度被截断"提示的签名（源长度&gt;目标长度）：相同则不再重复告警。</summary>
        private string? _lastTruncateWarning;

        /// <summary>
        /// 组帧缓存的键：任一发送配置变化都会使缓存失效（值类型，无堆分配；字符串按内容比较）。
        /// </summary>
        private readonly record struct TxFrameKey(
            int Channel,
            string? SendId,
            string? SendDlc,
            string? SendData,
            CanFrameFormat FrameFormat,
            bool BrsEnabled,
            bool CanfdSupported,
            bool IsExtended);

        /// <summary>已解析、已按 DLC 归一化的发送帧（不含时间戳，时间戳每拍重建以保证 TX 时间准确）。</summary>
        private sealed record PreparedTxFrame(
            int Channel,
            uint Id,
            byte[] Data,
            CanFrameFormat FrameFormat,
            bool IsCanFd,
            bool BitRateSwitch,
            bool IsExtended);

        /// <summary>组帧缓存快照：键 + 重试设置 + 解析结果（null 表示配置非法，已输出告警）。</summary>
        private sealed record TxFrameCache(TxFrameKey Key, bool AllowTimeoutRetry, PreparedTxFrame? Frame);

        /// <summary>
        /// 当前组帧缓存。周期发送每拍都需组帧，缓存可避免重复 Hex 解析与字节数组分配；
        /// 整体是不可变快照，跨线程读到的要么是完整旧快照、要么是完整新快照，不会读到半更新状态。
        /// </summary>
        private TxFrameCache? _txFrameCache;
        // 硬件切换取消令牌：快速切换时取消上一次未完成的操作，避免竞态
        private CancellationTokenSource? _switchHardwareCts;
        private readonly ConcurrentQueue<CanMessageModel> _messageQueue = new();
        /// <summary>C-3 修复：消息队列软上限，防止高负载。超过时丢弃最旧消息。</summary>
        private const int MaxQueueSize = 10000;

        /// <summary>统计栏统一占位符：不支持 / 未连接 / 未知一律显示该值，避免各处出现 "--" 与 "-- 单位" 混用。</summary>
        private const string StatPlaceholder = "--";
        private long _droppedCount;
        private readonly ConcurrentDictionary<string, CanMessageModel> _mergeDict = new();
        // 时间戳统一基准：全进程共享 Stopwatch 纪元（static）——接收侧（Kvaser/TOSUN 首帧校准）
        // 与发送侧（CurrentTimestampUs）的 CanMessage.TimestampUs 均为"进程相对微秒"，同一基准。
        // 显示时再减去本次总线会话首帧的时间原点，得到 T+ 形式的总线相对时间。
        // Stopwatch.Frequency 是 1 秒内的 tick 数，转微秒公式 = (elapsedTicks * 1_000_000) / Frequency。
        private static readonly double s_ticksToUs = 1_000_000.0 / Stopwatch.Frequency;
        private static readonly long s_epochTicks = Stopwatch.GetTimestamp();
        private static long CurrentTimestampUs() =>
            (long)((Stopwatch.GetTimestamp() - s_epochTicks) * s_ticksToUs);
        private readonly object _mergeLock = new();
        private Timer? _statisticsTimer;
        private int _isFlushing;
        /// <summary>OpenTMaster 按钮消抖：上次点击时间戳（ms）</summary>
        private long _lastOpenGuiClickMs;
        private DispatcherTimer? _batchTimer;
        private const int MaxMessages = 10000;
        /// <summary>UI 批量刷新定时器周期（ms）。下限对齐 AGENTS §9.2「定时器周期不低于 100ms」。</summary>
        private const int BatchIntervalMs = 100;
        /// <summary>过期报文判定时效：超过该时长（15 分钟 = 900000 ms）未更新的报文将被清理</summary>
        private const int StaleTimeoutMs = 900000;
        /// <summary>热插拔重扫描延迟（ms）：等待 TSMaster 处理完 WM_DEVICECHANGE 并刷新硬件视图后再枚举，避免读到旧列表</summary>
        private const int HotplugRescanDelayMs = 500;
        /// <summary>打开 TSMaster GUI 按钮消抖窗口（ms）：窗口内连续点击只响应第一次</summary>
        private const int OpenGuiDebounceMs = 1000;
        /// <summary>
        /// 周期发送最小间隔（ms）。0x320 等周期帧在实车为 10/20ms，故下限取 10ms。
        /// 该值仅用于总线发送节拍，由驱动层 ICyclicTx（PeriodicTimer）调度，不占用 UI 线程，
        /// 不适用 AGENTS §9.2 的 UI 定时器 100ms 约束（UI 批量刷新仍为 <see cref="BatchIntervalMs"/> = 100ms）。
        /// </summary>
        private const int MinPeriodicIntervalMs = 10;
        private DispatcherTimer? _staleCleanupTimer;

        #endregion

        public CanToolViewModel(ILogService log, ICanServiceManager canManager,
            IHardwareDeviceMonitor? deviceMonitor = null,
            IDbcService? dbcService = null,
            ICanTraceRecorder? traceRecorder = null,
            ICanTraceReplayService? replayService = null,
            IJ1939TransportReassembler? j1939Reassembler = null)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _canManager = canManager ?? throw new ArgumentNullException(nameof(canManager));
            _deviceMonitor = deviceMonitor;
            _dbcService = dbcService;
            _traceRecorder = traceRecorder;
            _replayService = replayService;
            _j1939Reassembler = j1939Reassembler;

            if (_replayService != null)
                _replayService.PlaybackStopped += OnReplayStopped;

            // P2-3：订阅结构化总线错误（驱动仅在已连接时发布；Destroy 退订）
            _canManager.BusError += OnBusError;

            LogDebug($"[{nameof(CanToolViewModel)}] 构造函数");

            // 热插拔订阅：设备插入/拔出时强制重扫描通道（监视器为单例，VM 存活期间订阅，Destroy 退订）
            if (_deviceMonitor != null)
                _deviceMonitor.DeviceChanged += OnHardwareDeviceChanged;

            // 初始化命令。异步命令体一律经 AsyncCommandGuard.RunAsync 包裹（AGENTS §14.3）：
            // Prism 9 DelegateCommand 无 Func<Task> 重载，async lambda 实为 async void，未守卫异常会逃逸到 UI 线程。
            ToggleBusCommand = new DelegateCommand(async () => await AsyncCommandGuard.RunAsync(ToggleBusAsync, OnCommandFailure),
                () => !string.IsNullOrWhiteSpace(SelectedDriverType)
                    && SelectedCanChannel != null
                    && SelectedCanBaudrate != null
                    && (!CanfdSupported || SelectedCanfdBaudrate != null)
                    && !IsConnecting);
            // 单次发送：此前仅存在私有 SendMessageAsync 而无任何 UI 入口，导致"单次发送"功能不可达。
            // CanExecute 复用 CanSendEnabled（总线开启、非只听、DLC 非 0、已选发送通道）。
            SendCommand = new DelegateCommand(
                async () => await AsyncCommandGuard.RunAsync(() => SendMessageAsync(), OnCommandFailure),
                () => CanSendEnabled);
            ToggleSendPanelCommand = new DelegateCommand(() => IsSendPanelExpanded = !IsSendPanelExpanded);
            // 两个 TOSUN 专用按钮与其余工具栏配置控件保持一致：总线运行期间一律禁用。
            // 原因：它们触达的是被设计判定为"连接态不可信"的路径——
            //   ①打开映射窗口（tsapp_show_channel_mapping_window）会改变 server 端映射，
            //     运行中的连接句柄与映射随即失配，服务不校验、不会自动断开；
            //   ②刷新映射会无条件覆盖 _cachedChannels，并经 RefreshChannelsAsync 重建
            //     CanChannels/SendChannelOptions，清空 ItemsSource 会把 SelectedCanChannel
            //     回写为 null 并触发默认波特率与发送通道复位 → UI 显示与实际连接脱钩
            //     （连接态热插拔路径正是为此显式跳过重扫，见 RescanChannelsOnDeviceChangeAsync）。
            OpenTMasterCommand = new DelegateCommand(
                async () => await AsyncCommandGuard.RunAsync(OpenTMasterAsync, OnCommandFailure),
                () => IsTosunSelected && IsNotBusOn)
                // 修复：Command 的 CanExecute 依赖 IsTosunSelected / IsBusOn，但 Prism DelegateCommand
                // 不会自动监听属性变化，必须显式订阅 PropertyChanged 以触发 RaiseCanExecuteChanged。
                .ObservesProperty(() => IsTosunSelected)
                .ObservesProperty(() => IsBusOn);
            RefreshTosunMappingsCommand = new DelegateCommand(
                // 注意：方法组不支持省略可选 ct 参数，改用 lambda 显式以 default 调用
                async () => await AsyncCommandGuard.RunAsync(() => RefreshTosunMappingsAsync(), OnCommandFailure), // P1-15：硬件 IO 后台化，不冻结 UI
                () => IsTosunSelected && IsNotBusOn)
                .ObservesProperty(() => IsTosunSelected)
                .ObservesProperty(() => IsBusOn);

            // P0：DBC 解码与 Trace 录制（命令体统一经 AsyncCommandGuard 兜底）
            LoadDbcCommand = new DelegateCommand(
                async () => await AsyncCommandGuard.RunAsync(LoadDbcAsync, OnCommandFailure));
            ClearDbcCommand = new DelegateCommand(() => ClearDbc());
            ToggleRecordingCommand = new DelegateCommand(
                async () => await AsyncCommandGuard.RunAsync(ToggleRecordingAsync, OnCommandFailure));
            LoadTraceCommand = new DelegateCommand(
                async () => await AsyncCommandGuard.RunAsync(LoadTraceAsync, OnCommandFailure));
            ToggleReplayCommand = new DelegateCommand(
                async () => await AsyncCommandGuard.RunAsync(ToggleReplayAsync, OnCommandFailure));
            TogglePauseReplayCommand = new DelegateCommand(TogglePauseReplay);
            // 倍速在回放启动时被快照到 options，运行期修改不会生效——因此回放/预览进行中禁用该命令，
            // 避免"点了倍速但节奏不变"的语义歧义。
            SelectReplaySpeedCommand = new DelegateCommand<string>(speed =>
            {
                // 右键菜单子项以固定字符串参数传入；不在选项集合内的值直接忽略
                if (!string.IsNullOrEmpty(speed) && ReplaySpeedOptions.Contains(speed))
                    SelectedReplaySpeed = speed;
            }, _ => !IsReplayPlaying && !IsPreviewPlaying);
            // 离线预览：与在线回放共享内核，仅输出端为 UI 渲染（不发送总线）
            TogglePreviewCommand = new DelegateCommand(
                async () => await AsyncCommandGuard.RunAsync(TogglePreviewAsync, OnCommandFailure));
            StopPreviewCommand = new DelegateCommand(
                async () => await AsyncCommandGuard.RunAsync(StopPreviewAsync, OnCommandFailure));
            ExitPreviewCommand = new DelegateCommand(
                async () => await AsyncCommandGuard.RunAsync(ExitPreviewAsync, OnCommandFailure));

            // 首次构建 Data 字节矩阵栅格（SendData 默认值 = DLC 8 → 首行激活）
            RefreshDataGrid();
        }

        #region 工具栏属性

        /// <summary>驱动类型选项列表（VIRTUAL 仅在开发开关开启时出现，见 DevFeatureFlags）</summary>
        public ObservableCollection<string> DriverTypes { get; } = new(BuildDriverTypeNames());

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

        /// <summary>发送周期预设选项（ms）。"1" 已移除：低于下限 10ms 无实际总线意义，且会被强制改写。</summary>
        public ObservableCollection<string> PeriodOptions { get; } = new() { "10", "20", "100", "1000" };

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
            set
            {
                if (SetProperty(ref _selectedCanBaudrate, value))
                {
                    NotifyCommandState();
                    RaisePropertyChanged(nameof(BusConfigText));
                }
            }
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
                    RaisePropertyChanged(nameof(BusConfigText));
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

        /// <summary>
        /// 是否以只听模式连接（阶段 4）。
        /// 关闭时走 Normal；开启后需重新连接生效，且禁止发送。
        /// </summary>
        public bool IsListenOnly
        {
            get => _isListenOnly;
            set
            {
                if (value && !CanUseListenOnly) return;
                if (SetProperty(ref _isListenOnly, value))
                {
                    RaisePropertyChanged(nameof(CanSendEnabled));
                    NotifySendCommandState();
                }
            }
        }

        /// <summary>当前驱动是否声明了 ListenOnly 能力（UI 据此启用复选框）。</summary>
        public bool CanUseListenOnly =>
            _canManager.Capabilities.Supports(CanCapabilities.ListenOnly);

        /// <summary>仅在驱动支持且总线未运行时允许切换只听模式。</summary>
        public bool CanEditListenOnly => CanUseListenOnly && !IsBusOn;

        /// <summary>
        /// 当前驱动是否声明发送回显（TXACK / Tx echo）。
        /// 支持时 TX 行由驱动回显产生（真实发送时刻），不再发送成功后乐观插入。
        /// </summary>
        private bool SupportsTxEcho =>
            _canManager.Capabilities.Supports(CanCapabilities.TxEcho);

        /// <summary>总线是否已开启</summary>
        public bool IsBusOn
        {
            get => _isBusOn;
            set
            {
                if (SetProperty(ref _isBusOn, value))
                {
                    // 总线状态切换即重置相对时间原点：新会话从 T+0 重新计时
                    Interlocked.Exchange(ref _busTimeBaseUs, 0);

                    // 切换图标
                    CanBusRunStopIcon = value
                        ? new Uri("pack://application:,,,/Assets/pause.png", UriKind.Absolute)
                        : new Uri("pack://application:,,,/Assets/play.png", UriKind.Absolute);

                    // 关闭总线时停止周期发送：清除"周期发送"复选框勾选态（TwoWay 绑定回 VM setter → StopPeriodic），
                    // 复选框随之自动取消勾选、循环停止。已为未勾选时 SetProperty 短路，不会重复停。
                    if (!value)
                        IsPeriodicSendChecked = false;

                    // Fix: Bus 状态变化时同步刷新发送按钮的可用状态
                    RaisePropertyChanged(nameof(CanSendEnabled));
                    NotifySendCommandState();
                    RaisePropertyChanged(nameof(IsNotBusOn));
                    RaisePropertyChanged(nameof(IsChannelConfigEditable));
                    RaisePropertyChanged(nameof(IsBrsEnabled));
                    RaisePropertyChanged(nameof(IsExtFrameEditable));
                    RaisePropertyChanged(nameof(CanEditListenOnly));
                }
            }
        }

        /// <summary>总线未运行时工具栏配置控件可用（驱动/通道/波特率/Canfd/BRS）</summary>
        public bool IsNotBusOn => !IsBusOn;

        /// <summary>
        /// 通道/波特率下拉框可编辑条件：总线未运行且已枚举到通道。
        /// <para>
        /// 未检测到 CAN 设备时 CanChannels 为空，此时禁用下拉框，
        /// 使其与 Bus On 后复用同一套禁用模板（底色/描边/箭头/文字一致），
        /// 避免出现"空列表水印灰"与"总线运行禁用灰"两种不同灰态。
        /// </para>
        /// </summary>
        public bool IsChannelConfigEditable => IsNotBusOn && CanChannels.Count > 0;

        /// <summary>总线运行/停止图标（play.png / pause.png）</summary>
        private Uri _canBusRunStopIcon = new("pack://application:,,,/Assets/play.png", UriKind.Absolute);
        public Uri CanBusRunStopIcon
        {
            get => _canBusRunStopIcon;
            set => SetProperty(ref _canBusRunStopIcon, value);
        }

        #endregion

        #region DBC / Trace

        /// <summary>DBC 加载状态文本（未加载/已加载帧数/失败原因）。</summary>
        public string DbcStatusText
        {
            get => _dbcStatusText;
            set => SetProperty(ref _dbcStatusText, value);
        }

        /// <summary>当前是否正在录制 Trace。</summary>
        public bool IsRecording
        {
            get => _isRecording;
            set
            {
                if (SetProperty(ref _isRecording, value))
                    RaisePropertyChanged(nameof(RecordButtonText));
            }
        }

        /// <summary>录制按钮文本（录制中显示 Stop Record）。</summary>
        public string RecordButtonText => IsRecording ? "Stop Record" : "Record";

        /// <summary>Trace 录制状态文本（录制中帧数/保存结果）。</summary>
        public string TraceStatusText
        {
            get => _traceStatusText;
            set => SetProperty(ref _traceStatusText, value);
        }

        /// <summary>可选的 Trace 回放倍速（UI 下拉框数据源）。</summary>
        public ObservableCollection<string> ReplaySpeedOptions { get; } = new() { "0.5x", "1x", "2x", "5x" };

        /// <summary>当前选择的回放倍速文本。</summary>
        public string SelectedReplaySpeed
        {
            get => _selectedReplaySpeed;
            set => SetProperty(ref _selectedReplaySpeed, value);
        }

        /// <summary>是否循环回放。</summary>
        public bool IsReplayLoop
        {
            get => _isReplayLoop;
            set => SetProperty(ref _isReplayLoop, value);
        }

        /// <summary>回放通道过滤选项（「全部」+ 0..31）。</summary>
        public ObservableCollection<string> ReplayChannelFilterOptions { get; } =
            new(Enumerable.Range(0, 32)
                .Select(i => i.ToString(CultureInfo.InvariantCulture))
                .Prepend("全部"));

        /// <summary>按记录通道过滤；「全部」表示不过滤。</summary>
        public string SelectedReplayChannelFilter
        {
            get => _selectedReplayChannelFilter;
            set => SetProperty(ref _selectedReplayChannelFilter, value);
        }

        /// <summary>按 CAN ID 过滤文本（十六进制，逗号/空格分隔；留空表示不过滤）。</summary>
        public string ReplayIdFilterText
        {
            get => _replayIdFilterText;
            set => SetProperty(ref _replayIdFilterText, value);
        }

        /// <summary>当前回放进度（0-100，基于当前循环已发送帧数）。</summary>
        public double ReplayProgress
        {
            get => _replayProgress;
            set => SetProperty(ref _replayProgress, value);
        }

        /// <summary>回放进度文本（当前循环/总数 + 百分比）。</summary>
        public string ReplayProgressText
        {
            get => _replayProgressText;
            set => SetProperty(ref _replayProgressText, value);
        }

        /// <summary>回放进行中禁止修改过滤条件，避免与后台循环使用的快照不一致。</summary>
        public bool CanEditReplayFilter => !IsReplayPlaying && !IsPreviewPlaying;

        /// <summary>是否正在回放。</summary>
        public bool IsReplayPlaying
        {
            get => _isReplayPlaying;
            set
            {
                if (SetProperty(ref _isReplayPlaying, value))
                {
                    RaisePropertyChanged(nameof(ReplayButtonText));
                    RaisePropertyChanged(nameof(CanPauseReplay));
                    RaisePropertyChanged(nameof(CanEditReplayFilter));
                    RaisePropertyChanged(nameof(CanStartPreview));
                    RaiseReplaySpeedCanExecuteChanged();
                }
            }
        }

        /// <summary>回放是否处于暂停状态。</summary>
        public bool IsReplayPaused
        {
            get => _isReplayPaused;
            set
            {
                if (SetProperty(ref _isReplayPaused, value))
                    RaisePropertyChanged(nameof(PauseReplayButtonText));
            }
        }

        /// <summary>回放按钮文本（回放中显示 Stop Replay）。</summary>
        public string ReplayButtonText => IsReplayPlaying ? "Stop Replay" : "Replay";

        /// <summary>暂停/继续按钮文本。</summary>
        public string PauseReplayButtonText => IsReplayPaused ? "Resume" : "Pause";

        /// <summary>暂停按钮是否可用（在线回放或离线预览进行中）。</summary>
        public bool CanPauseReplay => IsReplayPlaying || IsPreviewPlaying;

        /// <summary>Trace 回放状态文本（加载帧数/回放进度/结果）。</summary>
        public string TraceReplayStatusText
        {
            get => _traceReplayStatusText;
            set
            {
                if (SetProperty(ref _traceReplayStatusText, value))
                    RaisePropertyChanged(nameof(PlaybackStatusText));
            }
        }

        #region 离线预览

        /// <summary>离线预览的报文集合（不参与实时合并、不写入 Trace、不发送总线）。</summary>
        public BatchObservableCollection<CanMessageModel> PreviewMessages { get; } = new();

        /// <summary>
        /// 报文表格当前展示的集合：离线预览模式显示 <see cref="PreviewMessages"/>，
        /// 否则显示实时 <see cref="Messages"/>。切换模式时实时数据不受影响。
        /// </summary>
        public ObservableCollection<CanMessageModel> DisplayedMessages =>
            IsPreviewMode ? PreviewMessages : Messages;

        /// <summary>是否处于离线预览模式（退出后恢复实时表格）。</summary>
        public bool IsPreviewMode
        {
            get => _isPreviewMode;
            private set
            {
                if (SetProperty(ref _isPreviewMode, value))
                {
                    RaisePropertyChanged(nameof(DisplayedMessages));
                    RaisePropertyChanged(nameof(PlaybackStatusText));
                    RaisePropertyChanged(nameof(CanExitPreview));
                }
            }
        }

        /// <summary>离线预览是否正在播放。</summary>
        public bool IsPreviewPlaying
        {
            get => _isPreviewPlaying;
            private set
            {
                if (SetProperty(ref _isPreviewPlaying, value))
                {
                    RaisePropertyChanged(nameof(PreviewButtonText));
                    RaisePropertyChanged(nameof(CanPauseReplay));
                    RaisePropertyChanged(nameof(CanEditReplayFilter));
                    RaisePropertyChanged(nameof(CanStopPreview));
                    RaisePropertyChanged(nameof(CanStartPreview));
                    RaiseReplaySpeedCanExecuteChanged();
                }
            }
        }

        /// <summary>离线预览状态文本（加载/播放/停止/退出）。</summary>
        public string PreviewStatusText
        {
            get => _previewStatusText;
            set
            {
                if (SetProperty(ref _previewStatusText, value))
                    RaisePropertyChanged(nameof(PlaybackStatusText));
            }
        }

        /// <summary>工具栏当前播放状态文本（按模式显示在线回放或离线预览状态）。</summary>
        public string PlaybackStatusText => IsPreviewMode ? PreviewStatusText : TraceReplayStatusText;

        /// <summary>预览按钮文本（播放中显示 Stop Preview）。</summary>
        public string PreviewButtonText => IsPreviewPlaying ? "Stop Preview" : "Preview Trace";

        /// <summary>是否可以开始预览（在线回放中或预览播放中不可开始）。</summary>
        public bool CanStartPreview => !IsPreviewPlaying && !IsReplayPlaying;

        /// <summary>是否可以停止预览（仅预览播放中可用）。</summary>
        public bool CanStopPreview => IsPreviewPlaying;

        /// <summary>是否可以退出预览模式（预览播放中会先停止再退出）。</summary>
        public bool CanExitPreview => IsPreviewMode;

        #endregion

        /// <summary>加载 Trace 文件（供回放使用）。</summary>
        private async Task LoadTraceAsync()
        {
            if (_replayService == null)
            {
                TraceReplayStatusText = "Replay: 服务不可用";
                LogWarn("[CAN] Trace 回放服务未注册，无法加载文件");
                return;
            }

            if (_replayService.IsPlaying)
            {
                TraceReplayStatusText = "Replay: 回放中无法加载";
                LogWarn("[CAN] 回放进行中，拒绝加载新的 Trace 文件");
                return;
            }

            var dialog = new OpenFileDialog
            {
                Title = "选择 Trace 文件",
                Filter = "CAN Trace (*.blf;*.asc;*.csv;*.log;*.txt)|*.blf;*.asc;*.csv;*.log;*.txt|所有文件 (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false,
            };

            if (dialog.ShowDialog() != true)
                return;

            try
            {
                int count = await Task.Run(() => _replayService.Load(dialog.FileName));
                TraceReplayStatusText = $"Replay: {Path.GetFileName(dialog.FileName)} ({count} 帧)";
                PreviewStatusText = $"Preview: {Path.GetFileName(dialog.FileName)} ({count} 帧)";
                UpdateReplayProgress();
                LogInfo($"[CAN] 已加载 Trace 用于回放: {dialog.FileName}，帧数={count}");
            }
            catch (Exception ex)
            {
                TraceReplayStatusText = "Replay: 加载失败";
                PreviewStatusText = "Preview: 加载失败";
                LogError(ex, $"[CAN] Trace 加载失败: {ex.Message}");
            }
        }

        /// <summary>开始/停止 Trace 回放。</summary>
        private async Task ToggleReplayAsync()
        {
            if (_replayService == null)
            {
                LogWarn("[CAN] Trace 回放服务未注册，无法回放");
                return;
            }

            // 在线/离线互斥：预览模式（含已停止但仍在预览视图）下不允许启动在线回放
            if (IsPreviewMode)
            {
                TraceReplayStatusText = "Replay: 请先退出离线预览";
                LogWarn("[CAN] 离线预览模式下拒绝启动在线回放");
                return;
            }

            if (_replayService.IsPlaying)
            {
                _replayStopRequested = true;
                await _replayService.StopAsync();
                IsReplayPlaying = false;
                IsReplayPaused = false;
                UpdateReplayProgress();
                TraceReplayStatusText =
                    $"Replay: 已停止 {_replayService.CurrentLoopPlayedFrames}/{_replayService.TotalFrames}";
                LogInfo($"[CAN] Trace 回放停止: {_replayService.PlayedFrames}/{_replayService.TotalFrames}");
                return;
            }

            if (!_replayService.IsLoaded)
            {
                await LoadTraceAsync();
                if (!_replayService.IsLoaded)
                    return;
            }

            if (!IsBusOn)
            {
                TraceReplayStatusText = "Replay: 请先打开总线";
                LogWarn("[CAN] Trace 回放需要总线处于打开状态");
                return;
            }

            if (!TryBuildReplayIdFilter(out var idFilter, out string? filterError))
            {
                TraceReplayStatusText = $"Replay: {filterError}";
                LogWarn($"[CAN] Trace 回放 ID 过滤无效: {filterError}");
                return;
            }

            try
            {
                int channel = _canManager.GetConnectedChannel();
                var options = new CanTraceReplayOptions(
                    ParseReplaySpeed(_selectedReplaySpeed),
                    _isReplayLoop,
                    channel >= 0 ? channel : null,
                    ParseReplayChannelFilter(),
                    idFilter);

                _replayService.Start(options);
                _replayStopRequested = false;
                IsReplayPlaying = true;
                IsReplayPaused = false;
                UpdateReplayProgress();

                int skipped = _replayService.LoadedFrames - _replayService.TotalFrames;
                string filterNote = skipped > 0 ? $"（过滤 {skipped} 帧）" : string.Empty;
                TraceReplayStatusText =
                    $"Replay: 回放中 0/{_replayService.TotalFrames}{filterNote}";
                LogInfo(
                    $"[CAN] Trace 回放开始: {_replayService.TotalFrames} 帧" +
                    (skipped > 0 ? $"，过滤掉 {skipped} 帧" : string.Empty) +
                    $"，倍速={options.SpeedFactor}，循环={options.Loop}");
            }
            catch (Exception ex)
            {
                IsReplayPlaying = false;
                TraceReplayStatusText = ex is InvalidOperationException
                    ? $"Replay: {ex.Message}"
                    : "Replay: 启动失败";
                LogError(ex, $"[CAN] Trace 回放启动失败: {ex.Message}");
            }
        }

        /// <summary>暂停/继续回放（在线回放与离线预览共用）。</summary>
        private void TogglePauseReplay()
        {
            if (_replayService is not { IsPlaying: true } replay)
                return;

            bool resuming = replay.IsPaused;
            if (resuming)
            {
                replay.Resume();
                IsReplayPaused = false;
            }
            else
            {
                replay.Pause();
                IsReplayPaused = true;
            }

            UpdateReplayProgress();

            string prefix = IsPreviewMode ? "Preview: " : "Replay: ";
            string state = resuming
                ? (IsPreviewMode ? "预览中" : "回放中")
                : "已暂停";
            string text = $"{prefix}{state} {replay.CurrentLoopPlayedFrames}/{replay.TotalFrames}";

            if (IsPreviewMode)
                PreviewStatusText = text;
            else
                TraceReplayStatusText = text;
        }

        /// <summary>解析通道过滤：null 表示「全部」。</summary>
        private int? ParseReplayChannelFilter()
        {
            string? text = _selectedReplayChannelFilter;
            if (string.IsNullOrWhiteSpace(text) || text == "全部")
                return null;

            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int channel)
                ? Math.Clamp(channel, 0, 31)
                : null;
        }

        /// <summary>
        /// 解析 CAN ID 过滤文本：十六进制、逗号/空格/分号分隔，可带 0x 前缀。
        /// 空文本返回 null（不过滤）；存在非法 token 时返回 false。
        /// </summary>
        private bool TryBuildReplayIdFilter(out HashSet<uint>? idFilter, out string? error)
        {
            idFilter = null;
            error = null;

            string text = _replayIdFilterText?.Trim() ?? string.Empty;
            if (text.Length == 0)
                return true;

            string[] tokens = text.Split(
                new[] { ',', ';', ' ', '\t', '\r', '\n' },
                StringSplitOptions.RemoveEmptyEntries);

            var ids = new HashSet<uint>();
            foreach (string token in tokens)
            {
                string hex = token.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    ? token[2..]
                    : token;

                if (!uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint id)
                    || id > 0x1FFFFFFF)
                {
                    error = $"ID 过滤值无效：{token}";
                    return false;
                }

                ids.Add(id);
            }

            if (ids.Count > 0)
                idFilter = ids;

            return true;
        }

        /// <summary>刷新回放进度（基于当前循环已发送帧数）。</summary>
        private void UpdateReplayProgress()
        {
            if (_replayService == null)
            {
                ReplayProgress = 0;
                ReplayProgressText = "0/0";
                return;
            }

            int total = _replayService.TotalFrames;
            int current = total > 0
                ? Math.Clamp(_replayService.CurrentLoopPlayedFrames, 0, total)
                : 0;
            double percent = total > 0 ? current * 100.0 / total : 0;

            ReplayProgress = percent;
            ReplayProgressText = $"{current}/{total} ({percent:0}%)";
        }

        private static double ParseReplaySpeed(string? text)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                string value = text.Trim().TrimEnd('x', 'X');
                if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double speed)
                    && speed > 0
                    && !double.IsInfinity(speed))
                {
                    return speed;
                }
            }

            return 1.0;
        }

        /// <summary>回放线程收尾回调：切回 UI 线程刷新状态。</summary>
        private void OnReplayStopped(object? sender, EventArgs e)
        {
            UiDispatcher.TryBeginInvoke(() =>
            {
                // 收尾回调可能晚于 Destroy（服务已释放），异常不得逃逸到 Dispatcher 线程
                try
                {
                bool wasPreview = IsPreviewMode;
                IsReplayPlaying = false;
                IsPreviewPlaying = false;
                IsReplayPaused = false;
                UpdateReplayProgress();

                if (_replayService == null)
                    return;

                string result = _replayStopRequested ? "已停止" : "完成";
                string tail = _replayService.FailedFrames > 0
                    ? $"（失败 {_replayService.FailedFrames}）"
                    : string.Empty;

                if (wasPreview)
                {
                    // 停止后保留已渲染行；最后一批在途帧落表后关闭批量定时器
                    FlushPreviewMessages();
                    StopPreviewTimer();
                    PreviewStatusText =
                        $"Preview: {result} {_replayService.CurrentLoopPlayedFrames}/{_replayService.TotalFrames}{tail}";
                }
                else
                {
                    TraceReplayStatusText =
                        $"Replay: {result} {_replayService.CurrentLoopPlayedFrames}/{_replayService.TotalFrames}{tail}";
                }
                }
                catch (Exception ex)
                {
                    LogWarn($"[CAN] 回放收尾状态刷新失败: {ex.Message}");
                }
            }, DispatcherPriority.Background);
        }

        #region 离线预览

        /// <summary>开始/停止离线预览（不要求总线打开，绝不发送报文）。</summary>
        private async Task TogglePreviewAsync()
        {
            if (_replayService == null)
            {
                PreviewStatusText = "Preview: 服务不可用";
                LogWarn("[CAN] Trace 回放服务未注册，无法离线预览");
                return;
            }

            if (IsPreviewPlaying)
            {
                await StopPreviewAsync();
                return;
            }

            // 在线/离线互斥：在线回放进行中不允许启动预览
            if (IsReplayPlaying)
            {
                PreviewStatusText = "Preview: 请先停止在线回放";
                LogWarn("[CAN] 在线回放进行中，拒绝启动离线预览");
                return;
            }

            // 未加载时先弹出文件选择；用户取消则保持原表格
            if (!_replayService.IsLoaded)
            {
                await LoadTraceAsync();
                if (!_replayService.IsLoaded)
                    return;
            }

            if (!TryBuildReplayIdFilter(out var idFilter, out string? filterError))
            {
                PreviewStatusText = $"Preview: {filterError}";
                LogWarn($"[CAN] 离线预览 ID 过滤无效: {filterError}");
                return;
            }

            try
            {
                // 每次启动预览都从头渲染，避免与上一轮结果混杂
                PreviewMessages.ClearItemsBatch();
                Interlocked.Exchange(ref _previewBaseUnixUs, 0);

                var options = new CanTraceReplayOptions(
                    ParseReplaySpeed(_selectedReplaySpeed),
                    _isReplayLoop,
                    // 离线预览始终使用记录中的通道，不做通道覆盖
                    ChannelOverride: null,
                    ParseReplayChannelFilter(),
                    idFilter);

                var output = new PreviewReplayOutput(EnqueuePreviewFrame);

                // 先进入预览模式再启动：极短文件可能在 Start 返回前就播放结束，
                // 收尾回调需要凭 IsPreviewMode 判定走预览分支，避免误写在线回放状态。
                _replayStopRequested = false;
                IsPreviewMode = true;
                IsPreviewPlaying = true;
                IsReplayPaused = false;
                StartPreviewTimer();

                _replayService.Start(options, output);

                UpdateReplayProgress();

                int skipped = _replayService.LoadedFrames - _replayService.TotalFrames;
                string filterNote = skipped > 0 ? $"（过滤 {skipped} 帧）" : string.Empty;
                PreviewStatusText = $"Preview: 预览中 0/{_replayService.TotalFrames}{filterNote}";
                LogInfo(
                    $"[CAN] 离线预览开始: {_replayService.TotalFrames} 帧" +
                    (skipped > 0 ? $"，过滤掉 {skipped} 帧" : string.Empty) +
                    $"，倍速={options.SpeedFactor}，循环={options.Loop}");
            }
            catch (Exception ex)
            {
                IsPreviewPlaying = false;
                IsPreviewMode = false;
                StopPreviewTimer();
                PreviewStatusText = ex is InvalidOperationException
                    ? $"Preview: {ex.Message}"
                    : "Preview: 启动失败";
                LogError(ex, $"[CAN] 离线预览启动失败: {ex.Message}");
            }
        }

        /// <summary>停止离线预览（保留已渲染的预览行，停留在预览视图）。</summary>
        private async Task StopPreviewAsync()
        {
            if (_replayService is not { IsPlaying: true })
            {
                IsPreviewPlaying = false;
                return;
            }

            _replayStopRequested = true;
            await _replayService.StopAsync();
            IsPreviewPlaying = false;
            IsReplayPaused = false;
            FlushPreviewMessages();
            StopPreviewTimer();
            UpdateReplayProgress();
            PreviewStatusText =
                $"Preview: 已停止 {_replayService.CurrentLoopPlayedFrames}/{_replayService.TotalFrames}";
            LogInfo($"[CAN] 离线预览停止: {_replayService.PlayedFrames}/{_replayService.TotalFrames}");
        }

        /// <summary>退出离线预览模式，恢复实时报文表格（实时数据不丢失）。</summary>
        private async Task ExitPreviewAsync()
        {
            if (IsPreviewPlaying)
                await StopPreviewAsync();

            FlushPreviewMessages();
            StopPreviewTimer();
            IsPreviewMode = false;
            PreviewStatusText = $"Preview: 已退出（保留 {PreviewMessages.Count} 帧）";
            LogInfo("[CAN] 已退出离线预览，恢复实时报文表格");
        }

        /// <summary>
        /// 预览帧回调（回放后台线程）：把帧转换为表格模型并入队，由 100ms 定时器批量落表。
        /// 不做发送、不写 Trace、不做 J1939 重组，保留记录中的收发方向。
        /// </summary>
        private void EnqueuePreviewFrame(CanTraceFrame frame)
        {
            if (frame == null)
                return;

            // 时间轴原点取本次预览首个输出帧，显示为 T+ 相对时间
            long baseUs = Interlocked.Read(ref _previewBaseUnixUs);
            if (baseUs == 0)
            {
                Interlocked.CompareExchange(ref _previewBaseUnixUs, frame.UnixTimeUs, 0);
                baseUs = Interlocked.Read(ref _previewBaseUnixUs);
            }

            long relUs = frame.UnixTimeUs - baseUs;
            if (relUs < 0)
                relUs = 0;

            byte[] data = frame.Data ?? Array.Empty<byte>();
            var model = new CanMessageModel
            {
                Timestamp = FormatBusTime(relUs),
                // 预览不做合并：每帧独立一行，计数固定为 1
                Count = 1,
                Identifier = CanMessageFormatter.FormatIdentifier(frame.Id, frame.IsExtended),
                Channel = frame.Channel,
                Direction = frame.Direction,
                FrameFormatDisplay = CanMessageFormatter.FormatFrameFormatDisplay(frame.IsCanFd),
                IdFormat = frame.IsExtended ? CanIdFormat.Extended : CanIdFormat.Standard,
                Length = data.Length,
                RawData = FormatRawData(data),
                DecodedSignals = frame.DecodedSignals ?? string.Empty,
                Countdown = string.Empty,
                BrsDisplay = frame.BitRateSwitch ? "1" : "—",
                LastUpdated = DateTime.Now,
            };

            // 队列软上限：极端情况下（UI 线程长时间阻塞）丢弃最旧帧，避免内存无限增长
            while (_previewQueue.Count >= MaxMessages && _previewQueue.TryDequeue(out _))
            {
            }

            _previewQueue.Enqueue(model);
        }

        /// <summary>预览批量刷新（100ms 定时器在 UI 线程调用）：落表并按上限裁剪最旧行。</summary>
        private void FlushPreviewMessages()
        {
            if (!_previewQueue.IsEmpty)
            {
                var batch = new List<CanMessageModel>(_previewQueue.Count);
                while (_previewQueue.TryDequeue(out var model))
                {
                    batch.Add(model);
                }

                if (batch.Count > 0)
                {
                    PreviewMessages.AddRange(batch);

                    int overflow = PreviewMessages.Count - MaxMessages;
                    if (overflow > 0)
                        PreviewMessages.RemoveRangeBatch(overflow);
                }
            }

            if (IsPreviewPlaying)
                UpdateReplayProgress();
        }

        private void StartPreviewTimer()
        {
            if (_previewTimer != null)
                return;

            _previewTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(BatchIntervalMs)
            };
            _previewTimer.Tick += (_, _) => FlushPreviewMessages();
            _previewTimer.Start();
        }

        private void StopPreviewTimer()
        {
            if (_previewTimer == null)
                return;

            _previewTimer.Stop();
            _previewTimer = null;
        }

        #endregion

        /// <summary>加载 DBC 文件（解析在后台线程执行，避免大文件卡 UI）。</summary>
        private async Task LoadDbcAsync()
        {
            if (_dbcService == null)
            {
                DbcStatusText = "DBC: 服务不可用";
                LogWarn("[CAN] DBC 解码服务未注册，无法加载 DBC");
                return;
            }

            var dialog = new OpenFileDialog
            {
                Title = "选择 DBC 文件",
                Filter = "DBC 文件 (*.dbc)|*.dbc|所有文件 (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false,
            };

            if (dialog.ShowDialog() != true)
                return;

            try
            {
                var database = await Task.Run(() => _dbcService.Load(dialog.FileName));
                DbcStatusText = $"DBC: {Path.GetFileName(dialog.FileName)} ({database.FrameCount} 帧)";
                LogInfo($"[CAN] 已加载 DBC: {dialog.FileName}，帧数={database.FrameCount}");
            }
            catch (DbcFormatException ex)
            {
                DbcStatusText = "DBC: 格式无效";
                LogError($"[CAN] DBC 格式错误: {ex.Message}");
            }
            catch (Exception ex)
            {
                DbcStatusText = "DBC: 加载失败";
                LogError(ex, $"[CAN] DBC 加载失败: {ex.Message}");
            }
        }

        /// <summary>清除已加载的 DBC（报文列表保留既有解码文本）。</summary>
        private void ClearDbc()
        {
            _dbcService?.Clear();
            DbcStatusText = "DBC: 未加载";

            // DBC 解码文本在报文到达时已缓存进行模型；清空 DBC 需同步清理历史行，
            // 否则已停止更新的 ID 会继续显示旧解码结果（J1939 协议标注同样位于该字段，一并清除）。
            ClearDecodedSignals(Messages);
            ClearDecodedSignals(PreviewMessages);

            LogInfo("[CAN] DBC 已清除");
        }

        /// <summary>清空指定报文集合中已缓存的解码文本（不发通知删除行，仅逐行置空）。</summary>
        private static void ClearDecodedSignals(IEnumerable<CanMessageModel> messages)
        {
            foreach (var message in messages)
                message.DecodedSignals = string.Empty;
        }

        /// <summary>开始/停止 Trace 录制。</summary>
        private async Task ToggleRecordingAsync()
        {
            if (_traceRecorder == null)
            {
                LogWarn("[CAN] Trace 录制服务未注册，无法录制");
                return;
            }

            if (_traceRecorder.IsRecording)
            {
                // 立即回滚 UI 状态：StopAsync 期间统计定时器可能并发触发 UpdateTraceStatus，
                // 若此时仍为 true，会被误判为"后台异常停止"而重复收尾。
                IsRecording = false;
                var stats = await _traceRecorder.StopAsync();

                if (stats.HasError)
                {
                    TraceStatusText = "Trace: 已停止（写入异常）";
                    LogError(stats.Error!, $"[CAN] Trace 录制写入异常: {stats.Error!.Message}");
                }
                else
                {
                    TraceStatusText = $"Trace: 已保存 {stats.RecordedCount} 帧 → {Path.GetFileName(stats.FilePath ?? string.Empty)}";
                    LogInfo($"[CAN] Trace 录制停止: {stats.RecordedCount} 帧，丢弃 {stats.DroppedCount}，文件={stats.FilePath}");
                }
                return;
            }

            var dialog = new SaveFileDialog
            {
                Title = "保存 CAN Trace",
                Filter = "CSV 文件 (*.csv)|*.csv|Vector ASC (*.asc)|*.asc|Vector BLF (*.blf)|*.blf|Candump 日志 (*.log)|*.log",
                FileName = $"can_trace_{DateTime.Now:yyyyMMdd_HHmmss}.csv",
                DefaultExt = ".csv",
                AddExtension = true,
                OverwritePrompt = true,
            };

            if (dialog.ShowDialog() != true)
                return;

            try
            {
                var format = CanTraceFormatDetector.FromPath(dialog.FileName);
                _traceRecorder.Start(dialog.FileName, format);
                IsRecording = true;
                TraceStatusText = "Trace: 录制中 0 帧";
                LogInfo($"[CAN] Trace 录制开始: {dialog.FileName} ({format})");
            }
            catch (Exception ex)
            {
                IsRecording = false;
                TraceStatusText = "Trace: 启动失败";
                LogError(ex, $"[CAN] Trace 录制启动失败: {ex.Message}");
            }
        }

        /// <summary>解码单帧；未加载 DBC 时返回空串（热路径零分配）。</summary>
        private string DecodeSignals(CanMessage message)
        {
            if (_dbcService?.Database == null)
                return string.Empty;

            try
            {
                var signals = _dbcService.Decode(message);
                if (signals.Count == 0)
                    return string.Empty;

                return string.Join("; ", signals.Select(s => s.ToDisplayString()));
            }
            catch (Exception ex)
            {
                // 单帧解码失败不影响报文接收主链路（DBC 为只读，重复失败概率极低）
                LogWarn($"[CAN] DBC 解码失败 ID=0x{message.Id:X}: {ex.Message}");
                return string.Empty;
            }
        }

        /// <summary>刷新录制状态文本（由现有 2 秒统计定时器调用，避免额外定时器）。</summary>
        private void UpdateTraceStatus()
        {
            if (IsRecording && _traceRecorder is { IsRecording: false })
            {
                // 后台写盘循环异常结束会自行回到空闲态；UI 必须同步回滚，
                // 否则会长期显示"录制中 N 帧"（假录制），且 Enqueue 持续丢弃。
                IsRecording = false;
                TraceStatusText = "Trace: 录制异常已停止";
                LogWarn("[CAN] Trace 录制因写入异常在后台停止");
                _ = FinalizeFaultedRecordingAsync();
            }
            else if (_traceRecorder is { IsRecording: true } recorder)
            {
                string dropped = recorder.DroppedCount > 0 ? $"（丢弃 {recorder.DroppedCount}）" : string.Empty;
                TraceStatusText = $"Trace: 录制中 {recorder.RecordedCount} 帧{dropped}";
            }

            if (_replayService is { IsLoaded: true })
                UpdateReplayProgress();

            if (_replayService is { IsPlaying: true } replay)
            {
                int total = replay.TotalFrames;
                int current = total > 0 ? Math.Clamp(replay.CurrentLoopPlayedFrames, 0, total) : 0;
                string paused = replay.IsPaused ? "（暂停）" : string.Empty;

                if (IsPreviewMode)
                    PreviewStatusText = $"Preview: 预览中 {current}/{total}{paused}";
                else
                    TraceReplayStatusText = $"Replay: 回放中 {current}/{total}{paused}";
            }
        }

        /// <summary>后台写盘异常后的收尾：释放记录器资源并把具体错误回显到状态栏/日志。</summary>
        private async Task FinalizeFaultedRecordingAsync()
        {
            if (_traceRecorder == null)
                return;

            try
            {
                var stats = await _traceRecorder.StopAsync();
                if (stats.HasError)
                {
                    TraceStatusText = $"Trace: 录制异常已停止（{stats.RecordedCount} 帧）";
                    LogError(stats.Error!, $"[CAN] Trace 录制写入异常: {stats.Error!.Message}");
                }
            }
            catch (Exception ex)
            {
                LogWarn($"[CAN] Trace 异常收尾失败: {ex.Message}");
            }
        }

        #endregion

        #region J1939 TP 重组统计

        /// <summary>本次总线会话内成功重组完成的多帧消息数。</summary>
        public long J1939CompletedCount
        {
            get => _j1939CompletedCount;
            private set => SetProperty(ref _j1939CompletedCount, value);
        }

        /// <summary>本次总线会话内因序号错误/超时/中止而丢弃的消息数。</summary>
        public long J1939AbortedCount
        {
            get => _j1939AbortedCount;
            private set => SetProperty(ref _j1939AbortedCount, value);
        }

        /// <summary>当前进行中的 J1939 TP 重组会话数。</summary>
        public int J1939ActiveSessionCount
        {
            get => _j1939ActiveSessionCount;
            private set => SetProperty(ref _j1939ActiveSessionCount, value);
        }

        /// <summary>J1939 重组状态文本（完成/中止/进行中会话），未注入重组器时显示"未启用"。</summary>
        public string J1939StatusText
        {
            get => _j1939StatusText;
            private set => SetProperty(ref _j1939StatusText, value);
        }

        #endregion

        #region 报文监控

        /// <summary>CAN 报文列表（数据源），使用批量通知集合减少 UI 刷新频率</summary>
        public BatchObservableCollection<CanMessageModel> Messages { get; } = new();

        /// <summary>
        /// 统计栏总线配置摘要：当前 CAN 波特率 + CAN/CAN FD 模式，并显式以 "TX:" 前缀标注发送 ID 格式
        /// （标准/扩展），避免把"发送侧帧格式"误读为"总线连接配置"。
        /// 配置变更时由相关 setter 主动通知。
        /// </summary>
        public string BusConfigText
        {
            get
            {
                var baudText = SelectedCanBaudrate != null
                    ? $"{SelectedCanBaudrate.RealValue} bit/s"
                    : $"{StatPlaceholder} bit/s";
                var modeText = CanfdSupported ? "CanFd ISO" : "CAN";
                var frameText = SendIsExtended ? "Extended Frame" : "Standard Frame";
                return $"{baudText} {modeText} | TX: {frameText}";
            }
        }

        /// <summary>
        /// 当前通道 CAN 总线负载率（0.0~100.0，百分数值不带 % 号）。
        /// -1 表示不支持或未连接（NullCanService 恒为 -1；硬件查询失败亦降级为 -1）。
        /// 由总线统计定时器（2 秒周期）经 <see cref="QueryBusLoadAsync"/> 异步刷新；
        /// setter 公开以支持单元测试直接赋值。
        /// </summary>
        public double BusLoad
        {
            get => _busLoad;
            set
            {
                if (SetProperty(ref _busLoad, value))
                {
                    // 派生文本属性联动通知（BusLoadText 由 BusLoad 计算得出）
                    RaisePropertyChanged(nameof(BusLoadText));
                }
            }
        }

        /// <summary>
        /// 总线负载率显示文本（仅数值，单位 % 固定在视图层与 msg/s 同模式）：
        /// 有效值格式化为 "xx.x"，-1（不支持/未连接）显示 "--"。
        /// </summary>
        public string BusLoadText => BusLoad < 0 ? StatPlaceholder : $"{BusLoad:F1}";

        /// <summary>
        /// 自本次连接起累计收到的总线错误帧数（硬件级 ACK/位填充/CRC 等错误事件，
        /// 与 TOSUN 官方工具的 ACK_error 计数行同语义）。-1 表示未连接/不支持。
        /// 与总线统计同周期 2s 轮询刷新。
        /// </summary>
        public long ErrorFrameCount
        {
            get => _errorFrameCount;
            private set
            {
                if (SetProperty(ref _errorFrameCount, value))
                {
                    RaisePropertyChanged(nameof(ErrorFrameText));
                }
            }
        }

        /// <summary>错误帧计数显示文本：-1 显示占位符，否则为累计数值。</summary>
        public string ErrorFrameText => ErrorFrameCount < 0 ? StatPlaceholder : ErrorFrameCount.ToString();

        /// <summary>
        /// 当前通道控制器状态（来自 <see cref="CanCapabilities.BusState"/> 能力位）。
        /// 不支持/未连接时为 <see cref="CanBusState.Unknown"/>。
        /// </summary>
        public CanBusState BusState
        {
            get => _busState;
            private set
            {
                if (SetProperty(ref _busState, value))
                    RaisePropertyChanged(nameof(BusStateText));
            }
        }

        /// <summary>控制器状态显示文本：Unknown 显示 "--"，其余为 Active/Warning/Passive/BusOff。</summary>
        public string BusStateText => _busState switch
        {
            CanBusState.ErrorActive => "Active",
            CanBusState.ErrorWarning => "Warning",
            CanBusState.ErrorPassive => "Passive",
            CanBusState.BusOff => "BusOff",
            _ => StatPlaceholder,
        };

        /// <summary>
        /// 错误计数器快照（TEC/REC），来自 <see cref="CanCapabilities.ErrorCounters"/> 能力位。
        /// 不支持/未连接为 <c>null</c>。
        /// </summary>
        public CanErrorCounters? ErrorCounters
        {
            get => _errorCounters;
            private set
            {
                if (SetProperty(ref _errorCounters, value))
                    RaisePropertyChanged(nameof(ErrorCountersText));
            }
        }

        /// <summary>错误计数器显示文本："TEC/REC"，未知项显示 "--"；整体不可用时显示 "--"。</summary>
        public string ErrorCountersText => _errorCounters is { } c
            ? $"{(c.Tec?.ToString() ?? StatPlaceholder)}/{(c.Rec?.ToString() ?? StatPlaceholder)}"
            : StatPlaceholder;

        /// <summary>
        /// 最近一次结构化总线错误的显示文本（P2-3）：子类型（ACK/CRC/位错误…）+ 可选 TX 方向，
        /// 首次出现后附带本次连接累计次数；无错误或未连接时显示 "--"。
        /// </summary>
        public string LastBusErrorText
        {
            get => _lastBusErrorText;
            private set => SetProperty(ref _lastBusErrorText, value);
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

        #endregion

        #region 报文发送属性

        /// <summary>发送报文 ID</summary>
        public string SendId
        {
            get => _sendId;
            set
            {
                if (SetProperty(ref _sendId, value)
                    && !SendIsExtended
                    && ParseHexId(value) > 0x7FF)
                {
                    // ID 超过 11 位范围时自动切到扩展帧，避免"输入合法但标准帧无法发送"
                    SetProperty(ref _sendIsExtended, true, nameof(SendIsExtended));
                    RaisePropertyChanged(nameof(BusConfigText));
                }
            }
        }

        /// <summary>
        /// 发送帧是否使用 29 位扩展标识符（false = 11 位标准帧）。
        /// 直接传递给驱动层（Kvaser canMSG_EXT / TOSUN FIsExt），不再按 ID 数值推断，
        /// 因此支持低 ID 扩展帧（例如 0x100 的 29 位帧）。
        /// </summary>
        public bool SendIsExtended
        {
            get => _sendIsExtended;
            set
            {
                if (value == _sendIsExtended)
                    return;

                // 标准帧不允许超过 0x7FF；拒绝切换并通知 UI 回弹勾选状态
                if (!value && ParseHexId(SendId) > 0x7FF)
                {
                    LogWarn("[CAN] 当前 CanId 超过 0x7FF，不能切换为标准帧");
                    RaisePropertyChanged(nameof(SendIsExtended));
                    return;
                }

                if (SetProperty(ref _sendIsExtended, value))
                    RaisePropertyChanged(nameof(BusConfigText));
            }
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
                    RaisePropertyChanged(nameof(CanSendEnabled));
                    NotifySendCommandState();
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
            set
            {
                if (SetProperty(ref _sendChannel, value))
                {
                    RaisePropertyChanged(nameof(CanSendEnabled));
                    NotifySendCommandState();
                }
            }
        }

        /// <summary>发送周期(ms)。运行中修改会即时重启周期循环（新间隔生效），无需取消重勾。</summary>
        public string SendPeriod
        {
            get => _sendPeriod;
            set
            {
                if (!SetProperty(ref _sendPeriod, value))
                    return;
                // 运行中改周期：停掉旧循环、用当前值重启，使新间隔即时生效。
                // fire-and-forget 必须经由带异常观察的安全包装，否则异常会成为未观察任务异常。
                if (IsPeriodicRunning)
                    _ = SafeRestartPeriodicAsync();
            }
        }

        /// <summary>
        /// 周期发送复选框状态（可写，<b>TwoWay</b> 绑定）。
        /// 用户勾选/取消 → setter 启停周期循环；VM 程序化修改（如总线断开）同样走此路径。
        /// <para>
        /// <b>根因修复</b>：此前用只读派生 + Checked/Unchecked 命令事件，VM 端
        /// <c>RaisePropertyChanged</c> 会反向触发 CheckBox 的 Checked/Unchecked 路由事件 →
        /// 命令 → 再进 Start/Stop，形成"停→通知→停…"回环，切换周期时界面卡死。
        /// 改为 TwoWay 绑定 + 可写 setter 后，WPF 仅在<b>用户操作控件</b>时回调本 setter，
        /// VM 程序化改值只推送 UI、不会回触发 setter，回环从根上消除；命令事件一并移除。
        /// </para>
        /// </summary>
        public bool IsPeriodicSendChecked
        {
            get => _isPeriodicSendChecked;
            set
            {
                if (!SetProperty(ref _isPeriodicSendChecked, value))
                    return;

                // TwoWay 绑定：用户勾选/取消（UI→VM）或 VM 程序化改值（如 IsBusOn 断开置 false）进入此 setter。
                // VM 改值后 WPF 仅推送 UI、不回调本 setter，故无事件回环（Checked/Unchecked 命令已移除）。
                if (value)
                {
                    // B2：周期运行只在“周期发送”模式下有意义；程序化勾选时先对齐模式。
                    if (_sendMode != CanSendMode.Periodic)
                        SendMode = CanSendMode.Periodic;

                    // 启动是异步的（驱动层调度），失败/总线未开时由 StartPeriodicAsync 回滚勾选态；
                    // 必须经安全包装，避免 fire-and-forget 异常成为未观察任务异常。
                    _ = SafeStartPeriodicAsync();
                }
                else
                {
                    StopPeriodic();
                }
            }
        }

        /// <summary>
        /// 发送面板模式（单选）：单次发送 / 周期发送。
        /// 周期模式仅表示“将要/正在周期发送”，实际启停由 <see cref="IsPeriodicSendChecked"/> 控制。
        /// </summary>
        public CanSendMode SendMode
        {
            get => _sendMode;
            set
            {
                if (_sendMode == value)
                    return;

                // 约束：周期运行中禁止切换到单次发送。
                // UI 侧下拉框整体禁用；此处兜底，并通过 SendMode 变更通知让 TwoWay 绑定回弹。
                if (value == CanSendMode.Single && _isPeriodicRunning)
                {
                    LogWarn("[CAN] 周期发送运行中，禁止切换为单次发送；请先取消“周期运行”");
                    RaisePropertyChanged(nameof(SendMode));
                    RaisePropertyChanged(nameof(IsSingleSendMode));
                    RaisePropertyChanged(nameof(IsPeriodicSendMode));
                    return;
                }

                _sendMode = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(IsSingleSendMode));
                RaisePropertyChanged(nameof(IsPeriodicSendMode));
            }
        }

        /// <summary>“单次发送”单选项是否选中（TwoWay，供 RadioButton 绑定）。</summary>
        public bool IsSingleSendMode
        {
            get => _sendMode == CanSendMode.Single;
            set
            {
                if (value)
                    SendMode = CanSendMode.Single;
            }
        }

        /// <summary>“周期发送”单选项是否选中（TwoWay，供 RadioButton 绑定）。</summary>
        public bool IsPeriodicSendMode
        {
            get => _sendMode == CanSendMode.Periodic;
            set
            {
                if (value)
                    SendMode = CanSendMode.Periodic;
            }
        }

        /// <summary>发送模式下拉框是否可用：周期运行中禁止切换，先取消“周期运行”。</summary>
        public bool CanSelectSingleMode => !IsPeriodicRunning;

        /// <summary>帧格式：经典 CAN / CAN FD（标准帧与扩展帧由 IsExtFrame / SendIsExtended 单独表达）</summary>
        public CanFrameFormat SendFrameFormat
        {
            get => _sendFrameFormat;
            set
            {
                if (SetProperty(ref _sendFrameFormat, value))
                {
                    // 先修正越界的 DLC 值，再替换选项集合，避免 ComboBox 选中项丢失
                    // 切换到 CAN 时，若当前 DLC > 8 则重置为 8
                    if (value == CanFrameFormat.CAN && int.TryParse(_sendDlc, out int dlc) && dlc > 8)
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
            set
            {
                // 增量回写（格子编辑/DLC 重建）期间跳过全量重建，避免焦点丢失与重复删除单元格
                if (SetProperty(ref _sendData, value) && !_isSyncingData)
                    RefreshDataGrid();
            }
        }

        /// <summary>发送数据 8x8 字节矩阵（SendData 的栅格可视化，随 DLC 动态启停格子）。</summary>
        public ObservableCollection<CanDataRow> SendDataRows { get; } = new();

        /// <summary>
        /// 根据当前 SendData 与 DLC 重建 8x8 字节栅格：
        /// 8 行 x 8 列 = 64 字节，序号 r*8+c 即 byte[] 下标；下标 &lt; SendDataMaxBytes 的格子活跃可编辑，其余置灰。
        /// </summary>
        private void RefreshDataGrid()
        {
            var bytes = string.IsNullOrWhiteSpace(SendData)
                ? Array.Empty<byte>()
                : ParseHexData(SendData);
            var maxBytes = SendDataMaxBytes;

            // 置重入标志：重建期间逐一给格子赋初始值，避免每个格子回写 SendData 造成反复重建
            _isSyncingData = true;
            try
            {
                SendDataRows.Clear();
                for (var row = 0; row < 8; row++)
                {
                    var start = row * 8;
                    var cells = new ObservableCollection<CanDataCell>();
                    for (var col = 0; col < 8; col++)
                    {
                        var index = start + col;
                        var active = index < maxBytes;
                        var value = active && index < bytes.Length ? bytes[index] : (byte)0;
                        cells.Add(new CanDataCell(index, OnDataCellChanged)
                        {
                            IsActive = active,
                            Value = active ? value.ToString("X2") : string.Empty
                        });
                    }
                    SendDataRows.Add(new CanDataRow($"Byte {start:D2}-{start + 7:D2}", cells));
                }
            }
            finally
            {
                _isSyncingData = false;
            }
        }

        /// <summary>
        /// 单个字节格子变更 → 增量回写 SendData（byte[index]=新值），
        /// 发送链路仍然读取 SendData 字符串，业务模型零改动。
        /// </summary>
        private void OnDataCellChanged(int index, string value)
        {
            if (_isSyncingData)
                return;

            if (string.IsNullOrWhiteSpace(value))
                return;

            if (!byte.TryParse(value.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
                return;

            var bytes = ParseHexData(SendData);
            if (index < 0 || index >= bytes.Length)
                return;

            bytes[index] = b;
            _isSyncingData = true;
            try
            {
                SendData = string.Join(" ", bytes.Select(x => x.ToString("X2")));
            }
            finally
            {
                _isSyncingData = false;
            }
        }

        /// <summary>帧格式选项（来自 CanFrameFormat 枚举）</summary>
        public ObservableCollection<CanFrameFormat> FrameFormats { get; } = new(Enum.GetValues<CanFrameFormat>());

        /// <summary>DLC 选项（根据帧格式动态生成）</summary>
        public ObservableCollection<string> DlcOptions { get; private set; } = new() { "0", "1", "2", "3", "4", "5", "6", "7", "8" };

        #endregion

        #region 命令

        /// <summary>切换总线状态（开启/关闭）</summary>
        public ICommand ToggleBusCommand { get; }

        /// <summary>是否正在周期发送（驱动层周期任务的状态镜像）</summary>
        public bool IsPeriodicRunning => _isPeriodicRunning;

        /// <summary>
        /// 发送配置（CanId / DLC / 帧类型）是否可编辑：周期发送运行中锁定，需停止后方可修改。
        /// 避免运行期改配置导致某拍发出"改了 ID 但数据仍是旧长度"之类的中间状态帧；
        /// 发送数据（SendData）保持可编辑，运行中实时改数据是合理用法。
        /// </summary>
        public bool IsSendConfigEditable => !IsPeriodicRunning;

        /// <summary>
        /// 工具栏 IsExtFrame 复选框是否可用：总线运行中与周期发送期间均锁定。
        /// 该开关决定驱动层发送帧格式（标准/扩展），与相邻的 Canfd/Brs 工具栏配置保持一致，
        /// Bus On 后禁止切换，避免运行期发送语义漂移。
        /// </summary>
        public bool IsExtFrameEditable => !IsBusOn && !IsPeriodicRunning;

        /// <summary>单次发送当前发送面板中的报文（CanExecute 由 <see cref="CanSendEnabled"/> 决定）。</summary>
        public ICommand SendCommand { get; }

        /// <summary>切换报文发送面板展开/折叠</summary>
        public ICommand ToggleSendPanelCommand { get; }

        /// <summary>打开 TSMaster GUI（仅 TOSUN 驱动下可用）</summary>
        public ICommand OpenTMasterCommand { get; }
        /// <summary>从 TSCAN server 重新读取真实通道映射，覆盖 CanChannels。仅 TOSUN 驱动下可用。</summary>
        public ICommand RefreshTosunMappingsCommand { get; }

        /// <summary>加载 DBC 文件。</summary>
        public ICommand LoadDbcCommand { get; }

        /// <summary>清除已加载的 DBC。</summary>
        public ICommand ClearDbcCommand { get; }

        /// <summary>开始/停止 Trace 录制。</summary>
        public ICommand ToggleRecordingCommand { get; }

        /// <summary>加载 Trace 文件用于回放。</summary>
        public ICommand LoadTraceCommand { get; }

        /// <summary>开始/停止 Trace 回放。</summary>
        public ICommand ToggleReplayCommand { get; }

        /// <summary>暂停/继续 Trace 回放。</summary>
        public ICommand TogglePauseReplayCommand { get; }

        /// <summary>选择回放倍速（右键菜单子项以 0.5x/1x/2x/5x 作为参数传入）。</summary>
        public ICommand SelectReplaySpeedCommand { get; }

        /// <summary>开始/停止离线预览（不发送总线，仅表格按时间轴渲染）。</summary>
        public ICommand TogglePreviewCommand { get; }

        /// <summary>停止离线预览（保留已渲染的预览行）。</summary>
        public ICommand StopPreviewCommand { get; }

        /// <summary>退出离线预览模式，恢复实时报文表格。</summary>
        public ICommand ExitPreviewCommand { get; }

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
                // 清空波特率集合会把 ComboBox 的 SelectedItem 回写为 null，
                // 经 TwoWay 绑定将 CanfdSupported 隐式置 false、BrsEnabled 置 false。
                // 先记录用户原状态，重建列表后恢复，避免"切换驱动后 CAN FD 被静默关闭"。
                bool fdWasEnabled = CanfdSupported;
                bool brsWasEnabled = BrsEnabled;
                string? prevFdBaudName = _selectedCanfdBaudrate?.DisplayName;

                await RefreshChannelsAsync(ct);
                var (stdBaudrates, fdBaudrates) = await Task.Run(() =>
                    (std: _canManager.GetBaudrates(false), fd: _canManager.GetBaudrates(true)), ct);

                CanBaudrates.Clear();
                foreach (var rate in stdBaudrates)
                    CanBaudrates.Add(rate);

                CanfdBaudrates.Clear();
                foreach (var rate in fdBaudrates)
                    CanfdBaudrates.Add(rate);

                // 恢复 CAN FD 选择（优先沿用原 FD 波特率，其次默认 2M）
                if (fdWasEnabled)
                {
                    var fdBaud = (prevFdBaudName != null
                            ? fdBaudrates.FirstOrDefault(r => r.DisplayName == prevFdBaudName)
                            : null)
                        ?? fdBaudrates.FirstOrDefault(r => r.DisplayName == "2M");
                    if (fdBaud != null)
                        SelectedCanfdBaudrate = fdBaud;
                    else
                        CanfdSupported = false; // 新驱动无 FD 波特率选项，无法保持 FD
                }

                // RefreshChannels 先于波特率列表填充执行，SelectedCanChannel 的自动选中
                // 无法找到新硬件的默认波特率；此处显式补充默认选中逻辑。
                TrySelectDefaultBaudrates();

                // 恢复 BRS 用户选择（SelectedCanfdBaudrate 的联动会强制开启 BRS）
                if (fdWasEnabled)
                    BrsEnabled = brsWasEnabled;

                LogInfo($"[CAN] 硬件切换成功: {hardwareType} | 通道数={CanChannels.Count}");

                // 阶段 4：ListenOnly 能力随驱动变化，切换后刷新可用性并清掉不支持的值
                if (!CanUseListenOnly && _isListenOnly)
                {
                    _isListenOnly = false;
                    RaisePropertyChanged(nameof(IsListenOnly));
                }
                RaisePropertyChanged(nameof(CanUseListenOnly));
                RaisePropertyChanged(nameof(CanEditListenOnly));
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

        /// <summary>
        /// 构建驱动下拉项：默认与枚举一致；VIRTUAL 属开发入口，
        /// 仅在 <see cref="DevFeatureFlags.VirtualCanEnabled"/> 开启时暴露，避免生产界面出现未注册驱动。
        /// </summary>
        private static IEnumerable<string> BuildDriverTypeNames()
        {
            var names = Enum.GetNames<CanHardwareType>();
            return DevFeatureFlags.VirtualCanEnabled
                ? names
                : names.Where(name => name != nameof(CanHardwareType.VIRTUAL));
        }

        private static CanHardwareType? ParseHardwareType(string? typeName)
        {
            return typeName?.ToUpperInvariant() switch
            {
                "KVASER" => CanHardwareType.KVASER,
                "TOSUN" => CanHardwareType.TOSUN,
                "VIRTUAL" => CanHardwareType.VIRTUAL,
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

            // 仅在"CAN FD 已启用"时给 FD 波特率默认值。
            // 原实现无条件赋值，而 SelectedCanfdBaudrate 的 setter 会在非空时自动打开 CanfdSupported，
            // 导致"选中通道"这一动作隐式开启 CAN FD（与默认关闭语义冲突）。
            if (CanfdSupported)
            {
                var defaultFdBaud = CanfdBaudrates.FirstOrDefault(r => r.DisplayName == "2M");
                if (defaultFdBaud != null)
                    SelectedCanfdBaudrate = defaultFdBaud;
            }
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
        /// <para>6. StartStatisticsTimer() — 启动 2 秒周期总线统计轮询（负载率/错误帧）</para>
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
                catch (Exception ex)
                {
                    // 断开分支兜底（§14.3 try-catch 全覆盖）：DisconnectBusAsync 体内自吞异常，
                    // 但其 finally（DetachMessageObserver/StopStatisticsTimer）抛出的异常仍会外逸，
                    // 此处记录以保命令体全覆盖；AsyncCommandGuard 为最终兜底
                    LogError(ex, "[CAN] 关闭总线失败");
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
                    // 连接成功后把发送通道对齐到实际连接通道，避免发送面板默认指向未连接通道
                    int connected = _canManager.GetConnectedChannel();
                    if (connected >= 0 && SendChannel != connected)
                        SendChannel = connected;
                    StartStatisticsTimer();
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
                StopStatisticsTimer();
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
        private async Task RefreshChannelsAsync(CancellationToken ct = default)
        {
            try
            {
                var channels = await Task.Run(() => _canManager.GetAvailableChannels(), ct);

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

                    LogDebug($"[CAN] 可用通道数: {channels.Count}，首条: {CanChannels[0].ChannelName}");
                }
                else
                {
                    LogDebug("[CAN] 当前无可用通道（TOSUN：尚未读取真实通道映射；其他驱动：硬件未枚举到）");
                }

                // 发送通道变化后刷新发送按钮可用状态
                RaisePropertyChanged(nameof(CanSendEnabled));
                RaisePropertyChanged(nameof(IsChannelConfigEditable));
                NotifySendCommandState();
            }
            catch (OperationCanceledException)
            {
                // 切换/取消属于正常流程，向上传播由调用方处理，不误报为探测失败
                throw;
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

        private async Task RescanChannelsOnDeviceChangeAsync(bool force = false, CancellationToken ct = default)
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
                    await Task.Delay(HotplugRescanDelayMs, ct);

                // RefreshAvailableChannels 内部强制驱动重初始化/重枚举（Kvaser 重建 CANlib
                // 通道表、TOSUN 重读 server 映射），区别于 GetAvailableChannels 的缓存读取
                var channels = await Task.Run(() => _canManager.RefreshAvailableChannels(), ct);

                ApplyScannedChannels(channels);
            }
            catch (OperationCanceledException)
            {
                // 重扫描被取消属正常停止而非故障，不落 Warn（OCE 处理语义对齐 SafeSwitchHardwareAsync）
                LogInfo("[CAN] 热插拔通道重扫描已取消");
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

                LogInfo($"[CAN] 热插拔重扫描完成，可用通道数: {channels.Count}");
                RaisePropertyChanged(nameof(CanSendEnabled));
                RaisePropertyChanged(nameof(IsChannelConfigEditable));
                NotifySendCommandState();
            });
        }

        /// <summary>
        /// 根据当前 UI 选中值构建 <see cref="CanChannelConfig"/>，传递给驱动层。
        /// <para>调用链：ToggleBusAsync → BuildChannelConfig → CanServiceManager.ConnectChannelDetailedAsync → 驱动 ConnectAsync</para>
        /// <para>参数映射验证（2026-08 全链路审查通过）：</para>
        /// <list type="table">
        /// <listheader><term>Config 字段</term><description>来源 UI 绑定</description></listheader>
        /// <item><term>ChannelNumber</term><description> SelectedCanChannel.ChannelValue → Kvaser:canOpenChannel / TOSUN:tsapp_set_mapping</description></item>
        /// <item><term>Baudrate</term><description> SelectedCanBaudrate.RealValue →（bps，如 500000）→ Kvaser:canSetBusParams（bps → canlib 预置常量） / TOSUN:tsapp_configure_baudrate_can（调用点 Baudrate / 1000.0f 转 kbps）</description></item>
        /// <item><term>FdBaudrate</term><description> SelectedCanfdBaudrate.RealValue →（bps，如 2000000）→ Kvaser:canSetBusParamsFd（bps → canlib 预置 FD 常量） / TOSUN:tsapp_configure_baudrate_canfd（调用点 FdBaudrate / 1000.0f 转 kbps）</description></item>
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
                tosunHardwareChannel: hwCh,
                mode: IsListenOnly ? CanChannelMode.ListenOnly : CanChannelMode.Normal);
        }


        #endregion

        #region 报文观察者

        private void AttachMessageObserver()
        {
            if (_observer != null) return;

            // 新总线会话从干净的 J1939 传输会话开始
            _j1939Reassembler?.Reset();
            RefreshJ1939Statistics();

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
            _batchTimer.Tick += (_, _) =>
            {
                // 重组统计独立于报文队列：队列为空时也要刷新（会话超时后活动会话数会变化）
                RefreshJ1939Statistics();
                FlushMessages();
            };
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

            // 总线会话结束：清空 J1939 重组会话与统计，避免下次打开前展示残留的进行中会话
            _j1939Reassembler?.Reset();
            RefreshJ1939Statistics();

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
                string decodedSignals = DecodeSignals(message);

                // J1939 单帧 PGN 标注（TP.CM/TP.DT 由多帧重组单独处理，不在此标注）
                decodedSignals = J1939FrameAnnotator.AppendAnnotation(decodedSignals, message);

                // J1939 TP.CM/TP.DT 被动重组：完成一条多帧消息时追加一行（原始 TP 帧仍正常显示/录制）
                if (_j1939Reassembler != null
                    && _j1939Reassembler.TryProcess(message, out var j1939Message)
                    && j1939Message != null)
                {
                    EnqueueMessage(MapJ1939ToViewModel(j1939Message));
                }

                // Trace 先入队（异步落盘，不阻塞报文派发线程）；未录制时为空操作
                _traceRecorder?.Enqueue(message, decodedSignals);

                var model = MapToViewModel(message, decodedSignals);
                // TX/RX 分开合并；同 ID 的标准帧与扩展帧也分开，与发送侧乐观插入的键格式一致
                model.MergeKey = $"{message.Channel}|{message.Id:X3}|{(int)message.Direction}|{(message.IsExtended ? "E" : "S")}";

                // TX 方向帧来自驱动回显（Kvaser TXACK / TOSUN FIsTx / Virtual 本地回送），
                // 携带真实总线时间戳；驱动未声明 TxEcho 时 TX 行仍由发送侧乐观插入。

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
        }

        /// <summary>从 J1939 重组器读取统计并刷新 UI 文本（批量刷新定时器在 UI 线程调用）。</summary>
        private void RefreshJ1939Statistics()
        {
            if (_j1939Reassembler == null)
            {
                J1939StatusText = "J1939 TP: 未启用";
                return;
            }

            // 无 TP 流量时也按墙钟清理超时会话，避免"进行中会话数"长期停留在过期值
            _j1939Reassembler.Maintain(CanTime.NowUnixMicroseconds());

            long completed = _j1939Reassembler.CompletedCount;
            long aborted = _j1939Reassembler.AbortedCount;
            int active = _j1939Reassembler.ActiveSessionCount;

            J1939CompletedCount = completed;
            J1939AbortedCount = aborted;
            J1939ActiveSessionCount = active;
            J1939StatusText = $"J1939 TP: 完成 {completed} | 中止 {aborted} | 会话 {active}";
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
            // 取消令牌：随 DetachMessageObserver 取消 _receiveCts。修复 _isFlushing 卡死——
            // 原先将 flushCt 作为 Task.Run 的调度令牌：若它在调度前已被取消，Task.Run 不会执行
            // 操作体，其 finally（复位 _isFlushing）也不运行，标志永久卡 1，后续批量刷新全被跳过。
            // 改为传 CancellationToken.None 保证操作体必然执行，把取消判断下沉到操作体内：
            // 批次已取消立即返回（不调度 UI 写入），finally 必然触发以复位 _isFlushing。
            var flushCt = _receiveCts?.Token ?? CancellationToken.None;
            Task.Run(() =>
            {
                // 在途批次若已被取消，跳过（不调度 UI 写入）；flag 仍由 finally 复位
                if (flushCt.IsCancellationRequested)
                    return;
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
                            existing.FrameFormatDisplay = src.FrameFormatDisplay;
                            existing.IdFormat = src.IdFormat;
                            existing.BrsDisplay = src.BrsDisplay;
                            existing.DecodedSignals = src.DecodedSignals;
                            existing.LastUpdated = DateTime.Now;
                        }

                        // 批量添加，仅触发一次 CollectionChanged 通知
                        if (toAdd.Count > 0)
                        {
                            Messages.AddRange(toAdd);

                            // C-11 修复：批量移除超限消息
                            // H-1：RemoveRangeBatch 为逐条增量 Remove 通知（不再 Reset）——
                            // 报文饱和后每帧都要裁剪，Reset 会令 DataGrid 丢弃行容器全量重建（卡顿）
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
                    }
                }, DispatcherPriority.Background);
                }
                catch (Exception ex)
                {
                    // §4.1 策略①：fire-and-forget 后台批任务必须自带异常观察点，未观察异常会在
                    // GC 终结时上抛 TaskScheduler.UnobservedTaskException——此处捕获记录，任务正常完成
                    LogError(ex, "[CAN] 批量刷新合并去重后台任务异常");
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
                    // 总线关闭清理三件套：IsBusOn=false + DetachObserver + StopStatisticsTimer），
                    // 否则 _statisticsTimer 持续运行泄漏（KeepAlive 页面常驻）。
                    StopStatisticsTimer();

                    // C-12 修复：Faulted 时主动断开硬件通道，停止底层接收循环，
                    // 避免错误帧持续涌入内部队列导致无法恢复。
                    // fire-and-forget：避免在 Dispatcher 线程同步等待硬件断开导致死锁；
                    // 短生命周期收尾任务、无外部取消源，显式传 None（§3.4）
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
                    }, CancellationToken.None);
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
        /// 总线会话时间原点：本次 Bus On 后首帧的进程相对微秒（0 = 尚未建立）。
        /// 接收侧硬时间戳经首帧校准后与发送侧同基准，故此处直接做减法。
        /// </summary>
        private long _busTimeBaseUs;

        /// <summary>
        /// 计算相对总线时间原点的微秒偏移。首帧到达时建立原点；
        /// 位于原点之前的在途帧钳到 0，避免显示负时间。
        /// </summary>
        private long ResolveBusTimeUs(long timestampUs)
        {
            long baseUs = Interlocked.Read(ref _busTimeBaseUs);
            if (baseUs == 0)
            {
                Interlocked.CompareExchange(ref _busTimeBaseUs, timestampUs, 0);
                baseUs = Interlocked.Read(ref _busTimeBaseUs);
            }
            long rel = timestampUs - baseUs;
            return rel < 0 ? 0 : rel;
        }

        /// <summary>格式化总线相对时间为 T+秒.微秒（6 位小数，硬件微秒级精度）</summary>
        private static string FormatBusTime(long relUs)
        {
            long sec = relUs / 1_000_000;
            long rem = relUs % 1_000_000;
            return $"T+{sec}.{rem:000000}";
        }

        /// <summary>格式化原始数据,超过 16 字节时每 16 字节一组换行显示</summary>
        private static string FormatRawData(byte[] data) =>
            CanMessageFormatter.FormatRawData(data);

        private CanMessageModel MapToViewModel(CanMessage message, string decodedSignals = "")
        {
            // 时间列显示"总线相对时间"：以本次总线会话首帧的硬件时间戳为原点（T+0），
            // 后续帧显示相对该原点的硬件时间偏移（微秒级精度），Bus Off/切换硬件后重置。
            // 相比墙钟时间，它能直接体现帧间真实间隔，且不受系统时钟调整影响。
            var ts = FormatBusTime(ResolveBusTimeUs(message.TimestampUs));
            // P1-7：格式化只读数据，直接传内部数组，去掉每帧一次整帧克隆
            var dataHex = FormatRawData(message.Data);
            // 使用驱动提供的显式扩展标志，支持低 ID 扩展帧
            var idStr = CanMessageFormatter.FormatIdentifier(message.Id, message.IsExtended);
            var frameFormatDisplay = CanMessageFormatter.FormatFrameFormatDisplay(message.IsCanFd);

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
                FrameFormatDisplay = frameFormatDisplay,
                IdFormat = message.IsExtended ? CanIdFormat.Extended : CanIdFormat.Standard,
                Length = message.DataLength,
                RawData = dataHex,
                DecodedSignals = decodedSignals,
                Countdown = "",
                BrsDisplay = message.BitRateSwitch ? "1" : "—"
            };
        }

        #endregion

        /// <summary>
        /// 把 J1939 多帧重组结果映射为表格行：标识符列显示 PGN，协议列显示 J1939，
        /// 数据列显示完整负载（可超过 8 字节）；信号列显示源/目标地址与传输方式。
        /// </summary>
        private CanMessageModel MapJ1939ToViewModel(J1939Message message)
        {
            string transport = message.IsBroadcast ? "BAM" : "RTS/CTS";

            var model = new CanMessageModel
            {
                Timestamp = FormatBusTime(ResolveBusTimeUs(message.TimestampUs)),
                Count = 0,
                Identifier = $"PGN 0x{message.Pgn:X4}",
                Channel = message.Channel,
                Direction = message.Direction,
                FrameFormatDisplay = "J1939",
                IdFormat = CanIdFormat.Extended,
                Length = message.Length,
                RawData = FormatRawData(message.Data),
                DecodedSignals = $"SA=0x{message.SourceAddress:X2} DA=0x{message.DestinationAddress:X2} {transport}",
                Countdown = "",
                BrsDisplay = "—",
                MergeKey = $"J1939|{message.Channel}|{message.Pgn:X4}|{message.SourceAddress:X2}|{message.DestinationAddress:X2}|{(int)message.Direction}",
            };

            return model;
        }

        #region 总线统计

        private void StartStatisticsTimer()
        {
            // P2-3：新会话从零开始统计总线错误（文本复位 + 首现日志去重表清空）
            Interlocked.Exchange(ref _busErrorTotal, 0);
            _lastBusError = null;
            Interlocked.Exchange(ref _busErrorUiScheduled, 0);
            lock (_busErrorLogLock) _loggedBusErrorKinds.Clear();
            LastBusErrorText = StatPlaceholder;

            // 幂等：重复 Bus On（如切换硬件后重连）不得叠加多个统计定时器
            _statisticsTimer?.Dispose();

            // 2 秒周期轮询总线负载率与 RX 错误帧数；
            // 统一在后台线程发起、结果经 Query*Async 内部封送 UI，降低 Dispatcher 调度频率。
            _statisticsTimer = new Timer(_ => PollStatistics(), null, 0, 2000);
        }

        /// <summary>
        /// 单次总线统计轮询（Timer 回调）。
        /// 整体异常隔离：Timer 回调中未捕获的异常会在 ThreadPool 上成为未处理异常并终止进程。
        /// </summary>
        private void PollStatistics()
        {
            try
            {
                // 应用关闭时跳过此轮（Dispatcher 已不可用）
                if (!UiDispatcher.CheckAccess() && UiDispatcher.GetSafeDispatcher() == null)
                    return;

                // Trace 状态与总线统计同周期刷新（仅录制中生效，未录制时为空操作）
                UiDispatcher.TryBeginInvoke(UpdateTraceStatus, DispatcherPriority.Background);

                // 同周期轮询总线负载率与错误帧计数：
                // 是否发起查询由驱动能力声明决定（CanCapabilities），不再依赖返回 -1 的隐式约定；
                // 能力位不含对应项时直接置占位态（Text 显示占位符），避免无意义的跨层调用。
                var channel = _canManager.GetConnectedChannel();
                if (channel >= 0)
                {
                    // 驱动层周期任务可能因连续失败/通道失效自动停止：轮询镜像状态并回滚 UI 勾选，
                    // 避免出现"界面显示运行中、实际已停止"的假运行。
                    if (_isPeriodicRunning && !_canManager.IsCyclicActive(channel))
                    {
                        UiDispatcher.TryBeginInvoke(() =>
                        {
                            if (!_isPeriodicRunning) return;
                            RollbackPeriodicUiState();
                            LogWarn("[CAN] 驱动层周期发送已停止（可能连续失败），已取消勾选");
                        }, DispatcherPriority.Background);
                    }
                    var capabilities = _canManager.Capabilities;

                    if (capabilities.Supports(CanCapabilities.BusUsage))
                        _ = QueryBusLoadAsync(channel);
                    else
                        UiDispatcher.TryBeginInvoke(() => BusLoad = -1, DispatcherPriority.Background);

                    if (capabilities.Supports(CanCapabilities.ErrorFrameCount))
                        _ = QueryErrorFrameCountAsync(channel);
                    else
                        UiDispatcher.TryBeginInvoke(() => ErrorFrameCount = -1, DispatcherPriority.Background);

                    if (capabilities.Supports(CanCapabilities.BusState))
                        _ = QueryBusStateAsync(channel);
                    else
                        UiDispatcher.TryBeginInvoke(() => BusState = CanBusState.Unknown, DispatcherPriority.Background);

                    if (capabilities.Supports(CanCapabilities.ErrorCounters))
                        _ = QueryErrorCountersAsync(channel);
                    else
                        UiDispatcher.TryBeginInvoke(() => ErrorCounters = null, DispatcherPriority.Background);
                }
                else
                {
                    UiDispatcher.TryBeginInvoke(() =>
                    {
                        BusLoad = -1;
                        ErrorFrameCount = -1;
                        BusState = CanBusState.Unknown;
                        ErrorCounters = null;
                    }, DispatcherPriority.Background);
                }
            }
            catch (Exception ex)
            {
                LogWarn($"[CAN] 总线统计轮询异常: {ex.Message}");
            }
        }

        /// <summary>
        /// 查询当前通道总线负载率并封送 UI 更新。
        /// 查询失败（如驱动异常）按不支持处理置 -1，不中断总线统计循环（§5.1 分层：异常在此降级不外抛）。
        /// </summary>
        /// <param name="channel">当前连接的通道编号</param>
        private async Task QueryBusLoadAsync(int channel)
        {
            try
            {
                var load = await _canManager.GetBusLoadAsync(channel);
                UiDispatcher.TryBeginInvoke(() => BusLoad = load, DispatcherPriority.Background);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogWarn($"[CAN] 查询总线负载率失败 (Ch{channel}): {ex.Message}");
                UiDispatcher.TryBeginInvoke(() => BusLoad = -1, DispatcherPriority.Background);
            }
        }

        /// <summary>
        /// 查询当前通道累计错误帧数并封送 UI 更新（与总线负载率同周期轮询）。
        /// </summary>
        /// <param name="channel">当前连接的通道编号</param>
        private async Task QueryErrorFrameCountAsync(int channel)
        {
            try
            {
                var count = await _canManager.GetErrorFrameCountAsync(channel);
                UiDispatcher.TryBeginInvoke(() => ErrorFrameCount = count, DispatcherPriority.Background);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogWarn($"[CAN] 查询错误帧计数失败 (Ch{channel}): {ex.Message}");
                UiDispatcher.TryBeginInvoke(() => ErrorFrameCount = -1, DispatcherPriority.Background);
            }
        }

        /// <summary>
        /// 查询当前通道控制器状态并封送 UI 更新（能力位含 <see cref="CanCapabilities.BusState"/> 时）。
        /// </summary>
        /// <param name="channel">当前连接的通道编号</param>
        private async Task QueryBusStateAsync(int channel)
        {
            try
            {
                var state = await _canManager.GetBusStateAsync(channel);
                UiDispatcher.TryBeginInvoke(() => BusState = state, DispatcherPriority.Background);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogWarn($"[CAN] 查询总线状态失败 (Ch{channel}): {ex.Message}");
                UiDispatcher.TryBeginInvoke(() => BusState = CanBusState.Unknown, DispatcherPriority.Background);
            }
        }

        /// <summary>
        /// 查询当前通道 TEC/REC 并封送 UI 更新（能力位含 <see cref="CanCapabilities.ErrorCounters"/> 时）。
        /// </summary>
        /// <param name="channel">当前连接的通道编号</param>
        private async Task QueryErrorCountersAsync(int channel)
        {
            try
            {
                var counters = await _canManager.GetErrorCountersAsync(channel);
                UiDispatcher.TryBeginInvoke(() => ErrorCounters = counters, DispatcherPriority.Background);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogWarn($"[CAN] 查询错误计数器失败 (Ch{channel}): {ex.Message}");
                UiDispatcher.TryBeginInvoke(() => ErrorCounters = null, DispatcherPriority.Background);
            }
        }

        /// <summary>
        /// P2-3：结构化总线错误回调（驱动接收线程）。
        /// <para>
        /// 1. 日志聚合：每种“通道+子类型+方向”每次连接只记一条 Warn；
        ///    持续错误由驱动层 1/256 采样日志承载，避免故障总线刷屏。
        /// 2. UI 合并更新：任意时刻最多一个待执行的 Background 更新，
        ///    执行时读取最新错误与计数——错误风暴不会堆积 Dispatcher 队列，也不会显示过期类型。
        /// </para>
        /// </summary>
        private void OnBusError(object? sender, CanBusError error)
        {
            if (error == null) return;

            long total = Interlocked.Increment(ref _busErrorTotal);
            _lastBusError = error;
            string kindText = FormatBusError(error);

            string logKey = $"{error.Channel}|{(int)error.ErrorFrameKind}|{error.IsTransmitError}";
            bool firstOccurrence;
            lock (_busErrorLogLock)
                firstOccurrence = _loggedBusErrorKinds.Add(logKey);
            if (firstOccurrence)
            {
                LogWarn($"[CAN] 总线错误类型首次出现: {kindText} | Ch={error.Channel} " +
                        $"原始码=0x{error.RawCode:X} 本次连接累计={total}" +
                        (string.IsNullOrEmpty(error.Detail) ? string.Empty : $" 详情={error.Detail}"));
            }

            // 合并更新：已有待执行更新时直接返回，由它读取最新值
            if (Interlocked.Exchange(ref _busErrorUiScheduled, 1) != 0) return;
            UiDispatcher.TryBeginInvoke(() =>
            {
                Interlocked.Exchange(ref _busErrorUiScheduled, 0);
                var latest = _lastBusError;
                if (latest == null) return;

                long currentTotal = Interlocked.Read(ref _busErrorTotal);
                string text = FormatBusError(latest);
                if (currentTotal > 1) text += $" ({currentTotal})";
                LastBusErrorText = text;
            }, DispatcherPriority.Background);
        }

        /// <summary>错误事件显示文本：优先子类型，其次粗粒度类别；发送侧错误追加 "/TX"。</summary>
        private static string FormatBusError(CanBusError error)
        {
            string kindText = error.ErrorFrameKind != CanErrorFrameKind.None
                ? error.ErrorFrameKindText
                : error.Kind switch
                {
                    CanBusErrorKind.ControllerStatus => "控制器状态",
                    CanBusErrorKind.BusOff => "BusOff",
                    CanBusErrorKind.Overflow => "溢出",
                    CanBusErrorKind.ErrorFrame => "错误帧",
                    _ => "未知错误",
                };

            return error.IsTransmitError ? kindText + "/TX" : kindText;
        }

        private void StopStatisticsTimer()
        {
            _statisticsTimer?.Dispose();
            _statisticsTimer = null;
            // 统计停止后负载率/错误帧/总线状态/错误计数器复位为占位态（Text 属性显示 "--"）
            BusLoad = -1;
            ErrorFrameCount = -1;
            BusState = CanBusState.Unknown;
            ErrorCounters = null;
        }

        private void NotifyCommandState() =>
            ((DelegateCommand)ToggleBusCommand).RaiseCanExecuteChanged();

        /// <summary>刷新单次发送命令可用性（CanSendEnabled 变化时调用）。</summary>
        private void NotifySendCommandState()
        {
            if (SendCommand is DelegateCommand command)
                command.RaiseCanExecuteChanged();
        }

        /// <summary>刷新回放倍速命令可用性（回放/预览状态变化时调用）。</summary>
        private void RaiseReplaySpeedCanExecuteChanged()
        {
            if (SelectReplaySpeedCommand is DelegateCommand<string> command)
                command.RaiseCanExecuteChanged();
        }

        /// <summary>发送类控件是否可用：总线已开启、DLC 非 0、有可用通道</summary>
        public bool CanSendEnabled => IsBusOn && !IsListenOnly && SendDlc != "0" && SendChannel.HasValue;
        #endregion

        #region 命令实现

        /// <summary>
        /// 命令体兜底异常处理（AsyncCommandGuard 的 onFailure 回调）：
        /// 记录命令体内未被自身 try-catch 覆盖的异常，保证异常不逃逸到 UI 线程（AGENTS §14.3）。
        /// </summary>
        /// <param name="ex">逃逸到守卫的异常</param>
        private void OnCommandFailure(Exception ex)
        {
            LogError(ex, "[CAN] 命令执行未捕获异常（已由 AsyncCommandGuard 兜底）");
        }

        /// <summary>
        /// 手动发送一帧（周期发送已下沉驱动层，不再经过此方法）。
        /// 返回值表示本帧是否真的发出。
        /// </summary>
        /// <param name="allowTimeoutRetry">
        /// 驱动层发送超时时是否允许重试一次。
        /// </param>
        private async Task<bool> SendMessageAsync(bool allowTimeoutRetry = true)
        {
            if (!IsBusOn)
            {
                LogWarn("[CAN] 总线未开启，无法发送");
                return false;
            }

            // 通道一致性校验：Manager 当前只连接一个通道，向未连接通道发送必然失败，
            // 这里提前拒绝并给出明确日志，避免"发送无反应"的静默失败。
            // connectedChannel < 0 表示底层连接信息暂不可得（如连接/断开切换瞬间），
            // 此时不拦截，交由发送队列/驱动返回真实结果。
            int connectedChannel = _canManager.GetConnectedChannel();
            if (connectedChannel >= 0 && (SendChannel ?? connectedChannel) != connectedChannel)
            {
                LogWarn($"[CAN] 发送通道 Ch{SendChannel} 与已连接通道 Ch{connectedChannel} 不一致，已拒绝发送");
                return false;
            }

            try
            {
                var key = new TxFrameKey(
                    SendChannel ?? 0, SendId, SendDlc, SendData, SendFrameFormat, BrsEnabled, CanfdSupported, SendIsExtended);

                // 组帧缓存：配置未变时复用已解析/已归一化的数据，避免每拍重复 Hex 解析与数组分配；
                // 时间戳不缓存，每拍用当前时间构造 CanMessage，保证 TX 显示时间准确。
                var cache = _txFrameCache;
                if (cache == null || cache.AllowTimeoutRetry != allowTimeoutRetry || cache.Key != key)
                    _txFrameCache = cache = new TxFrameCache(key, allowTimeoutRetry, BuildTxFrame(key));

                if (cache.Frame == null)
                    return false;
                var frame = cache.Frame;

                var message = new CanMessage(
                    timestampUs: CurrentTimestampUs(),
                    channel: frame.Channel,
                    id: frame.Id,
                    data: frame.Data,
                    direction: CanDirectionType.Tx,
                    frameFormat: frame.FrameFormat,
                    isCanFd: frame.IsCanFd,
                    bitRateSwitch: frame.BitRateSwitch,
                    allowTimeoutRetry: allowTimeoutRetry,
                    isExtended: frame.IsExtended);

                // P1-5：手动发送单帧走高优先级，避免被周期帧洪峰按 DropOldest 淘汰
                var success = await _canManager.SendAsync(message, CanSendOptions.HighPriority);

                if (success)
                {
                    // 不逐拍打日志：NLog 规则为 minlevel="Trace"，Info/Debug 都会落盘。
                    // 周期发送已下沉驱动层，这里只处理手动发送的 TX 显示。

                    // 驱动声明 TxEcho 时由回显产生 TX 行（真实发送时刻），避免重复；
                    // 未声明时沿用乐观插入。
                    if (!SupportsTxEcho)
                    {
                        // 将 TX 报文加入 DataGrid 显示队列（复用 FlushMessages 合并去重逻辑）
                        var txModel = MapToViewModel(message, DecodeSignals(message));
                        txModel.MergeKey = $"{message.Channel}|{message.Id:X3}|{(int)message.Direction}|{(message.IsExtended ? "E" : "S")}";
                        EnqueueMessage(txModel);
                    }

                    return true;
                }

                LogWarn("[CAN] 发送失败");
                return false;
            }
            catch (CanServiceException ex)
            {
                LogError($"[CAN] 发送异常: {ex.Message} (错误码={ex.ErrorCode})");
                return false;
            }
            catch (Exception ex)
            {
                LogError($"[CAN] 发送异常: {ex.Message}");
                return false;
            }
        }


        private async Task OpenTMasterAsync()
        {
            if (!IsTosunSelected)
            {
                LogWarn("[TOSUN] 仅 TOSUN 驱动支持打开 TSMaster GUI");
                return;
            }

            // 兜底守卫（命令 CanExecute 已禁用按钮）：运行中改映射会使连接句柄与映射失配
            if (IsBusOn)
            {
                LogWarn("[TOSUN] 总线运行中，无法打开通道映射窗口，请先关闭总线");
                return;
            }

            // 消抖：OpenGuiDebounceMs 窗口内连续点击只响应第一次
            long nowMs = Environment.TickCount64;
            long lastMs = Interlocked.Read(ref _lastOpenGuiClickMs);
            if (nowMs - lastMs < OpenGuiDebounceMs)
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
                    // 走 VM 守卫版切换流程（含断开总线、通道/波特率刷新），
                    // 不直调 Manager——后者只换服务引用并断开通道，会让 IsBusOn 与实际连接状态脱钩
                    await SwitchHardwareAsync(hwType.Value);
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
        /// 修复 P1：使用 CanMappingRefreshResult 结构化结果区分成功/失败/不支持，
        /// 失败时记录警告日志，不静默忽略。
        /// P1-15：RefreshTosunMappings 为同步硬件 IO（TSMaster server 通信），移入后台线程——
        /// server 无响应时不再冻结 UI；await 续体回 UI 线程处理结果。
        /// </summary>
        private async Task RefreshTosunMappingsAsync(CancellationToken ct = default)
        {
            if (!IsTosunSelected)
            {
                LogWarn("[TOSUN] 仅 TOSUN 驱动支持刷新真实通道映射");
                return;
            }

            // 兜底守卫（命令 CanExecute 已禁用按钮）：连接态 server 映射视图滞后且抖动，
            // 重扫会覆盖 _cachedChannels 并经 RefreshChannelsAsync 重建列表，
            // 导致显示通道/波特率/发送通道与硬件实际连接脱钩（同 RescanChannelsOnDeviceChangeAsync 的连接态跳过约定）
            if (IsBusOn)
            {
                LogWarn("[TOSUN] 总线运行中，无法刷新通道映射，请先关闭总线");
                return;
            }

            try
            {
                var result = await Task.Run(() => _canManager.RefreshTosunMappings(), ct);
                switch (result.Status)
                {
                    case CanMappingRefreshStatus.Success:
                        LogInfo($"[TOSUN] 刷新成功，共 {result.ChannelCount} 条映射");
                        await RefreshChannelsAsync(ct);
                        break;
                    case CanMappingRefreshStatus.NotSupported:
                        LogWarn($"[TOSUN] {result.ErrorMessage}");
                        break;
                    case CanMappingRefreshStatus.Failed:
                        LogError($"[TOSUN] 刷新真实映射失败: {result.ErrorMessage}");
                        break;
                }
            }
            catch (Exception ex)
            {
                LogError($"[TOSUN] 刷新真实映射异常: {ex.Message}");
            }
        }

        private async Task StartPeriodicAsync()
        {
            if (!IsBusOn)
            {
                LogWarn("[CAN] 总线未开启，无法启动周期发送");
                SetProperty(ref _isPeriodicSendChecked, false);
                return;
            }

            // 幂等守卫：已在运行时直接返回，避免重复启动。
            if (IsPeriodicRunning)
                return;

            var generation = Interlocked.Increment(ref _periodicGeneration);

            // 通道一致性校验：Manager 同一时刻只连接一个通道，发送通道与之不一致时驱动必然拒绝。
            // 在此显式拒绝并回滚勾选，避免"界面显示运行中、实际从未发出"的假运行。
            int connectedChannel = _canManager.GetConnectedChannel();
            if (connectedChannel >= 0 && SendChannel != connectedChannel)
            {
                LogWarn($"[CAN] 发送通道 Ch{SendChannel} 与已连接通道 Ch{connectedChannel} 不一致，无法启动周期发送");
                SetProperty(ref _isPeriodicSendChecked, false);
                return;
            }

            // 周期下限 10ms：仅拦截非法输入与过快节拍（1ms 无实际总线意义）。
            // 10/20ms 预设直接生效，不再被静默改写为 100ms——0x320 等周期帧在实车即为 10/20ms。
            if (!int.TryParse(SendPeriod, out var periodMs) || periodMs < MinPeriodicIntervalMs)
            {
                LogWarn($"[CAN] 周期无效或过短（<{MinPeriodicIntervalMs}ms），已重置为 {MinPeriodicIntervalMs}ms");
                periodMs = MinPeriodicIntervalMs;
                SendPeriod = MinPeriodicIntervalMs.ToString();
            }

            // 组帧一次，交给驱动层按周期调度；周期运行期间发送配置被锁定，帧快照不会漂移。
            var key = new TxFrameKey(
                SendChannel ?? 0, SendId, SendDlc, SendData, SendFrameFormat, BrsEnabled, CanfdSupported, SendIsExtended);
            var cache = _txFrameCache;
            if (cache == null || cache.AllowTimeoutRetry || cache.Key != key)
                _txFrameCache = cache = new TxFrameCache(key, AllowTimeoutRetry: false, BuildTxFrame(key));

            if (cache.Frame == null)
                return;
            var frame = cache.Frame;

            var message = new CanMessage(
                timestampUs: CurrentTimestampUs(),
                channel: frame.Channel,
                id: frame.Id,
                data: frame.Data,
                direction: CanDirectionType.Tx,
                frameFormat: frame.FrameFormat,
                isCanFd: frame.IsCanFd,
                bitRateSwitch: frame.BitRateSwitch,
                allowTimeoutRetry: false,
                isExtended: frame.IsExtended);

            var started = await _canManager.StartCyclicAsync(message, TimeSpan.FromMilliseconds(periodMs));

            // 启动期间用户已停止/重启：丢弃本次结果，并把刚启动的任务停掉
            if (generation != Volatile.Read(ref _periodicGeneration))
            {
                if (started)
                    _ = StopDriverCyclicAsync(message.Channel);
                return;
            }

            if (!started)
            {
                LogError("[CAN] 驱动层周期发送启动失败（驱动不支持或通道未连接）");
                SetProperty(ref _isPeriodicSendChecked, false);
                return;
            }

            _isPeriodicRunning = true;
            _periodicChannel = message.Channel;

            // 周期帧由驱动层发送：驱动声明 TxEcho 时逐帧回显，界面无需启动记录；
            // 未声明时保留一条 TX 记录表示任务已启动。
            if (!SupportsTxEcho)
            {
                var txModel = MapToViewModel(message);
                txModel.MergeKey = $"{message.Channel}|{message.Id:X3}|{(int)message.Direction}|{(message.IsExtended ? "E" : "S")}";
                EnqueueMessage(txModel);
            }

            RaisePropertyChanged(nameof(IsPeriodicRunning));
            RaisePropertyChanged(nameof(IsSendConfigEditable));
            RaisePropertyChanged(nameof(IsExtFrameEditable));
            RaisePropertyChanged(nameof(CanSelectSingleMode));
            LogInfo($"[CAN] 开始周期触发（驱动层调度） | ID={SendId} 周期={periodMs}ms");
        }

        /// <summary>
        /// 运行中重启周期任务：先等待驱动层停止完成，再用新周期启动，避免停止请求晚到把新任务停掉。
        /// 由 <see cref="SendPeriod"/> setter 在运行态修改周期时调用。
        /// </summary>
        private async Task RestartPeriodicAsync()
        {
            if (_isPeriodicRunning)
            {
                _isPeriodicRunning = false;
                // 必须停止"实际启动的通道"，而不是当前 UI 选中的通道
                await StopDriverCyclicAsync(_periodicChannel ?? SendChannel ?? 0);
                _periodicChannel = null;
                RaisePropertyChanged(nameof(IsPeriodicRunning));
                RaisePropertyChanged(nameof(CanSelectSingleMode));
            }
            await StartPeriodicAsync();
        }

        /// <summary>
        /// 周期启动安全包装：fire-and-forget 入口（复选框/周期变更）统一经此调用。
        /// 捕获命令体外的异常并回滚勾选态，避免未观察任务异常与"界面勾选但未运行"。
        /// </summary>
        private async Task SafeStartPeriodicAsync()
        {
            try
            {
                await StartPeriodicAsync();
            }
            catch (OperationCanceledException)
            {
                // 总线切换/断开导致的取消属正常流程
            }
            catch (Exception ex)
            {
                LogError(ex, "[CAN] 启动周期发送异常");
                RollbackPeriodicUiState();
            }
        }

        /// <summary>周期重启安全包装：与 <see cref="SafeStartPeriodicAsync"/> 同语义。</summary>
        private async Task SafeRestartPeriodicAsync()
        {
            try
            {
                await RestartPeriodicAsync();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                LogError(ex, "[CAN] 重启周期发送异常");
                RollbackPeriodicUiState();
            }
        }

        /// <summary>周期状态异常回滚：清除运行标志、取消勾选并刷新派生可用性。</summary>
        private void RollbackPeriodicUiState()
        {
            _isPeriodicRunning = false;
            _periodicChannel = null;
            SetProperty(ref _isPeriodicSendChecked, false);
            RaisePropertyChanged(nameof(IsPeriodicRunning));
            RaisePropertyChanged(nameof(IsSendConfigEditable));
            RaisePropertyChanged(nameof(IsExtFrameEditable));
            RaisePropertyChanged(nameof(CanSelectSingleMode));
        }

        /// <summary>
        /// 停止周期触发（幂等：已停止时直接返回，避免重复日志/通知）。
        /// <para>
        /// <b>不</b>在此 Raise <see cref="IsPeriodicSendChecked"/>：该属性现为可写 TwoWay 绑定，
        /// 由调用方（用户复选框 setter / <see cref="IsBusOn"/> 断开置 false / Destroy）负责其值与 UI 同步；
        /// 此处仅管理 <c>_periodicRunner</c> 与 <see cref="IsPeriodicRunning"/>。
        /// </para>
        /// </summary>
        private void StopPeriodic()
        {
            // 先让在途的异步启动失效（即使当前尚未置为 running）
            Interlocked.Increment(ref _periodicGeneration);

            // 幂等守卫：已停止则跳过（不重复日志/通知）
            if (!_isPeriodicRunning)
                return;

            _isPeriodicRunning = false;

            // 停止实际启动的通道；若记录缺失再退回当前选中通道
            var channel = _periodicChannel ?? SendChannel ?? 0;
            _periodicChannel = null;
            _ = StopDriverCyclicAsync(channel);

            RaisePropertyChanged(nameof(IsPeriodicRunning));
            RaisePropertyChanged(nameof(IsSendConfigEditable));
            RaisePropertyChanged(nameof(IsExtFrameEditable));
            RaisePropertyChanged(nameof(CanSelectSingleMode));
            LogInfo("[CAN] 停止周期触发（驱动层调度）");
        }

        /// <summary>异步停止驱动层周期任务；异常只记日志，不影响 UI 状态切换。</summary>
        private async Task StopDriverCyclicAsync(int channel)
        {
            try
            {
                await _canManager.StopCyclicAsync(channel);
            }
            catch (Exception ex)
            {
                LogWarn($"[CAN] 停止驱动层周期发送失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 启动超时清除定时器：每 10 秒扫描一次，移除超过 <see cref="StaleTimeoutMs"/>（15 分钟）未更新的报文。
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

            LogInfo($"[CAN] 超时清除 {staleMessages.Count} 条报文");
        }

        /// <summary>解析十六进制字符串为 uint（支持最高 29 位 CAN ID，0x1FFFFFFF）</summary>
        private static uint ParseHexId(string? hex) => CanMessageFormatter.ParseHexId(hex);

        private static byte[] ParseHexData(string? text) => CanMessageFormatter.ParseHexData(text);

        /// <summary>
        /// 将数据调整为指定 DLC 对应的实际字节长度：不足补 0x00，超出则截取。
        /// 对 CAN FD 编码值（9-15）自动映射为实际字节数；<paramref name="truncatedBytes"/> 返回被截掉的字节数。
        /// </summary>
        private static byte[] NormalizeDataLength(byte[] data, int dlc, out int truncatedBytes) =>
            CanMessageFormatter.NormalizeDataLength(data, dlc, out truncatedBytes);

        /// <summary>
        /// 解析发送配置并校验，产出可复用的帧数据；配置非法时返回 null（已输出告警）。
        /// 仅在组帧缓存失效（首次发送或配置变化）时调用，因此相关告警不会按拍频重复。
        /// </summary>
        private PreparedTxFrame? BuildTxFrame(TxFrameKey key)
        {
            var id = ParseHexId(key.SendId);
            if (id > 0x1FFFFFFF)
            {
                LogWarn("[CAN] CanId 超出 29 位范围（最大 0x1FFFFFFF）");
                return null;
            }
            if (!key.IsExtended && id > 0x7FF)
            {
                LogWarn("[CAN] 标准帧 CanId 不能超过 0x7FF，请勾选 Ext ID 或修改 CanId");
                return null;
            }
            var data = ParseHexData(key.SendData);
            var sourceLength = data.Length;

            // DLC 必须为 0..15 的合法值；非法值不再"跳过归一化"把原始数据直接下发，
            // 否则超长数据会在 CanMessage 构造期抛异常（周期发送路径将变成未处理异常）。
            if (!int.TryParse(key.SendDlc, out int dlc) || dlc < 0 || dlc > CanDlc.MaxDlc)
            {
                LogWarn($"[CAN] 发送 DLC 无效（{key.SendDlc}），取值范围 0~{CanDlc.MaxDlc}");
                return null;
            }

            // 根据 DLC 调整数据长度：不足补 0x00，超出则截取（截断时给出一次显式提示，不再静默丢数据）
            data = NormalizeDataLength(data, dlc, out var truncatedBytes);
            WarnTruncationOnce(truncatedBytes, sourceLength, DlcToByteLength(dlc));

            if (data.Length == 0)
            {
                LogWarn("[CAN] 发送数据为空，已忽略");
                return null;
            }

            var isCanFd = data.Length > 8 || key.FrameFormat == CanFrameFormat.CANFD;

            // 长度上限兜底：DLC 归一化应已保证，但非法输入/未来改动下仍需显式拒绝，
            // 避免把异常抛给驱动或 CanMessage 构造函数。
            if (data.Length > CanDlc.MaxFdLength || (!isCanFd && data.Length > CanDlc.MaxClassicLength))
            {
                LogWarn($"[CAN] 发送数据长度 {data.Length} 字节超出{(isCanFd ? "CAN FD 64" : "经典 CAN 8")}字节上限");
                return null;
            }
            // 通道未开启 FD 时，阻止发送 FD 帧，避免驱动层异常
            if (!key.CanfdSupported && (key.FrameFormat == CanFrameFormat.CANFD || isCanFd))
            {
                LogWarn("[CAN] 当前通道不支持 CAN FD，无法发送 FD 帧");
                return null;
            }

            return new PreparedTxFrame(
                Channel: key.Channel,
                Id: id,
                Data: data,
                FrameFormat: key.FrameFormat,
                IsCanFd: isCanFd,
                BitRateSwitch: isCanFd && key.BrsEnabled,
                IsExtended: key.IsExtended);
        }

        /// <summary>
        /// 数据超出 DLC 对应长度时的提示：仅在"截断情况发生变化"时输出一次，
        /// 避免周期发送（10ms）每拍重复告警；恢复正常长度后重置提示状态。
        /// </summary>
        private void WarnTruncationOnce(int truncatedBytes, int sourceLength, int targetLength)
        {
            if (truncatedBytes > 0)
            {
                var signature = $"{sourceLength}>{targetLength}";
                if (!string.Equals(_lastTruncateWarning, signature, StringComparison.Ordinal))
                {
                    _lastTruncateWarning = signature;
                    LogWarn($"[CAN] 发送数据 {sourceLength} 字节超出 DLC 对应长度 {targetLength} 字节，已截断 {truncatedBytes} 字节后发送");
                }
            }
            else
                _lastTruncateWarning = null;
        }

        /// <summary>
        /// 将 CAN FD DLC 编码值映射为实际字节数。
        /// DLC 0-8 直接对应 0-8 字节；DLC 9-15 对应 CAN FD 编码（12,16,20,24,32,48,64 字节）。
        /// </summary>
        private static int DlcToByteLength(int dlc) => CanDlc.DlcToLength(dlc);

        /// <summary>
        /// 根据当前 DLC 值自动生成/调整数据，DLC 变更时调用，保证数据长度与 DLC 一致。
        /// <para>截短：仅保留前 N 字节；扩长：保留已有字节，新增字节按 <see cref="PresetDefaultData"/> 预设模板填充，
        /// 超出模板长度（8 字节）则用 0x00 补足。</para>
        /// 对 CAN FD 编码值（9-15）使用映射后的实际字节数。
        /// </summary>
        private void RefreshDefaultData()
        {
            if (!int.TryParse(_sendDlc, out int dlc) || dlc < 0)
                return;

            var currentData = string.IsNullOrWhiteSpace(SendData)
                ? Array.Empty<byte>()
                : ParseHexData(SendData);

            var targetLength = DlcToByteLength(dlc);
            if (targetLength <= 0)
            {
                SendData = string.Empty;
                return;
            }

            // 统一处理：保留已有字节（截短则只留前 targetLength），其余按预设模板补位
            var result = new byte[targetLength];
            var copyLen = Math.Min(currentData.Length, targetLength);
            Array.Copy(currentData, result, copyLen);
            for (var i = copyLen; i < targetLength; i++)
                result[i] = i < PresetDefaultData.Length ? PresetDefaultData[i] : (byte)0;

            SendData = string.Join(" ", result.Select(b => b.ToString("X2")));
        }

        /// <summary>
        /// 根据当前帧类型重新生成 DLC 选项列表。
        /// STD → 0-8；FD → 0-15（其中 9-15 为 CAN FD DLC 编码值，经 DlcToByteLength 映射为实际字节数）。
        /// </summary>
        private void RegenerateDlcOptions()
        {
            var newOptions = _sendFrameFormat == CanFrameFormat.CANFD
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
            // 15 分钟未更新的报文，无论总线开/关。修复"断开总线或热插拔 Faulted 后定时器随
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
                    // 离线预览缓冲随页面失活一并释放（预览视图数据不落盘、无需保留）
                    StopPreviewTimer();
                    _previewQueue.Clear();
                    PreviewMessages.ClearItemsBatch();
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
                try { _switchHardwareCts?.Cancel(); } catch (ObjectDisposedException) { } // CTS 已释放（AGENTS §5.2.1-2）
                try { _switchHardwareCts?.Dispose(); } catch (ObjectDisposedException) { } // CTS 已释放（AGENTS §5.2.1-1）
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
                        // 收尾任务无外部取消源，显式传 None（§3.4 Task.Run 必须提供取消令牌）
                        _ = Task.Run(async () =>
                        {
                            try { await _canManager.DisconnectChannelAsync(ch); }
                            catch (Exception ex) { LogWarn($"[CAN] Destroy 异步断开连接异常: {ex.Message}"); }
                        }, CancellationToken.None);
                    }
                    // 本地状态同步清理（不等待硬件断开完成，避免阻塞 UI 线程）
                    IsBusOn = false;
                }

                // 3. 注销观察者
                try { DetachMessageObserver(); }
                catch (Exception ex) { LogError(ex, "[CAN] Destroy 注销观察者异常"); }

                // 3b. P2-3：退订总线错误事件
                try { _canManager.BusError -= OnBusError; }
                catch (Exception ex) { LogWarn($"[CAN] Destroy 注销总线错误订阅异常: {ex.Message}"); }

                // 3c. 停止 Trace 录制并刷盘（内部有界等待，避免文件尾部丢失）
                try { _traceRecorder?.Dispose(); }
                catch (Exception ex) { LogWarn($"[CAN] Destroy 停止 Trace 录制异常: {ex.Message}"); }

                // 3d. 停止 Trace 回放并退订状态事件
                try
                {
                    if (_replayService != null)
                    {
                        _replayService.PlaybackStopped -= OnReplayStopped;
                        _replayService.Dispose();
                    }
                }
                catch (Exception ex) { LogWarn($"[CAN] Destroy 停止 Trace 回放异常: {ex.Message}"); }

                // 3e. 清空 J1939 传输会话
                try { _j1939Reassembler?.Reset(); }
                catch (Exception ex) { LogWarn($"[CAN] Destroy 清空 J1939 会话异常: {ex.Message}"); }

                // 4. 停止总线统计
                try { StopStatisticsTimer(); }
                catch (Exception ex) { LogError(ex, "[CAN] Destroy 停止总线统计异常"); }

                // 5. 清空合并字典，释放引用
                // ConcurrentDictionary.Clear 无特定异常类型，不属容忍语境，按非容忍处理（AGENTS §5.2）
                try { _mergeDict.Clear(); }
                catch (Exception ex)
                {
                    if (FatalExceptionClassifier.IsFatal(ex)) throw; // 致命异常不吞，交全局防线（AGENTS §5.2）
                    LogWarn($"[CAN] Destroy 清空合并字典异常: {ex.Message}");
                }
            }
            catch (Exception ex)
            {
                LogError($"[{nameof(CanToolViewModel)}] Destroy 异常: {ex.Message}");
            }

            // 销毁时批量清空报文列表
            try { Messages.ClearItemsBatch(); }
            catch (Exception ex) { LogError(ex, "[CAN] Destroy 清空报文列表异常"); }

            // 销毁时停止预览批量定时器并释放预览缓冲
            try
            {
                // 清空接收缓冲，避免 VM 销毁后仍有残留模型引用
                _messageQueue.Clear();

                StopPreviewTimer();
                _previewQueue.Clear();
                PreviewMessages.ClearItemsBatch();
            }
            catch (Exception ex) { LogWarn($"[CAN] Destroy 清空预览缓冲异常: {ex.Message}"); }
        }

        #endregion
    }
}

