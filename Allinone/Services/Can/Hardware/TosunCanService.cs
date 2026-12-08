using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Models;
using Allinone.Globals;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Strategy;
using TSMaster;
using OfficialTsMasterApi = TSMaster.TsMasterApi;
using Allinone.Services.Logging.Abstractions;
using Allinone.Services.Logging;
using Allinone.Models.Can;

namespace Allinone.Services.Can.Hardware
{
    public sealed class TosunCanService : HardwareServiceBase, ICanDeviceScanner, ICanDiagnostics,
        ICanChannelMapping, ICanVendorGui, ICanVendorSettings, ICanChannelDiagnostics
    {
        public override CanHardwareType HardwareType => CanHardwareType.TOSUN;

        /// <summary>
        /// TOSUN 错误帧“仅日志”模式：开启后仍记录 Warn 日志与统计，但不向 UI 发布 BusError。
        /// 默认关闭，通过环境变量 <c>ALLINONE_TOSUN_ERROR_LOG_ONLY=1</c> 启用。
        /// </summary>
        protected override bool NotifyBusErrorSubscribers =>
            !CanDiagnosticsOptions.TosunErrorLogOnly;

        /// <summary>
        /// TOSUN 适配层已实现能力：经典 CAN / FD / BRS / 扩展帧 / 总线负载 / 错误帧计数 / 只听模式。
        /// <para>
        /// 只听模式由 TSMaster 硬件控制器原生支持：经典 CAN 走
        /// <c>tsapp_configure_baudrate_can</c> 的 <c>AListenOnly</c> 参数，
        /// CAN FD 走 <c>TLIBCANFDControllerMode.lfdmACKOff</c>（不发送 ACK）。
        /// </para>
        /// 探测结论（TSMaster 2024.8 与 2026.9 两版实测）：公开 API（<c>TLIBCANBusStatistics</c>、
        /// <c>tscan_get_bus_status</c>）只提供负载率与帧计数（含 <c>cbsAllErrorFrame</c>），
        /// 不导出 TEC / REC；但 2026 版内部系统变量中新增了 <c>ControllerState</c>，
        /// 可据此提供 <see cref="CanCapabilities.BusState"/>。
        /// </para>
        /// <para>
        /// 方案 A（内部系统变量桥接）：连接成功后枚举内部变量（2026 版为无前缀全局命名，
        /// 旧版/多通道工程可能带 <c>StatisticsCAN&lt;n&gt;.</c> 前缀），
        /// 发现控制器状态变量则动态追加 <see cref="CanCapabilities.BusState"/>；
        /// 只有 TEC/REC 时也追加（状态位不可用时按 96/128/255 阈值推算）；
        /// 发现 TEC/REC 变量才追加 <see cref="CanCapabilities.ErrorCounters"/>；探测失败保持不声明。
        /// </para>
        /// <para>
        /// 周期发送：TSMaster 公开 <c>tsapp_add_cyclic_msg_can/canfd</c>，但适配层统一走服务层
        /// 软件调度器并声明 <see cref="CanCapabilities.PeriodicTx"/>——逐周期 <c>TransmitResult</c>
        /// 失败可见、删除/取消语义一致、与 Kvaser 行为统一；不声明
        /// <see cref="CanCapabilities.HardwarePeriodicTx"/>（周期任务未下沉到控制器）。
        /// </para>
        /// </summary>
        public override CanCapabilities Capabilities
        {
            get
            {
                var capabilities = CanCapabilities.ClassicCan
                    | CanCapabilities.CanFd
                    | CanCapabilities.BitRateSwitch
                    | CanCapabilities.ExtendedId
                    | CanCapabilities.RemoteFrame
                    | CanCapabilities.BusUsage
                    | CanCapabilities.ErrorFrameCount
                    | CanCapabilities.ListenOnly
                    | CanCapabilities.PeriodicTx
                    | CanCapabilities.TxEcho;

                if (_busStateDiscovered)
                    capabilities |= CanCapabilities.BusState;
                if (_errorCountersDiscovered)
                    capabilities |= CanCapabilities.ErrorCounters;

                return capabilities;
            }
        }

        // ── 方案 A：内部系统变量桥接（控制器状态 / TEC / REC）────────────────────
        // 允许空：部分故障注入测试通过 GetUninitializedObject 构造实例，字段初始化器不会执行。
        private object? _diagMapLock = new();
        private Dictionary<int, TosunDiagnosticMap>? _diagnosticMaps = new();
        private object DiagMapLock => _diagMapLock ??= new object();
        private Dictionary<int, TosunDiagnosticMap> DiagnosticMaps => _diagnosticMaps ??= new();
        private volatile bool _busStateDiscovered;
        private volatile bool _errorCountersDiscovered;
        private bool _busStateQueryLogged;

        /// <summary>
        /// 每通道探测到的诊断系统变量名（TSMaster 内部变量，单字段上限 32 字节）。
        /// </summary>
        private sealed class TosunDiagnosticMap
        {
            public string? ControllerStatusName;
            public TLIBSystemVarType ControllerStatusType;
            public string? TransmitErrorName;
            public TLIBSystemVarType TransmitErrorType;
            public string? ReceiveErrorName;
            public TLIBSystemVarType ReceiveErrorType;

            /// <summary>上次记录的控制器状态原值（仅用于标定日志，NaN = 尚未记录）。</summary>
            public double LastRawStatus = double.NaN;

            /// <summary>是否已观测到非 0 状态；用于抑制连接初期（总线未 On）的 0=BusOff 闪现。</summary>
            public bool HasSeenNonZeroStatus;

            /// <summary>上一次已识别的控制器状态（Unknown = 尚未观测），用于 BusOff/恢复事件判定。</summary>
            public CanBusState LastBusState = CanBusState.Unknown;

            public bool HasAny =>
                ControllerStatusName != null || TransmitErrorName != null || ReceiveErrorName != null;

            public bool HasErrorCounters => TransmitErrorName != null || ReceiveErrorName != null;
        }

        #region 常量
        /// <summary>tsapp_get_mapping 循环上限（TSMaster 最大逻辑通道数）</summary>
        private const int MaxAppChannels = 64;

        // TLIBCAN.FProperties 位（官方 TSMaster.h：MASK_CANProp_DIR_TX / REMOTE / EXTEND）
        private const byte CanPropDirTx = 0x01;
        private const byte CanPropRemote = 0x02;
        private const byte CanPropExtend = 0x04;

        /// <summary>
        /// 【接收模式开关】预留扩展点，当前固定为 Callback 模式。
        /// <c>true</c>  = Callback 模式（tsapp_register_event_canfd 回调，默认，性能更高）
        /// <c>false</c> = FIFO 模式（tsfifo_receive_canfd_msgs_list 轮询，兼容性更好）
        ///
        /// <b>注意</b>：当此常量为 true 时，FIFO 相关代码（StartFifoReceive / CanFdReceiveBufferSize /
        /// MaxReceiveErrors / InitLibrary 中的 tsfifo_enable_receive_fifo 调用）永远不会被执行，
        /// 但代码完整保留以便后续切换模式时直接启用。
        /// 使用 static readonly 包装而非 const，是为了避免 CS0162（编译期常量导致 FIFO 分支被标记为不可达）。
        /// </summary>
        private const bool UseReceiveCallbackConst = true;
        // 使用 static readonly 包装 const 以消除 CS0162（编译期常量导致 FIFO 分支被标记为不可达）
        private static readonly bool UseReceiveCallback = UseReceiveCallbackConst;

        /// <summary>FIFO 接收缓冲区大小（仅 FIFO 模式，当前未启用）</summary>
        private const int CanFdReceiveBufferSize = 256;
        /// <summary>FIFO 接收最大连续错误数（仅 FIFO 模式，当前未启用）</summary>
        private const int MaxReceiveErrors = 10;

        #endregion

        private static readonly LibraryLifetime Library = new();
        // 只保护回调保活集合，不在此锁内调用厂商 API。
        private static readonly object _libLock = new();
        // 注销失败时原生侧仍可能持有函数指针；仅在最后一个库使用者完成卸载后解除保活。
        private static readonly List<TCANFDQueueEvent_Win32> RetiredRxCallbacks = new();
        private static readonly HashSet<TOnUSBPlugEvent> UsbCallbackRoots = new();
        private bool _ownsLibraryReference;
        private volatile bool _libraryAvailable; // 修复 P2-3：volatile 保证多线程可见性
        private readonly ILogService? _log;
        private readonly string _appName;

        // ── 统一时间戳基准：进程相对微秒（与 KvaserCanService 接收侧 / CanToolViewModel 发送侧同一基准）──
        // TSMaster 的 FTimeUS 属于 server 绝对时基；换算与墙钟锚点统一交给此映射器，
        // 所有通道共享同一锚点，避免按实例/按通道反复校准引入跨通道偏差。
        private readonly CanTimestampMapper _timestamps;

        /// <summary>
        /// 把 TSMaster 的绝对微秒时间戳（FTimeUS）换算为"进程相对微秒"。
        /// 由 <see cref="CanTimestampMapper"/> 统一锚定，所有通道共享同一基准。
        /// </summary>
        private long CalibrateTimestamp(long hardwareTimestampUs)
            => _timestamps.ToProcessUsFromMicroseconds(hardwareTimestampUs);

        private void LogDebug(string message) => _log?.Debug(message);

        /// <summary>
        /// 现场校准追踪：仅在 <see cref="CanDiagnosticsOptions.TosunStatTraceEnabled"/> 时输出，
        /// 使用固定 <c>[TOSUN][STATTRACE]</c> 前缀与 key=value 格式，便于日志筛选与解析。
        /// </summary>
        private void StatTrace(string message)
        {
            if (CanDiagnosticsOptions.TosunStatTraceEnabled)
                _log?.Info($"[TOSUN][STATTRACE] {message}");
        }

        private static string FormatStat(double value)
            => value.ToString("0.###", CultureInfo.InvariantCulture);

        // 采样发送追踪限流状态（仅 TosunStatTraceEnabled 时使用）。
        private long _txTraceSecond = -1;
        private int _txTraceInSecond;

        /// <summary>
        /// 采样期间的发送格式追踪：输出实际下发的 FD/BRS/DLC，用于现场确认帧类型。
        /// 每秒最多 <c>50</c> 条，避免周期发送刷爆日志；手工单次发送不会被限流。
        /// </summary>
        private void TraceTransmit(int channel, CanMessage message, byte dlc, bool brs, int ret)
        {
            long second = Environment.TickCount64 / 1000;
            if (second != Volatile.Read(ref _txTraceSecond))
            {
                Volatile.Write(ref _txTraceSecond, second);
                Volatile.Write(ref _txTraceInSecond, 0);
            }

            if (Interlocked.Increment(ref _txTraceInSecond) > 50)
                return;

            _log?.Info($"[TOSUN][STATTRACE] event=tx ch={channel} id=0x{message.Id:X} " +
                       $"fd={message.IsCanFd} brs={brs} dlc={dlc} len={message.DataLength} ret={ret}");
        }

        // ---- Callback 接收 ----
        /// <summary>实例级 CAN FD 回调委托。必须存为字段防止 GC 回收；注册后由 TSMaster 原生线程回调。</summary>
        private TCANFDQueueEvent_Win32? _rxCallback;
        /// <summary>回调是否已注册，避免多通道重复注册。</summary>
        private volatile bool _callbackRegistered;
        /// <summary>
        /// TSCAN 进程需要声明的逻辑通道数下限，连接时传给 <c>tsapp_set_can_channel_count</c>。
        /// 取"已加载的真实映射条目数"与"<c>config.ChannelNumber+1</c>"两者最大值，避免 code=81。
        /// 只由 <c>UpdateChannelList</c> 写入。
        /// </summary>
        public int CachedChannelCount { get; private set; }
        /// <summary>当前生效的通道列表缓存。只由 <c>UpdateChannelList</c> 写入。</summary>
        private IReadOnlyList<CanChannelInfo> _cachedChannels = Array.Empty<CanChannelInfo>();
        /// <summary>
        /// 标记：是否已从 TSCAN server 读到真实通道映射。
        /// false 时 GetAvailableChannels() 返回空列表，避免在下拉框里显示"理论值"。
        /// RefreshChannelMappingsFromServer() 成功后才设为 true。
        /// volatile 保证跨线程可见性（写入可能在后台线程，读取可能在 UI 线程）。
        /// </summary>
        private volatile bool _realMappingLoaded;

        /// <summary>是否已加载真实通道映射（用户已点击刷新映射或打开 TSMaster GUI）。
        /// 用于连接前校验：若未加载映射，提示用户先刷新。</summary>
        public bool IsMappingLoaded => _realMappingLoaded;

        /// <summary>ICanChannelMapping：从 TSCAN server 重新读取真实通道映射。</summary>
        public CanMappingRefreshResult RefreshMappings() => RefreshChannelMappingsFromServer();

        /// <summary>ICanVendorGui：打开 TSMaster 通道映射/硬件配置窗口。</summary>
        public Task<bool> AsyncOpenMappingGui(CancellationToken cancellationToken = default)
            => AsyncOpenChannelMapping();

        /// <summary>
        /// ICanVendorSettings：应用映射查询设置并使已加载的映射缓存失效。
        /// <para>
        /// 应用名切换的是 TSMaster 的 application 命名空间，旧缓存不再可信，必须强制用户
        /// 重新刷新映射后再连接；总线运行中修改会造成连接句柄与映射失配，直接拒绝。
        /// </para>
        /// </summary>
        public string? ApplyMappingSettings(string? appName, bool requireFullChannelMapping)
        {
            ThrowIfDisposed();

            if (_isGloballyConnected)
                return "总线运行中，无法修改 TOSUN 映射设置，请先关闭总线";

            try
            {
                CanDiagnosticsOptions.SetTosunMappingSessionValues(appName, requireFullChannelMapping);
            }
            catch (ArgumentException ex)
            {
                return ex.Message;
            }

            lock (_chLock)
            {
                _cachedChannels = Array.Empty<CanChannelInfo>();
                CachedChannelCount = 0;
                _realMappingLoaded = false;
            }

            _log?.Info($"[TOSUN] 映射设置已应用: app={CanDiagnosticsOptions.TosunMappingSourceAppName}, " +
                       $"requireFull={CanDiagnosticsOptions.RequireFullChannelMapping}; " +
                       "映射缓存已失效，请重新刷新映射后再连接");
            return null;
        }

        // ---- USB 拔出事件（方案 C：TSMaster 原生设备事件，连接态热插拔精确检测）----
        /// <summary>
        /// TSMaster 原生 USB 拔出回调（register_usb_removal_event）。必须存字段防 GC 回收；
        /// 由 TSMaster 原生线程调用，与 <c>_rxCallback</c> 同一套 EnterNative/ExitNative 租约保护。
        /// </summary>
        private TOnUSBPlugEvent? _usbRemovalCallback;
        /// <summary>USB 拔出事件是否已注册（进程级注册，仅一次）。</summary>
        private volatile bool _usbRemovalEventRegistered;
        private volatile bool _usbUnregistrationPending;

        private bool IsTsMasterProcessRunning
        {
            get
            {
                var processes = Process.GetProcessesByName("TSMaster");
                var windowedProcesses = processes.Where(p => p.MainWindowHandle != IntPtr.Zero).ToList();
                bool running = windowedProcesses.Any();
                if (processes.Any())
                {
                    _log?.Info($"[TOSUN] 进程检查: 共发现 {processes.Length} 个 TSMaster 进程，其中有窗口的 {windowedProcesses.Count} 个");
                }
                return running;
            }
        }

        /// <summary>
        /// 全局连接状态标记。tsapp_connect() 是全局操作，连接所有已配置通道。
        /// 此标记用于避免重复调用 tsapp_connect() 导致已连接通道被重新连接。
        /// volatile 保证跨线程可见性（Dispose 可能在不同线程调用）。
        /// </summary>
        private volatile bool _isGloballyConnected;
        /// <summary>已成功声明给 TSMaster 的逻辑通道数；连接新通道时只能增大，绝不能缩小。</summary>
        private int _declaredChannelCount;
        /// <summary>串行化全局会话变更（connect / disconnect / 增通道重连），避免跨通道连接流程交错。</summary>
        private readonly object _globalSessionLock = new();
        // 库引用可共享，物理连接不可共享。令牌不引用服务实例；同一实例仍可打开多个逻辑通道。
        private static object? _connectionOwner;
        private readonly object _connectionToken = new();

        private void ReserveConnection()
        {
            var owner = Interlocked.CompareExchange(ref _connectionOwner, _connectionToken, null);
            if (owner != null && !ReferenceEquals(owner, _connectionToken))
                throw new CanServiceException("TOSUN 全局连接正由另一实例使用或等待清理",
                    hardwareType: "TOSUN", domain: CanErrorDomain.Tosun);
        }

        private void ReleaseConnectionIfIdle()
        {
            if (!_isGloballyConnected && !_disconnectPending)
                Interlocked.CompareExchange(ref _connectionOwner, null, _connectionToken);
        }

        private void DisconnectOwnedConnection(int channel, Func<int> disconnect)
        {
            if (!_isGloballyConnected && !_disconnectPending) return;
            _disconnectPending = true;
            EnsureNativeSuccess(disconnect(), channel, "断开硬件");
            _isGloballyConnected = false;
            _disconnectPending = false;
        }
        // 最后一个通道的物理断开未确认；禁止再次配置/启动，直到同一上下文重试成功。
        private volatile bool _disconnectPending;
        // 发生致命原生异常后库状态未知：不再调用任何厂商 API，保留库引用与连接所有权。
        private volatile bool _libraryFaulted;

        /// <summary>
        /// 单个逻辑通道的运行时状态。
        /// 同时承载 Callback 模式和 FIFO 模式所需的字段：Callback 模式只用 IsOpen/IsReceiving/Cts，
        /// FIFO 模式额外使用 ReceiveTask。两种模式下 Cts 都用于通道级取消（断开时 Cancel）。
        /// </summary>
        private sealed class ChannelCtx
        {
            public int Channel { get; set; }
            public string? DeviceSerial { get; init; }
            public string? DeviceName { get; init; }
            /// <summary>连接时使用的 server 映射；新增通道需要重放全部映射时使用。</summary>
            public CanChannelInfo? Mapping { get; set; }
            /// <summary>连接时使用的通道配置；新增通道需要重放全部波特率配置时使用。</summary>
            public CanChannelConfig? Config { get; set; }
            /// <summary>通道级取消令牌。两种接收模式均使用：断开通道时 Cancel，FIFO 模式还用于停止轮询 Task。</summary>
            public CancellationTokenSource? Cts { get; set; }
            /// <summary>通道是否已打开。回调用无锁读取，必须为 volatile 保证可见性。</summary>
            public volatile bool IsOpen;
            /// <summary>此通道是否已启动回调接收。设为 false 后回调仍会触发但静默丢弃该通道的帧。</summary>
            public volatile bool IsReceiving;
            /// <summary>FIFO 模式下的后台轮询 Task（仅 FIFO 模式使用，当前未启用）。</summary>
            public Task? ReceiveTask;
        }

        private readonly Dictionary<int, ChannelCtx> _channels = new();
        private readonly object _chLock = new();

        /// <summary>
        /// 无锁通道快照：原生接收回调按通道号直接读取，避免每帧争用 <see cref="_chLock"/>。
        /// 写入统一发生在 <see cref="_chLock"/> 内并通过 <see cref="Volatile.Write{T}"/> 发布；
        /// 读侧只依赖 <see cref="ChannelCtx.IsOpen"/>/<see cref="ChannelCtx.IsReceiving"/> 的可见性。
        /// </summary>
        private readonly ChannelCtx?[] _channelSlots = new ChannelCtx?[CanLimits.MaxChannelNumber + 1];

        /// <summary>登记通道（调用方必须已持有 <see cref="_chLock"/>）。</summary>
        private void AddChannelLocked(ChannelCtx ctx)
        {
            _channels[ctx.Channel] = ctx;
            if ((uint)ctx.Channel < (uint)_channelSlots.Length)
                Volatile.Write(ref _channelSlots[ctx.Channel], ctx);
        }

        /// <summary>移除通道（调用方必须已持有 <see cref="_chLock"/>）。</summary>
        private void RemoveChannelLocked(int channel)
        {
            _channels.Remove(channel);
            if ((uint)channel < (uint)_channelSlots.Length)
                Volatile.Write(ref _channelSlots[channel], null);
        }

        /// <summary>清空全部通道（调用方必须已持有 <see cref="_chLock"/>）。</summary>
        private void ClearChannelsLocked()
        {
            _channels.Clear();
            AllErrorFrameBaselines.Clear();
            AllErrorFrameSamples.Clear();
            PendingErrorFrameBaselines.Clear();
            for (int i = 0; i < _channelSlots.Length; i++)
                Volatile.Write(ref _channelSlots[i], null);

            // 诊断变量属于某次连接的 TSMaster 工程；清空通道时一并丢弃，避免重连后复用旧变量名。
            lock (DiagMapLock)
            {
                DiagnosticMaps.Clear();
                _busStateDiscovered = false;
                _errorCountersDiscovered = false;
            }
            _busStateQueryLogged = false;
        }

        // ── RX 错误帧事件计数 ──
        // 错误帧判定只使用官方 is_err / FIsError 标志（TCAN/TCANFD FProperties 的 0x80 位）。
        // 计数优先使用官方 cbsAllErrorFrame 统计（连接时记录基线），回调计数仅作兜底。
        // 按通道独立：多通道同时连接时互不影响，重连只清本通道。
        private readonly PerChannelErrorFrameCounter _rxErrorFrameCounts = new();
        private readonly PerChannelErrorFrameCounter _txErrorFrameCounts = new();
        // 允许空：部分故障注入测试通过 GetUninitializedObject 构造实例，字段初始化器不会执行。
        private ConcurrentDictionary<int, double>? _allErrorFrameBaselines = new();
        private ConcurrentDictionary<int, double> AllErrorFrameBaselines =>
            _allErrorFrameBaselines ??= new ConcurrentDictionary<int, double>();

        /// <summary>
        /// cbsAllErrorFrame 采样 TTL（毫秒）。UI 统计轮询与错误事件刷新可能并发触发，
        /// 150ms 内复用同一通道的上次成功值，避免重复原生统计调用；基线校准/重连必须绕过缓存。
        /// </summary>
        private const int AllErrorFrameCacheTtlMs = 150;

        /// <summary>
        /// 连接后延迟捕获统计基线的时长（毫秒）。官方 enable_bus_statistics 只启动统计定时器，
        /// 首个周期前读取值可能仍为 0 或旧值；等待一个周期再取基线，避免把服务器历史累计算进本次连接。
        /// </summary>
        internal const int AllErrorFrameBaselineDelayMs = 500;

        /// <summary>错误帧基线稳定性采样间隔（毫秒）：连续两次读数一致才写入基线。</summary>
        private const int AllErrorFrameBaselineStabilityDelayMs = 100;

        /// <summary>错误帧基线最大采样次数；全部不稳定时回退回调估算，不写入 0 基线。</summary>
        private const int AllErrorFrameBaselineMaxAttempts = 10;

        // 允许空：同上，兼容 GetUninitializedObject 构造。
        private ConcurrentDictionary<int, long>? _pendingErrorFrameBaselines = new();
        private ConcurrentDictionary<int, long> PendingErrorFrameBaselines =>
            _pendingErrorFrameBaselines ??= new ConcurrentDictionary<int, long>();
        private long _baselineGenerationSeq;

        private sealed class AllErrorFrameSample
        {
            /// <summary>采样时刻（Environment.TickCount64）；long.MinValue = 尚未采样。</summary>
            public long TickMs = long.MinValue;
            public double Value;
            public readonly object Gate = new();
        }

        // 允许空：同上，兼容 GetUninitializedObject 构造。
        private ConcurrentDictionary<int, AllErrorFrameSample>? _allErrorFrameSamples = new();
        private ConcurrentDictionary<int, AllErrorFrameSample> AllErrorFrameSamples =>
            _allErrorFrameSamples ??= new ConcurrentDictionary<int, AllErrorFrameSample>();

        /// <summary>错误帧日志节流：上次输出日志时的累计值与 TickCount64 时间戳。</summary>
        private long _errorFrameLogTotal;
        private long _errorFrameLogLastTick;

        // ── 热路径日志采样计数（逐帧日志会淹没日志并产生插值分配，按 1/256 采样）──
        private long _txLogCounter;
        private int _ackDegradationLogged;

        // ── RX 存活看门狗（可选，默认关闭）：发现“有过流量后厂商回调停止触发/驱动静默失联” ──
        // 可空仅为兼容单测的 GetUninitializedObject 构造；生产构造路径恒为非 null。
        private readonly RxLivenessWatchdog? _rxWatchdog =
            new(CanDiagnosticsOptions.TosunRxWatchdogTimeoutMs);
        private System.Threading.Timer? _rxWatchdogTimer;

        public TosunCanService() : this(null, null) { }
        public TosunCanService(ILogService? log) : this(log, null) { }
        public TosunCanService(ILogService? log, ICanTimeSource? timeSource) : base(log, timeSource)
        {
            _log = log;
            _timestamps = new CanTimestampMapper(TimeSource);
            _appName = System.IO.Path.GetFileNameWithoutExtension(
                Environment.ProcessPath ?? "Allinone");
            // 修复 P1：FD Strategy 改用基类方法注入 this 作为 ICanTransmitter，编译期保证。
            RegisterFdStrategy();
            InitLibrary();

            if (_rxWatchdog?.Enabled == true)
            {
                int timeoutMs = CanDiagnosticsOptions.TosunRxWatchdogTimeoutMs;
                int periodMs = Math.Clamp(timeoutMs / 2, 50, 1000);
                _rxWatchdogTimer = new System.Threading.Timer(
                    OnRxWatchdogTick, state: null, dueTime: periodMs, period: periodMs);
                _log?.Info($"[TOSUN] RX 存活看门狗已启用：超时 {timeoutMs}ms，检查周期 {periodMs}ms");
            }
        }

        /// <summary>
        /// 把 TSMaster 错误码翻译为可读字符串。优先用官方 <c>tsapp_get_error_description</c>，
        /// 失败/未识别时回退到内置的错误码→含义映射（覆盖常见硬件缺失、通道占用、设备未授权等）。
        /// 错误码 81 = Invalid application channel mapping（最常见：PC 上没接 TOSUN 设备或设备驱动未就绪）。
        /// 错误码 97 = Not initialized（罕见：tsapp_set_current_application 未先调用）。
        /// </summary>
        private string GetTsMasterErrorDescription(int code)
        {
            // 0 是 TSMaster 的标准成功码
            if (code == 0) return "OK";

            // 1) 优先用 TSMaster 官方描述
            try
            {
                IntPtr desc = IntPtr.Zero;
                int rc = RunNative(() => OfficialTsMasterApi.tsapp_get_error_description(code, ref desc));
                if (rc == 0 && desc != IntPtr.Zero)
                {
                    var s = Marshal.PtrToStringAnsi(desc);
                    if (!string.IsNullOrWhiteSpace(s)) return s.Trim();
                }
            }
            catch (Exception ex)
            {
                // 致命异常不吞（AGENTS §5.2）；库未初始化时会抛 NRE 等 → 记 Debug 后走下方内置回退表
                if (FatalExceptionClassifier.IsFatal(ex)) throw;
                LogDebug($"[TOSUN] 获取错误码 {code} 官方描述失败，回退内置描述表: {ex.Message}");
            }

            // 2) 官方返回码兜底（数值与帮助文档 ReturnCode.html 对齐）
            string? official = CanDriverErrorMapper.GetTosunDescription(code);
            if (official != null)
            {
                return code switch
                {
                    81 => official + "（请检查 TOSUN 设备是否连接、驱动是否就绪，或在 TSMaster 中配置通道映射）",
                    97 => official + "（请确认 libTSMaster.dll 路径与 initialize_lib_tsmaster 调用顺序）",
                    _ => official,
                };
            }

            return $"Unknown TSMaster error (code={code})";
        }

        private void CheckLibrary()
        {
            if (!_libraryAvailable)
                throw new InvalidOperationException("TSMaster 库未加载（请确认已安装 TSMaster 并检查 DLL 平台匹配）");
        }

        /// <summary>
        /// 处理致命原生异常（AccessViolationException / SEHException）后的状态恢复。
        /// 当 TSMaster 底层驱动发生内存访问异常时，整个库可能已处于不稳定状态，
        /// 需要进行状态重置以防止后续操作继续崩溃。
        /// </summary>
        private void HandleFatalNativeException()
        {
            _log?.Error("[TOSUN] 执行致命异常后的状态恢复...");

            // 0) P0-1：先标记库已故障，后续任何清理都不得再触达原生层（库状态未知，
            //    二次调用可能再次崩溃）。UnregisterRxCallback 在该标记下只保活委托、不调用原生。
            _libraryFaulted = true;

            // 1) 标记库不可用，防止后续调用继续崩溃
            _libraryAvailable = false;

            // 连接状态保留至厂商确认断开。

            // 2) 清理通道状态
            lock (_chLock)
            {
                foreach (var ctx in _channels.Values)
                {
                    ctx.IsOpen = false;
                    ctx.IsReceiving = false;
                    ctx.Cts?.Cancel();
                    ctx.Cts?.Dispose();
                }
                ClearChannelsLocked();
            }
            _rxWatchdog?.DisarmAll();

            // 3) 回调注销：故障态下仅把委托放入保活集合（原生仍可能持有函数指针），不调用原生。
            UnregisterRxCallback();

            // 4) USB 拔出回调同样只保活、不调用原生；置 pending 拒绝后续连接。
            //    委托已由 UsbCallbackRoots 强引用，进程结束前不会被 GC 回收。
            _usbUnregistrationPending = true;

            // 5) 致命异常后不再调用原生断开：库状态未知，二次调用可能再次崩溃。
            //    标记为未确认，Dispose 保留库引用与连接所有权，要求重启应用。
            _disconnectPending = true;

            // 当前仍处在连接/断开事务中，并发诊断与原生回调不一定已退出。
            _log?.Error("[TOSUN] 运行库发生致命故障，请重启应用；库引用保留至安全释放");
        }

        /// <summary>
        /// 预触发 TsMasterApi 的静态构造器，判断 TSMaster 运行时是否可用。
        /// TypeInitializationException 会在第一次访问任意静态成员时抛出（包括 DllNotFoundException、NullReferenceException 等），
        /// 必须在此处显式捕获；否则后续每次调用 API 都会重复抛出，无法被普通 try/catch 拦截。
        ///
        /// <b>真正根因（ilspycmd 反编译 cctor 证实）</b>：
        /// Interop.TSMasterAPI.dll 的 cctor 内部读 <c>HKCU\Software\TOSUN\TSMaster\bin64</c>（或 x86 进程的 bin），
        /// 然后调 <c>registryKey.GetValue("bin64").ToString()</c>，结果赋给 SetDllDirectory。
        /// 当 TSMaster 注册表项**存在但缺少 bin64 值**（典型情况：用户没运行过 TSMaster GUI）时，
        /// GetValue 返回 null，null.ToString() 抛 <b>NullReferenceException</b>，
        /// cctor 失败，绑定到 TypeInitializationException，后续每次访问静态成员都重抛 NRE。
        ///
        /// <b>解法</b>：在 cctor 触发 <b>之前</b>主动把 HKCU\Software\TOSUN\TSMaster\bin64 写好。
        /// 这样 cctor 走到 GetValue("bin64") 就能拿到正确路径，NRE 消失。
        /// （SetDllDirectory 的设置是防御性的，实际上 LoadLibrary 解析 ".\TSMaster.dll" 仍依赖 CWD，
        /// 所以即便注册表设置成功，第一次访问 TSMaster API 前仍需确保依赖 DLL 在搜索路径上。）
        ///
        /// <b>位宽匹配</b>：x64 进程应写 bin64 键，x86 进程应写 bin 键。
        /// </summary>
        private static bool ProbeApiAvailable(ILogService? log)
        {
            try
            {
                // 1) 定位 TSMaster 完整安装目录（与进程位宽匹配）
                var installDir = ResolveTosunInstallDir();
                if (string.IsNullOrEmpty(installDir) || !System.IO.Directory.Exists(installDir))
                {
                    log?.Warn("[TOSUN] 未找到 TSMaster 安装目录。请安装 TSMaster 或设置环境变量 TOSUN_HOME / TSMaster_HOME。");
                    return false;
                }

                // 2) 验证 TSMaster.dll 存在且位宽匹配；不匹配时自动切换到 bin/bin64
                var dllPath = System.IO.Path.Combine(installDir, "TSMaster.dll");
                if (!System.IO.File.Exists(dllPath))
                {
                    log?.Warn($"[TOSUN] 目录 {installDir} 找不到 TSMaster.dll");
                    return false;
                }
                if (!IsMatchingBitness(dllPath))
                {
                    var alt = TrySiblingAltDir(installDir);
                    if (alt != null && System.IO.File.Exists(System.IO.Path.Combine(alt, "TSMaster.dll")) &&
                        IsMatchingBitness(System.IO.Path.Combine(alt, "TSMaster.dll")))
                    {
                        log?.Info($"[TOSUN] 位宽不匹配，自动从 {installDir} 切换到 {alt}");
                        installDir = alt;
                        dllPath = System.IO.Path.Combine(installDir, "TSMaster.dll");
                    }
                    else
                    {
                        log?.Warn($"[TOSUN] 位宽不匹配：进程={(IntPtr.Size == 8 ? "x64" : "x86")}，" +
                                  $"但 {dllPath} 是 {(GetPeBitness(dllPath) == 0x14c ? "x86" : "x64")}，" +
                                  "且找不到匹配位宽的同级目录。");
                        return false;
                    }
                }

                // 3) 防御性：把目录加入 Win32 DLL 搜索路径
                Kernel32.SetDllDirectory(installDir);

                // 4) 【关键】cctor 触发前主动把 HKCU\Software\TOSUN\TSMaster\bin64 写好，
                //    避免 cctor 内部 `GetValue("bin64").ToString()` 在值为 null 时抛 NRE。
                if (!EnsureTosunRegistryHint(installDir, log))
                {
                    return false;
                }

                // 5) 触发 cctor（现在 cctor 内部 GetValue("bin64") 能拿到正确路径，NRE 消失）
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(
                    typeof(OfficialTsMasterApi).TypeHandle);
                log?.Info($"[TOSUN] cctor 触发成功 ({(IntPtr.Size == 8 ? "x64" : "x86")})，运行时: {installDir}");
                return true;
            }
            catch (TypeInitializationException ex)
            {
                LogInitializationFailure(log, ex);
                return false;
            }
            catch (DllNotFoundException ex)
            {
                log?.Warn($"[TOSUN] TSMaster DLL 未找到: {ex.Message}");
                return false;
            }
            catch (BadImageFormatException ex)
            {
                log?.Warn($"[TOSUN] TSMaster DLL 平台不匹配: {ex.Message}");
                return false;
            }
            catch (Exception ex)
            {
                log?.Warn($"[TOSUN] TSMaster 可用性探测失败: {ex.Message}\n{ex.StackTrace}");
                return false;
            }
        }

        /// <summary>
        /// 在 HKCU\Software\TOSUN\TSMaster 下写入 bin / bin64 注册表值（与进程位宽对应）。
        /// 这是 cctor 内部唯一会读取的注册表项；缺失此值会直接导致 cctor NullReferenceException。
        /// </summary>
        private static bool EnsureTosunRegistryHint(string installDir, ILogService? log)
        {
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                    @"Software\TOSUN\TSMaster", writable: true);
                if (k == null)
                {
                    log?.Warn("[TOSUN] 无法创建 HKCU\\Software\\TOSUN\\TSMaster 注册表项");
                    return false;
                }
                var valueName = IntPtr.Size == 8 ? "bin64" : "bin";
                // 不覆盖用户已配置的路径；只在缺失时写入
                var existing = k.GetValue(valueName) as string;
                if (string.IsNullOrEmpty(existing) || !System.IO.Directory.Exists(existing))
                {
                    k.SetValue(valueName, installDir);
                    log?.Info($"[TOSUN] 已写入 HKCU\\Software\\TOSUN\\TSMaster\\{valueName} = {installDir}");
                }
                else
                {
                    log?.Info($"[TOSUN] HKCU\\Software\\TOSUN\\TSMaster\\{valueName} 已存在: {existing}");
                    // 即便已存在，仍强制同步一下 SetDllDirectory 的路径
                    Kernel32.SetDllDirectory(existing);
                }
                return true;
            }
            catch (Exception ex)
            {
                log?.Warn($"[TOSUN] 写入注册表失败: {ex.GetType().Name}: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 详细输出 cctor 失败链路（每层 inner exception）。
        /// 这样能直接看到 TSMaster 内部到底缺什么依赖。
        /// </summary>
        private static void LogInitializationFailure(ILogService? log, Exception top)
        {
            var ex = top;
            int depth = 0;
            while (ex != null && depth < 8)
            {
                var inner = ex.InnerException;
                if (ex is TypeInitializationException tie && inner != null)
                {
                    log?.Warn($"[TOSUN] cctor 失败层 {depth}: {ex.GetType().Name} → {inner.GetType().Name}: {inner.Message}");
                    log?.Warn($"[TOSUN]   StackTrace:\n{inner.StackTrace}");
                }
                else
                {
                    log?.Warn($"[TOSUN] cctor 失败层 {depth}: {ex.GetType().Name}: {ex.Message}");
                    if (!string.IsNullOrEmpty(ex.StackTrace))
                        log?.Warn($"[TOSUN]   StackTrace:\n{ex.StackTrace}");
                }
                ex = inner;
                depth++;
            }

            // 给出最可能的原因提示
            log?.Warn("[TOSUN] 提示: TSMaster.dll 是 Delphi 应用，强依赖 350+ 个 BPL/DLL（同目录的 rtlTSMaster.bpl、libTSCAN.dll 等）。");
            log?.Warn("[TOSUN] 提示: 请确认 TSMaster 已正确安装（默认 C:\\Program Files (x86)\\TOSUN\\TSMaster\\），");
            log?.Warn("[TOSUN] 提示: 进程是 x64 时需加载 bin64\\TSMaster.dll，x86 时加载 bin\\TSMaster.dll。");
            log?.Warn("[TOSUN] 提示: 或者设置环境变量 TOSUN_HOME 指向 TSMaster 安装根目录。");
        }

        /// <summary>
        /// 在多个可能位置解析 TSMaster 安装目录，<b>并根据当前进程位宽优先选择匹配的 bin</b>。
        /// 顺序：注册表 → TOSUN_HOME/TSMaster_HOME 环境变量 → 标准安装路径（x64 优先 bin64）→ 同级 bin/bin64 切换。
        /// </summary>
        private static string? ResolveTosunInstallDir()
        {
            // 工具方法：从 "bin" / "bin64" 目录反推出安装根目录
            static string? TryBinDirsUnder(string root)
            {
                if (string.IsNullOrEmpty(root)) return null;
                var bin64 = System.IO.Path.Combine(root, "bin64");
                var bin = System.IO.Path.Combine(root, "bin");
                bool isX64 = IntPtr.Size == 8;
                if (isX64 && System.IO.Directory.Exists(bin64)) return bin64;
                if (!isX64 && System.IO.Directory.Exists(bin)) return bin;
                // 退而求其次
                if (System.IO.Directory.Exists(bin)) return bin;
                if (System.IO.Directory.Exists(bin64)) return bin64;
                return null;
            }

            // 1) 注册表（32 位 TSMaster 注册到 HKLM\SOFTWARE\TOSUN 或 HKLM\SOFTWARE\WOW6432Node\TOSUN）
            try
            {
                foreach (var view in new[] {
                    Microsoft.Win32.RegistryView.Registry32,
                    Microsoft.Win32.RegistryView.Registry64 })
                {
                    using var baseKey = Microsoft.Win32.RegistryKey.OpenBaseKey(
                        Microsoft.Win32.RegistryHive.LocalMachine, view);
                    foreach (var subKey in new[] { @"SOFTWARE\TOSUN\TSMaster", @"SOFTWARE\TOSUN" })
                    {
                        using var k = baseKey.OpenSubKey(subKey);
                        if (k == null) { continue; }

                        // 1a) 优先尝试 libTSMaster_x64 / libTSMaster_x86（明确位宽）
                        var libKey = IntPtr.Size == 8 ? "libTSMaster_x64" : "libTSMaster_x86";
                        var libPath = k.GetValue(libKey) as string;
                        if (!string.IsNullOrEmpty(libPath) && System.IO.File.Exists(libPath))
                        {
                            var dir = System.IO.Path.GetDirectoryName(libPath);
                            if (!string.IsNullOrEmpty(dir) && System.IO.Directory.Exists(dir))
                            {
                                return dir;
                            }
                        }

                        // 1b) 退回到 InstallDir / Path / InstallPath
                        var dir2 = k.GetValue("InstallDir") as string
                                ?? k.GetValue("Path") as string
                                ?? k.GetValue("InstallPath") as string;
                        if (!string.IsNullOrEmpty(dir2) && System.IO.Directory.Exists(dir2))
                        {
                            // 注册表可能指向 bin 自身或 bin 的上一级，统一规范为 bin/bin64
                            var sub = TryBinDirsUnder(dir2);
                            if (sub != null) { return sub; }
                            // 如果本身就是 bin
                            if (System.IO.Path.GetFileName(dir2).Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                                System.IO.Path.GetFileName(dir2).Equals("bin64", StringComparison.OrdinalIgnoreCase))
                            {
                                return dir2;
                            }
                            return dir2;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // 注册表访问失败（权限 / 64-32 重定向）不致命：记 Debug 后继续按标准路径探测（AGENTS §5.2）
                if (FatalExceptionClassifier.IsFatal(ex)) throw;
                LogService.DefaultInstance?.Debug($"[TOSUN] 注册表查询安装目录失败，继续按标准路径探测: {ex.Message}");
            }

            // 2) 标准安装路径（按位宽优先选匹配目录）
            bool isX64 = IntPtr.Size == 8;
            var candidates = isX64
                ? new[] {
                    @"C:\Program Files (x86)\TOSUN\TSMaster\bin64",
                    @"C:\Program Files\TOSUN\TSMaster\bin64",
                    // 退路：x86 目录（位宽不匹配时 ProbeApiAvailable 会自动切到 bin64）
                    @"C:\Program Files (x86)\TOSUN\TSMaster\bin",
                    @"C:\Program Files\TOSUN\TSMaster\bin",
                }
                : new[] {
                    @"C:\Program Files (x86)\TOSUN\TSMaster\bin",
                    @"C:\Program Files\TOSUN\TSMaster\bin",
                    @"C:\Program Files (x86)\TOSUN\TSMaster\bin64",
                    @"C:\Program Files\TOSUN\TSMaster\bin64",
                };
            foreach (var c in candidates)
            {
                if (System.IO.Directory.Exists(c)) { return c; }
            }

            // 3) 环境变量
            var env = Environment.GetEnvironmentVariable("TOSUN_HOME")
                   ?? Environment.GetEnvironmentVariable("TSMaster_HOME");
            if (!string.IsNullOrEmpty(env))
            {
                var sub = TryBinDirsUnder(env);
                if (sub != null) { return sub; }
                if (System.IO.Directory.Exists(env)) { return env; }
            }

            return null;
        }

        /// <summary>读取 PE 文件头 Machine 字段。返回 0x14c=x86, 0x8664=x64。失败返回 0。</summary>
        private static ushort GetPeBitness(string pePath)
        {
            try
            {
                using var fs = System.IO.File.OpenRead(pePath);
                Span<byte> header = stackalloc byte[0x400];
                int read = fs.Read(header);
                if (read < 0x40) { return 0; }
                int e_lfanew = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(header.Slice(0x3C, 4));
                if (e_lfanew <= 0 || e_lfanew + 6 > read) { return 0; }
                return System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(e_lfanew + 4, 2));
            }
            catch (Exception ex)
            {
                // 读取/解析 PE 头失败按位宽未知（0）降级：致命异常仍向上传播（AGENTS §5.2）
                if (FatalExceptionClassifier.IsFatal(ex)) throw;
                LogService.DefaultInstance?.Debug($"[TOSUN] 读取 PE 位宽失败（按未知 0 处理）: {ex.Message}");
                return 0;
            }
        }

        private static bool IsMatchingBitness(string pePath)
        {
            ushort m = GetPeBitness(pePath);
            if (m == 0) { return true; }// 读不出来就不阻塞
            return (m == 0x8664) == (IntPtr.Size == 8);
        }

        /// <summary>若当前是 bin，则返回 bin64；若当前是 bin64，则返回 bin。返回 null 表示同级无候选。</summary>
        private static string? TrySiblingAltDir(string dir)
        {
            var parent = System.IO.Path.GetDirectoryName(dir);
            if (string.IsNullOrEmpty(parent)) { return null; }
            var name = System.IO.Path.GetFileName(dir);
            string altName = name.Equals("bin", StringComparison.OrdinalIgnoreCase) ? "bin64" : "bin";
            var alt = System.IO.Path.Combine(parent, altName);
            return System.IO.Directory.Exists(alt) ? alt : null;
        }

        /// <summary>
        /// Win32 Kernel32 原生方法封装（用于 DLL 路径扩展与显式加载）。
        /// </summary>
        private static class Kernel32
        {
            [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
            public static extern bool SetDllDirectory(string lpPathName);

            [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
            public static extern IntPtr LoadLibrary(string lpFileName);
        }

        /// <summary>管理进程级运行库的首开、末关；未提交的初始化不能被其他实例借用。</summary>
        private sealed class LibraryLifetime
        {
            // 只保护引用计数及转换标志。厂商调用在锁外执行，不与回调集合锁嵌套。
            private readonly object _state = new();
            private int _references;
            private bool _transition;
            private bool _unconfirmed;

            public void Acquire(Func<int> initialize, Func<int> add, Func<int> select, Action finalize)
            {
                lock (_state)
                {
                    while (_transition)
                    {
                        if (!Monitor.Wait(_state, TimeSpan.FromSeconds(3)))
                            throw new TimeoutException("等待 TOSUN 运行库初始化或卸载超时");
                    }
                    if (_unconfirmed)
                        throw new InvalidOperationException("TOSUN 运行库状态未确认，请重启应用");
                    if (_references > 0)
                    {
                        _references++;
                        return;
                    }
                    _transition = true;
                }

                bool initialized = false, committed = false, uncertain = true;
                try
                {
                    int code = initialize();
                    uncertain = false; // 初始化明确返回才可解释其结果；抛异常不能证明未取得库。
                    Check(code, "initialize_lib_tsmaster");
                    initialized = true;
                    uncertain = true;
                    Check(add(), "tsapp_add_application");
                    Check(select(), "tsapp_set_current_application");
                    committed = true;
                    uncertain = false;
                }
                catch (Exception failure) when (!FatalExceptionClassifier.IsFatal(failure))
                {
                    if (initialized)
                    {
                        try
                        {
                            finalize();
                            uncertain = false;
                        }
                        catch (Exception rollback) when (!FatalExceptionClassifier.IsFatal(rollback))
                        {
                            throw new AggregateException("TOSUN 初始化失败，回滚未确认，请重启应用", failure, rollback);
                        }
                    }
                    throw;
                }
                finally
                {
                    lock (_state)
                    {
                        _references = committed ? 1 : 0;
                        _unconfirmed = uncertain;
                        _transition = false;
                        Monitor.PulseAll(_state);
                    }
                }
            }

            private static void Check(int code, string operation)
            {
                if (code != 0)
                    throw new CanServiceException($"[TOSUN] {operation} 失败 (code={code})",
                        code, "TOSUN", CanErrorDomain.Tosun);
            }

            public void Release(Action finalize)
            {
                lock (_state)
                {
                    if (--_references != 0) return;
                    _transition = true;
                }
                bool confirmed = false;
                try
                {
                    finalize();
                    confirmed = true;
                }
                finally
                {
                    lock (_state)
                    {
                        _unconfirmed = !confirmed;
                        _transition = false;
                        Monitor.PulseAll(_state);
                    }
                }
            }
        }

        private void InitLibrary()
        {
            try
            {
                // 第一步：用反射预触发静态构造器，安全地判断 API 类型是否可以初始化
                // 若此处失败，后续所有 TsMasterApi.xxx() 调用都会重复抛出 TypeInitializationException
                if (!ProbeApiAvailable(_log))
                {
                    _libraryAvailable = false;
                    return;
                }

                Library.Acquire(
                    () => RunNative(() => OfficialTsMasterApi.initialize_lib_tsmaster(_appName)),
                    () => RunNative(() => OfficialTsMasterApi.tsapp_add_application(_appName)),
                    () => RunNative(() => OfficialTsMasterApi.tsapp_set_current_application(_appName)),
                    () => RunNative(OfficialTsMasterApi.finalize_lib_tsmaster));
                _ownsLibraryReference = true;
                _libraryAvailable = true;

                // FIFO 模式需启用接收 FIFO（Callback 模式不需要）
                if (!UseReceiveCallback)
                {
                    try
                    {
                        RunNative(() => OfficialTsMasterApi.tsfifo_enable_receive_fifo());
                        _log?.Info("[TOSUN] FIFO 接收已启用");
                    }
                    catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
                    {
                        _log?.Warn($"[TOSUN] tsfifo_enable_receive_fifo 失败: {ex.Message}");
                    }
                }
            }
            catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
            {
                _log?.Error(ex, "[TOSUN] 运行库加载失败");
                _libraryAvailable = false;
            }
        }

        private void FiniLibrary()
        {
            if (!_ownsLibraryReference) return;
            _ownsLibraryReference = false;
            Library.Release(() =>
            {
                // P0-1：此时 NativeCallGuard 已关闭，关闭阶段的 P/Invoke 统一经 RunNativeAtShutdown 串行执行。
                RunNativeAtShutdown(() =>
                {
                    if (!UseReceiveCallback)
                        OfficialTsMasterApi.tsfifo_disable_receive_fifo();
                    OfficialTsMasterApi.finalize_lib_tsmaster();
                });
                lock (_libLock)
                {
                    RetiredRxCallbacks.Clear();
                    UsbCallbackRoots.Clear();
                }
            });
        }

        /// <summary>
        /// 防御性 override：<b>当前永远不会被基类调用</b>（因为 GetAvailableChannels 已被重写为直接返回缓存）。
        /// 保留此 override 是为了防止未来误删 GetAvailableChannels override 后，
        /// 基类兜底路径把"CH0: TC1013 CH0 [S/N]"这种理论值塞进下拉框——
        /// 直接抛异常强制走 GetCurrentChannelMappings，保证 TOSUN 下拉框 100% 反映 TSCAN server 真实映射。
        /// </summary>
        protected override IReadOnlyList<CanChannelInfo> ProbeAvailableChannels()
        {
            // TOSUN 不再用"理论值"填充下拉框：通道列表只反映 TSCAN server 当前真实存在的映射。
            throw new NotSupportedException(
                "TOSUN 通道列表应通过 GetCurrentChannelMappings() 读取 TSCAN server 真实映射，" +
                "不要走 ProbeAvailableChannels 兜底。");
        }

        /// <summary>
        /// 读取 TSCAN server 当前生效的"应用逻辑通道 → 物理硬件"映射（<c>tsapp_get_mapping</c>）。
        /// 严格按 server 端真实存在的映射取数，不做任何"按物理设备顺序兜底"之类的伪绑定。
        /// <para>关键实现：</para>
        /// <list type="bullet">
        ///   <item>不依赖 <c>tsapp_get_can_channel_count</c>（弹窗时还没声明 channel count，固定返回 0）。</item>
        ///   <item>直接循环 FAppChannelIndex 0..63 逐条查 <c>tsapp_get_mapping</c>。</item>
        ///   <item><b>严格字段校验</b>：server 对未声明的逻辑通道也会返回 ret=0 + 全零字段，
        ///         所以必须额外校验 <c>FHWDeviceName 非空</c> 且 <c>FHWIndex 在已枚举的物理设备范围内</c>
        ///         才算"真实映射"。</item>
        ///   <item>显示名用 server 返回的真实字段（FAppChannelType + FAppChannelIndex + FHWDeviceName + FHWChannelIndex）。</item>
        ///   <item>FAppName 始终清零——避开我们传错 appName 时 server 端做 strcmp 把后面垃圾字节算进去的问题。</item>
        /// </list>
        /// </summary>
        public IReadOnlyList<CanChannelInfo> GetCurrentChannelMappings()
        {
            ThrowIfDisposed();
            if (!_libraryAvailable) { return Array.Empty<CanChannelInfo>(); }
            try
            {
                // 关键：不依赖 tsapp_get_can_channel_count。
                // tsapp_get_can_channel_count 是"本进程通过 set_can_channel_count 声明的逻辑通道数"，
                // 弹 TSMaster 窗口时还没连接过，固定返回 0——直接用它会 return 空。
                // 改用"按 FAppChannelIndex 0..MaxAppChannels 逐条查 tsapp_get_mapping"的硬扫方式。

                // 先枚举物理硬件数，用于校验 mapping.FHWIndex 是否在合法范围内。
                // server 对未声明的逻辑通道也会返回 ret=0 + FHWIndex=0 的"全零假数据"，
                // 此时 FHWIndex=0 恰好等于"枚举到的第一个硬件索引"——会误判。
                // 所以仅靠 FHWIndex 边界不够，必须配合 FHWDeviceName 非空才靠谱。
                int hwCount = 0;
                try
                {
                    RunNative(() => OfficialTsMasterApi.tsapp_enumerate_hw_devices(ref hwCount));
                }
                catch (Exception ex)
                {
                    // 枚举失败时退回到只校验 FHWDeviceName（业务降级）；致命异常不吞（AGENTS §5.2）
                    if (FatalExceptionClassifier.IsFatal(ex)) throw;
                    LogDebug($"[TOSUN] 枚举物理硬件失败，退回到仅校验 FHWDeviceName: {ex.Message}");
                }

                // ★【性能优化】S/N 反查缓存：一次性遍历所有硬件设备，按"设备名 → S/N"构建字典。
                // 避免在 for 循环内每个 channel 都重新调 enumerate + get_hw_info。
                // 设备名匹配用 OrdinalIgnoreCase（TSMaster 返回的设备名大小写不稳定）。
                var serialByDevName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    for (int hwIdx = 0; hwIdx < hwCount; hwIdx++)
                    {
                        var info = new TLIBHWInfo();
                        if (RunNative(() => OfficialTsMasterApi.tsapp_get_hw_info_by_index(hwIdx, ref info)) == 0)
                        {
                            var hwDevName = DecodeFixedAnsi(info.FDeviceName!, 32);
                            if (!string.IsNullOrEmpty(hwDevName) && !serialByDevName.ContainsKey(hwDevName))
                            {
                                serialByDevName[hwDevName] = DecodeFixedAnsi(info.FSerialString!, 64);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    // 拿不到 S/N 不影响映射（业务降级）；致命异常不吞（AGENTS §5.2）
                    if (FatalExceptionClassifier.IsFatal(ex)) throw;
                    LogDebug($"[TOSUN] 读取硬件 S/N 失败，跳过 S/N 反查缓存: {ex.Message}");
                }

                // 【重要】按官方契约必须指定 FAppName：不同 application 的映射相互独立，
                // TSMaster GUI 的映射默认位于 "TSMaster" 应用下。
                // 查询源应用名可通过 ALLINONE_TOSUN_MAPPING_APP_NAME 覆盖；
                // 连接时仍用 _appName 写入本应用自己的映射，二者职责分离。
                string mappingSourceAppName = CanDiagnosticsOptions.TosunMappingSourceAppName;
                _log?.Info($"[TOSUN] get_mapping 查询应用名='{mappingSourceAppName}'");
                var result = new List<CanChannelInfo>();

                for (int i = 0; i < MaxAppChannels; i++)
                {
                    var mapping = new TLIBTSMapping
                    {
                        FAppName = ToFixedAnsi(mappingSourceAppName),
                        FAppChannelIndex = i,
                        FAppChannelType = TLIBApplicationChannelType.APP_CAN,
                        FHWDeviceType = TLIBBusToolDeviceType.TS_USB_DEVICE,
                        FHWIndex = 0,
                        FHWChannelIndex = 0,
                        FHWDeviceSubType = 0,
                        FHWDeviceName = new byte[32],
                        FMappingDisabled = 0,
                    };

                    int rr = RunNative(() => OfficialTsMasterApi.tsapp_get_mapping(ref mapping));
                    if (rr != 0 || mapping.FMappingDisabled != 0)
                    {
                        continue;
                    }

                    string chTypeName = MapChannelType(mapping.FAppChannelType);
                    int appChIdx = mapping.FAppChannelIndex;

                    // 严格校验映射有效性：必须基于原始 FHWDeviceName，不能用枚举名回退值，
                    // 否则 FHWDeviceName 为空但 FHWDeviceSubType 非 0 的“半初始化映射”会绕过校验。
                    // server 对未声明的逻辑通道也会返回 ret=0 + 全零字段；连接成功后，
                    // TSMaster 会为未分配通道创建 "default" 设备名的默认映射，需一并排除。
                    string devName = mapping.FHWDeviceName == null
                        ? string.Empty
                        : DecodeFixedAnsi(mapping.FHWDeviceName, 32);
                    int hwChIdx = mapping.FHWChannelIndex;

                    if (string.IsNullOrEmpty(devName)
                        || devName.Equals("default", StringComparison.OrdinalIgnoreCase))
                    { continue; }
                    if (hwCount > 0 && (mapping.FHWIndex < 0 || mapping.FHWIndex >= hwCount))
                    { continue; }

                    string serial = serialByDevName.TryGetValue(devName, out var s) ? s : "";

                    string chName = $"{chTypeName} CH{appChIdx} → {devName} CH{hwChIdx}"
                        + (string.IsNullOrEmpty(serial) ? "" : $" [{serial}]");

                    result.Add(new CanChannelInfo
                    {
                        ChannelValue = appChIdx,
                        ChannelName = chName,
                        HardwareIndex = mapping.FHWIndex,
                        HardwareChannel = hwChIdx,
                        TosunDeviceSubType = mapping.FHWDeviceSubType,
                        HardwareDeviceName = devName,
                        HardwareDeviceType = (int)mapping.FHWDeviceType,
                        AppChannelType = (int)mapping.FAppChannelType,
                        Serial = serial,
                    });
                }

                _log?.Info($"[TOSUN] 通道映射查询: app='{mappingSourceAppName}', 找到 {result.Count} 条");

                // 物理在位门控（方案 A：TSMaster 设备名驱动，不依赖 OS USB VID）：
                // TSCAN server 的映射/硬件枚举会滞后于物理插拔，不能单独作为"通道是否有效"的权威。
                // 这里用 TSMaster 自身"当前在线设备名集合"（tsapp_enumerate_hw_devices 的 FDeviceName）
                // 与每条映射的 FHWDeviceName 求交，剔除已物理移除的通道。
                // 设备名来自 TSMaster 域（如 "TC1013"），与 OS USB VID / 设备型号无关，换设备/换厂商天然兼容。
                // 枚举失败或返回空集合时保守保留（避免 TSMaster 瞬态未就绪误清空）。
                try
                {
                    int before = result.Count;
                    if (before > 0)
                    {
                        result = result.FindAll(r => IsHardwareDeviceOnline(r.HardwareDeviceName));
                        if (result.Count != before)
                            _log?.Info($"[TOSUN] 物理在位校验(设备名驱动): 剔除 {before - result.Count} 条 TSMaster 当前不在线的通道");
                    }
                }
                catch (Exception ex)
                {
                    _log?.Warn($"[TOSUN] 物理在位校验失败，保守保留映射: {ex.Message}");
                }

                // 按 ChannelValue 排序，让 UI 显示稳定
                result.Sort((a, b) => a.ChannelValue.CompareTo(b.ChannelValue));
                return result;
            }
            catch (Exception ex)
            {
                _log?.Warn($"[TOSUN] 读取 channel mapping 失败: {ex.Message}");
                return Array.Empty<CanChannelInfo>();
            }
        }

        /// <summary>TLIBApplicationChannelType → 显示用字符串</summary>
        private static string MapChannelType(TLIBApplicationChannelType t) => t switch
        {
            TLIBApplicationChannelType.APP_CAN => "CAN",
            TLIBApplicationChannelType.APP_LIN => "LIN",
            TLIBApplicationChannelType.APP_FlexRay => "FlexRay",
            TLIBApplicationChannelType.APP_Ethernet => "Ethernet",
            TLIBApplicationChannelType.APP_AI => "AI",
            TLIBApplicationChannelType.APP_AO => "AO",
            TLIBApplicationChannelType.APP_DI => "DI",
            TLIBApplicationChannelType.APP_DO => "DO",
            TLIBApplicationChannelType.APP_GPS => "GPS",
            _ => $"APP({t})",
        };

        /// <summary>
        /// 用 TSCAN server 真实映射覆盖缓存的通道列表。
        /// 由 CanServiceManager.AsyncOpenTosunGui 在弹出"硬件配置"和"通道映射"窗口后调用，
        /// 让 CanChannels 与 server 端落库的绑定关系保持一致。
        /// </summary>
        public void UpdateChannelList(IReadOnlyList<CanChannelInfo> channels)
        {
            ThrowIfDisposed();
            if (channels == null) { return; }
            _cachedChannels = channels;
            CachedChannelCount = channels.Count;
            _log?.Info($"[TOSUN] 通道列表已更新，共 {channels.Count} 条");
        }

        /// <summary>对外暴露当前缓存的通道列表（避免重复调用底层 API）。</summary>
        public IReadOnlyList<CanChannelInfo> CachedChannels => _cachedChannels;

        /// <summary>
        /// 从 TSCAN server 读取真实通道映射并覆盖本地缓存。
        /// 修复 P1：返回值改为 CanMappingRefreshResult 区分成功/失败/0 条，
        /// VM 端可观察具体状态，UI 不再静默显示过期数据。
        /// </summary>
        public CanMappingRefreshResult RefreshChannelMappingsFromServer()
        {
            ThrowIfDisposed();
            try
            {
                var realMappings = GetCurrentChannelMappings();
                // 关键：无条件覆盖本地缓存——这样用户在 TSMaster GUI 取消映射后再刷新，
                // ComboBox 也会同步清空，而不是继续显示旧的"假映射"。
                UpdateChannelList(realMappings);
                _realMappingLoaded = true;
                if (realMappings.Count > 0)
                { _log?.Info($"[TOSUN] 已用 TSCAN server 真实映射刷新 CanChannels，共 {realMappings.Count} 条"); }
                else
                { _log?.Info("[TOSUN] TSCAN server 暂未配置映射（用户首次使用或已在 Channel Mapping 窗口取消），CanChannels 已清空"); }
                return CanMappingRefreshResult.Success(realMappings.Count);
            }
            catch (Exception ex)
            {
                _log?.Warn($"[TOSUN] 刷新真实通道映射失败: {ex.Message}");
                return CanMappingRefreshResult.Failed(ex.Message);
            }
        }

        /// <summary>
        /// 覆盖基类：直接返回缓存，避免每次都重新枚举硬件。
        /// 上层 VM/View 应该用此结果构建 CanChannels 下拉框。
        /// 如果 <c>_realMappingLoaded</c> 为 false（用户尚未打开 TSMaster GUI 或尚未读取真实映射），
        /// 直接返回空列表，不在下拉框里显示"理论值"。
        /// <para>
        /// <b>关键</b>：取消所有"ProbeAvailableChannels 兜底"分支——
        /// 一旦走到 Probe，就会把 <c>CH0: TC1013 CH0 [S/N]</c> 这种"理论值"塞进下拉框，
        /// 跟用户已取消的 TSCAN 真实映射完全不一致。TOSUN 驱动下，下拉框必须 100% 反映
        /// TSCAN server 当前真实存在的映射，没有就显示空。
        /// </para>
        /// </summary>
        public override IReadOnlyList<CanChannelInfo> GetAvailableChannels()
        {
            if (!_realMappingLoaded) { return Array.Empty<CanChannelInfo>(); }
            // 即便 _realMappingLoaded=true 也只返回缓存的"真实映射"。
            // 缓存为空 = TSCAN server 暂未配置或用户已取消映射 → 下拉框显示空。
            return _cachedChannels;
        }

        /// <summary>
        /// 热插拔重扫描：实时向 TSCAN server 重新枚举物理设备与逻辑通道映射，
        /// 无条件覆盖本地缓存（复用 <see cref="RefreshChannelMappingsFromServer"/>）。
        /// TOSUN 的通道由 TSMaster server 侧映射决定，重扫描即重新读取 server 真实映射。
        /// <para>
        /// <b>设备拔出检测（回调模式主路径）</b>：TOSUN 回调接收在设备拔出时<b>无错误回调</b>
        /// （不再收到帧而已），无法像 Kvaser 那样在接收循环即时发现。故在热插拔事件触发的
        /// 重扫描中做活跃性校验——重枚举后若<b>已连接通道</b>对应的映射从 server 消失
        /// （物理设备已拔出，<c>GetCurrentChannelMappings</c> 会将其过滤掉），
        /// 经 <see cref="HardwareServiceBase.MarkChannelFaulted"/> 上报 Faulted，
        /// 驱动自行清理。仅在重扫描<b>成功</b>时判定，避免枚举瞬态失败误报。
        /// </para>
        /// </summary>
        public IReadOnlyList<CanChannelInfo> RescanChannels()
        {
            ThrowIfDisposed();
            return ScanWithLifecycleGate(RescanMappedChannels, GetAvailableChannels);
        }

        private IReadOnlyList<CanChannelInfo> RescanMappedChannels()
        {
            try
            {
                ChannelCtx[] channels;
                lock (_chLock) channels = _channels.Values.ToArray();
                var result = RefreshChannelMappingsFromServer();
                if (!result.IsSuccess) return _cachedChannels;
                foreach (var ctx in channels)
                {
                    int connectedCh = ctx.Channel;
                    var connectedHwName = ctx.DeviceName;
                    // 失效判定 1：重枚举后该逻辑通道映射从 server 消失（GetCurrentChannelMappings
                    // 会过滤掉已移除硬件的映射）。
                    bool mappingPresent = _cachedChannels.Any(c => c.ChannelValue == connectedCh);

                    // 失效判定 2：物理设备在线性显式校验（与 Kvaser 严格过滤对称，覆盖
                    // "映射仍残留但物理设备已消失"的边缘情况）——枚举当前在线物理设备，
                    // 连接时引用的硬件设备名不在在线集合中即判定拔出。
                    bool hardwareOnline = true;
                    if (!string.IsNullOrEmpty(connectedHwName))
                        hardwareOnline = IsHardwareDeviceOnline(connectedHwName);

                    if (!mappingPresent || !hardwareOnline)
                    {
                        var reason = !mappingPresent
                            ? $"热插拔重扫描发现通道 {connectedCh} 对应硬件已移除（TSCAN server 映射消失）"
                            : $"热插拔重扫描发现通道 {connectedCh} 的物理设备 {connectedHwName} 已离线";
                        _log?.Warn($"[TOSUN] {reason}");
                        MarkChannelFaulted(connectedCh, reason);
                    }
                }

                return _cachedChannels;
            }
            catch (Exception ex)
            {
                _log?.Warn($"[TOSUN] 热插拔通道重扫描失败：{ex.Message}");
                return Array.Empty<CanChannelInfo>();
            }
        }

        /// <summary>
        /// 判定指定 TOSUN 设备当前是否物理在线（热插拔拔出检测，方案 A：TSMaster 设备名驱动）。
        /// <para>
        /// 用 <c>tsapp_enumerate_hw_devices</c> + <c>tsapp_get_hw_info_by_index</c> 遍历 TSMaster 当前在线的硬件，
        /// 按 <paramref name="deviceName"/> 与 <c>FDeviceName</c> 做 <see cref="StringComparison.OrdinalIgnoreCase"/> 匹配。
        /// 设备名来自 TSMaster 自身域（如 "TC1013"），与 OS USB VID / 设备型号无关，换设备/换厂商天然兼容。
        /// </para>
        /// 枚举失败、返回空集合、或无法确认时返回 <c>true</c>（保守判定，避免瞬态故障误报拔出）。
        /// </summary>
        private bool IsHardwareDeviceOnline(string deviceName)
        {
            if (string.IsNullOrEmpty(deviceName))
                return true; // 无设备名无法校验：保守保留

            try
            {
                int hwCount = 0;
                if (RunNative(() => OfficialTsMasterApi.tsapp_enumerate_hw_devices(ref hwCount)) != 0)
                    return true; // 枚举 API 失败：保守保留
                if (hwCount == 0)
                    return true; // TSMaster 未枚举到任何设备（可能瞬态未就绪）：保守保留，避免误清空

                for (int i = 0; i < hwCount; i++)
                {
                    var info = new TLIBHWInfo();
                    if (RunNative(() => OfficialTsMasterApi.tsapp_get_hw_info_by_index(i, ref info)) != 0)
                        continue;
                    var onlineName = DecodeFixedAnsi(info.FDeviceName!, 32);
                    if (!string.IsNullOrEmpty(onlineName)
                        && onlineName.Equals(deviceName, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                return false; // TSMaster 在线设备集中不含该设备名 → 已物理移除
            }
            catch (Exception ex)
            {
                _log?.Debug($"[TOSUN] 物理设备在线性枚举异常，保守视为在线: {ex.Message}");
                return true;
            }
        }

        /// <summary>
        /// 把字符串写入 TSMaster 固定长度 <c>char[n]</c> 字段：ASCII、NUL 结尾、超长截断。
        /// 官方结构体的 FAppName 为 <c>char[32]</c>，因此最多写入 31 个字符 + NUL。
        /// </summary>
        private static byte[] ToFixedAnsi(string value, int size = 32)
        {
            var buffer = new byte[size];
            if (string.IsNullOrEmpty(value)) return buffer;

            var bytes = System.Text.Encoding.ASCII.GetBytes(value);
            Array.Copy(bytes, buffer, Math.Min(bytes.Length, size - 1));
            return buffer;
        }

        /// <summary>
        /// 把 TSMaster 给的固定长度 byte[] 转成可读字符串。去除尾部 NUL 与空白。
        /// </summary>
        private static string DecodeFixedAnsi(byte[] buffer, int maxLen)
        {
            if (buffer == null) { return string.Empty; }
            int len = Math.Min(buffer.Length, maxLen);
            int end = 0;
            while (end < len && buffer[end] != 0) end++;
            try { return System.Text.Encoding.ASCII.GetString(buffer, 0, end).Trim(); }
            catch (ArgumentException) { return string.Empty; } // 参数越界等解码异常（正常不可达）按业务降级返回空串
        }

        /// <summary>
        /// 注册 TSMaster 原生 USB 拔出事件（方案 C：register_usb_removal_event）。
        /// <para>
        /// 回调来自 TSCAN server 内部 USB 监视（TSMaster 原生线程），携带被拔设备的 VidPid 与 Serial，
        /// 与各通道连接时保存的设备序列号比对——仅当<b>当前连接的
        /// TOSUN 设备</b>被物理拔出才经 <see cref="HardwareServiceBase.MarkChannelFaulted"/> 上报
        /// Faulted，驱动执行断开清理，VM 仅刷新界面。
        /// 相比 WM_DEVICECHANGE（全系统广播、无设备标识，任何无关 USB 插拔都触发）实现精确热插拔检测。
        /// </para>
        /// 序列号任一侧缺失无法精确比对时保守视为本设备拔出（TSMaster 事件域远窄于系统级广播）。
        /// <para>
        /// 线程安全：依赖 <c>HardwareServiceBase._connectLock</c> 串行化连接/断开操作
        /// （与 <c>_callbackRegistered</c> 同一约定），不会并发进入此方法。
        /// </para>
        /// </summary>
        private void RegisterUsbRemovalEvent(Func<TOnUSBPlugEvent, int> register)
        {
            if (_usbRemovalEventRegistered) return;

            _usbRemovalCallback = (string vidPid, string serial) =>
            {
                // P0-5：回调入口进入原生租约——Dispose 卸载库前会等待在途回调退出，
                // 服务关闭后新回调被拒绝（忽略）
                try { EnterNative(); }
                catch (ObjectDisposedException) { return; }

                try
                {
                    if (!_usbRemovalEventRegistered || _usbUnregistrationPending) return;
                    // 在通道表锁内快照故障处理动作（捕获代次），离锁后才调度清理。
                    Action[] faults;
                    lock (_chLock)
                    {
                        faults = _channels.Values.Where(c => c.IsOpen &&
                            (string.IsNullOrEmpty(c.DeviceSerial) || string.IsNullOrEmpty(serial) ||
                             string.Equals(c.DeviceSerial, serial, StringComparison.OrdinalIgnoreCase)))
                            .Select(c => CaptureChannelFault(c.Channel, $"物理设备 {c.DeviceName} 已拔出（USB 移除事件）"))
                            .OfType<Action>().ToArray();
                    }
                    foreach (var fault in faults) fault();
                }
                catch (Exception ex)
                {
                    // 与 _rxCallback 同一铁律：回调内任何异常必须吞掉，防止 TSMaster 停止调用此回调
                    _log?.Error(ex, "[TOSUN] USB 拔出回调异常 — 已吞掉防止回调链中断");
                }
                finally
                {
                    ExitNative(); // 与入口 EnterNative 成对
                }
            };

            try
            {
                int ret = register(_usbRemovalCallback);
                if (ret != 0)
                {
                    _log?.Warn($"[TOSUN] USB 拔出事件注册失败 ret={ret}（回退：由热插拔重扫描活跃性校验兜底）");
                    _usbRemovalCallback = null;
                    return;
                }
                _usbRemovalEventRegistered = true;
                lock (_libLock) UsbCallbackRoots.Add(_usbRemovalCallback);
                _log?.Info("[TOSUN] TSMaster USB 拔出事件已注册（连接态热插拔精确检测，方案 C）");
            }
            catch (Exception ex)
            {
                _log?.Warn($"[TOSUN] USB 拔出事件注册异常（回退：由热插拔重扫描活跃性校验兜底）: {ex.Message}");
                _usbRemovalCallback = null;
            }
        }

        /// <summary>
        /// 注销 TSMaster 原生 USB 拔出事件并清空连接设备快照。
        /// 最后一个通道断开时调用（无连接时无需监听）；致命异常恢复 / Dispose 时强制调用。
        /// </summary>
        private bool UnregisterUsbRemovalEvent(Func<TOnUSBPlugEvent, int> unregister)
        {
            var callback = _usbRemovalCallback;
            if (!_usbRemovalEventRegistered || callback == null) return true;
            _usbUnregistrationPending = true;
            try
            {
                int code = unregister(callback);
                if (code != 0)
                {
                    _log?.Warn($"[TOSUN] USB 回调注销未确认 (code={code})，保留原委托");
                    return false;
                }
                lock (_libLock) UsbCallbackRoots.Remove(callback);
                _usbRemovalEventRegistered = false;
                _usbRemovalCallback = null;
                _usbUnregistrationPending = false;
                return true;
            }
            catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
            {
                _log?.Warn($"[TOSUN] USB 回调注销异常，保留原委托: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 连接 TOSUN 硬件通道。
        ///
        /// 【连接工作流】
        /// 1. 解析映射参数：唯一来源 = server 真实缓存映射（_cachedChannels），缺失则 fail-fast 失败
        /// 2. 声明逻辑通道总数：目标通道号+1
        /// 3. 设置通道映射：调用 tsapp_set_mapping_verbose
        /// 4. 验证映射：用 tsapp_get_mapping 回读确认（仅日志，不阻塞）
        /// 5. 连接硬件：tsapp_connect
        /// 6. 配置波特率：CAN 仲裁域 + 可选 CAN FD 数据域
        /// 7. 注册通道状态，准备接收
        ///
        /// 【映射参数来源】
        /// - 唯一权威来源：TSCAN server 真实映射（_cachedChannels，用户经 GUI 配置或手动刷新确认）。
        ///   缓存找不到目标通道时直接抛 CanServiceException 失败（提示刷新映射），
        ///   不再用 config 合成 deviceName/deviceType 等理论值硬连（deviceType 硬编码 TS_USB_DEVICE
        ///   会误连虚拟设备、deviceName 枚举名不可靠，极易 code=81）。
        /// </summary>
        protected override async Task<bool> AsyncConnectHardware(CanChannelConfig config, CancellationToken ct)
        {
            EnsureDisconnectConfirmed();
            CheckLibrary();
            return await Task.Run(() =>
            {
                lock (_globalSessionLock)
                {
                ReserveConnection();
                // P1-5：回滚路径需要映射参数；catch 块不可见 try 内的局部变量，故提前声明。
                TLIBApplicationChannelType appChannelType = default;
                TLIBBusToolDeviceType deviceType = default;
                try
                {
                    // ========== Step 1: 解析映射参数（唯一来源 = TSCAN server 真实缓存映射） ==========
                    if (_usbUnregistrationPending && !UnregisterUsbRemovalEvent(
                        cb => RunNative(() => OfficialTsMasterApi.unregister_usb_removal_event(cb))))
                        throw new CanServiceException("旧 USB 回调注销未确认，拒绝建立新连接",
                            hardwareType: "TOSUN", domain: CanErrorDomain.Tosun);
                    // 快照一次缓存，保证映射解析与后续完整性校验使用同一份列表。
                    var cachedChannels = _cachedChannels ?? Array.Empty<CanChannelInfo>();
                    CanChannelInfo? targetMapping = null;
                    if (_realMappingLoaded && cachedChannels.Count > 0)
                    {
                        targetMapping = cachedChannels.FirstOrDefault(
                            m => m.ChannelValue == config.ChannelNumber && m.HardwareIndex >= 0);
                    }

                    // fail-fast：TOSUN 通道映射的唯一权威来源是 TSCAN server（经 GUI 配置或手动刷新确认）。
                    // 缓存找不到目标通道 = 映射未加载/已失效。不再用 config 合成 deviceName/deviceType/appChannelType
                    // 等理论值硬连（deviceType 硬编码 TS_USB_DEVICE 会误连虚拟设备，deviceName 用枚举名不可靠，
                    // 极易 code=81）——直接失败并提示刷新映射，与显示侧"只反映 server 真实映射"原则一致。
                    if (targetMapping == null)
                    {
                        _log?.Error($"[TOSUN] 通道 {config.ChannelNumber} 无有效 server 映射" +
                                    $"（_realMappingLoaded={_realMappingLoaded}），请先在 TSMaster GUI 配置映射" +
                                    "并点击\"刷新映射\"后重试");
                        throw new CanServiceException(
                            $"通道 {config.ChannelNumber} 的 TOSUN 映射未加载或已失效，请刷新通道映射后重试",
                            hardwareType: "TOSUN",
                            domain: CanErrorDomain.Tosun);
                    }

                    int hwIdx = targetMapping.HardwareIndex;
                    int hwChannel = targetMapping.HardwareChannel;
                    var deviceSubType = (TLIB_TS_Device_Sub_Type)targetMapping.TosunDeviceSubType;
                    string deviceName = targetMapping.HardwareDeviceName;
                    deviceType = (TLIBBusToolDeviceType)targetMapping.HardwareDeviceType;
                    appChannelType = (TLIBApplicationChannelType)targetMapping.AppChannelType;
                    _log?.Info($"[TOSUN] 映射参数来源=server缓存: hwIdx={hwIdx}, hwCh={hwChannel}, " +
                               $"devSubType={deviceSubType}, devName={deviceName}, " +
                               $"devType={deviceType}, appChType={appChannelType}");

                    // 已有全局连接时新增通道：tsapp_connect/set_mapping 是全局操作，
                    // 不能只给新通道设映射后跳过 connect。这里做一次受控的“全量重放”：
                    // 暂停接收 → tsapp_disconnect → 重设通道数/映射/波特率 → tsapp_connect。
                    bool alreadyOpen;
                    lock (_chLock)
                        alreadyOpen = _channels.TryGetValue(config.ChannelNumber, out var existingCtx) && existingCtx.IsOpen;

                    if (_isGloballyConnected && !alreadyOpen)
                    {
                        ReconnectActiveSessionForNewChannelLocked(config, targetMapping);
                        return true;
                    }

                    // 可选的全量映射校验：默认关闭（允许稀疏映射）；
                    // 开启时必须在会话级原生调用（set_can_channel_count/connect）之前失败。
                    ValidateFullChannelMapping(
                        cachedChannels.Select(c => c.ChannelValue),
                        config.ChannelNumber,
                        CanDiagnosticsOptions.RequireFullChannelMapping);

                    // ========== Step 2: 声明逻辑通道总数 ==========
                    // 官方文档只定义 set_can_channel_count 为“application CAN 通道总数”，
                    // 未要求所有通道都必须映射；未映射通道由 TSMaster 创建 default 映射。
                    // 因此本路径只映射当前通道，总数取“最大通道号 + 1”。
                    // 只能增大，不能缩小：缩小会破坏已连接的高编号通道映射。
                    int totalLogicalChannels = Math.Max(config.ChannelNumber + 1, _declaredChannelCount);
                    _log?.Info($"[TOSUN] totalLogicalChannels={totalLogicalChannels} (ch={config.ChannelNumber})");

                    int ret = RunNative(() => OfficialTsMasterApi.tsapp_set_can_channel_count(totalLogicalChannels));
                    if (ret != 0)
                        throw new CanServiceException(
                            $"set_can_channel_count fail (count={totalLogicalChannels}, code={ret}): {GetTsMasterErrorDescription(ret)}",
                            ret, "TOSUN", domain: CanErrorDomain.Tosun);
                    _log?.Info($"[TOSUN] set_can_channel_count 成功: {totalLogicalChannels}");

                    // ========== Step 3: 设置通道映射 ==========
                    // 注意：参数必须与 TSMaster 端实际硬件信息一致，否则映射无效导致 code=81
                    ret = RunNative(() => OfficialTsMasterApi.tsapp_set_mapping_verbose(
                        _appName, appChannelType,
                        config.ChannelNumber, deviceName,
                        deviceType,
                        (int)deviceSubType, hwIdx,
                        hwChannel, true));
                    if (ret != 0)
                    {
                        throw new CanServiceException(
                            $"set_mapping fail (device={deviceName}, hwIdx={hwIdx}, hwCh={hwChannel}, code={ret}): {GetTsMasterErrorDescription(ret)}",
                            ret, "TOSUN", domain: CanErrorDomain.Tosun);
                    }
                    _log?.Info($"[TOSUN] set_mapping_verbose 成功: ch={config.ChannelNumber}, device={deviceName}, hwIdx={hwIdx}, hwCh={hwChannel}");

                    // ========== Step 4: 验证映射（仅日志，不阻塞连接） ==========
                    try
                    {
                        var verifyMapping = new TLIBTSMapping
                        {
                            FAppName = ToFixedAnsi(CanDiagnosticsOptions.TosunMappingSourceAppName),
                            FAppChannelIndex = config.ChannelNumber,
                            FAppChannelType = appChannelType,
                            FHWDeviceType = deviceType,
                            FHWIndex = 0,
                            FHWChannelIndex = 0,
                            FHWDeviceSubType = 0,
                            FHWDeviceName = new byte[32],
                            FMappingDisabled = 0,
                        };
                        int verifyRet = RunNative(() => OfficialTsMasterApi.tsapp_get_mapping(ref verifyMapping));
                        string verifyDevName = DecodeFixedAnsi(verifyMapping.FHWDeviceName, 32);
                        _log?.Info($"[TOSUN] 映射验证: ret={verifyRet}, disabled={verifyMapping.FMappingDisabled}, " +
                                   $"devName={verifyDevName}, hwIdx={verifyMapping.FHWIndex}, hwCh={verifyMapping.FHWChannelIndex}");
                    }
                    catch (Exception ex)
                    {
                        LogDebug($"[TOSUN] 映射验证失败（不影响连接）: {ex.Message}");
                    }

                    // ========== Step 4.5: 配置波特率 / FD（必须在 tsapp_connect 之前） ==========
                    // 【P0-TOSUN 根因修复】TSMaster 的 tsapp_connect() 会按"当前已生效的波特率/FD 模式"
                    // 立即让控制器上线。若先 connect（控制器以经典 CAN 上线）再调用
                    // tsapp_configure_baudrate_canfd 把通道从经典 CAN 运行时切换到 CAN FD 模式，
                    // TC1013 控制器会卡在错误/总线关闭态：表现为回调持续刷 0x1FFFFFFF 幽灵帧、
                    // TX ret=0 但无任何有效 RX（即"Bus On 后通信失败"，Kvaser 因显式 canBusOn 且走经典 CAN 不受影响）。
                    // 正确顺序：set_channel_count → set_mapping → 【配置波特率/FD】→ tsapp_connect。
                    // FD 模式由下方 tsapp_configure_baudrate_canfd 决定（经典 CAN 配置不切 FD）。
                    // 第 3 参数 = 只听模式（AListenOnly），按用户勾选传；
                    // 第 4 参数 = 板载 120Ω 终端电阻（AInstallTermResistor120Ohm）：
                    // 本工具不提供终端电阻开关，固定传 false，避免在已装外部终端的总线上
                    // 误并出 60Ω 负载；需要时请在硬件侧配置。
                    // TSMaster 的 tsapp_configure_baudrate_can / _canfd 第 2/3 参数需要 kbps，
                    // config.Baudrate / FdBaudrate 规范单位为 bps，此处按 /1000.0f 转换为 kbps，
                    // 仅作用于 TSMaster 边界，Kvaser 侧代码（直接使用 bps）完全不受影响。
                    // 波特率/FD 配置失败时映射已下发：撤销映射，避免残留映射被后续全局连接误带上线。
                    try { ConfigureChannelBaudrateLocked(config); }
                    catch
                    {
                        TryRollbackMapping(config.ChannelNumber, appChannelType, deviceType);
                        throw;
                    }

                    // 位时序告警与 FD 数据段配置已收敛到 ConfigureChannelBaudrateLocked。

                    // ========== Step 5: 连接硬件 ==========
                    // tsapp_connect() 是全局操作，连接所有已配置通道。
                    // 使用 _isGloballyConnected 标记避免重复调用导致已连接通道被重新连接。
                    if (!_isGloballyConnected)
                    {
                        // 非零返回与抛异常不同：后者无法证明原生侧没有建立连接。
                        _disconnectPending = true;
                        ret = RunNative(() => OfficialTsMasterApi.tsapp_connect());
                        _disconnectPending = false;
                        if (ret != 0)
                        {
                            // 回滚映射：连接失败时清理已设置的映射，避免残留错误映射影响后续连接
                            TryRollbackMapping(config.ChannelNumber, appChannelType, deviceType);
                            int hwCount = 0;
                            try { RunNative(() => OfficialTsMasterApi.tsapp_enumerate_hw_devices(ref hwCount)); }
                            catch (Exception ex)
                            {
                                // 枚举失败仅使错误描述中的 hwCount 保持 0（业务降级）；致命异常不吞（AGENTS §5.2）
                                if (FatalExceptionClassifier.IsFatal(ex)) throw;
                                LogDebug($"[TOSUN] 连接失败时枚举硬件数量失败: {ex.Message}");
                            }
                            var desc = GetTsMasterErrorDescription(ret);

                            string bitnessHint = ret == 81
                                ? $"。当前声明 {totalLogicalChannels} 个逻辑通道，仅映射了 CH{config.ChannelNumber}；" +
                                  "若该 TSMaster 版本要求全量映射，请先在 GUI 配置 0.." +
                                  $"{config.ChannelNumber} 的映射。另请确认 TSMaster GUI 已启动并打开设备；" +
                                  $"本进程是 {(IntPtr.Size == 8 ? "x64" : "x86")}，位宽需与 TSMaster 一致"
                                : "";

                            throw new CanServiceException(
                                $"connect fail (code={ret}, hwCount={hwCount}, totalLogical={totalLogicalChannels}): {desc}{bitnessHint}",
                                ret, "TOSUN", domain: CanErrorDomain.Tosun);
                        }
                        _isGloballyConnected = true;
                        _declaredChannelCount = totalLogicalChannels;
                        // 新一次全局连接：清空时间戳锚点，避免沿用上一次会话的
                        // FTimeUS 起点（设备/驱动重新初始化后该时钟可能重置）。
                        _timestamps.Reset();
                        _log?.Info("[TOSUN] 全局连接已建立");

                        // 总线负载统计引擎默认关闭，StatisticsCAN 系统变量与
                        // tsapp_get_bus_statistics 均依赖其运行；启用失败仅告警（辅助功能，不阻塞连接）。
                        int statRet = RunNative(() => OfficialTsMasterApi.tsapp_enable_bus_statistics(true));
                        if (statRet != 0)
                            _log?.Warn($"[TOSUN] 启用总线统计失败 ret={statRet}（{GetTsMasterErrorDescription(statRet)}），负载率将不可用");
                    }
                    else
                    {
                        _log?.Info("[TOSUN] 全局连接已存在，跳过 tsapp_connect()");
                    }

                    // 波特率 / FD 配置已提前到 tsapp_connect() 之前（见 Step 4.5）：
                    // 避免在控制器已上线（经典 CAN）后再运行时切到 FD 模式导致卡错误态。

                    lock (_chLock)
                    {
                        AddChannelLocked(new ChannelCtx
                        {
                            Channel = config.ChannelNumber,
                            DeviceName = deviceName,
                            DeviceSerial = targetMapping.Serial?.Trim(),
                            Mapping = targetMapping,
                            Config = config,
                            Cts = new CancellationTokenSource(),
                            IsOpen = true
                        });
                    }
                    // RX 错误帧计数基线清零（仅本通道，重连后重新累计；不影响其它通道）
                    ResetErrorFrameCount(config.ChannelNumber);
                    Interlocked.Exchange(ref _errorFrameLogTotal, 0);
                    Interlocked.Exchange(ref _errorFrameLogLastTick, 0);
                    _log?.Info($"[TOSUN] CH{config.ChannelNumber} connected @ {config.Baudrate / 1000.0f}k" +
                               (config.IsCanFdEnabled ? $" FD:{config.FdBaudrate / 1000.0f}k BRS={config.EnableBitRateSwitch}" : "") +
                               $" device={deviceName}({deviceSubType})");

                    // 方案 A：探测 TSMaster 内部统计系统变量（控制器状态 / TEC / REC）。
                    // 失败仅记日志并降级为 "--"，不影响连接与收发。
                    ProbeDiagnosticSystemVariables(config.ChannelNumber);

                    // 连接成功：快照设备标识 + 注册 TSMaster 原生 USB 拔出事件（方案 C 热插拔精确检测）。
                    // Serial 唯一来源 = server 映射缓存（GetCurrentChannelMappings 经 TLIBHWInfo.FSerialString 填充），
                    // 与拔出事件回调的 ASerial 参数精确比对，确保只对本设备被拔出做出反应。
                    RegisterUsbRemovalEvent(cb => RunNative(() => OfficialTsMasterApi.register_usb_removal_event(cb)));

                    return true;
                }
                catch (AccessViolationException ex)
                {
                    _log?.Error($"[TOSUN] CH{config.ChannelNumber} 连接时发生内存访问异常 (AccessViolationException): {ex.Message}");
                    _log?.Error($"[TOSUN] 可能原因: TSMaster 驱动崩溃、设备断开、进程位宽不匹配或硬件故障");
                    _log?.Error($"[TOSUN] 建议: 1)确认 TSMaster 已正确安装且版本匹配 2)检查物理设备连接 3)重启应用重试");
                    HandleFatalNativeException();
                    // P1-5：原生状态未知已由 HandleFatalNativeException 标记为断开未确认；
                    // 必须抛错而不是返回 false，否则上层会误判“未连接”而跳过后续断开。
                    throw new CanServiceException(
                        $"CH{config.ChannelNumber} 连接时发生内存访问异常，原生库状态未知，需重启应用",
                        ex, hardwareType: "TOSUN", domain: CanErrorDomain.Tosun);
                }
                catch (SEHException ex)
                {
                    _log?.Error($"[TOSUN] CH{config.ChannelNumber} 连接时发生原生异常 (SEHException): {ex.Message}");
                    _log?.Error($"[TOSUN] 可能原因: TSMaster 底层驱动异常、COM 对象损坏或内存损坏");
                    HandleFatalNativeException();
                    throw new CanServiceException(
                        $"CH{config.ChannelNumber} 连接时发生原生异常，原生库状态未知，需重启应用",
                        ex, hardwareType: "TOSUN", domain: CanErrorDomain.Tosun);
                }
                catch (CanServiceException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _log?.Error($"[TOSUN] CH{config.ChannelNumber} 连接时发生未预期异常: {ex.GetType().Name}: {ex.Message}");
                    _log?.Error($"[TOSUN] StackTrace: {ex.StackTrace}");
                    // P1-5：异常可能发生在原生映射/波特率/全局连接已生效之后，
                    // 必须事务式回滚；返回 false 会让 Manager 误判“未连接”而跳过断开。
                    RollbackFailedConnectLocked(config, appChannelType, deviceType);
                    throw new CanServiceException(
                        $"CH{config.ChannelNumber} 连接失败（已回滚）: {ex.GetType().Name}: {ex.Message}",
                        ex, hardwareType: "TOSUN", domain: CanErrorDomain.Tosun);
                }
                finally
                {
                    // connect 抛异常或上线后尚未登记通道即失败：仍需让 Manager 找到断开重试入口。
                    if (_disconnectPending || _isGloballyConnected)
                    {
                        lock (_chLock)
                        {
                            if (_channels.Count == 0)
                            {
                                AddChannelLocked(new ChannelCtx { Channel = config.ChannelNumber });
                                _disconnectPending = true;
                            }
                        }
                    }
                    ReleaseConnectionIfIdle();
                }
                }
            }, ct);
        }

        /// <summary>
        /// 断开指定通道并清理 ChannelCtx。
        /// 仅当最后一个通道断开时才调用 <c>tsapp_disconnect</c>，避免影响其他活跃通道。
        /// 断开后 ctx 从 <c>_channels</c> 移除，Cts Cancel 并 Dispose。
        /// </summary>
        protected override Task AsyncDisconnectHardware(int channel, CancellationToken ct)
            => Task.Run(() =>
            {
                lock (_globalSessionLock)
                {
                    DisconnectChannelCore(channel,
                        () => RunNative(OfficialTsMasterApi.tsapp_disconnect));
                }
            }, ct);

        private void DisconnectChannelCore(int channel, Func<int> disconnect)
        {
            ChannelCtx? ctx;
            bool last;
            lock (_chLock)
            {
                if (!_channels.TryGetValue(channel, out ctx)) return;
                ctx.IsOpen = false;
                ctx.IsReceiving = false;
                last = _channels.Count == 1;
            }
            _rxWatchdog?.Disarm(channel);
            ctx.Cts?.Cancel();
            if (last) DisconnectOwnedConnection(channel, disconnect);
            lock (_chLock) RemoveChannelLocked(channel);
            RemoveDiagnosticMap(channel);
            AllErrorFrameBaselines.TryRemove(channel, out _);
            AllErrorFrameSamples.TryRemove(channel, out _);
            PendingErrorFrameBaselines.TryRemove(channel, out _);
            ctx.Cts?.Dispose();
            if (last)
            {
                _declaredChannelCount = 0;
                UnregisterUsbRemovalEvent(cb => RunNative(() => OfficialTsMasterApi.unregister_usb_removal_event(cb)));
                ReleaseConnectionIfIdle();
            }
            _log?.Info($"[TOSUN] CH{channel} 已断开");
        }

        /// <summary>
        /// 撤销单通道映射（空设备名 = 无效映射）。
        /// 仅记日志、不向上抛（致命异常除外），保证调用方仍能拿到真实连接失败原因。
        /// </summary>
        private void TryRollbackMapping(
            int channel, TLIBApplicationChannelType appChannelType, TLIBBusToolDeviceType deviceType)
        {
            try
            {
                int ret = RunNative(() => OfficialTsMasterApi.tsapp_set_mapping_verbose(
                    _appName, appChannelType, channel, "", deviceType, 0, 0, 0, false));
                if (ret == 0)
                    _log?.Info($"[TOSUN] 已回滚通道 {channel} 的映射");
                else
                    _log?.Warn($"[TOSUN] 回滚通道 {channel} 映射失败 ret={ret}（{GetTsMasterErrorDescription(ret)}）");
            }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw;
                _log?.Warn($"[TOSUN] 回滚通道 {channel} 映射异常: {ex.Message}");
            }
        }

        /// <summary>
        /// P1-5：连接流程抛出非预期异常后的状态回滚。
        /// 异常可能发生在映射、波特率、全局连接或通道登记之后，按已生效层级逐级撤销：
        /// 通道已登记 → 断开该通道；全局已连接 → 全局断开；仅下发了映射/波特率 → 撤销映射。
        /// 任一步无法确认即置 <c>_disconnectPending</c>，由 <see cref="EnsureDisconnectConfirmed"/>
        /// 阻止后续配置并要求显式断开，而不是把“原生已连接”谎报成“从未连接”。
        /// 调用方必须持有 <c>_globalSessionLock</c>。
        /// </summary>
        private void RollbackFailedConnectLocked(
            CanChannelConfig config, TLIBApplicationChannelType appChannelType, TLIBBusToolDeviceType deviceType)
        {
            int channel = config.ChannelNumber;
            bool channelOpen, hasOtherOpenChannels;
            lock (_chLock)
            {
                channelOpen = _channels.TryGetValue(channel, out var ctx) && ctx.IsOpen;
                // 新增通道走全局重放路径时，其它通道可能仍处于打开状态：此时绝不能全局断开。
                hasOtherOpenChannels = _channels.Values.Any(c => c.IsOpen && c.Channel != channel);
            }

            if (channelOpen)
            {
                // 通道已登记：走标准断开路径（含最后一个通道时的全局断开与 USB 事件注销）。
                try
                {
                    DisconnectChannelCore(channel, () => RunNative(OfficialTsMasterApi.tsapp_disconnect));
                    return;
                }
                catch (Exception ex)
                {
                    if (FatalExceptionClassifier.IsFatal(ex)) throw;
                    _disconnectPending = true;
                    _log?.Error($"[TOSUN] CH{channel} 连接失败后回滚断开未确认: {ex.Message}");
                    return;
                }
            }

            if (!hasOtherOpenChannels && (_isGloballyConnected || _disconnectPending))
            {
                _disconnectPending = true;
                try
                {
                    int ret = RunNative(OfficialTsMasterApi.tsapp_disconnect);
                    if (ret == 0)
                    {
                        _isGloballyConnected = false;
                        _disconnectPending = false;
                        _declaredChannelCount = 0;
                        _log?.Info("[TOSUN] 连接失败后已回滚全局连接");
                    }
                    else
                    {
                        _log?.Error($"[TOSUN] 连接失败后回滚全局断开失败 ret={ret}（{GetTsMasterErrorDescription(ret)}），保持断开未确认");
                    }
                }
                catch (Exception ex)
                {
                    if (FatalExceptionClassifier.IsFatal(ex)) throw;
                    _log?.Error($"[TOSUN] 连接失败后回滚全局断开异常，保持断开未确认: {ex.Message}");
                }
            }

            TryRollbackMapping(channel, appChannelType, deviceType);
        }

        /// <summary>
        /// 配置单通道仲裁域/FD 数据域波特率。必须在 tsapp_connect 之前调用。
        /// </summary>
        /// <remarks>
        /// 位时序以实测稳定为优先，采样点来源分两类：
        /// <list type="bullet">
        /// <item>500K 仲裁域：80%（SEG1=63、SEG2=16、Prescaler=1、SJW=2）。
        /// 与 TOSUN 官方 GUI 硬件配置默认值（TSEG1=63、TSEG2=16）一致，也是本机实测稳定配置。</item>
        /// <item>2M 数据域：75%（SEG1=14、SEG2=5、Prescaler=1、SJW=2）。
        /// 与 TSMaster 预置一致；官方 GUI 默认数据段为 80%（15/4），但本 ECU 在
        /// 87.5%/80% 组合下持续产生错误帧，故保留已验证稳定的 75%。</item>
        /// <item>其余波特率按 TOSUN 官方推荐表：10K/20K/50K/125K/250K 为 16 TQ、87.5%；
        /// 800K 为 10 TQ、80%；1M 为 8 TQ、75%。100K 官方表未单列，按 ≤500K 档规则补齐；
        /// 4M 等无官方推荐值的波特率继续使用 TSMaster 预置。</item>
        /// </list>
        /// </remarks>
        private static readonly IReadOnlyDictionary<int, TosunCanRegTiming> OfficialBitTimings =
            new Dictionary<int, TosunCanRegTiming>
            {
                [10_000] = new(Seg1: 13, Seg2: 2, Prescaler: 250, Sjw: 2),
                [20_000] = new(Seg1: 13, Seg2: 2, Prescaler: 125, Sjw: 2),
                [50_000] = new(Seg1: 13, Seg2: 2, Prescaler: 50, Sjw: 2),
                [100_000] = new(Seg1: 13, Seg2: 2, Prescaler: 25, Sjw: 2),
                [125_000] = new(Seg1: 13, Seg2: 2, Prescaler: 20, Sjw: 2),
                [250_000] = new(Seg1: 13, Seg2: 2, Prescaler: 10, Sjw: 2),
                [500_000] = new(Seg1: 63, Seg2: 16, Prescaler: 1, Sjw: 2),
                [800_000] = new(Seg1: 7, Seg2: 2, Prescaler: 5, Sjw: 2),
                [1_000_000] = new(Seg1: 5, Seg2: 2, Prescaler: 5, Sjw: 2),
                [2_000_000] = new(Seg1: 14, Seg2: 5, Prescaler: 1, Sjw: 2),
            };

        /// <summary>TOSUN 低层寄存器位时序参数（对应 <c>tsapp_configure_can{fd}_regs</c>）。</summary>
        private readonly record struct TosunCanRegTiming(int Seg1, int Seg2, int Prescaler, int Sjw)
        {
            /// <summary>采样点百分比，按总量化数 = 1 + SEG1 + SEG2 计算。</summary>
            public double SamplePointPercent => 100.0 * (1 + Seg1) / (1 + Seg1 + Seg2);
        }

        private void ConfigureChannelBaudrateLocked(CanChannelConfig config)
        {
            bool hasArbTiming = OfficialBitTimings.TryGetValue(config.Baudrate, out var arbTiming);
            TosunCanRegTiming fdTiming = default;
            bool hasFdTiming = !config.IsCanFdEnabled
                || OfficialBitTimings.TryGetValue(config.FdBaudrate, out fdTiming);

            if (!hasArbTiming || !hasFdTiming)
            {
                _log?.Info($"[TOSUN] CH{config.ChannelNumber} 波特率 {config.Baudrate}" +
                           (config.IsCanFdEnabled ? $"/{config.FdBaudrate}" : "") +
                           " 无官方位时序示例，使用 TSMaster 预置");
                ConfigureChannelWithPresetLocked(config);
                return;
            }

            try
            {
                ConfigureChannelWithRegistersLocked(config, arbTiming, fdTiming);
            }
            catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
            {
                _log?.Warn($"[TOSUN] 通道 {config.ChannelNumber} 官方位时序配置失败，回退 TSMaster 预置: {ex.Message}");
                ConfigureChannelWithPresetLocked(config);
            }
        }

        /// <summary>
        /// 用官方低层 API 下发 TSEG/SJW/预分频，保持波特率不变，只调整采样点。
        /// 失败时由调用方回退到 TSMaster 波特率预置。
        /// </summary>
        private void ConfigureChannelWithRegistersLocked(
            CanChannelConfig config,
            TosunCanRegTiming arbTiming,
            TosunCanRegTiming fdTiming)
        {
            if (!config.IsCanFdEnabled)
            {
                int ret = RunNative(() => OfficialTsMasterApi.tsapp_configure_can_regs(
                    config.ChannelNumber,
                    config.Baudrate / 1000.0f,
                    arbTiming.Seg1, arbTiming.Seg2, arbTiming.Prescaler, arbTiming.Sjw,
                    config.IsListenOnly ? 1 : 0,
                    0));

                EnsureNativeSuccess(ret, config.ChannelNumber, "配置仲裁域官方位时序");
                _log?.Info($"[TOSUN] CH{config.ChannelNumber} 官方位时序: " +
                           $"仲裁 {arbTiming.SamplePointPercent:F2}% " +
                           $"(SEG1={arbTiming.Seg1}, SEG2={arbTiming.Seg2}, " +
                           $"Prescaler={arbTiming.Prescaler}, SJW={arbTiming.Sjw})");
                return;
            }

            int fdRet = RunNative(() => OfficialTsMasterApi.tsapp_configure_canfd_regs(
                config.ChannelNumber,
                config.Baudrate / 1000.0f,
                arbTiming.Seg1, arbTiming.Seg2, arbTiming.Prescaler, arbTiming.Sjw,
                config.FdBaudrate / 1000.0f,
                fdTiming.Seg1, fdTiming.Seg2, fdTiming.Prescaler, fdTiming.Sjw,
                TLIBCANFDControllerType.lfdtISOCAN,
                config.IsListenOnly
                    ? TLIBCANFDControllerMode.lfdmACKOff
                    : TLIBCANFDControllerMode.lfdmNormal,
                0)); // 板载 120Ω 终端电阻固定不启用
            EnsureNativeSuccess(fdRet, config.ChannelNumber, "配置 CAN FD 官方位时序");
            _log?.Info($"[TOSUN] CH{config.ChannelNumber} 官方位时序: " +
                       $"仲裁 {arbTiming.SamplePointPercent:F2}% " +
                       $"(SEG1={arbTiming.Seg1}, SEG2={arbTiming.Seg2}, " +
                       $"Prescaler={arbTiming.Prescaler}, SJW={arbTiming.Sjw}); " +
                       $"数据 {fdTiming.SamplePointPercent:F2}% " +
                       $"(SEG1={fdTiming.Seg1}, SEG2={fdTiming.Seg2}, " +
                       $"Prescaler={fdTiming.Prescaler}, SJW={fdTiming.Sjw})");
        }

        private void ConfigureChannelWithPresetLocked(CanChannelConfig config)
        {
            int baudRet = RunNative(() => OfficialTsMasterApi.tsapp_configure_baudrate_can(
                config.ChannelNumber, config.Baudrate / 1000.0f,
                config.IsListenOnly,
                false));
            EnsureNativeSuccess(baudRet, config.ChannelNumber, "配置仲裁域波特率及工作模式");

            if (!config.IsCanFdEnabled) return;

            if (config.FdBaudrate <= 0)
                throw new CanServiceException("CAN FD 数据域波特率必须大于零",
                    hardwareType: "TOSUN", domain: CanErrorDomain.Tosun);

            int fdRet = RunNative(() => OfficialTsMasterApi.tsapp_configure_baudrate_canfd(
                config.ChannelNumber, config.Baudrate / 1000.0f, config.FdBaudrate / 1000.0f,
                TLIBCANFDControllerType.lfdtISOCAN,  // ISO CAN FD
                config.IsListenOnly
                    ? TLIBCANFDControllerMode.lfdmACKOff
                    : TLIBCANFDControllerMode.lfdmNormal,
                false)); // 板载 120Ω 终端电阻固定不启用
            EnsureNativeSuccess(fdRet, config.ChannelNumber, "配置 FD 波特率及工作模式");
        }

        /// <summary>
        /// 重放单通道映射（server 缓存中的真实映射）。
        /// </summary>
        private void SetChannelMappingLocked(int channel, CanChannelInfo mapping)
        {
            int ret = RunNative(() => OfficialTsMasterApi.tsapp_set_mapping_verbose(
                _appName,
                (TLIBApplicationChannelType)mapping.AppChannelType,
                channel,
                mapping.HardwareDeviceName,
                (TLIBBusToolDeviceType)mapping.HardwareDeviceType,
                mapping.TosunDeviceSubType,
                mapping.HardwareIndex,
                mapping.HardwareChannel,
                true));
            if (ret != 0)
                throw new CanServiceException(
                    $"set_mapping fail (ch={channel}, device={mapping.HardwareDeviceName}, " +
                    $"hwIdx={mapping.HardwareIndex}, hwCh={mapping.HardwareChannel}, code={ret}): " +
                    GetTsMasterErrorDescription(ret),
                    ret, "TOSUN", domain: CanErrorDomain.Tosun);
        }

        /// <summary>
        /// 按“通道号从 0 连续”的完整目标列表重建全局会话：
        /// set_channel_count → 全部映射 → 全部波特率 → tsapp_connect。
        /// 调用方必须持有 <see cref="_globalSessionLock"/> 且已断开旧全局连接。
        /// </summary>
        private void ApplyGlobalSessionLocked(
            IReadOnlyList<(int Channel, CanChannelInfo Mapping, CanChannelConfig Config)> targets)
        {
            if (targets.Count == 0)
                throw new CanServiceException("TOSUN 全局会话不能为空",
                    hardwareType: "TOSUN", domain: CanErrorDomain.Tosun);

            EnsureGlobalSessionTargetsValid(targets.Select(t => t.Channel));

            // 通道总数必须覆盖最大通道号；允许稀疏映射（未映射通道由 TSMaster 创建 default 映射）。
            int count = targets.Max(t => t.Channel) + 1;
            int ret = RunNative(() => OfficialTsMasterApi.tsapp_set_can_channel_count(count));
            if (ret != 0)
                throw new CanServiceException(
                    $"set_can_channel_count fail (count={count}, code={ret}): {GetTsMasterErrorDescription(ret)}",
                    ret, "TOSUN", domain: CanErrorDomain.Tosun);
            foreach (var target in targets)
                SetChannelMappingLocked(target.Channel, target.Mapping);

            foreach (var target in targets)
                ConfigureChannelBaudrateLocked(target.Config);

            // 非零返回与抛异常不同：后者无法证明原生侧没有建立连接。
            _disconnectPending = true;
            ret = RunNative(() => OfficialTsMasterApi.tsapp_connect());
            _disconnectPending = false;
            if (ret != 0)
                throw new CanServiceException(
                    $"connect fail (code={ret}, count={count}, mapped=[{string.Join(",", targets.Select(t => t.Channel))}]): {GetTsMasterErrorDescription(ret)}",
                    ret, "TOSUN", domain: CanErrorDomain.Tosun);

            _isGloballyConnected = true;
            _declaredChannelCount = count;
            _timestamps.Reset();

            int statRet = RunNative(() => OfficialTsMasterApi.tsapp_enable_bus_statistics(true));
            if (statRet != 0)
                _log?.Warn($"[TOSUN] 启用总线统计失败 ret={statRet}（{GetTsMasterErrorDescription(statRet)}）");

            // 统计引擎（重新）启动后延迟记录错误帧基线：等统计定时器首个周期，
            // 避免读到 0/旧值把服务器历史算进本次连接。
            foreach (var target in targets)
                ScheduleErrorFrameBaselineCapture(target.Channel);

            _log?.Info($"[TOSUN] 全局会话重建成功: channels=[{string.Join(",", targets.Select(t => t.Channel))}]");
        }

        /// <summary>
        /// 返回 0..<paramref name="maxChannel"/> 中未出现在 <paramref name="mappedChannels"/> 的通道号。
        /// </summary>
        internal static IReadOnlyList<int> FindMissingChannels(IEnumerable<int> mappedChannels, int maxChannel)
        {
            var mapped = new HashSet<int>(mappedChannels);
            var missing = new List<int>();
            for (int ch = 0; ch <= maxChannel; ch++)
            {
                if (!mapped.Contains(ch))
                    missing.Add(ch);
            }

            return missing;
        }

        /// <summary>
        /// 按 <see cref="CanDiagnosticsOptions.RequireFullChannelMapping"/> 校验 0..N 映射完整性。
        /// <para>
        /// 默认不校验（允许稀疏映射）。开启后，必须在触碰现有全局会话之前失败，
        /// 避免因缺少映射导致 <c>tsapp_connect</c> 返回 code=81 并影响已连接通道。
        /// </para>
        /// </summary>
        internal static void ValidateFullChannelMapping(
            IEnumerable<int> mappedChannels,
            int maxChannel,
            bool requireFull)
        {
            if (!requireFull) return;

            var missing = FindMissingChannels(mappedChannels, maxChannel);
            if (missing.Count == 0) return;

            throw new CanServiceException(
                $"TOSUN RequireFullChannelMapping=true，但缺少 CH{string.Join(",CH", missing)} 的映射；" +
                $"请在 TSMaster 中配置 0..{maxChannel} 的完整映射，或关闭 ALLINONE_TOSUN_REQUIRE_FULL_MAPPING",
                hardwareType: "TOSUN", domain: CanErrorDomain.Tosun);
        }

        /// <summary>
        /// 校验全局会话的目标通道集合：通道号在合法范围内且不重复。
        /// <para>
        /// 官方文档只定义 <c>set_can_channel_count</c> 为“application CAN 通道总数”，
        /// 未要求所有通道都必须映射；未映射通道由 TSMaster 创建 default 映射。
        /// 因此允许稀疏集合（例如只映射 CH0 和 CH2），总数按最大通道号 + 1 计算。
        /// </para>
        /// <para>
        /// 故障隔离：新增通道路径必须在 <c>tsapp_disconnect</c> 之前调用本校验，
        /// 使“通道集合不合法”这类可预知的失败在触碰现有会话前终止，
        /// 不会因一个新通道的配置问题把已连接通道一并下线。
        /// </para>
        /// </summary>
        private static void EnsureGlobalSessionTargetsValid(IEnumerable<int> channels)
        {
            var seen = new HashSet<int>();
            foreach (int channel in channels)
            {
                if (channel < 0 || channel > CanLimits.MaxChannelNumber)
                {
                    throw new CanServiceException(
                        $"TOSUN 逻辑通道号越界：{channel}（允许 0~{CanLimits.MaxChannelNumber}）",
                        hardwareType: "TOSUN", domain: CanErrorDomain.Tosun);
                }

                if (!seen.Add(channel))
                {
                    throw new CanServiceException(
                        $"TOSUN 目标通道集合存在重复通道：CH{channel}",
                        hardwareType: "TOSUN", domain: CanErrorDomain.Tosun);
                }
            }

            if (seen.Count == 0)
            {
                throw new CanServiceException(
                    "TOSUN 全局会话不能为空",
                    hardwareType: "TOSUN", domain: CanErrorDomain.Tosun);
            }
        }

        /// <summary>
        /// 已存在全局连接时新增通道：
        /// 暂停接收 → tsapp_disconnect → 全量重放映射/波特率 → tsapp_connect。
        /// 失败时尽量回滚到原通道集合；原生状态未知则标记断开未确认。
        /// </summary>
        private void ReconnectActiveSessionForNewChannelLocked(
            CanChannelConfig newConfig, CanChannelInfo newMapping)
        {
            List<(ChannelCtx Ctx, bool WasReceiving)> existing;
            lock (_chLock)
            {
                existing = _channels.Values
                    .Where(c => c.IsOpen)
                    .OrderBy(c => c.Channel)
                    .Select(c => (c, c.IsReceiving))
                    .ToList();
            }

            if (existing.Count == 0)
                throw new CanServiceException("全局连接状态与本地通道表不一致，无法新增通道",
                    hardwareType: "TOSUN", domain: CanErrorDomain.Tosun);

            foreach (var entry in existing)
            {
                if (entry.Ctx.Mapping == null || entry.Ctx.Config == null)
                    throw new CanServiceException(
                        $"CH{entry.Ctx.Channel} 缺少重连所需的映射/配置信息，请断开后重新连接",
                        hardwareType: "TOSUN", domain: CanErrorDomain.Tosun);
            }

            var oldTargets = existing
                .Select(e => (Channel: e.Ctx.Channel, Mapping: e.Ctx.Mapping!, Config: e.Ctx.Config!))
                .ToList();
            var newTargets = oldTargets
                .Append((Channel: newConfig.ChannelNumber, Mapping: newMapping, Config: newConfig))
                .OrderBy(t => t.Channel)
                .ToList();

            // 故障隔离：目标集合不满足全局会话约束时必须在断开现有会话之前失败，
            // 否则一个可预知非法的新通道会把已连接通道一并下线（随后才回滚）。
            ValidateFullChannelMapping(
                newTargets.Select(t => t.Channel),
                newTargets.Max(t => t.Channel),
                CanDiagnosticsOptions.RequireFullChannelMapping);
            EnsureGlobalSessionTargetsValid(newTargets.Select(t => t.Channel));

            // 暂停已有通道接收，避免断开/重连期间把旧会话帧送入业务层。
            foreach (var entry in existing)
                entry.Ctx.IsReceiving = false;

            _disconnectPending = true;
            int ret = RunNative(() => OfficialTsMasterApi.tsapp_disconnect());
            if (ret != 0)
            {
                foreach (var entry in existing)
                    entry.Ctx.IsReceiving = entry.WasReceiving;
                // 断开未确认：保留 pending，禁止继续配置，交由用户重试。
                throw new CanServiceException(
                    $"新增通道前全局断开失败 (code={ret}): {GetTsMasterErrorDescription(ret)}",
                    ret, "TOSUN", domain: CanErrorDomain.Tosun);
            }
            _isGloballyConnected = false;
            _disconnectPending = false;

            try
            {
                ApplyGlobalSessionLocked(newTargets);
            }
            catch (Exception)
            {
                // connect 抛原生异常时 _disconnectPending=true，原生状态未知，不再尝试回滚。
                if (!_disconnectPending)
                {
                    try
                    {
                        ApplyGlobalSessionLocked(oldTargets);
                        foreach (var target in oldTargets)
                            ResetErrorFrameCount(target.Channel);
                        foreach (var entry in existing)
                            entry.Ctx.IsReceiving = entry.WasReceiving;
                    }
                    catch (Exception rollbackEx)
                    {
                        if (FatalExceptionClassifier.IsFatal(rollbackEx)) throw;
                        _disconnectPending = true;
                        foreach (var entry in existing)
                            entry.Ctx.IsOpen = false;
                        _log?.Error(rollbackEx,
                            $"[TOSUN] 新增通道失败后回滚旧会话也失败，已标记断开未确认: {rollbackEx.Message}");
                    }
                }
                else
                {
                    foreach (var entry in existing)
                        entry.Ctx.IsOpen = false;
                }
                throw;
            }

            // 成功：恢复已有通道接收状态，登记新通道（接收由 Manager 的 StartReceive 流程启动）。
            lock (_chLock)
            {
                foreach (var entry in existing)
                    entry.Ctx.IsReceiving = entry.WasReceiving;

                AddChannelLocked(new ChannelCtx
                {
                    Channel = newConfig.ChannelNumber,
                    DeviceName = newMapping.HardwareDeviceName,
                    DeviceSerial = newMapping.Serial?.Trim(),
                    Mapping = newMapping,
                    Config = newConfig,
                    Cts = new CancellationTokenSource(),
                    IsOpen = true,
                    IsReceiving = false,
                });
            }

            foreach (var target in newTargets)
                ResetErrorFrameCount(target.Channel);
            Interlocked.Exchange(ref _errorFrameLogTotal, 0);
            Interlocked.Exchange(ref _errorFrameLogLastTick, 0);

            ProbeDiagnosticSystemVariables(newConfig.ChannelNumber);
            RegisterUsbRemovalEvent(cb => RunNative(() => OfficialTsMasterApi.register_usb_removal_event(cb)));
        }

        private void EnsureDisconnectConfirmed()
        {
            if (_disconnectPending)
                throw new CanServiceException("上一次硬件断开未确认，请重试断开",
                    hardwareType: "TOSUN", domain: CanErrorDomain.Tosun);
        }

        /// <inheritdoc />
        public override IReadOnlyList<int> GetConnectedChannels()
        {
            lock (_chLock) return _channels.Keys.ToArray();
        }

        /// <summary>
        /// 查询通道是否已连接。基于本地 <c>_channels</c> 状态，不调用底层 API。
        /// </summary>
        protected override Task<bool> IsChannelConnected(int channel)
        {
            EnsureDisconnectConfirmed();
            lock (_chLock) return Task.FromResult(_channels.TryGetValue(channel, out var c) && c.IsOpen);
        }

        /// <summary>
        /// 启动指定通道的接收。根据 <see cref="UseReceiveCallback"/> 分派到 callback 或 FIFO 子方法。
        /// 通道未注册时直接返回。
        /// </summary>
        protected override Task AsyncStartReceiveHardware(int channel, CancellationToken ct)
        {
            ChannelCtx? ctx;
            lock (_chLock) if (!_channels.TryGetValue(channel, out ctx)) return Task.CompletedTask;

            if (UseReceiveCallback)
                StartCallbackReceive(channel, ctx);
            else
                StartFifoReceive(channel, ctx, ct);

            return Task.CompletedTask;
        }

        /// <summary>
        /// 统一处理 TOSUN 错误帧：累计 RX 错误帧计数并上报结构化错误事件。
        /// Callback 与 FIFO 两条接收路径共用，避免路径间行为不一致。
        /// </summary>
        private void HandleErrorFrame(int channel, uint rawId, byte fdlc, byte fproperties, long timeUs)
        {
            // 官方 FProperties bit0=DIR_TX：区分本节点发送引起的错误帧与总线接收错误帧。
            bool isTx = (fproperties & CanPropDirTx) != 0;
            long directionTotal = (isTx ? _txErrorFrameCounts : _rxErrorFrameCounts).Increment(channel);
            long overallTotal = _rxErrorFrameCounts.Read(channel) + _txErrorFrameCounts.Read(channel);
            LogErrorFrameThrottled(channel, rawId, fdlc, directionTotal, overallTotal, isTx);

            // 阶段 4 / P2-1：结构化错误事件。TOSUN 只给出“错误帧”标志，
            // 不提供具体子类型；SubtypeInferred=true 用于 UI 标注“RX/TX（未细分）”，
            // 不臆测为 ACK 错误。rawId 作为驱动原始字段保留，便于后续与厂商资料对照。
            // fproperties 保留官方 FProperties（错误帧为 0x80 位），避免日志显示 0x0 引起误判。
            FireBusError(new CanBusError(
                channel,
                CalibrateTimestamp(timeUs),
                CanBusErrorKind.ErrorFrame,
                fproperties,
                $"FDLC={fdlc}（驱动未提供错误子类型）",
                ErrorFrameKind: CanErrorFrameKind.Other,
                IsTransmitError: isTx,
                SubtypeInferred: true,
                RawId: rawId));
        }

        /// <summary>清零指定通道的错误帧计数，并延迟重建官方 cbsAllErrorFrame 基线（仅该通道）。</summary>
        private void ResetErrorFrameCount(int channel)
        {
            _rxErrorFrameCounts.Reset(channel);
            _txErrorFrameCounts.Reset(channel);
            ScheduleErrorFrameBaselineCapture(channel);
        }

        /// <summary>
        /// 读取官方累计错误帧统计（cbsAllErrorFrame）。返回 false 表示统计不可用，
        /// 调用方应回退到回调事件计数。
        /// </summary>
        private bool TryReadAllErrorFrameCount(int channel, out double value)
        {
            double stat = 0;
            int ret = RunNative(() => OfficialTsMasterApi.tsapp_get_bus_statistics(
                TLIBApplicationChannelType.APP_CAN, channel, TLIBCANBusStatistics.cbsAllErrorFrame, ref stat));
            if (ret == 0)
            {
                if (!double.IsFinite(stat) || stat < 0)
                {
                    LogDebug($"[TOSUN] cbsAllErrorFrame 返回值无效 (Ch{channel}): {FormatStat(stat)}");
                    StatTrace($"event=stat-invalid ch={channel} raw={FormatStat(stat)}");
                    value = 0;
                    return false;
                }

                value = stat;
                StatTrace($"event=stat-read ch={channel} ret=0 raw={FormatStat(stat)}");
                return true;
            }

            LogDebug($"[TOSUN] 读取 cbsAllErrorFrame 失败 (Ch{channel}): ret={ret}");
            StatTrace($"event=stat-read ch={channel} ret={ret}");
            value = 0;
            return false;
        }

        /// <summary>
        /// 带 TTL 的 cbsAllErrorFrame 读取：同一通道 <see cref="AllErrorFrameCacheTtlMs"/> 内复用上次成功值。
        /// 读取失败不写缓存（保持回调计数兜底可立即生效）；基线校准/重连走未缓存路径并主动失效。
        /// </summary>
        private bool TryReadAllErrorFrameCountCached(int channel, out double value)
        {
            var sample = AllErrorFrameSamples.GetOrAdd(channel, _ => new AllErrorFrameSample());
            long now = Environment.TickCount64;
            lock (sample.Gate)
            {
                if (IsAllErrorFrameSampleFresh(sample.TickMs, now))
                {
                    value = sample.Value;
                    return true;
                }

                if (!TryReadAllErrorFrameCount(channel, out double fresh))
                {
                    value = 0;
                    return false;
                }

                sample.TickMs = now;
                sample.Value = fresh;
                value = fresh;
                return true;
            }
        }

        /// <summary>采样是否仍在 TTL 内（抽离为纯函数，便于无硬件单测）。</summary>
        internal static bool IsAllErrorFrameSampleFresh(long sampleTickMs, long nowMs)
            => sampleTickMs != long.MinValue && nowMs - sampleTickMs < AllErrorFrameCacheTtlMs;

        /// <summary>
        /// 调度延迟基线捕获：先清除旧基线与采样，等控制器进入 ErrorActive 后再读取。
        /// 期间 <see cref="AsyncGetErrorFrameCount"/> 返回 Unknown（UI 显示“--”），
        /// 避免在 BusOff/初始化阶段把 0 或服务器历史累计算进本次连接。
        /// </summary>
        private void ScheduleErrorFrameBaselineCapture(int channel)
        {
            long generation = Interlocked.Increment(ref _baselineGenerationSeq);
            StatTrace($"event=baseline-schedule ch={channel} gen={generation}");
            PendingErrorFrameBaselines[channel] = generation;
            AllErrorFrameBaselines.TryRemove(channel, out _);
            AllErrorFrameSamples.TryRemove(channel, out _);

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(AllErrorFrameBaselineDelayMs).ConfigureAwait(false);

                    // 期间发生了重连/断开：旧调度作废，由最新调度负责。
                    if (!IsLatestBaselineGeneration(channel, generation))
                        return;

                    // 连接初期控制器可能仍处于 BusOff/初始化状态，此时统计值不稳定；
                    // 等进入 ErrorActive 后再采样，避免把历史累计或 0 当成基线。
                    await WaitForControllerErrorActiveAsync(channel, CancellationToken.None)
                        .ConfigureAwait(false);

                    // 等待期间可能发生重连/断开/新的基线调度，必须再次校验。
                    if (!IsLatestBaselineGeneration(channel, generation))
                        return;

                    bool channelOpen;
                    lock (_chLock)
                    {
                        channelOpen = _channels.TryGetValue(channel, out var ctx) && ctx.IsOpen;
                    }

                    if (!_libraryAvailable || !_isGloballyConnected || !channelOpen)
                    {
                        PendingErrorFrameBaselines.TryRemove(channel, out _);
                        return;
                    }

                    // 连续两次读数一致才写基线；统计持续不稳定时保持回调估算，不写 0。
                    bool captured = false;
                    for (int attempt = 1; attempt <= AllErrorFrameBaselineMaxAttempts; attempt++)
                    {
                        if (!IsLatestBaselineGeneration(channel, generation))
                            return;

                        if (await TryCaptureStableErrorFrameBaselineAsync(channel, generation).ConfigureAwait(false))
                        {
                            captured = true;
                            break;
                        }

                        await Task.Delay(AllErrorFrameBaselineStabilityDelayMs).ConfigureAwait(false);
                    }

                    if (!IsLatestBaselineGeneration(channel, generation))
                        return;
                    PendingErrorFrameBaselines.TryRemove(channel, out _);

                    if (!captured)
                    {
                        Log?.Warn($"[TOSUN] CH{channel} 错误帧统计不稳定或不可用，改用回调估算计数");
                        StatTrace($"event=baseline-unstable-exhausted ch={channel}");
                    }
                }
                catch (Exception ex)
                {
                    LogDebug($"[TOSUN] 延迟捕获错误帧基线失败 (Ch{channel}): {ex.Message}");
                }
            });
        }

        private bool IsLatestBaselineGeneration(int channel, long generation)
            => PendingErrorFrameBaselines.TryGetValue(channel, out var latest) && latest == generation;

        /// <summary>
        /// 等待控制器进入 ErrorActive（最多 5 秒），用于稳定错误帧基线采样。
        /// 控制器长期 BusOff 或查询不可用时超时返回，由调用方按当前统计建立基线并留日志。
        /// </summary>
        private async Task WaitForControllerErrorActiveAsync(int channel, CancellationToken cancellationToken)
        {
            const int pollIntervalMs = 100;
            const int timeoutMs = 5000;
            long deadline = Environment.TickCount64 + timeoutMs;

            while (Environment.TickCount64 < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!_libraryAvailable || !_isGloballyConnected)
                    return;

                lock (_chLock)
                {
                    if (!_channels.TryGetValue(channel, out var ctx) || !ctx.IsOpen)
                        return;
                }

                try
                {
                    CanBusState state = await AsyncGetBusState(channel, cancellationToken)
                        .WaitAsync(TimeSpan.FromMilliseconds(500), cancellationToken)
                        .ConfigureAwait(false);
                    if (state == CanBusState.ErrorActive)
                        return;
                }
                catch (TimeoutException)
                {
                    // 单次查询超时：继续轮询，总超时由 deadline 控制。
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
                {
                    LogDebug($"[TOSUN] 等待控制器 ErrorActive 查询失败 (Ch{channel}): {ex.Message}");
                }

                await Task.Delay(pollIntervalMs, cancellationToken).ConfigureAwait(false);
            }

            Log?.Warn($"[TOSUN] CH{channel} 等待控制器 ErrorActive 超时（5s），将尝试稳定采样；失败则回退回调估算");
        }

        /// <summary>
        /// 计算本次连接错误帧增量；<paramref name="resetDetected"/> 表示统计被外部清零
        /// （当前值小于基线），调用方应重锚基线而不是继续钳 0。
        /// </summary>
        internal static long ComputeErrorFrameDelta(double current, double baseline, out bool resetDetected)
        {
            resetDetected = current < baseline;
            return resetDetected
                ? 0L
                : (long)Math.Max(0, Math.Round(current - baseline));
        }

        /// <summary>
        /// 连续读取两次 cbsAllErrorFrame，只有两次都有效且一致时才写入基线。
        /// 读数无效/漂移时返回 false，由调用方重试或回退回调估算，绝不写入 0 基线。
        /// </summary>
        private async Task<bool> TryCaptureStableErrorFrameBaselineAsync(int channel, long generation)
        {
            if (!IsLatestBaselineGeneration(channel, generation))
                return false;

            if (!TryReadAllErrorFrameCount(channel, out double first))
                return false;

            await Task.Delay(AllErrorFrameBaselineStabilityDelayMs).ConfigureAwait(false);

            if (!IsLatestBaselineGeneration(channel, generation))
                return false;

            if (!TryReadAllErrorFrameCount(channel, out double second))
                return false;

            if (Math.Abs(second - first) > 0.5)
            {
                StatTrace($"event=baseline-unstable ch={channel} " +
                          $"first={FormatStat(first)} second={FormatStat(second)}");
                return false;
            }

            if (!_isGloballyConnected)
                return false;

            AllErrorFrameBaselines[channel] = second;
            AllErrorFrameSamples.TryRemove(channel, out _);
            StatTrace($"event=baseline ch={channel} raw={FormatStat(second)} stable=true");
            return true;
        }

        /// <summary>
        /// 错误帧日志节流：首条立即记录；之后最多每秒汇总一条（带区间增量）。
        /// 无 ACK / 总线干扰时错误帧可达数千条/秒，逐条 DEBUG 曾使日志在 25 秒内膨胀到 10MB+。
        /// 仅影响日志输出，错误计数与结构化事件不变。
        /// </summary>
        private void LogErrorFrameThrottled(
            int channel, uint rawId, byte fdlc, long directionTotal, long overallTotal, bool isTx)
        {
            long now = Environment.TickCount64;
            if (overallTotal != 1 && now - Volatile.Read(ref _errorFrameLogLastTick) < 1000)
                return;

            Interlocked.Exchange(ref _errorFrameLogLastTick, now);
            long previousTotal = Interlocked.Exchange(ref _errorFrameLogTotal, overallTotal);
            long delta = overallTotal - previousTotal;

            LogDebug($"[TOSUN] {(isTx ? "TX" : "RX")}错误帧 CH{channel}(0x{rawId:X8}) DLC={fdlc} " +
                     $"本方向累计 {directionTotal}，总累计 {overallTotal}（自上次 +{delta}）已计数并丢弃");
        }

        // ---- Callback 模式 ----
        /// <summary>
        /// 启动回调接收。全局回调仅注册一次（tsapp_register_event_canfd 是进程级的，重复注册会覆盖）。
        ///
        /// 仅在原生注册成功后标记接收；注册与状态发布在同一次原生调用租约内完成。
        /// </summary>
        private void StartCallbackReceive(int channel, ChannelCtx ctx)
        {
            if (!_callbackRegistered)
            {
                TCANFDQueueEvent_Win32 callback = (IntPtr _, ref TLIBCANFD fm) =>
                {
                    // P0-5：回调入口进入原生租约——Dispose 卸载库前会等待在途回调退出，
                    // 服务关闭后新回调被拒绝（忽略）
                    try { EnterNative(); }
                    catch (ObjectDisposedException) { return; }

                    // 实时路径约束：回调运行在 TSMaster 原生线程，禁止逐帧日志 I/O 与锁竞争。
                    // 通道上下文经 _channelSlots 无锁读取；StopReceive/断开后的回调静默丢弃。
                    int ch = fm.FIdxChn;
                    uint rawId = (uint)fm.FIdentifier;
                    ChannelCtx? targetCtx = (uint)ch < (uint)_channelSlots.Length
                        ? Volatile.Read(ref _channelSlots[ch])
                        : null;
                    if (targetCtx == null || !targetCtx.IsOpen || !targetCtx.IsReceiving)
                        return;

                    try
                    {
                        // 任意回调（含错误帧）都证明接收链路存活，先刷新看门狗
                        _rxWatchdog?.Touch(ch, Environment.TickCount64);

                        // P0：错误帧判定必须先于正常帧解析。错误帧的 FDLC/FData 无业务意义，
                        // 提前返回可避免错误风暴（无 ACK 重传/总线干扰）下逐帧分配与拷贝数据缓冲。
                        // 只认官方 FIsError 标志。
                        if (IsErrorFrame(fm))
                        {
                            HandleErrorFrame(ch, rawId, fm.FDLC, fm.FProperties, (long)fm.FTimeUS);
                            return;
                        }

                        // RTR 仅适用于经典 CAN：FD 帧携带远程位视为驱动/固件异常，丢弃并上报
                        if (IsIllegalRemoteFd(fm))
                        {
                            ReportIllegalRemoteFd(ch, (long)fm.FTimeUS);
                            return;
                        }

                        // TSMaster 某些帧的 FIdentifier 高位可能携带内部标志位，
                        // 需要 mask 到 29 位范围后再传给 CanMessage。
                        uint canId = rawId & 0x1FFFFFFF;
                        if (rawId != canId)
                            LogDebug($"[TOSUN] CH{ch} FIdentifier 高位含非 CAN ID 位 raw=0x{rawId:X8} masked=0x{canId:X}");

                        // DLC=0 是合法帧（空数据段），不再丢弃

                        long timestampUs = CalibrateTimestamp((long)fm.FTimeUS);
                        FireMessageReceived(BuildReceivedMessage(
                            ch, fm, timestampUs, _timestamps.ToWallClockUs(timestampUs)));
                    }
                    catch (Exception ex)
                    {
                        // ★ 关键：回调内任何异常都会导致 TSMaster 停止调用此回调。
                        //    必须兜底，防止单帧坏数据瘫痪整个接收链路。
                        _log?.Error(ex, $"[TOSUN] CB! CH{ch} 回调异常 rawId=0x{rawId:X8} — 已吞掉异常防止回调链中断");
                    }
                    finally
                    {
                        ExitNative(); // P0-5：与入口 EnterNative 成对
                    }
                };

                RunNative(() =>
                {
                    if (_callbackRegistered) return;
                    EnsureNativeSuccess(OfficialTsMasterApi.tsapp_register_event_canfd(IntPtr.Zero, callback),
                        channel, "注册 CAN FD 接收回调");
                    _rxCallback = callback;
                    _callbackRegistered = true;
                });
            }

            ctx.IsReceiving = true;
            _rxWatchdog?.Arm(channel, Environment.TickCount64);
            _log?.Info($"[TOSUN] CH{channel} 回调接收已注册 (callback mode)");
        }

        /// <summary>
        /// 看门狗定时检查：仅对“已收到首帧且仍处于接收态”的通道上报失联，避免空闲总线误报。
        /// </summary>
        private void OnRxWatchdogTick(object? state)
        {
            try
            {
                if (IsDisposed) return; // Dispose 期间不产生故障上报
                int timeoutMs = CanDiagnosticsOptions.TosunRxWatchdogTimeoutMs;
                _rxWatchdog?.Evaluate(Environment.TickCount64, channel =>
                {
                    bool receiving;
                    lock (_chLock)
                    {
                        receiving = _channels.TryGetValue(channel, out var ctx) && ctx.IsReceiving;
                    }
                    if (!receiving) return;

                    _log?.Warn($"[TOSUN] CH{channel} RX 存活看门狗超时：{timeoutMs}ms 未收到新帧，判定接收链路失联");
                    MarkChannelFaulted(channel,
                        $"RX 存活看门狗超时（{timeoutMs}ms 未收到新帧，回调可能已停止）");
                });
            }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw;
                LogDebug($"[TOSUN] RX 看门狗检查异常: {ex.Message}");
            }
        }

        private static void EnsureNativeSuccess(int code, int channel, string operation)
        {
            if (code != 0)
                throw new CanServiceException($"[TOSUN] CH{channel} {operation}失败 (code={code})",
                    code, "TOSUN", domain: CanErrorDomain.Tosun);
        }

        /// <summary>
        /// 注销 CAN FD 接收回调。
        /// <para>
        /// P0-1：<c>_libraryFaulted</c> 时库状态未知，绝对不再触达原生层，只把委托放入
        /// <see cref="RetiredRxCallbacks"/> 保活（原生可能仍持有函数指针），避免二次崩溃。
        /// </para>
        /// <para>
        /// 调用点仅限 <see cref="DisposeCore"/>（此时 NativeCallGuard 已关闭，故经
        /// <see cref="HardwareServiceBase.RunNativeAtShutdown(Action)"/> 串行执行）
        /// 与致命异常恢复（上方短路，不调用原生）。
        /// </para>
        /// </summary>
        private bool UnregisterRxCallback()
        {
            var callback = _rxCallback;
            if (callback == null) return true;

            if (_libraryFaulted)
            {
                lock (_libLock) RetiredRxCallbacks.Add(callback);
                _rxCallback = null;
                _callbackRegistered = false;
                return false;
            }

            bool removed = false;
            try
            {
                int code = RunNativeAtShutdown(
                    () => OfficialTsMasterApi.tsapp_unregister_event_canfd(IntPtr.Zero, callback));
                removed = code == 0;
                if (!removed) _log?.Warn($"[TOSUN] 注销 CAN FD 接收回调失败 (code={code})");
                return removed;
            }
            catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
            {
                _log?.Error(ex, "[TOSUN] 注销 CAN FD 接收回调异常");
                return false;
            }
            finally
            {
                if (!removed)
                {
                    lock (_libLock) RetiredRxCallbacks.Add(callback);
                }
                _rxCallback = null;
                _callbackRegistered = false;
            }
        }

        // ---- FIFO 模式 ----
        /// <summary>
        /// 【预留扩展点，当前未启用】FIFO 模式接收：用 <c>tsfifo_receive_canfd_msgs_list</c> 轮询。
        /// 启动一个后台 Task，循环读取 FIFO 中的报文，连续错误超过 <see cref="MaxReceiveErrors"/> 次时退出。
        /// 通过 LinkedCts 同时响应外部取消和通道级取消。
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
            Justification = "cts 所有权转移给接收任务，由其 finally 释放。")]
        private void StartFifoReceive(int channel, ChannelCtx ctx, CancellationToken externalCt)
        {
            ctx.IsReceiving = true;
            _rxWatchdog?.Arm(channel, Environment.TickCount64);
            var cts = CancellationTokenSource.CreateLinkedTokenSource(externalCt, ctx.Cts?.Token ?? CancellationToken.None);

            ctx.ReceiveTask = Task.Run(async () =>
            {
                var receiveBuffer = new TLIBCANFD[CanFdReceiveBufferSize];
                int consecutiveErrors = 0;

                while (!cts.Token.IsCancellationRequested)
                {
                    try
                    {
                        int ctxChannel = ctx.Channel;
                        int rxCount = CanFdReceiveBufferSize;
                        int ret = RunNative(() => OfficialTsMasterApi.tsfifo_receive_canfd_msgs_list(
                            ref receiveBuffer, ref rxCount, ctxChannel, true));

                        if (ret != 0)
                        {
                            if (++consecutiveErrors >= MaxReceiveErrors)
                            {
                                _log?.Warn($"[TOSUN] FIFO CH{channel} 连续 {consecutiveErrors} 次错误 ret={ret}，暂停接收");
                                // FIFO 模式（预留路径）：连续错误达上限判定通道失效，
                                // 上报故障后由驱动生命周期任务清理。
                                MarkChannelFaulted(channel, $"FIFO 连续接收错误达上限 {MaxReceiveErrors}（ret={ret}，通道失效）");
                                break;
                            }
                            if (consecutiveErrors == 1 || consecutiveErrors % 5 == 0)
                                LogDebug($"[TOSUN] FIFO CH{channel} receive error ret={ret} (连续{consecutiveErrors})");
                            await Task.Delay(50, cts.Token);
                            continue;
                        }
                        consecutiveErrors = 0;
                        _rxWatchdog?.Touch(ctxChannel, Environment.TickCount64);

                        for (int i = 0; i < rxCount; i++)
                        {
                            cts.Token.ThrowIfCancellationRequested();
                            var fm = receiveBuffer[i];
                            if (!ctx.IsOpen || !ctx.IsReceiving) return;

                            uint rawId = (uint)fm.FIdentifier;

                            // 与 Callback 路径共用同一错误帧处理：先判定、后解析数据；
                            // 只认官方 FIsError 标志。
                            if (IsErrorFrame(fm))
                            {
                                HandleErrorFrame(ctxChannel, rawId, fm.FDLC, fm.FProperties, (long)fm.FTimeUS);
                                continue;
                            }

                            // 与回调路径一致：RTR + FD 属非法组合，丢弃并上报
                            if (IsIllegalRemoteFd(fm))
                            {
                                ReportIllegalRemoteFd(ctxChannel, (long)fm.FTimeUS);
                                continue;
                            }

                            long timestampUs = CalibrateTimestamp((long)fm.FTimeUS);
                            FireMessageReceived(BuildReceivedMessage(
                                ctxChannel, fm, timestampUs, _timestamps.ToWallClockUs(timestampUs)));
                        }

                        if (rxCount == 0)
                            await Task.Delay(1, cts.Token);
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex)
                    {
                        if (++consecutiveErrors >= MaxReceiveErrors)
                        {
                            _log?.Error(ex, $"[TOSUN] FIFO CH{channel} 连续异常，退出接收循环");
                            MarkChannelFaulted(channel, $"FIFO 连续接收异常达上限 {MaxReceiveErrors}（通道失效）");
                            break;
                        }
                        LogDebug($"[TOSUN] FIFO CH{channel} 接收异常 (连续{consecutiveErrors}): {ex.Message}");
                        try { await Task.Delay(100, cts.Token); } catch (OperationCanceledException) { break; } // cts 取消（正常停止），退出接收循环
                    }
                }
                cts.Dispose();
            }, CancellationToken.None);  // Task.Run 不带 ct（通过内部 cts 控制停止）

            _log?.Info($"[TOSUN] CH{channel} FIFO 接收已启动 (FIFO mode)");
        }

        /// <summary>
        /// 将 CAN/CAN FD DLC 编码值映射为实际字节数（复用 <see cref="CanDlc"/>，避免两套换算表）。
        /// </summary>
        private static int DlcToActualLength(byte dlc) => CanDlc.DlcToLength(dlc);

        /// <summary>
        /// 停止指定通道的接收，但不关闭通道（通道仍可发送）。
        /// Callback 模式下仅设 <c>IsReceiving=false</c>（回调仍触发但静默丢弃该通道帧）；
        /// FIFO 模式下额外 Cancel Cts 并清空 ReceiveTask。
        /// </summary>
        protected override Task AsyncStopReceiveHardware(int channel, CancellationToken ct)
        {
            lock (_chLock)
            {
                if (_channels.TryGetValue(channel, out var c))
                {
                    c.IsReceiving = false;
                    _rxWatchdog?.Disarm(channel);
                    // FIFO 模式下取消后台轮询 Task
                    if (!UseReceiveCallback)
                    {
                        c.Cts?.Cancel();
                        c.ReceiveTask = null;
                    }
                }
            }
            return Task.CompletedTask;
        }

        /// <summary>
        /// 发送单帧 CAN/CAN FD 报文。
        /// 按帧类型调用官方独立 API：经典帧走 <c>tsapp_transmit_can_async</c> + <see cref="TLIBCAN"/>；
        /// FD 帧走 <c>tsapp_transmit_canfd_async</c> + <see cref="TLIBCANFD"/>（FData 固定 64 字节，不足补零）。
        /// </summary>
        protected override Task<TransmitResult> AsyncOnTransmit(
            int channel, CanMessage message, CanSendOptions options, CancellationToken ct)
        {
            // TSMaster 的 tsapp_transmit_canfd_async 只保证“已提交”，无总线 ACK 等待语义；
            // 显式请求 WaitForAck 时降级为 Queued，并只告警一次，避免误导调用方。
            if (options.WaitForAck && Interlocked.Exchange(ref _ackDegradationLogged, 1) == 0)
                _log?.Warn("[TOSUN] 驱动不支持 ACK 等待，WaitForAck 请求降级为 Queued");

            return base.AsyncOnTransmit(channel, message, options, ct);
        }

        protected override async Task<TransmitResult> AsyncOnTransmit(int channel, CanMessage msg, CancellationToken ct)
        {
            ChannelCtx? ctx;
            lock (_chLock)
            {
                if (!_channels.TryGetValue(channel, out ctx) || !ctx.IsOpen)
                    return TransmitResult.Fail("CH not open", CanSendStatus.NotConnected);
            }

            return await Task.Run(() =>
            {
                byte[]? rentedData = null;
                try
                {
                    int ret;
                    byte wireDlc;
                    bool wireBrs = false;

                    if (msg.IsCanFd)
                    {
                        rentedData = ArrayPool<byte>.Shared.Rent(CanDlc.MaxFdLength);
                        var canfd = CreateTxFrame(channel, msg, rentedData);
                        ret = RunNative(() => OfficialTsMasterApi.tsapp_transmit_canfd_async(ref canfd));
                        wireDlc = canfd.FDLC;
                        wireBrs = canfd.FIsBRS;
                    }
                    else
                    {
                        // 官方 transmit_can_async / transmit_canfd_async 是两个独立 API：
                        // 经典帧必须走 TLIBCAN，不能借用 FD 结构在 FD 通道上发送。
                        rentedData = ArrayPool<byte>.Shared.Rent(CanDlc.MaxClassicLength);
                        var can = CreateClassicTxFrame(channel, msg, rentedData);
                        ret = RunNative(() => OfficialTsMasterApi.tsapp_transmit_can_async(ref can));
                        wireDlc = can.FDLC;
                    }

                    // 采样期间记录实际下发的帧格式（FD/BRS/DLC），让日志自证帧类型；
                    // 仅在 ALLINONE_TOSUN_STAT_TRACE=1 时启用，且内部限流。
                    if (CanDiagnosticsOptions.TosunStatTraceEnabled)
                        TraceTransmit(channel, msg, wireDlc, wireBrs, ret);

                    // 热路径日志治理：逐帧 Info 在 100~1000 帧/秒下会淹没日志并拖慢发送，
                    // 改为 1/256 采样 Debug；失败始终 Warn（可见性由 UI 的 TX 行承担）。
                    if (ret != 0
                        || (Interlocked.Increment(ref _txLogCounter) & 0xFF) == 1)
                    {
                        string frameLabel = msg.IsCanFd ? "FD" : "STD";
                        string rtrLabel = msg.IsRemoteFrame ? " RTR" : "";
                        string brsLabel = msg.IsCanFd ? $" BRS={wireBrs}" : "";
                        string dataHex = BitConverter.ToString(msg.DataArray).Replace("-", " ");
                        string diagLabel = $" chn={channel} ext={msg.IsExtended} fd={msg.IsCanFd} brs={wireBrs}";
                        string line = $"[TOSUN] CH{channel} TX {frameLabel}{rtrLabel} ID=0x{msg.Id:X} DLC={wireDlc} len={msg.DataLength}{brsLabel} ret={ret} [{dataHex}]{diagLabel}";
                        if (ret != 0)
                            _log?.Warn(line);
                        else
                            LogDebug(line);
                    }

                    return ret == 0
                        ? TransmitResult.Ok()
                        : TransmitResult.Fail(
                            $"TX fail ret={ret}: {GetTsMasterErrorDescription(ret)}",
                            CanDriverErrorMapper.MapTosun(ret),
                            ret);
                }
                finally
                {
                    if (rentedData != null)
                        ArrayPool<byte>.Shared.Return(rentedData);
                }
            }, ct);
        }

        /// <summary>
        /// 构造 TSMaster 发送帧（抽离为纯函数，便于无硬件单测）。
        /// <paramref name="buffer64"/> 至少 64 字节，由调用方复用；本方法负责清零与拷贝。
        /// </summary>
        internal static TLIBCANFD CreateTxFrame(int channel, CanMessage msg, byte[] buffer64)
        {
            if (msg == null) throw new ArgumentNullException(nameof(msg));
            if (buffer64 == null) throw new ArgumentNullException(nameof(buffer64));
            if (buffer64.Length < CanDlc.MaxFdLength)
                throw new ArgumentException($"发送缓冲至少 {CanDlc.MaxFdLength} 字节", nameof(buffer64));

            bool isFd = msg.IsCanFd;
            bool isBrs = isFd && msg.BitRateSwitch;
            bool isRemote = msg.IsRemoteFrame;
            var data = msg.DataArray;

            int maxLen = isFd ? CanDlc.MaxFdLength : CanDlc.MaxClassicLength;
            int copyLen = isRemote ? 0 : Math.Min(data.Length, maxLen);
            // ArrayPool 返回的缓冲区可能残留上一使用者的数据，必须清零：
            // FDLC 按合法 FD 长度向上取整（如 9~11 字节 → DLC=12），若只拷贝 data.Length 字节，
            // 其后的残留字节会被驱动一并发送到总线。清零后不足部分确定性补 0x00。
            Array.Clear(buffer64, 0, CanDlc.MaxFdLength);
            if (copyLen > 0)
                Array.Copy(data, 0, buffer64, 0, copyLen);

            byte dlc = isRemote
                ? (byte)Math.Clamp(msg.Dlc, 0, CanDlc.MaxClassicLength)
                : isFd ? ActualLengthToDlc(copyLen) : (byte)copyLen;

            return new TLIBCANFD
            {
                FIdxChn = (byte)channel,
                FIdentifier = (int)msg.Id,
                FDLC = dlc,
                FIsTx = true,
                FIsFD = isFd,
                FIsBRS = isBrs,
                FIsExt = msg.IsExtended,
                FIsRemote = isRemote,
                FData = buffer64
            };
        }

        /// <summary>
        /// 构造 TSMaster 经典 CAN 发送帧（<c>tsapp_transmit_can_async</c> 专用）。
        /// <para>
        /// 官方 <c>TLIBCAN.FData</c> 为 <c>byte[8]</c>（SizeConst=8），
        /// <paramref name="buffer8"/> 至少 8 字节；本方法清零并按经典 CAN 规则拷贝 0~8 字节。
        /// <c>FProperties</c> 使用官方 <c>PropertyMask</c> 位：TX / Remote / Ext。
        /// </para>
        /// </summary>
        internal static TLIBCAN CreateClassicTxFrame(int channel, CanMessage msg, byte[] buffer8)
        {
            if (msg == null) throw new ArgumentNullException(nameof(msg));
            if (buffer8 == null) throw new ArgumentNullException(nameof(buffer8));
            if (buffer8.Length < CanDlc.MaxClassicLength)
                throw new ArgumentException($"经典帧发送缓冲至少 {CanDlc.MaxClassicLength} 字节", nameof(buffer8));

            bool isRemote = msg.IsRemoteFrame;
            var data = msg.DataArray;
            int copyLen = isRemote ? 0 : Math.Min(data.Length, CanDlc.MaxClassicLength);

            Array.Clear(buffer8, 0, CanDlc.MaxClassicLength);
            if (copyLen > 0)
                Array.Copy(data, 0, buffer8, 0, copyLen);

            byte dlc = isRemote
                ? (byte)Math.Clamp(msg.Dlc, 0, CanDlc.MaxClassicLength)
                : (byte)copyLen;

            byte properties = CanPropDirTx;
            if (isRemote) properties |= CanPropRemote;
            if (msg.IsExtended) properties |= CanPropExtend;

            return new TLIBCAN
            {
                FIdxChn = (byte)channel,
                FProperties = properties,
                FDLC = dlc,
                FReserved = 0,
                FIdentifier = (int)msg.Id,
                FTimeUS = 0,
                FData = buffer8,
            };
        }

        /// <summary>
        /// 是否为错误帧。只使用官方字段 <c>FIsError</c>（TCAN/TCANFD 的
        /// <c>FProperties &amp; 0x80</c>），不再依赖任何未文档化的 ID 约定。
        /// </summary>
        internal static bool IsErrorFrame(TLIBCANFD frame) => frame.FIsError;

        /// <summary>是否为非法组合：RTR 仅适用于经典 CAN。</summary>
        internal static bool IsIllegalRemoteFd(TLIBCANFD frame) => frame.FIsRemote && frame.FIsFD;

        /// <summary>
        /// 把 TSMaster 接收帧转换为统一的 <see cref="CanMessage"/>（纯函数，便于无硬件单测）。
        /// 调用方必须先排除错误帧与 <see cref="IsIllegalRemoteFd"/> 非法组合。
        /// </summary>
        internal static CanMessage BuildReceivedMessage(
            int channel, TLIBCANFD frame, long timestampUs, long systemTimestampUs)
        {
            bool isFd = frame.FIsFD;
            bool isRemote = frame.FIsRemote;
            uint canId = (uint)frame.FIdentifier & 0x1FFFFFFF;

            // 远程帧的 FDLC 表示请求的数据长度，数据段不存在；经典 CAN 上限 8 字节。
            int actualLen = isRemote
                ? Math.Clamp((int)frame.FDLC, 0, CanDlc.MaxClassicLength)
                : DlcToActualLength(frame.FDLC);
            if (!isRemote && !isFd && actualLen > CanDlc.MaxClassicLength)
                actualLen = CanDlc.MaxClassicLength;

            var data = new byte[isRemote ? 0 : actualLen];
            if (!isRemote && actualLen > 0)
                Array.Copy(frame.FData, data, actualLen);

            return CanMessage.CreateWithOwnedData(
                timestampUs, channel, canId, data,
                frame.FIsTx ? CanDirectionType.Tx : CanDirectionType.Rx,
                isFd ? CanFrameFormat.CANFD : CanFrameFormat.CAN,
                isCanFd: isFd,
                bitRateSwitch: isFd && frame.FIsBRS,
                isExtended: frame.FIsExt,
                isRemoteFrame: isRemote,
                systemTimestampUs: systemTimestampUs,
                dlc: isRemote ? actualLen : (int?)null);
        }

        private void ReportIllegalRemoteFd(int channel, long timeUs)
            => FireBusError(new CanBusError(
                channel,
                CalibrateTimestamp(timeUs),
                CanBusErrorKind.ErrorFrame,
                0,
                "RTR 标志与 CAN FD 并存，已丢弃"));

        /// <summary>
        /// 将实际字节数反向映射为 CAN FD DLC 编码值（复用 <see cref="CanDlc"/>，向上取最近合法值）。
        /// </summary>
        private static byte ActualLengthToDlc(int byteLen) => (byte)CanDlc.LengthToDlc(byteLen, isCanFd: true);

        public override IReadOnlyList<CanBaudrateInfo> GetBaudrateInfos(bool isFd)
        {
            // 修复 P1：与 Kvaser 行为对齐 —— isCanFd=false 仅返回标准速率，isCanFd=true 仅返回 FD 速率。
            // 原实现：isCanFd=true 时返回标准+FD 全部速率，导致 FD 下拉框出现不应有的 100K/125K/250K/500K。
            // RealValue 规范单位为 bps（与 UI 选择、Kvaser 配置一致）；TSMaster 的 tsapp_configure_baudrate_can*
            // 需要 kbps，调用处在 TosunCanService 内按 Baudrate / 1000.0f 转换。
            var l = new List<CanBaudrateInfo>();
            if (!isFd)
            {
                l.Add(new(100000, "100K"));
                l.Add(new(125000, "125K"));
                l.Add(new(250000, "250K"));
                l.Add(new(500000, "500K"));
            }
            else
            {
                l.Add(new(1000000, "1M"));
                l.Add(new(2000000, "2M"));
                l.Add(new(4000000, "4M"));
            }
            return l;
        }

        /// <summary>
        /// 获取指定通道的 CAN 总线负载率。
        /// 经 TOSUN 专用统计接口 <c>tsapp_get_bus_statistics</c>（cbsBusLoad）读取；
        /// 统计引擎在 tsapp_connect 成功后已由 AsyncConnectHardware 显式启用。
        /// </summary>
        public override Task<double> AsyncGetBusLoad(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            if (!_libraryAvailable || !_isGloballyConnected)
                return Task.FromResult(-1.0);

            // P1-1：原生统计读取放到后台线程，避免 UI/发送线程同步阻塞
            return Task.Run(() =>
            {
                try
                {
                    double busLoad = 0;
                    int ret = RunNative(() => OfficialTsMasterApi.tsapp_get_bus_statistics(
                        TLIBApplicationChannelType.APP_CAN, channel, TLIBCANBusStatistics.cbsBusLoad, ref busLoad));
                    if (ret == 0)
                        return Math.Min(100.0, Math.Max(0.0, busLoad));
                    LogDebug($"[TOSUN] 读取总线负载率失败 (Ch{channel}): ret={ret}");
                }
                catch (Exception ex)
                {
                    LogDebug($"[TOSUN] 读取总线负载率异常 (Ch{channel}): {ex.Message}");
                }

                return -1.0;
            }, cancellationToken);
        }

        /// <summary>
        /// 获取指定通道自本次连接起累计收到的 RX 错误帧数。
        /// 优先使用官方 <c>cbsAllErrorFrame</c> 统计（连接时记录基线后取差值）；
        /// 统计不可用时回退到回调错误帧事件计数。
        /// </summary>
        public override async Task<long> AsyncGetErrorFrameCount(int channel, CancellationToken cancellationToken = default)
            => (await AsyncGetErrorFrameCountDetail(channel, cancellationToken).ConfigureAwait(false)).Count;

        /// <summary>
        /// 获取错误帧计数及实际来源：优先官方 <c>cbsAllErrorFrame</c>（Statistics，唯一权威口径）；
        /// 统计不可用时回退回调事件（Estimated，仅作估算，UI 需标注）。
        /// </summary>
        public override Task<CanErrorFrameCount> AsyncGetErrorFrameCountDetail(
            int channel,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            if (!_isGloballyConnected)
                return Task.FromResult(new CanErrorFrameCount(-1L, CanErrorFrameCountSource.Unknown));

            // 原生统计读取放到后台线程，避免 UI/发送线程同步阻塞。
            return Task.Run(() =>
            {
                // 连接后基线尚在等待统计首个周期：返回不可用，避免把历史累计算进本次连接。
                if (PendingErrorFrameBaselines.ContainsKey(channel))
                {
                    StatTrace($"event=count-pending ch={channel} source=Unknown");
                    return new CanErrorFrameCount(-1L, CanErrorFrameCountSource.Unknown);
                }

                if (AllErrorFrameBaselines.TryGetValue(channel, out var baseline)
                    && TryReadAllErrorFrameCountCached(channel, out var current))
                {
                    long delta = ComputeErrorFrameDelta(current, baseline, out bool resetDetected);
                    if (resetDetected)
                    {
                        // 统计被其它客户端/工具清零：重锚基线，保留后续增量。
                        AllErrorFrameBaselines[channel] = current;
                        StatTrace($"event=count-reset ch={channel} raw={FormatStat(current)} " +
                                  $"old-baseline={FormatStat(baseline)}");
                        LogDebug($"[TOSUN] cbsAllErrorFrame 被清零，已重锚基线 (Ch{channel}): " +
                                 $"baseline={current}");
                    }
                    else
                    {
                        StatTrace($"event=count ch={channel} raw={FormatStat(current)} " +
                                  $"baseline={FormatStat(baseline)} delta={delta} source=Statistics");
                    }
                    return new CanErrorFrameCount(delta, CanErrorFrameCountSource.Statistics);
                }

                // 基线不可用（读取失败或统计不稳定）：不懒建基线，避免把历史累计锚成 0，
                // 直接回退到回调计数并标注估算口径。
                long callbackCount = _rxErrorFrameCounts.Read(channel) + _txErrorFrameCounts.Read(channel);
                StatTrace($"event=count-fallback ch={channel} callback={callbackCount} source=Estimated");
                return new CanErrorFrameCount(
                    callbackCount,
                    CanErrorFrameCountSource.Estimated);
            }, cancellationToken);
        }

        /// <summary>
        /// TOSUN 未提供独立的 TXERR 计数；错误帧计数已按 FProperties 方向位区分 TX/RX，
        /// 但无法得到“仅 TXERR 上升沿”的事件数，返回 -1（未知/不支持）。
        /// </summary>
        public override Task<long> AsyncGetLocalTxErrorCount(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            return Task.FromResult(-1L);
        }

        /// <summary>TOSUN 诊断查询实时读取系统变量，无缓存可刷新。</summary>
        public override Task AsyncRefreshDiagnostics(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            return Task.CompletedTask;
        }

        /// <summary>
        /// 方案 A：读取控制器状态（来自 TSMaster 内部统计系统变量）。
        /// <para>
        /// 状态值按 TSMaster 常见约定映射：0=ErrorActive、1=ErrorWarning、2=ErrorPassive、3=BusOff；
        /// 未识别值返回 <see cref="CanBusState.Unknown"/> 并记录原始值，便于实机标定后调整映射。
        /// </para>
        /// </summary>
        public override Task<CanBusState> AsyncGetBusState(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            if (!_isGloballyConnected)
                return Task.FromResult(CanBusState.Unknown);

            var map = GetDiagnosticMap(channel);
            if (map == null)
                return Task.FromResult(CanBusState.Unknown);

            if (map.ControllerStatusName != null && !_busStateQueryLogged)
            {
                _busStateQueryLogged = true;
                _log?.Info($"[TOSUN] CH{channel} 首次查询控制器状态: var={map.ControllerStatusName} type={map.ControllerStatusType}");
            }

            // P1-1：系统变量读取可能触发 SDK 内部等待，放到后台线程
            return Task.Run(() =>
            {
                try
                {
                    var state = CanBusState.Unknown;
                    uint rawCode = 0;
                    CanErrorCounters? counters = null;
                    string? derivedDetail = null;
                    bool hasRawStatus = false;

                    double raw = double.NaN;
                    if (map.ControllerStatusName != null
                        && TryReadTosunSystemVariable(map.ControllerStatusName, map.ControllerStatusType, out raw))
                    {
                        hasRawStatus = true;
                        rawCode = unchecked((uint)(long)raw);
                        // 1/2 为未实测档位：用 TEC/REC 标准阈值校准，读不到计数器则不猜测。
                        if (raw is 1 or 2)
                            counters = ReadErrorCountersCore(map);
                        state = MapTosunControllerStatus(raw, counters);
                    }
                    else
                    {
                        // P1：状态变量不可用/读取失败时，用 TEC/REC 阈值推算（96 警告 / 128 被动 / 255 关闭）
                        counters = ReadErrorCountersCore(map);
                        state = DeriveStateFromCounters(counters);
                        if (state != CanBusState.Unknown)
                        {
                            derivedDetail =
                                $"状态位不可用，按 TEC/REC 推算（TEC={counters?.Tec?.ToString() ?? "--"} REC={counters?.Rec?.ToString() ?? "--"}）";
                        }
                    }

                    if (state == CanBusState.Unknown)
                    {
                        if (hasRawStatus)
                        {
                            _log?.Debug($"[TOSUN] CH{channel} 控制器状态原值 {raw} → Unknown" +
                                        "（TEC/REC 不可用或档位未标定）");
                        }
                        return CanBusState.Unknown;
                    }

                    // 标定辅助：原值发生变化时以 Info 记录一次，便于对照 TSMaster GUI 校准映射，
                    // 避免每个轮询周期刷 Debug 日志。
                    bool isInitialZero;
                    bool logStatus = false;
                    CanBusState? previousState = null;
                    CanBusErrorKind? transition = null;
                    lock (DiagMapLock)
                    {
                        // 初始 0：官方 API 未定义 ControllerState 枚举，按“统计尚未就绪”处理，
                        // 不把它标记为 BusOff（避免日志/UI 误读）。
                        isInitialZero = hasRawStatus && rawCode == 0 && !map.HasSeenNonZeroStatus;
                        if (rawCode != 0)
                            map.HasSeenNonZeroStatus = true;

                        if (isInitialZero)
                        {
                            if (map.LastRawStatus != 0)
                            {
                                map.LastRawStatus = 0;
                                logStatus = true;
                            }
                        }
                        else
                        {
                            previousState = map.LastBusState;
                            transition = CanBusStateTransitions.Detect(map.LastBusState, state);
                            map.LastBusState = state;
                            if (double.IsNaN(map.LastRawStatus) || map.LastRawStatus != raw)
                            {
                                map.LastRawStatus = raw;
                                logStatus = true;
                            }
                        }
                    }

                    if (isInitialZero)
                    {
                        if (logStatus)
                        {
                            _log?.Info($"[TOSUN] CH{channel} 控制器状态原值 0" +
                                       "（初始未就绪，按 Unknown 处理）");
                        }
                        return CanBusState.Unknown;
                    }

                    if (logStatus)
                    {
                        _log?.Info($"[TOSUN] CH{channel} 控制器状态原值 {raw} → {state}");
                    }

                    // BusOff / 恢复作为结构化事件上报（锁外触发，避免事件回调持锁）
                    if (transition is { } kind && previousState is { } previous)
                    {
                        long nowUs = CanTime.NowProcessMicroseconds();
                        string detail = derivedDetail == null
                            ? $"状态迁移 {previous} → {state}"
                            : $"状态迁移 {previous} → {state}；{derivedDetail}";
                        FireBusError(new CanBusError(
                            channel,
                            nowUs,
                            kind,
                            0,
                            detail,
                            Snapshot: new CanControllerSnapshot(
                                state,
                                counters?.Tec,
                                counters?.Rec,
                                counters?.Overrun,
                                rawCode),
                            RawStatusFlags: rawCode));
                    }

                    return state;
                }
                catch (Exception ex)
                {
                    _log?.Debug($"[TOSUN] 读取控制器状态异常 (Ch{channel}): {ex.Message}");
                    return CanBusState.Unknown;
                }
            }, cancellationToken);
        }

        /// <summary>
        /// 方案 A：读取错误计数器（来自 TSMaster 内部统计系统变量）。
        /// 只有 TEC 没有 REC 时，<see cref="CanErrorCounters.Rec"/> 为 <c>null</c>（未知），不会伪造成 0。
        /// </summary>
        public override Task<CanErrorCounters?> AsyncGetErrorCounters(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            if (!_isGloballyConnected)
                return Task.FromResult<CanErrorCounters?>(null);

            var map = GetDiagnosticMap(channel);
            if (map == null || !map.HasErrorCounters)
                return Task.FromResult<CanErrorCounters?>(null);

            // P1-1：TEC/REC 系统变量读取放到后台线程
            return Task.Run<CanErrorCounters?>(() =>
            {
                try
                {
                    return ReadErrorCountersCore(map);
                }
                catch (Exception ex)
                {
                    _log?.Debug($"[TOSUN] 读取错误计数器异常 (Ch{channel}): {ex.Message}");
                    return null;
                }
            }, cancellationToken);
        }

        /// <summary>ICanChannelDiagnostics：该通道是否已探测到控制器状态（或可用于推算的 TEC/REC）。</summary>
        public bool IsBusStateSupported(int channel)
        {
            var map = GetDiagnosticMap(channel);
            return map != null && (map.ControllerStatusName != null || map.HasErrorCounters);
        }

        /// <summary>ICanChannelDiagnostics：该通道是否已探测到 TEC/REC 错误计数器。</summary>
        public bool IsErrorCountersSupported(int channel)
        {
            var map = GetDiagnosticMap(channel);
            return map != null && map.HasErrorCounters;
        }

        /// <summary>
        /// 同步读取错误计数器（供 <see cref="AsyncGetErrorCounters"/> 与 BusState 兜底共用）。
        /// TEC/REC 任一缺失时保持 <c>null</c>，不伪造成 0。
        /// </summary>
        private CanErrorCounters? ReadErrorCountersCore(TosunDiagnosticMap? map)
        {
            if (map == null || !map.HasErrorCounters)
                return null;

            int? tec = null, rec = null;

            if (map.TransmitErrorName != null
                && TryReadTosunSystemVariable(map.TransmitErrorName, map.TransmitErrorType, out double tecValue))
                tec = (int)Math.Round(tecValue);

            if (map.ReceiveErrorName != null
                && TryReadTosunSystemVariable(map.ReceiveErrorName, map.ReceiveErrorType, out double recValue))
                rec = (int)Math.Round(recValue);

            if (tec == null && rec == null)
                return null;

            return new CanErrorCounters(tec, rec);
        }

        /// <summary>
        /// 状态位不可用时的 TEC/REC 阈值推算：96 警告、128 被动、255 视为总线关闭。
        /// </summary>
        private static CanBusState DeriveStateFromCounters(CanErrorCounters? counters)
        {
            if (counters is not { } c || (c.Tec == null && c.Rec == null))
                return CanBusState.Unknown;

            int tec = c.Tec ?? 0;
            int rec = c.Rec ?? 0;

            if (tec >= 255) return CanBusState.BusOff;
            if (tec >= 128 || rec >= 128) return CanBusState.ErrorPassive;
            if (tec >= 96 || rec >= 96) return CanBusState.ErrorWarning;
            return CanBusState.ErrorActive;
        }

        /// <summary>
        /// 方案 A：探测 TSMaster 内部统计系统变量（<c>StatisticsCAN&lt;n&gt;.*</c>）。
        /// 成功发现后动态追加 BusState / ErrorCounters 能力位；失败仅记日志。
        /// 变量由 <c>tsapp_enable_bus_statistics</c> 创建，可能存在短暂延迟，首次未发现时延迟重试一次。
        /// </summary>
        private void ProbeDiagnosticSystemVariables(int channel, int attempt = 0)
        {
            if (!CanDiagnosticsOptions.TosunSystemVariablesEnabled)
                return;

            try
            {
                int internalCount = 0, userCount = 0;
                int ret = RunNative(() => OfficialTsMasterApi.tsapp_get_system_var_count(ref internalCount, ref userCount));
                _log?.Info($"[TOSUN] CH{channel} 系统变量枚举: ret={ret}, internal={internalCount}, user={userCount}");
                if (ret != 0 || internalCount <= 0)
                    return;

                var allVars = new List<(string Name, TLIBSystemVarType Type, string Category, string Comment, double Min, double Max, string Unit)>();

                void Collect(bool isUser, int count)
                {
                    for (int i = 0; i < count; i++)
                    {
                        var def = new TLIBSystemVarDef
                        {
                            FName = new byte[32],
                            FCategory = new byte[32],
                            FComment = new byte[32],
                            FUnit = new byte[32],
                        };

                        int r = RunNative(() => OfficialTsMasterApi.tsapp_get_system_var_def_by_index(isUser, i, ref def));
                        if (r != 0) continue;

                        string name = DecodeFixedString(def.FName);
                        if (name.Length == 0) continue;

                        allVars.Add((name, def.FDataType, DecodeFixedString(def.FCategory),
                            DecodeFixedString(def.FComment), def.FValueMin, def.FValueMax, DecodeFixedString(def.FUnit)));
                    }
                }

                Collect(false, internalCount);
                if (userCount > 0) Collect(true, userCount);

                // 2026 版把诊断/统计变量放在全局命名空间（ControllerState、BusLoad 等，无前缀）；
                // 旧版或多通道工程可能带 StatisticsCAN<n>. 前缀。优先收敛到当前通道前缀，
                // 前缀无法匹配时：仅有一个前缀则回退使用，存在多个前缀则放弃（避免跨通道误读）。
                string preferredPrefix = $"StatisticsCAN{channel + 1}.";
                var scopedVars = allVars
                    .Where(v => v.Name.StartsWith(preferredPrefix, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                string scope = preferredPrefix;
                if (scopedVars.Count == 0)
                {
                    var prefixes = allVars
                        .Select(v => GetStatisticsPrefix(v.Name))
                        .Where(p => !string.IsNullOrEmpty(p))
                        .Select(p => p!)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    if (prefixes.Count == 1)
                    {
                        scope = prefixes[0];
                        scopedVars = allVars
                            .Where(v => v.Name.StartsWith(scope, StringComparison.OrdinalIgnoreCase))
                            .ToList();
                        _log?.Info($"[TOSUN] CH{channel} 未匹配前缀 {preferredPrefix}，回退使用唯一前缀 {scope}");
                    }
                    else if (prefixes.Count > 1)
                    {
                        _log?.Warn($"[TOSUN] CH{channel} 存在多个统计前缀，无法确定通道归属: {string.Join(", ", prefixes)}");
                        return;
                    }
                    else
                    {
                        scope = string.Empty; // 全局命名空间（2026 版实测布局）
                        scopedVars = allVars;
                    }
                }

                var map = new TosunDiagnosticMap();
                string statusCategory = string.Empty, statusComment = string.Empty, statusRange = string.Empty;
                foreach (var (name, type, category, comment, min, max, unit) in scopedVars)
                {
                    string suffix = scope.Length > 0 && name.StartsWith(scope, StringComparison.OrdinalIgnoreCase)
                        ? name.Substring(scope.Length)
                        : name;

                    // 读取接口要求完整名：FName 是短名，FCategory 是命名空间（实测 StatisticsCAN1）；
                    // 短名直接读返回 103（SYSTEM_VAR_NOT_FOUND）。
                    string completeName = category.Length > 0 ? $"{category}.{name}" : name;

                    if (map.ControllerStatusName == null
                        && IsControllerStatusVariable(suffix))
                    {
                        map.ControllerStatusName = completeName;
                        map.ControllerStatusType = type;
                        statusCategory = category;
                        statusComment = comment;
                        statusRange = $"[{min},{max}] {unit}";
                    }
                    else if (map.TransmitErrorName == null
                        && IsTransmitErrorVariable(suffix))
                    {
                        map.TransmitErrorName = completeName;
                        map.TransmitErrorType = type;
                    }
                    else if (map.ReceiveErrorName == null
                        && IsReceiveErrorVariable(suffix))
                    {
                        map.ReceiveErrorName = completeName;
                        map.ReceiveErrorType = type;
                    }
                }

                lock (DiagMapLock)
                {
                    DiagnosticMaps[channel] = map;
                    RecomputeDiagnosticCapabilitiesLocked();
                }

                _log?.Info($"[TOSUN] CH{channel} 变量清单(scope={(scope.Length == 0 ? "global" : scope)}, " +
                           $"{scopedVars.Count}): {string.Join(", ", scopedVars.Take(30).Select(v => v.Name))}");

                if (map.HasAny)
                {
                    _log?.Info($"[TOSUN] CH{channel} 诊断变量已就绪: status={map.ControllerStatusName ?? "-"}, " +
                               $"TEC={map.TransmitErrorName ?? "-"}, REC={map.ReceiveErrorName ?? "-"}");

                    if (map.ControllerStatusName != null)
                    {
                        _log?.Info($"[TOSUN] CH{channel} 状态变量定义: name={map.ControllerStatusName}, " +
                                   $"category='{statusCategory}', comment='{statusComment}', range={statusRange}, type={map.ControllerStatusType}");
                    }
                }
                else if (attempt < 2)
                {
                    int delayMs = attempt == 0 ? 1200 : 3000;
                    _log?.Info($"[TOSUN] CH{channel} 暂未匹配到诊断变量，{delayMs}ms 后重试（第 {attempt + 2}/3 次）");
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await Task.Delay(delayMs).ConfigureAwait(false);
                            if (_isGloballyConnected)
                                ProbeDiagnosticSystemVariables(channel, attempt + 1);
                        }
                        catch (Exception ex)
                        {
                            _log?.Debug($"[TOSUN] 诊断变量延迟探测异常: {ex.Message}");
                        }
                    });
                }
                else
                {
                    _log?.Info($"[TOSUN] CH{channel} 未发现诊断变量，BusState/TEC/REC 保持不可用（UI 显示 --）");
                }
            }
            catch (Exception ex)
            {
                _log?.Debug($"[TOSUN] 诊断变量探测异常: {ex.Message}");
            }
        }

        /// <summary>按定义类型读取 TSMaster 内部系统变量；类型不支持或调用失败返回 false。</summary>
        private bool TryReadTosunSystemVariable(string name, TLIBSystemVarType type, out double value)
        {
            value = 0;
            int r;

            switch (type)
            {
                case TLIBSystemVarType.lsvtInt32:
                {
                    int v = 0;
                    r = RunNative(() => OfficialTsMasterApi.tsapp_get_system_var_int32(name, ref v));
                    value = v;
                    break;
                }
                case TLIBSystemVarType.lsvtUInt32:
                {
                    uint v = 0;
                    r = RunNative(() => OfficialTsMasterApi.tsapp_get_system_var_uint32(name, ref v));
                    value = v;
                    break;
                }
                case TLIBSystemVarType.lsvtInt64:
                {
                    long v = 0;
                    r = RunNative(() => OfficialTsMasterApi.tsapp_get_system_var_int64(name, ref v));
                    value = v;
                    break;
                }
                case TLIBSystemVarType.lsvtUInt64:
                {
                    ulong v = 0;
                    r = RunNative(() => OfficialTsMasterApi.tsapp_get_system_var_uint64(name, ref v));
                    value = v;
                    break;
                }
                case TLIBSystemVarType.lsvtDouble:
                {
                    double v = 0;
                    r = RunNative(() => OfficialTsMasterApi.tsapp_get_system_var_double(name, ref v));
                    value = v;
                    break;
                }
                default:
                    _log?.Warn($"[TOSUN] 未知系统变量类型: {name} type={(int)type}");
                    return false;
            }

            if (r != 0)
                _log?.Debug($"[TOSUN] 读取系统变量失败: {name} type={type} ret={r}");

            return r == 0;
        }

        private TosunDiagnosticMap? GetDiagnosticMap(int channel)
        {
            lock (DiagMapLock)
                return DiagnosticMaps.TryGetValue(channel, out var map) ? map : null;
        }

        /// <summary>通道断开时丢弃该通道的诊断变量映射，并按剩余通道重算驱动级能力位。</summary>
        private void RemoveDiagnosticMap(int channel)
        {
            lock (DiagMapLock)
            {
                DiagnosticMaps.Remove(channel);
                RecomputeDiagnosticCapabilitiesLocked();
            }
        }

        /// <summary>按当前已探测到的通道映射重算 BusState / ErrorCounters 驱动级能力位。</summary>
        private void RecomputeDiagnosticCapabilitiesLocked()
        {
            _busStateDiscovered = DiagnosticMaps.Values.Any(
                m => m.ControllerStatusName != null || m.HasErrorCounters);
            _errorCountersDiscovered = DiagnosticMaps.Values.Any(m => m.HasErrorCounters);
        }

        /// <summary>
        /// 控制器状态值映射（基于 TSMaster 2026.9 实测与 GUI 对照）：
        /// <list type="bullet">
        /// <item>3 = 错误主动（Error Active）：GUI「控制器状态」显示“错误主动”、发送错误计数 TEC=0；</item>
        /// <item>0 = 总线关闭（Bus Off）：连接初期、总线尚未 On 时读到 0；</item>
        /// <item>1/2 = 未实测档位：不再按“健康度顺序”猜测，改用 TEC/REC 标准阈值校准；</item>
        /// <item>1/2 且读不到 TEC/REC 时返回 <see cref="CanBusState.Unknown"/>，避免把未校准值当成真实状态。</item>
        /// </list>
        /// </summary>
        /// <summary>
        /// 将 TSMaster 的 ControllerState 原始值映射为总线状态。
        /// <para>
        /// 注意：官方 API Help/PDF 未定义 0~3 的枚举语义；0/3 依据 2026.9 GUI 对照校准，
        /// 属于经验映射，不是官方定义。1/2 未实测：TEC/REC 不可用时返回 Unknown，不猜测。
        /// </para>
        /// </summary>
        internal static CanBusState MapTosunControllerStatus(double raw, CanErrorCounters? counters) => raw switch
        {
            3 => CanBusState.ErrorActive,
            0 => CanBusState.BusOff,
            1 or 2 => DeriveStateFromCounters(counters),
            _ => CanBusState.Unknown,
        };

        /// <summary>取统计变量前缀（如 <c>StatisticsCAN1.</c>），用于按通道归类；无法识别返回 null。</summary>
        private static string? GetStatisticsPrefix(string name)
        {
            int start = name.IndexOf("Statistics", StringComparison.OrdinalIgnoreCase);
            if (start < 0) return null;

            int dot = name.IndexOf('.', start);
            if (dot < 0) return null;

            return name.Substring(0, dot + 1);
        }

        /// <summary>解码定长字节数组中的 C 字符串（最多 32 字节，NUL 截断）。</summary>
        private static string DecodeFixedString(byte[] buffer)
        {
            int length = Array.IndexOf(buffer, (byte)0);
            if (length < 0) length = buffer.Length;
            return System.Text.Encoding.UTF8.GetString(buffer, 0, length).Trim();
        }

        /// <summary>
        /// 诊断变量精确白名单（大小写不敏感，整名匹配）。
        /// <para>
        /// 禁止再用 <c>Status</c> / <c>TEC</c> / <c>REC</c> 子串匹配：
        /// <c>BusLoadStatus</c>、<c>Record...</c> 等无关变量会被误判为控制器状态/错误计数器。
        /// 白名单只保留已确认或语义明确的名字；新增变量需先实测再入表。
        /// </para>
        /// </summary>
        private static readonly HashSet<string> ControllerStatusVarNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "ControllerState", "ControllerStatus", "BusState", "CanControllerState", "CanControllerStatus",
        };

        private static readonly HashSet<string> TransmitErrorVarNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "TEC", "TransmitError", "TransmitErrorCounter", "TxError", "TxErrorCounter", "TxErr",
        };

        private static readonly HashSet<string> ReceiveErrorVarNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "REC", "ReceiveError", "ReceiveErrorCounter", "RxError", "RxErrorCounter", "RxErr",
        };

        internal static bool IsControllerStatusVariable(string suffix)
            => ControllerStatusVarNames.Contains(suffix.Trim());

        internal static bool IsTransmitErrorVariable(string suffix)
            => TransmitErrorVarNames.Contains(suffix.Trim());

        internal static bool IsReceiveErrorVariable(string suffix)
            => ReceiveErrorVarNames.Contains(suffix.Trim());

        /// <summary>
        /// 打开TSMaster GUI的主窗口。用户需要在该窗口里手动打开设备后，TOSUN 才能成功连接到硬件。
        /// </summary>
        /// <returns></returns>
        public Task<bool> AsyncOpenTMasterWindow()
        {
            ThrowIfDisposed();
            if (!_libraryAvailable)
            {
                _log?.Warn("[TOSUN] TSMaster 库不可用，无法打开 TSMaster 窗口（请确认已安装 TSMaster）");
                return Task.FromResult(false);
            }

            if (IsTsMasterProcessRunning)
            {
                _log?.Info("[TOSUN] TSMaster 进程已在运行，跳过重复打开");
                return Task.FromResult(false);
            }

            _log?.Info("[TOSUN] 开始打开 TSMaster 主窗口...");
            return RunGui(() =>
            {
                int ret = RunNative(() => OfficialTsMasterApi.tsapp_show_tsmaster_window("TSMaster", false));
                _log?.Info($"[TOSUN] tsapp_show_tsmaster_window() 返回值={ret}");
                bool success = ret == 0;
                if (success)
                {
                    _log?.Info("[TOSUN] TSMaster 主窗口已关闭");
                }
                else
                {
                    _log?.Warn($"[TOSUN] TSMaster 主窗口打开失败，返回值={ret}");
                }
                return success;
            });
        }

        /// <summary>
        /// 查看硬件配置窗口。用户可以在该窗口里看到已连接的 TOSUN 设备列表，以及它们的型号、序列号、固件版本等信息。
        /// </summary>
        /// <returns></returns>
        public Task<bool> AsyncOpenHardwareConfig()
        {
            ThrowIfDisposed();
            if (!_libraryAvailable)
            {
                _log?.Warn("[TOSUN] TSMaster 库不可用，无法打开硬件配置窗口");
                return Task.FromResult(false);
            }

            if (IsTsMasterProcessRunning)
            {
                _log?.Info("[TOSUN] TSMaster 进程已在运行，跳过重复打开");
                return Task.FromResult(false);
            }

            _log?.Info("[TOSUN] 开始打开 TSMaster 硬件配置窗口...");
            return RunGui(() =>
            {
                int ret = RunNative(() => OfficialTsMasterApi.tsapp_show_hardware_configuration_window());
                _log?.Info($"[TOSUN] tsapp_show_hardware_configuration_window() 返回值={ret}");
                bool success = ret == 0;
                if (success)
                {
                    _log?.Info("[TOSUN] TSMaster 硬件配置窗口已关闭");
                }
                else
                {
                    _log?.Warn($"[TOSUN] TSMaster 硬件配置窗口打开失败，返回值={ret}");
                }
                return success;
            });
        }

        /// <summary>
        /// 查看通道映射窗口。用户可以在该窗口里看到当前应用声明的逻辑通道与物理设备通道的映射关系，以及修改映射配置（修改后需重启应用）。
        /// </summary>
        /// <returns></returns>
        public Task<bool> AsyncOpenChannelMapping()
        {
            ThrowIfDisposed();
            if (!_libraryAvailable)
            {
                _log?.Warn("[TOSUN] TSMaster 库不可用，无法打开通道映射窗口");
                return Task.FromResult(false);
            }

            if (IsTsMasterProcessRunning)
            {
                _log?.Info("[TOSUN] TSMaster 进程已在运行，跳过重复打开");
                return Task.FromResult(false);
            }

            _log?.Info("[TOSUN] 开始打开 TSMaster 通道映射窗口...");
            return RunGui(() =>
            {
                _log?.Info("[TOSUN] 调用 tsapp_show_channel_mapping_window()...");
                int ret = RunNative(() => OfficialTsMasterApi.tsapp_show_channel_mapping_window());
                _log?.Info($"[TOSUN] tsapp_show_channel_mapping_window() 返回值={ret}");
                
                bool success = ret == 0;
                if (success)
                {
                    _log?.Info("[TOSUN] TSMaster 通道映射窗口已关闭");
                }
                else
                {
                    _log?.Warn($"[TOSUN] TSMaster 通道映射窗口打开失败，返回值={ret}");
                }
                return success;
            });
        }

        /// <summary>
        /// 包裹 TSMaster GUI 弹窗调用。
        /// 底层 <c>tsapp_show_*</c> 是同步阻塞调用，用 <see cref="Task.Run"/> 切到线程池。
        /// 返回值：true=调用成功；false=调用失败。
        /// </summary>
        private async Task<bool> RunGui(Func<bool> fn)
        {
            try
            {
                return await Task.Run(fn);
            }
            catch (TypeInitializationException ex)
            {
                _log?.Error($"[TOSUN] TSMaster GUI 打开失败（cctor异常）: {ex.Message}");
                return false;
            }
            catch (Exception ex)
            {
                _log?.Error($"[TOSUN] TSMaster GUI 打开失败: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// P0-5 修复：硬件资源清理迁入基类模板的 DisposeCore——调用时机保证已无在途原生调用
        /// （基类先关闭 NativeCallGuard 租约并等待归零），此处可直接执行断开/注销/卸载。
        /// P1-14 修复：锁内只做轻量状态清理（不调用外部/原生代码——AGENTS 3.2 禁止持锁调外部方法）；
        /// 原生调用（tsapp_disconnect / 回调注销 / FiniLibrary）移到锁外——依赖上述
        /// "无在途原生调用"不变量，锁外执行不可能与其他硬件操作并发，安全。
        /// </summary>
        protected override void DisposeCore()
        {
            _rxWatchdogTimer?.Dispose();
            _rxWatchdogTimer = null;
            _rxWatchdog?.DisarmAll();
            DisposeHardwareResources(
                () => RunNativeAtShutdown(() => OfficialTsMasterApi.tsapp_disconnect()),
                FiniLibrary);
        }

        private void DisposeHardwareResources(Func<int> disconnect, Action releaseLibrary)
        {
            // 探测失败或初始化已回滚的实例从未拥有库，不能断开另一个实例的连接。
            if (!_ownsLibraryReference) return;

            // 致命异常后库状态未知：不调用厂商断开、不卸载，保留引用并等待进程结束。
            if (_libraryFaulted)
            {
                _log?.Error("[TOSUN] 运行库已因致命异常停用，保留库引用与连接所有权；请重启应用");
                return;
            }

            lock (_chLock)
            {
                foreach (var c in _channels.Values) { c.IsReceiving = false; c.Cts?.Cancel(); c.Cts?.Dispose(); }
                ClearChannelsLocked();
            }
            _rxWatchdog?.DisarmAll();

            // ── 原生调用：锁外执行（P0-5 已保证无在途原生调用）；致命异常仍向上传播（AGENTS §5.2）──
            UnregisterRxCallback();
            try { DisconnectOwnedConnection(-1, disconnect); }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw;
                _log?.Error(ex, "[TOSUN] 最终断开未确认，禁止其它实例接管，请重启应用");
            }

            // 注销 USB 拔出事件（方案 C）：库即将卸载，原生回调指针必须先失效再允许 GC 回收
            UnregisterUsbRemovalEvent(cb => RunNativeAtShutdown(
                () => OfficialTsMasterApi.unregister_usb_removal_event(cb)));

            if (_disconnectPending) return; // 不卸载仍可能有活跃连接的原生库。
            releaseLibrary();
            ReleaseConnectionIfIdle();
        }
    }
}
