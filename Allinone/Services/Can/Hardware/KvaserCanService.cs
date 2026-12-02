using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Globals;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Strategy;
using Allinone.Models;
using Kvaser.CanLib;
using System.Linq;
using Allinone.Services.Logging.Abstractions;
using Allinone.Models.Can;

namespace Allinone.Services.Can.Hardware
{
    /// <summary>
    /// Kvaser CAN 硬件服务实现。
    /// 调用 Kvaser CANlib API 完成底层通信。
    /// </summary>
    public sealed class KvaserCanService : HardwareServiceBase, ICanDeviceScanner, ICanDiagnostics, ICanBusRecovery
    {
        public override CanHardwareType HardwareType => CanHardwareType.KVASER;

        /// <summary>
        /// CANlib 以句柄为并发单位，不同通道可并行；P1-2 按通道拆分原生锁。
        /// </summary>
        protected override bool SupportsConcurrentChannelNativeCalls => true;

        /// <inheritdoc />
        public override bool SupportsIndependentChannelClose => true;

        /// <summary>
        /// Kvaser 适配层已实现能力：经典 CAN / FD / BRS / 扩展帧 / 总线负载 / 错误帧计数 /
        /// 控制器状态 / 错误计数器（阶段 2B，来自 canReadStatus + canReadErrorCounters 采样缓存）/
        /// 软件接收过滤 / 硬件掩码过滤（P1-6，单条 IdMask 规则无损下沉 canSetAcceptanceFilter）/
        /// 硬件范围过滤（对齐的 2 的幂区间可无损下沉，其余保持全收由软件裁剪）/
        /// 监听模式 / 驱动层软件周期发送 / 发送回显（TXACK，按开启结果动态声明）/
        /// 远程帧（RTR，canMSG_RTR 收发，DLC 表示请求数据长度）。
        /// </summary>
        public override CanCapabilities Capabilities =>
            CanCapabilities.ClassicCan
            | CanCapabilities.CanFd
            | CanCapabilities.BitRateSwitch
            | CanCapabilities.ExtendedId
            | CanCapabilities.RemoteFrame
            | CanCapabilities.BusUsage
            | CanCapabilities.ErrorFrameCount
            | CanCapabilities.BusState
            | CanCapabilities.ErrorCounters
            | CanCapabilities.MaskFilter
            | CanCapabilities.RangeFilter
            | CanCapabilities.ListenOnly
            | CanCapabilities.PeriodicTx
            | CanCapabilities.ConfigurableBitTiming
            // 仅在某个通道成功开启 TXACK 后声明：开启失败时 UI 回退乐观插入，避免 TX 行缺失
            | (_txEchoEnabled ? CanCapabilities.TxEcho : CanCapabilities.None);

        // ── 接收循环配置（P2-4：魔法数字提取为常量） ──
        private const int ReceiveBufferSize = 64;       // CAN FD 最大单帧字节数
        private const int MaxReceiveErrors = 10;        // 连续错误上限
        private const int NoMsgBackoffMs = 1;           // 无消息回退延时
        private const int ErrorBackoffMs = 10;          // 错误回退延时
        private const int RetryBackoffMs = 50;          // 异常回退延时
        private const int EventWaitTimeoutMs = 500;     // 事件等待安全超时（防通知丢失睡死）
        private const int ReceiveBatchSize = 64;        // P1-4：单次持锁批量读取上限
        private const int MaxChannelCount = 64;         // 通道数上限（防御性）

        /// <summary>
        /// 接收循环读取一帧的委托类型（封装原生 canRead + RunNative 租约门卫）。
        /// 仅作为单测注入点：生产路径恒为 null，走下方原生实现；单测通过反射赋值以注入脚本帧源，
        /// 无需真实 Kvaser 硬件即可覆盖接收过滤逻辑（NERR / 错误帧 / 错误掩码 / TXACK 丢弃等）。
        /// </summary>
        private delegate Canlib.canStatus FrameReaderDelegate(
            int handle, byte[] buffer, out int id, out int dlc, out int flags, out long timestamp);
#pragma warning disable CS0649 // 仅单测通过反射赋值（脚本帧源注入点），生产路径恒为 null
        private FrameReaderDelegate? _frameReader;
#pragma warning restore CS0649
        // 与读取入口一样允许无硬件测试挂起实际写入边界，验证关闭顺序。
        private readonly Func<int, int, byte[], int, int, Canlib.canStatus> _writeFrame = Canlib.canWrite;
        private readonly Func<int, Canlib.canStatus> _closeHandle = Canlib.canClose;
        private readonly Func<int, Canlib.canStatus> _busOff = Canlib.canBusOff;
        // 最终释放仍未确认关闭时，宁可保留库引用与回调，也不让原生侧调用已回收的委托。
        private static readonly System.Collections.Concurrent.ConcurrentBag<ChannelRuntime> UnconfirmedHandles = new();
        // 直接调用驱动的等待预算。Manager 的观察预算独立于真实关闭任务。
        private TimeSpan _receiveExitTimeout = TimeSpan.FromSeconds(2);

        /// <summary>CANlib 事件回调（P1-3）：仅做唤醒，不做业务处理。</summary>
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void CanNotifyDelegate(int handle, IntPtr context, uint notifyEvent);

        /// <summary>kvSetNotifyCallback 事件位：有帧可读。</summary>
        private const uint CanNotifyRx = 0x0001;

        [DllImport("canlib32.dll", EntryPoint = "kvSetNotifyCallback", CallingConvention = CallingConvention.StdCall)]
        private static extern int SetNotifyCallbackNative(
            int handle, CanNotifyDelegate? callback, IntPtr context, uint notifyFlags);

        // 通道运行时信息
        private class ChannelRuntime
        {
            // 句柄身份而非通道号：旧任务即使跨越同号重连也不能再取得租约。
            public NativeCallGuard Calls { get; } = new();
            public int Handle { get; set; }
            public CancellationTokenSource? Cts { get; set; }
            public CancellationTokenSource? ReceiveCts { get; set; }
            public Task? ReceiveTask { get; set; }
            // 同一句柄的关闭只执行一次；调用方超时后重试会加入同一事务。
            public Task? CloseTask { get; set; }
            public bool IsOpen => Handle >= 0 && (Cts?.IsCancellationRequested ?? true) == false;

            // ── P1-3：事件驱动接收（注册成功才启用；失败回退轮询）──
            public SemaphoreSlim? RxSignal { get; set; }
            public CanNotifyDelegate? NotifyCallback { get; set; }
            public bool EventDriven { get; set; }

            // ── 硬件时间戳刻度（每通道可回读实际值；换算统一交给 CanTimestampMapper）──
            /// <summary>本通道硬件时间戳刻度（微秒/计数），默认 1000；连接时按实际回读值覆盖。</summary>
            public int TimerScaleUs = DefaultTimerScaleUs;
        }

        private readonly Dictionary<int, ChannelRuntime> _channels = new();

        /// <summary>
        /// 每通道监控计数（仅统计与 UI 提示，不做自动恢复）。
        /// 错误帧计数：canBusStatistics.errFrame 差分累加（硬件统计，覆盖自身发送未获
        /// ACK 产生的错误帧——canRead 路径无此事件，见 GetErrorFrameCountAsync）。
        /// </summary>
        private sealed class CanChannelCounters
        {
            public long ErrorFrames;         // 自本次连接起累计的总线错误帧数（纯 errFrame 差分）
            public long LocalTxErrorEvents;  // 自本次连接起累计的本节点 TXERR 上升沿事件数（事件，非帧）
            public long LastErrFrameRaw;     // 最近一次总线统计快照的 errFrame 原始值（差分基线）
        }
        private readonly Dictionary<int, CanChannelCounters> _channelCounters = new();

        /// <summary>
        /// 每通道总线统计采样状态（去重复用缓存）。
        /// canRequestBusStatistics 连续调用会互相切薄统计窗口（canlib.h：统计值 busOn 起
        /// 累计、每次 request 生成一份快照），同一轮询周期内总线负载与错误帧计数必须
        /// 共享同一次快照，否则后到者只能读到近空窗口。
        /// </summary>
        private sealed class BusStatsSampler
        {
            public readonly object Sync = new();
            public long LastSampleTicks;                    // 上次成功采样时刻（Stopwatch 时钟）
            public Canlib.canBusStatistics? Last;           // 上次成功采样快照（锁内读写）
            public bool TxErrLatched;                       // 上次 canReadStatus 的 canSTAT_TXERR 位（上升沿计数用）
            public long LastStatusFlags = -1;                // 最近一次 canReadStatus 的状态位（-1 = 尚未成功读取）
            public int LastTec;                              // 最近一次 canReadErrorCounters 的 TEC
            public int LastRec;                              // 最近一次 canReadErrorCounters 的 REC
            public int LastOverrun;                          // 最近一次 canReadErrorCounters 的溢出计数
            public bool HasErrorCounters;                    // 是否已成功读取过错误计数器
            public CanBusState LastBusState = CanBusState.Unknown; // 上次控制器状态（BusOff/恢复事件判定）
        }
        private readonly Dictionary<int, BusStatsSampler> _busStatsSamplers = new();

        /// <summary>统计采样最小间隔（ms）：UI 轮询周期 2s，1s 内直接复用上次快照</summary>
        private const int MinStatsSampleIntervalMs = 1000;

        // Kvaser canlib.h 中 canSTAT_* 状态位（当前包装层仅暴露 canSTAT_TXERR，
        // 其余状态位在此按官方头文件定义，用于 BusState 映射）。
        private const long CanStatErrorPassive = 0x00000001;
        private const long CanStatBusOff = 0x00000002;
        private const long CanStatErrorWarning = 0x00000004;
        private const long CanStatErrorActive = 0x00000008;

        private static int _libraryInitRefCount;
        private static readonly object _libraryInitLock = new();

        // ── 原生 canIoCtl 直通（P/Invoke）──
        // 包装层 canIoCtl 的 ref int 重载内部封送存在疑点，这里直接调用原生 4 参签名：
        // canStatus canIoCtl(int handle, unsigned int func, void *buf, unsigned int buflen)，
        // 由调用方显式给出 buflen，保证"写参数"型 ioctl（TXACK / 错误帧上报）真正到达驱动。
        [DllImport("canlib32.dll", EntryPoint = "canIoCtl")]
        private static extern int canIoCtlNative(int handle, uint func, ref int arg, uint buflen);

        // ── 原生 canReadErrorCounters 直通（P/Invoke）：规避包装层封送疑点 ──
        // 14:54 复测：总线出现 16 个错误帧但 TEC 全程读 0——若 16 帧全部源于自身
        // 发送未获 ACK 的重传，TEC 应达 128 且按 10fps 衰减（首心跳应见 ~119）。
        // 该矛盾指向两种可能：错误帧来自其它节点，或包装层 canReadErrorCounters
        // 内部封送存在与 canIoCtl 同类缺陷导致恒读 0。原生直通消除后一变量，
        // 使 TEC 成为可采信的"自身发送错误"判据。
        [DllImport("canlib32.dll", EntryPoint = "canReadErrorCounters")]
        private static extern int canReadErrorCountersNative(int handle, out int txErr, out int rxErr, out int overErr);

        // ── 原生 canWriteWait 直通（P/Invoke）：等待总线 ACK 的发送 ──
        // 包装层未封装该入口；timeout 单位毫秒。等待期间占用原生调用租约，
        // 多通道并发时可能排队，调用方应使用较短超时。
        [DllImport("canlib32.dll", EntryPoint = "canWriteWait")]
        private static extern int canWriteWaitNative(
            int handle, int id, byte[] msg, uint dlc, uint flags, uint timeoutMs);

        /// <summary>DLC=0 时用于原生封送的非空缓冲（避免空数组指针语义差异）。</summary>
        private static readonly byte[] s_emptyTxBuffer = new byte[1];

        private int _ackFallbackLogged;

        // canIOCTL_SET_ERROR_FRAMES_REPORTING（canlib.h L2984，包装层未封装此成员）：
        // 仅控制"接收到的错误帧"是否进入 canRead 队列（canMSG_ERROR_FRAME），且官方
        // 默认已开启。注意：自身发送未获 ACK 不产生 canRead 错误帧事件（canMSGERR_*
        // 无 ACK 子类型）——错误帧计数信号源是 canBusStatistics.errFrame，见
        // GetErrorFrameCountAsync。此处显式设置仅排除设备/驱动版本差异。
        private static readonly uint CANIOCTL_SET_ERROR_FRAMES_REPORTING =
            (uint)Canlib.canIOCTL_SET_ERROR_FRAMES_REPORTING;

        // canIOCTL_SET_TXACK：开启后已发送帧会带 canMSG_TXACK 标志回送到 canRead 队列，
        // 用于获取真实发送时刻。常量必须取自包装层：历史硬编码 4 是早期头文件编号，
        // 当前 canlib 为 7，错误编号会被驱动以 canERR_PARAM(-1) 拒绝。
        private static readonly uint CANIOCTL_SET_TXACK = (uint)Canlib.canIOCTL_SET_TXACK;

        // canIOCTL_SET_TIMER_SCALE：时间戳刻度（微秒/计数），CANlib 默认 1000（1ms）。
        // 设为 10 后 canRead 返回的 timestamp 单位为 10µs（与 python-can / pycanlib 一致）。
        private static readonly uint CANIOCTL_SET_TIMER_SCALE = (uint)Canlib.canIOCTL_SET_TIMER_SCALE;
        private static readonly uint CANIOCTL_GET_TIMER_SCALE = (uint)Canlib.canIOCTL_GET_TIMER_SCALE;

        /// <summary>目标时间戳刻度（微秒/计数）。</summary>
        private const int TargetTimerScaleUs = 10;
        /// <summary>CANlib 默认时间戳刻度（微秒/计数）。</summary>
        private const int DefaultTimerScaleUs = 1000;

        /// <summary>
        /// 把 Kvaser 硬件时间戳换算为"进程相对微秒"。
        /// CANlib 的计数在所有句柄上属于同一时基，因此统一交给 <see cref="CanTimestampMapper"/>，
        /// 由本服务唯一锚点完成换基；不再按通道各自首帧校准（那会引入不可控的跨通道偏差）。
        /// </summary>
        private long CalibrateTimestamp(ChannelRuntime rt, long hardwareTimestampTicks)
            => _timestamps.ToProcessUsFromTicks(hardwareTimestampTicks, rt.TimerScaleUs);

        private readonly ILogService? _log;

        /// <summary>
        /// 统一时间戳映射：所有通道共享同一硬件时基与同一锚点，
        /// 避免旧实现“每通道各自首帧校准”造成跨通道时间不可比。
        /// </summary>
        private readonly CanTimestampMapper _timestamps;

        /// <summary>标记原生 CANlib 库是否已成功加载。</summary>
        private volatile bool _libraryLoaded;

        /// <summary>至少一个通道成功开启 TXACK 回显；Capabilities 据此动态声明 TxEcho。</summary>
        private volatile bool _txEchoEnabled;

        public KvaserCanService() : this(null, null) { }

        public KvaserCanService(ILogService? log) : this(log, null) { }

        public KvaserCanService(ILogService? log, ICanTimeSource? timeSource) : base(log, timeSource)
        {
            _log = log;
            _timestamps = new CanTimestampMapper(TimeSource);

            // 修复 P1：FD Strategy 改用基类方法注入 this 作为 ICanTransmitter，编译期保证。
            RegisterFdStrategy();

            // 构造时直接加载原生库，失败只记日志不抛异常
            LoadCanLibrary();
        }

        /// <summary>加载 CANlib 原生库（引用计数模式）。失败只记日志，不抛异常。</summary>
        /// <remarks>
        /// 每个实例持有一份运行库引用，避免其他实例重扫时卸载本实例使用的库。
        /// </remarks>
        private void LoadCanLibrary()
        {
            lock (_libraryInitLock)
            {
                if (_libraryLoaded) return;
                RunNative(LoadCanLibraryCore);
            }
        }

        /// <summary>卸载 CANlib 库（引用计数模式）。</summary>
        /// <remarks>
        /// 仅由已排空原生调用的 DisposeCore 归还本实例的库引用。
        /// </remarks>
        private void UnloadCanLibrary()
        {
            lock (_libraryInitLock)
            {
                UnloadCanLibraryCore();
            }
        }

        /// <summary>
        /// 重建 CANlib 设备通道表：在<b>同一个原生临界区</b>内完成 unload + re-initialize。
        /// <para>
        /// 必须整体互斥——若在 unload 与 initialize 之间放开串行锁，其它线程会在"库已卸载"
        /// 窗口内发起 P/Invoke（canERR_NOTINITIALIZED，甚至调用已卸载 DLL 的导出函数）。
        /// </para>
        /// </summary>
        /// <returns>true=已实际重新初始化（通道表重建）；false=仍有其它实例共享库（无法卸载，通道表未重建）</returns>
        private bool RebuildCanLibrary()
        {
            lock (_libraryInitLock)
            {
                bool rebuilt = false;
                RunNative(() =>
                {
                    UnloadCanLibraryCore();
                    rebuilt = _libraryInitRefCount == 0;
                    LoadCanLibraryCore();
                });
                return rebuilt;
            }
        }

        /// <summary>归入本实例的一份引用，调用方持有库生命周期锁。</summary>
        private void LoadCanLibraryCore()
        {
            try
            {
                if (_libraryInitRefCount == 0)
                    Canlib.canInitializeLibrary();
                _libraryInitRefCount++;
                _libraryLoaded = true;
                _log?.Info("[Kvaser] CANlib 原生库加载成功");
            }
            catch (DllNotFoundException)
            {
                _log?.Warn("[Kvaser] 原生库 canlib32.dll 未找到，Kvaser 硬件不可用。请安装 Kvaser CAN 驱动程序。");
            }
            catch (Exception ex)
            {
                _log?.Warn($"[Kvaser] CANlib 初始化失败，Kvaser 硬件不可用：{ex.Message}");
            }
        }

        /// <summary>归还本实例的一份引用，调用方持有库生命周期锁。</summary>
        private void UnloadCanLibraryCore()
        {
            if (_libraryLoaded)
            {
                _libraryLoaded = false;
                _libraryInitRefCount--;
                if (_libraryInitRefCount == 0)
                {
                    Canlib.canUnloadLibrary();
                    // P2-12：卸载后必须重置加载标志——否则下次 Connect 误以为库仍加载
                    //（canOpenChannel 在库已卸载时静默失败/异常，无明确诊断）
                }
            }
        }

        protected override async Task<bool> ConnectHardwareAsync(CanChannelConfig config, CancellationToken ct)
        {
            lock (_channels)
            {
                if (_channels.ContainsKey(config.ChannelNumber))
                    throw new CanServiceException($"Kvaser Ch{config.ChannelNumber} 上次关闭未确认，请先重试断开");
            }
            if (!_libraryLoaded)
            {
                throw new CanServiceException(
                    "Kvaser CANlib 原生库 (canlib32.dll) 未加载。请安装 Kvaser CAN 驱动程序。",
                    hardwareType: "Kvaser",
                    domain: CanErrorDomain.Kvaser);
            }

            return await Task.Run(() =>
            {
                // CAN FD 模式需要在打开通道时就指定标志
                int flags = Canlib.canOPEN_ACCEPT_VIRTUAL;
                if (config.IsCanFdEnabled)
                    flags |= Canlib.canOPEN_CAN_FD;

                // 打开 CAN 通道（P0-5：原生调用经 RunNative 租约门卫）
                int handle = RunNative(() => Canlib.canOpenChannel(config.ChannelNumber, flags));
                if (handle < 0)
                {
                    _log?.Warn($"Channel {config.ChannelNumber} open failed: {handle} ({GetKvaserErrorDesc(handle)})");
                    return false;
                }

                // 时间戳分辨率：CANlib 默认 1000µs（1ms），下面在连接事务内尝试提升到 10µs。
                int timerScaleUs = DefaultTimerScaleUs;
                try
                {
                    // ── 时间戳分辨率：默认 1ms → 10µs（与 python-can / pycanlib 一致）──
                    // 连接期句柄尚未发布到 _channels，且本方法持有 _transactions 租约，
                    // 与下方 TXACK / ERROR_FRAMES 的 canIoCtl 直通模式一致。
                    int scaleArg = TargetTimerScaleUs;
                    int setScaleStatus = canIoCtlNative(
                        handle, CANIOCTL_SET_TIMER_SCALE, ref scaleArg, sizeof(int));
                    if (setScaleStatus == (int)Canlib.canStatus.canOK)
                    {
                        // 必须回读实际生效值：部分旧驱动/设备会忽略该设置，若仍按 10µs 解释
                        // 会把时间戳整体缩小 100 倍。
                        int actualScale = DefaultTimerScaleUs;
                        int getScaleStatus = canIoCtlNative(
                            handle, CANIOCTL_GET_TIMER_SCALE, ref actualScale, sizeof(int));
                        timerScaleUs = getScaleStatus == (int)Canlib.canStatus.canOK && actualScale > 0
                            ? actualScale
                            : TargetTimerScaleUs;
                        _log?.Info($"[Kvaser] 通道 {config.ChannelNumber} 时间戳分辨率={timerScaleUs}µs");
                    }
                    else
                    {
                        // 设置失败：保持驱动默认 1000µs，行为与现状一致（不放大不缩小）
                        _log?.Warn($"[Kvaser] 通道 {config.ChannelNumber} 设置时间戳分辨率失败: {setScaleStatus}（保持默认 {DefaultTimerScaleUs}µs）");
                    }

                    // 设置仲裁域波特率
                    // 未配置 BitTiming 时保持原行为：使用 canlib 预置常量（携带推荐时序）。
                    // 配置了 BitTiming 时必须传规范 bps + 显式 TSEG/SJW，预置常量会覆盖用户时序。
                    int arbTseg1 = 0, arbTseg2 = 0, arbSjw = 0, arbSamples = 0;
                    int arbBitrateArg = ToCanlibBitrate(config.Baudrate);
                    if (config.BitTiming != null)
                    {
                        var resolved = BitTimingSolver.Resolve(config.BitTiming, config.Baudrate, isFd: false);
                        arbTseg1 = resolved.Tseg1;
                        arbTseg2 = resolved.Tseg2;
                        arbSjw = resolved.Sjw;
                        arbSamples = 1;
                        arbBitrateArg = config.Baudrate;
                    }

                    var status = RunNative(() => Canlib.canSetBusParams(
                        handle, arbBitrateArg, arbTseg1, arbTseg2, arbSjw, arbSamples));
                    if (status != Canlib.canStatus.canOK)
                        throw new CanServiceException($"SetBusParams failed: {status}",
                            errorCode: (int)status,
                            hardwareType: "Kvaser",
                            domain: CanErrorDomain.Kvaser);

                    // CAN FD 设置数据域波特率
                    if (config.IsCanFdEnabled)
                    {
                        int fdTseg1 = 0, fdTseg2 = 0, fdSjw = 0;
                        int fdBaudrateArg = ToCanlibFdBaudrate(config.FdBaudrate);
                        if (config.FdBitTiming != null)
                        {
                            var resolvedFd = BitTimingSolver.Resolve(config.FdBitTiming, config.FdBaudrate, isFd: true);
                            fdTseg1 = resolvedFd.Tseg1;
                            fdTseg2 = resolvedFd.Tseg2;
                            fdSjw = resolvedFd.Sjw;
                            fdBaudrateArg = config.FdBaudrate;

                            // TDC/SSP 由 Kvaser 控制器按数据域位时序自动处理，
                            // canlib 未暴露独立 SSP 参数；此处仅记录用户意图。
                            if (config.FdBitTiming.Tdc)
                                _log?.Info($"[Kvaser] 通道 {config.ChannelNumber} CAN FD TDC 由控制器自动处理");
                        }

                        status = RunNative(() => Canlib.canSetBusParamsFd(
                            handle, fdBaudrateArg, fdTseg1, fdTseg2, fdSjw));
                        if (status != Canlib.canStatus.canOK)
                            throw new CanServiceException($"SetBusParamsFd failed: {status}",
                                errorCode: (int)status,
                                hardwareType: "Kvaser",
                                domain: CanErrorDomain.Kvaser);
                    }

                    // 设置硬件过滤器（接收所有报文）
                    // P2-12：返回值检查——过滤器设置失败不影响收发主流程，但需告警诊断
                    var filterStatus = RunNative(() => Canlib.canSetAcceptanceFilter(handle, 0, 0, 0));
                    if (filterStatus != Canlib.canStatus.canOK)
                        _log?.Warn($"[Kvaser] 通道 {config.ChannelNumber} canSetAcceptanceFilter 失败: {filterStatus}（继续连接）");

                    // 开启驱动层 TXACK 回送（canIOCTL_SET_TXACK，arg=1，经原生 P/Invoke 直通）：
                    // 回显帧带 canMSG_TXACK 标志，接收循环以 Tx 方向投递，UI 据此显示真实发送时刻；
                    // 开启失败则能力位不声明 TxEcho，UI 自动回退到发送成功后乐观插入，避免 TX 行缺失。
                    // 注意：Kvaser 内部 TXACK 缓冲可能延迟派发，回显帧的时间戳为硬件发送时刻，
                    // 与到达顺序不一致属驱动行为，UI 以时间戳为准。
                    int txackArg = 1;
                    var txackResult = canIoCtlNative(handle, CANIOCTL_SET_TXACK, ref txackArg, sizeof(int));
                    if (txackResult == (int)Canlib.canStatus.canOK)
                    {
                        _txEchoEnabled = true;
                    }
                    else
                    {
                        _log?.Warn($"[Kvaser] 通道 {config.ChannelNumber} 开启 TXACK 回显失败: {txackResult}（TX 行回退为乐观插入）");
                    }

                    // 显式开启驱动层错误帧上报（canIOCTL_SET_ERROR_FRAMES_REPORTING，arg=1）：
                    // 仅影响"接收到的错误帧"进入 canRead 队列（用于接收侧异常告警日志），
                    // 官方默认即开启，此处经原生 P/Invoke 显式设置以排除设备/驱动版本差异。
                    // 注意：RX ACK Error 计数的信号源是 canBusStatistics.errFrame 差分
                    // （自身发送未获 ACK 无 canRead 事件），见 GetErrorFrameCountAsync。
                    // 失败仅告警不阻断连接（不影响收发主流程）。
                    int errFramesArg = 1;
                    var errFramesResult = canIoCtlNative(
                        handle, CANIOCTL_SET_ERROR_FRAMES_REPORTING, ref errFramesArg, sizeof(int));
                    if (errFramesResult != (int)Canlib.canStatus.canOK)
                        _log?.Warn($"[Kvaser] 通道 {config.ChannelNumber} 开启错误帧上报失败: {errFramesResult}（RX ACK Error 计数将不可用）");

                    // 阶段 4：只听模式——在 canBusOn 之前把输出驱动器切到 SILENT（不发送 ACK）。
                    // 普通模式显式切回 NORMAL，避免复用句柄时残留静默状态。
                    int driverMode = config.IsListenOnly
                        ? (int)Canlib.canDRIVER_SILENT
                        : (int)Canlib.canDRIVER_NORMAL;
                    var outputStatus = RunNative(() => Canlib.canSetBusOutputControl(handle, driverMode));
                    if (outputStatus != Canlib.canStatus.canOK)
                    {
                        if (config.IsListenOnly)
                            throw new CanServiceException(
                                $"canSetBusOutputControl(SILENT) failed: {outputStatus}",
                                errorCode: (int)outputStatus,
                                hardwareType: "Kvaser",
                                domain: CanErrorDomain.Kvaser);
                        _log?.Warn($"[Kvaser] 通道 {config.ChannelNumber} 设置输出模式失败: {outputStatus}（继续连接）");
                    }

                    // 启动总线
                    status = RunNative(() => Canlib.canBusOn(handle));
                    if (status != Canlib.canStatus.canOK)
                    {
                        throw new CanServiceException($"canBusOn failed: {status}",
                            errorCode: (int)status,
                            hardwareType: "Kvaser",
                            domain: CanErrorDomain.Kvaser);
                    }

                    // 保存通道运行时信息
                    var rt = new ChannelRuntime
                    {
                        Handle = handle,
                        Cts = new CancellationTokenSource(),
                        TimerScaleUs = timerScaleUs
                    };
                    int ch = config.ChannelNumber;
                    lock (_channels)
                    {
                        _channels[ch] = rt;
                        _channelCounters[ch] = new CanChannelCounters();
                        _busStatsSamplers[ch] = new BusStatsSampler();
                    }

                    return true;
                }
                catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
                {
                    RollbackOpenChannel(config.ChannelNumber, handle, ex);
                    throw;
                }
            }, ct);
        }

        private void RollbackOpenChannel(int channel, int handle, Exception connectionError)
        {
            var pending = new ChannelRuntime { Handle = handle };
            lock (_channels) _channels[channel] = pending;
            try { RunNative(() => CloseNativeHandle(pending, channel)); }
            catch (Exception cleanupError) when (!FatalExceptionClassifier.IsFatal(cleanupError))
            {
                var primary = connectionError as CanServiceException;
                throw new CanServiceException(
                    $"[Kvaser] Ch{channel} 连接失败: {connectionError.Message}；关闭句柄未确认: {cleanupError.Message}",
                    new AggregateException(connectionError, cleanupError), primary?.ErrorCode ?? 0,
                    "Kvaser", CanErrorDomain.Kvaser, primary?.SendStatus);
            }
            lock (_channels) _channels.Remove(channel);
        }

        /// <summary>
        /// P1-6：把接收过滤规则尽力下沉到 Kvaser 硬件验收过滤器（canSetAcceptanceFilter）。
        /// <para>
        /// Kvaser 每个帧类型（标准/扩展）只支持一个验收过滤器，因此只有"单条 IdMask 规则"
        /// 能无损表达；无规则、多条规则、仅类型规则等一律回退为"全部接收"，
        /// 由基类软件过滤精确裁剪——硬件过滤只减少无效帧进入接收循环，不承担正确性
        /// （超集语义：宁可多收，不可漏收）。
        /// </para>
        /// </summary>
        /// <summary>
        /// P2-2：BusOff 原地重启。CANlib 语义为“bus off 后再次 canBusOn 即可重启控制器”；
        /// 通道已关闭/未连接时返回 false，由 Manager 回退为断开重连。
        /// </summary>
        public Task<bool> TryRestartBusAsync(int channel, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            ChannelRuntime? rt;
            lock (_channels)
            {
                if (!_channels.TryGetValue(channel, out rt) || !rt.IsOpen)
                    return Task.FromResult(false);
            }

            using var lease = rt.Calls.TryAcquire();
            if (lease == null) return Task.FromResult(false);
            try
            {
                var status = RunNative(() => Canlib.canBusOn(rt.Handle));
                if (status != Canlib.canStatus.canOK)
                {
                    _log?.Warn($"[Kvaser] BusOff 原地重启失败 (Ch={channel}): {status}");
                    return Task.FromResult(false);
                }

                _log?.Info($"[Kvaser] BusOff 原地重启成功 (Ch={channel})");
                return Task.FromResult(true);
            }
            catch (Exception ex)
            {
                _log?.Warn($"[Kvaser] BusOff 原地重启异常 (Ch={channel}): {ex.Message}");
                return Task.FromResult(false);
            }
        }

        protected override void OnReceiveFiltersChanged(int channel, IReadOnlyList<CanFilter> filters)        {
            ChannelRuntime? rt;
            lock (_channels)
            {
                if (!_channels.TryGetValue(channel, out rt))
                    return;
            }

            using var lease = rt.Calls.TryAcquire();
            if (lease == null) return;
            var mapped = BuildAcceptanceFilters(filters);
            ApplyAcceptanceFilter(rt!.Handle, channel, ext: 0, mapped[0]);
            ApplyAcceptanceFilter(rt.Handle, channel, ext: 1, mapped[1]);
        }

        /// <summary>
        /// 将过滤规则映射为 [标准帧, 扩展帧] 两个 (code, mask)；（0,0）表示该帧类型全部接收。
        /// 单条 IdMask 规则可无损映射；单条 Range 规则仅当区间是“对齐的 2 的幂块”时可无损映射，
        /// 其余情况返回全收，由软件过滤兜底（硬件过滤始终是软件过滤的超集）。
        /// </summary>
        private static (int Code, int Mask)[] BuildAcceptanceFilters(IReadOnlyList<CanFilter> filters)
        {
            var result = new (int Code, int Mask)[2];
            if (filters.Count != 1)
                return result;

            var filter = filters[0];
            const uint stdIdLimit = 0x7FF;      // 11 位标准 ID
            const uint extIdLimit = 0x1FFFFFFF; // 29 位扩展 ID

            switch (filter.Mode)
            {
                case CanFilterMode.IdMask:
                    // 标准帧：显式限定扩展帧时跳过；掩码高位参与匹配而标准帧高位恒 0，
                    // 说明该规则不可能命中标准帧，同样跳过
                    if (filter.IsExtended != true && (filter.Id & filter.Mask & ~stdIdLimit) == 0)
                        result[0] = ((int)(filter.Id & stdIdLimit), (int)(filter.Mask & stdIdLimit));

                    // 扩展帧：显式限定标准帧时跳过
                    if (filter.IsExtended != false)
                        result[1] = ((int)(filter.Id & extIdLimit), (int)(filter.Mask & extIdLimit));
                    break;

                case CanFilterMode.Range:
                    if (filter.IsExtended != true)
                        result[0] = BuildRangeAcceptance(filter.Id, filter.IdTo, stdIdLimit);
                    if (filter.IsExtended != false)
                        result[1] = BuildRangeAcceptance(filter.Id, filter.IdTo, extIdLimit);
                    break;
            }

            return result;
        }

        /// <summary>
        /// 把闭区间 [from, to] 映射为单个 (code, mask)。
        /// 仅“起点按区间长度对齐、长度为 2 的幂”的区间可被单个掩码无损表达；
        /// 其余返回 (0,0)（全收），由软件过滤精确裁剪。
        /// </summary>
        private static (int Code, int Mask) BuildRangeAcceptance(uint from, uint to, uint limit)
        {
            // 该帧类型不可能命中（起点已超过该类型 ID 上限）→ 硬件保持全收
            if (from > limit)
                return (0, 0);

            uint upper = Math.Min(to, limit);
            uint span = upper - from + 1;
            if (span == 0 || (span & (span - 1)) != 0)
                return (0, 0); // 非 2 的幂
            if ((from & (span - 1)) != 0)
                return (0, 0); // 未按区间长度对齐

            uint mask = ~(span - 1) & limit;
            return ((int)(from & limit), (int)mask);
        }

        /// <summary>按帧类型下发单个硬件验收过滤器；(0,0) 等价于该类型全部接收。</summary>
        private void ApplyAcceptanceFilter(int handle, int channel, int ext, (int Code, int Mask) filter)
        {
            var status = RunNative(() => Canlib.canSetAcceptanceFilter(handle, filter.Code, filter.Mask, ext));
            if (status != Canlib.canStatus.canOK)
                _log?.Warn($"[Kvaser] 通道 {channel} 设置硬件接收过滤失败: {status}（回退软件过滤）");
        }

        protected override Task DisconnectHardwareAsync(int channel, CancellationToken ct)
            => DisconnectHardwareTrackedAsync(channel, null, ct);

        protected override async Task DisconnectHardwareTrackedAsync(int channel, Action<CanCloseStage>? report, CancellationToken ct)
        {
            ChannelRuntime? rt;
            lock (_channels)
            {
                if (!_channels.TryGetValue(channel, out rt))
                    return;
            }

            // 超时只能停止观察；持有原生租约期间绝不并发执行 canBusOff/canClose。
            var drained = rt.Calls.CloseAsync();
            rt.Cts?.Cancel();
            var stage = CanCloseStage.DrainingNativeCalls;
            async Task ObserveAsync(Task task)
            {
                if (report == null) await task.WaitAsync(_receiveExitTimeout, CancellationToken.None).ConfigureAwait(false);
                else await task.ConfigureAwait(false);
            }
            try
            {
                report?.Invoke(stage);
                await ObserveAsync(drained).ConfigureAwait(false);
                stage = CanCloseStage.WaitingForReceiveExit;
                report?.Invoke(stage);
                await ObserveAsync(WaitReceiveExitAsync(rt)).ConfigureAwait(false);
                stage = CanCloseStage.DisconnectingDriver;
                report?.Invoke(stage);
                await ObserveAsync(GetOrStartCloseTask(rt, channel, report)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                throw new CanServiceException(
                    $"[Kvaser] Ch{channel} 关闭未确认：{stage}，可再次重试断开",
                    hardwareType: "Kvaser", domain: CanErrorDomain.Kvaser);
            }
        }

        private Task GetOrStartCloseTask(ChannelRuntime rt, int channel, Action<CanCloseStage>? report)
        {
            // 入口受基类连接门闩串行化。由下一次调用判定是否重试，不让工作线程重置字段。
            if (rt.CloseTask is { IsFaulted: false } pending) return pending;

            var task = Task.Run(() =>
            {
                RunNative(channel, () => CloseNativeHandle(rt, channel, report));
                // 句柄已确认关闭；接收任务若仍未退出，保留其委托与信号，避免释放仍在使用的对象。
                if (rt.ReceiveTask is { IsCompleted: false })
                    _log?.Warn($"[Kvaser] Ch{channel} 句柄已关闭但接收任务仍在退出中，保留运行时对象");
                else
                    ReleaseRuntime(rt);

                lock (_channels)
                {
                    _channels.Remove(channel);
                    _channelCounters.Remove(channel);
                    _busStatsSamplers.Remove(channel);
                    // 全部通道关闭后，设备可能断电/驱动重载导致硬件计时器原点变化；
                    // 清空共享锚点，下一次连接的首帧重新建立基准（会话内仍保持跨通道统一）。
                    if (_channels.Count == 0)
                        _timestamps.Reset();
                }
            }, CancellationToken.None);
            _ = task.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            rt.CloseTask = task;
            return task;
        }

        /// <inheritdoc />
        public override IReadOnlyList<int> GetConnectedChannels()
        {
            // 包含配置失败且回滚未确认、尚未发布给基类的句柄。
            lock (_channels) return _channels.Keys.ToArray();
        }

        private async Task WaitReceiveExitAsync(ChannelRuntime rt)
        {
            if (rt.ReceiveTask == null) return;
            try { await rt.ReceiveTask.ConfigureAwait(false); }
            catch (OperationCanceledException) when (rt.Cts?.IsCancellationRequested == true) { return; }
            catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
            {
                _log?.Warn($"[Kvaser] 句柄 {rt.Handle} 接收任务异常结束，继续关闭: {ex.Message}");
            }
        }

        private void CloseNativeHandle(ChannelRuntime rt, int channel, Action<CanCloseStage>? report = null)
        {
            // 辅助操作失败不跳过 canClose；只有关闭结果能终结句柄所有权。
            void TryCleanup(string operation, Func<int> call)
            {
                try
                {
                    int code = call();
                    if (code != 0) _log?.Warn($"[Kvaser] Ch{channel} {operation} 返回 {code}，继续关闭句柄");
                }
                catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
                {
                    _log?.Warn($"[Kvaser] Ch{channel} {operation} 异常: {ex.Message}，继续关闭句柄");
                }
            }
            if (rt.NotifyCallback != null)
                TryCleanup("注销 RX", () => SetNotifyCallbackNative(rt.Handle, null, IntPtr.Zero, 0));
            TryCleanup("canBusOff", () => (int)_busOff(rt.Handle));
            report?.Invoke(CanCloseStage.ClosingHandle);
            var status = _closeHandle(rt.Handle);
            if (status == Canlib.canStatus.canERR_INVHANDLE)
                _log?.Warn($"[Kvaser] Ch{channel} 句柄 {rt.Handle} 已失效 ({status})");
            else if (status != Canlib.canStatus.canOK)
                throw new CanServiceException($"[Kvaser] Ch{channel} canClose({rt.Handle}) 未确认: {status}",
                    (int)status, "Kvaser", CanErrorDomain.Kvaser);
        }

        private static void ReleaseRuntime(ChannelRuntime rt)
        {
            GC.KeepAlive(rt.NotifyCallback);
            rt.NotifyCallback = null;
            rt.RxSignal?.Dispose();
            rt.ReceiveCts?.Dispose();
            rt.Cts?.Dispose();
        }

        protected override Task<bool> IsChannelConnected(int channel)
        {
            lock (_channels)
                return Task.FromResult(_channels.TryGetValue(channel, out var rt) && rt.IsOpen);
        }

        /// <summary>
        /// 从硬件读取一帧：优先走注入的 <see cref="_frameReader"/>（单测），否则走原生 canRead + RunNative 租约门卫。
        /// <para>
        /// 使用非阻塞 <c>canRead</c> 而非 <c>canReadWait(..., 10)</c>：后者在全局原生串行锁内最长等待 10ms，
        /// 会连同其它通道的接收、发送、状态采样一起排队。改为立即返回 <c>canERR_NOMSG</c>，
        /// 空轮询的等待交回接收循环在锁外 <c>Task.Delay</c>，锁持有时间降至微秒级。
        /// </para>
        /// </summary>
        /// <summary>P1-4：一次持锁读取的原始帧（数据已复制，脱离复用缓冲区）。</summary>
        private readonly record struct RawFrame(
            int Id, int Dlc, int Flags, long Timestamp, byte[] Data);

        /// <summary>P1-4：批量读取结果。</summary>
        private readonly record struct BatchReadResult(
            int Count, Canlib.canStatus Status);

        private Canlib.canStatus ReadFrameCore(
            int handle, byte[] buffer, out int id, out int dlc, out int flags, out long timestamp)
        {
            if (_frameReader != null)
                return _frameReader(handle, buffer, out id, out dlc, out flags, out timestamp);

            // 局部变量承接 out 参数：避免 lambda 捕获方法 out 参数（CS1628）
            int localId = 0, localDlc = 0, localFlags = 0;
            long localTs = 0;
            var status = Canlib.canRead(
                handle, out localId, buffer, out localDlc, out localFlags, out localTs);
            id = localId; dlc = localDlc; flags = localFlags; timestamp = localTs;
            return status;
        }

        /// <summary>
        /// P1-4：一次持锁批量读取最多 <paramref name="maxCount"/> 帧，数据当场复制并脱离复用缓冲区。
        /// 遇到 NOMSG/错误即返回已读帧，避免每帧一次原生锁。
        /// </summary>
        private BatchReadResult ReadFrameBatch(
            int channel, int handle, byte[] buffer, List<RawFrame> frames, int maxCount)
        {
            return RunNative(channel, () =>
            {
                Canlib.canStatus status = Canlib.canStatus.canERR_NOMSG;
                int count = 0;

                while (count < maxCount)
                {
                    int id = 0, dlc = 0, flags = 0;
                    long timestamp = 0;
                    try
                    {
                        status = ReadFrameCore(
                            handle, buffer, out id, out dlc, out flags, out timestamp);
                    }
                    catch (OperationCanceledException) when (count > 0)
                    {
                        // 单测脚本帧源耗尽/中止：先返还已读帧，下一轮再退出
                        status = Canlib.canStatus.canERR_NOMSG;
                        break;
                    }

                    if (status != Canlib.canStatus.canOK)
                        break;

                    bool isError = (flags & (int)Canlib.canMSG_ERROR_FRAME) != 0
                        || (flags & (int)Canlib.canMSG_NERR) != 0
                        || (flags & (int)Canlib.canMSGERR_MASK) != 0;
                    bool isCanFd = (flags & (int)Canlib.canFDMSG_FDF) != 0;
                    bool isRtr = (flags & (int)Canlib.canMSG_RTR) != 0;

                    int effectiveDlc = dlc;
                    byte[] data;

                    if (isError || isRtr || dlc < 0 || dlc > buffer.Length)
                    {
                        data = Array.Empty<byte>();
                        // RTR 的 dlc 是请求的数据长度，必须保留（0~8）；仅数据段为空
                        if (isRtr)
                            effectiveDlc = Math.Clamp(dlc, 0, CanDlc.MaxClassicLength);
                    }
                    else
                    {
                        if (!isCanFd && effectiveDlc > 8)
                            effectiveDlc = 8;
                        data = effectiveDlc == 0 ? Array.Empty<byte>() : new byte[effectiveDlc];
                        if (effectiveDlc > 0)
                            Buffer.BlockCopy(buffer, 0, data, 0, effectiveDlc);
                    }

                    frames.Add(new RawFrame(id, effectiveDlc, flags, timestamp, data));
                    count++;
                }

                return new BatchReadResult(count, status);
            });
        }

        /// <summary>
        /// P1-3：注册 CANlib RX 事件。成功返回 true；失败/单测注入时返回 false 并回退轮询。
        /// 回调只释放信号量，不做任何原生调用或业务处理。
        /// </summary>
        private bool TryEnableRxNotify(int channel, ChannelRuntime rt)
        {
            if (_frameReader != null)
                return false; // 单测脚本帧源没有真实事件，保持轮询路径

            var signal = new SemaphoreSlim(0, 1);
            CanNotifyDelegate callback = (_, __, ___) =>
            {
                try { signal.Release(); }
                catch (SemaphoreFullException) { /* 已有未消费唤醒，合并即可 */ }
                catch (ObjectDisposedException) { /* 通道关闭与回调竞态 */ }
            };

            try
            {
                int status = RunNative(channel, () => SetNotifyCallbackNative(rt.Handle, callback, IntPtr.Zero, CanNotifyRx));
                if (status == 0)
                {
                    rt.RxSignal = signal;
                    rt.NotifyCallback = callback;
                    return true;
                }

                _log?.Warn($"[Kvaser] 通道 {channel} kvSetNotifyCallback 失败({status})，回退 1ms 轮询");
            }
            catch (EntryPointNotFoundException)
            {
                _log?.Warn($"[Kvaser] kvSetNotifyCallback 不可用，通道 {channel} 回退 1ms 轮询");
            }
            catch (Exception ex)
            {
                _log?.Debug($"[Kvaser] 通道 {channel} 注册 RX 事件异常: {ex.Message}");
            }

            signal.Dispose();
            return false;
        }

        protected override Task StartReceiveHardwareAsync(int channel, CancellationToken ct)
        {
            ChannelRuntime? rt;
            lock (_channels)
            {
                if (!_channels.TryGetValue(channel, out rt))
                    return Task.CompletedTask;
                if (rt.ReceiveTask is { IsCompleted: false }) return Task.CompletedTask;
            }

            using var lease = rt.Calls.TryAcquire();
            if (lease == null) return Task.CompletedTask;
            // P1-3：优先启用 CANlib RX 事件；失败/单测注入时回退轮询
            rt.EventDriven = rt.NotifyCallback != null || TryEnableRxNotify(channel, rt);
            rt.ReceiveCts?.Dispose();
            rt.ReceiveCts = CancellationTokenSource.CreateLinkedTokenSource(ct, rt.Cts!.Token);
            ct = rt.ReceiveCts.Token;

            // 启动后台接收任务（与 Samples StartReceiveLoop 逻辑一致）
            rt.ReceiveTask = Task.Run(async () =>
            {
                var buffer = new byte[ReceiveBufferSize];
                var pendingFrames = new Queue<RawFrame>(ReceiveBatchSize);
                var rawBatch = new List<RawFrame>(ReceiveBatchSize);
                int errorCount = 0;

                try
                {
                    while (!ct.IsCancellationRequested && errorCount < MaxReceiveErrors && rt.IsOpen)
                    {
                        try
                        {
                            // P1-4：一次持锁取一批，逐帧处理时不重复抢原生锁
                            Canlib.canStatus status;
                            if (pendingFrames.Count == 0)
                            {
                                rawBatch.Clear();
                                if (!rt.Calls.TryEnter()) break;
                                BatchReadResult batch;
                                try { batch = ReadFrameBatch(channel, rt.Handle, buffer, rawBatch, ReceiveBatchSize); }
                                finally { rt.Calls.Exit(); }
                                status = batch.Status;
                                foreach (var frame in rawBatch)
                                    pendingFrames.Enqueue(frame);
                                if (pendingFrames.Count > 0)
                                    status = Canlib.canStatus.canOK;
                            }
                            else
                            {
                                status = Canlib.canStatus.canOK;
                            }

                            int id = 0; int dlc = 0; int flags = 0; long timestamp = 0;
                            byte[] receivedData = Array.Empty<byte>();
                            if (status == Canlib.canStatus.canOK)
                            {
                                var raw = pendingFrames.Dequeue();
                                id = raw.Id; dlc = raw.Dlc; flags = raw.Flags; timestamp = raw.Timestamp;
                                receivedData = raw.Data;
                            }

                            if (status == Canlib.canStatus.canOK)
                            {
                                errorCount = 0;

                                // 解析标志位（先于 DLC 处理：FD 标志决定 DLC 的解码方式）
                                bool isErrorFrame = (flags & (int)Canlib.canMSG_ERROR_FRAME) != 0;
                                bool isNerr = (flags & (int)Canlib.canMSG_NERR) != 0;
                                bool isErrorMask = (flags & (int)Canlib.canMSGERR_MASK) != 0;
                                bool isTx = (flags & (int)Canlib.canMSG_TXACK) != 0;
                                bool isCanFd = (flags & (int)Canlib.canFDMSG_FDF) != 0;
                                bool isRtr = (flags & (int)Canlib.canMSG_RTR) != 0;
                                bool isExt = (flags & (int)Canlib.canMSG_EXT) != 0;
                                bool brs = (flags & (int)Canlib.canFDMSG_BRS) != 0;

                                // 异常/状态帧一律丢弃，不进入业务链路：
                                //  • canMSG_ERROR_FRAME：总线错误帧（CRC/位填充错误的残骸会以怪异 ID + 乱码数据混入 UI）
                                //  • canMSG_NERR：NERR 信号激活（收发器/控制器报告 bus off、error passive 等严重状态），
                                //    其 ID/DLC/data 未定义，正是 0x01D 这类非法 CAN ID 的来源
                                //  • canMSGERR_MASK：硬件/软件溢出、stuff/form/crc/bit 等各类错误子类型（含 OVERRUN）
                                if (isErrorFrame || isNerr || isErrorMask)
                                {
                                    // 仅告警不再计数：errFrame 差分累加（GetErrorFrameCountAsync）
                                    // 已覆盖全部错误帧（含 canRead 可推送的接收侧错误帧），
                                    // 此处再累加会重复计数。日志由基类 FireBusError 统一采样
                                    //（首次 + 每 256 次一条 Warn），避免故障总线刷屏。

                                    // 阶段 4 / P2-1：结构化错误事件（保留厂商原始 flags，并解码子类型与方向）
                                    var classified = ClassifyErrorFlags(flags);
                                    FireBusError(new CanBusError(
                                        channel,
                                        CalibrateTimestamp(rt, timestamp),
                                        classified.Kind,
                                        unchecked((uint)flags),
                                        classified.SubtypeInferred ? "驱动未提供错误子类型，按 ACK/总线错误归类" : null,
                                        ErrorFrameKind: classified.Subtype,
                                        IsTransmitError: classified.IsTransmit,
                                        SubtypeInferred: classified.SubtypeInferred,
                                        Snapshot: BuildControllerSnapshot(channel)));
                                    continue;
                                }

                                // TXACK echo 帧以 Tx 方向投递（不再丢弃）：
                                // 应用层仅在驱动未声明 TxEcho 时才乐观插入 TX 行，回显帧与乐观行不会重复；
                                // 时间戳为硬件发送时刻，驱动延迟派发不会影响时间语义。
                                // 注：错误帧/状态帧已在上面优先过滤，回显帧不参与该分支。

                                // RTR 仅适用于经典 CAN：FD 帧携带 RTR 标志视为驱动/固件异常，丢弃并上报
                                if (isRtr && isCanFd)
                                {
                                    FireBusError(new CanBusError(
                                        channel,
                                        CalibrateTimestamp(rt, timestamp),
                                        CanBusErrorKind.ErrorFrame,
                                        unchecked((uint)flags),
                                        "RTR 标志与 CAN FD 并存，已丢弃",
                                        Snapshot: BuildControllerSnapshot(channel)));
                                    continue;
                                }

                                // 防御性校验：dlc 必须在合理范围内
                                if (dlc < 0 || dlc > ReceiveBufferSize)
                                {
                                    _log?.Warn($"[Kvaser] 接收异常 DLC={dlc}，丢弃");
                                    errorCount++;
                                    continue;
                                }

                                // P1-4：数据已在批量读取时复制并钳制，直接接管，避免二次拷贝
                                byte[] data = receivedData;
                                // 根据硬件标志设置帧类型：CAN FD 帧映射为 FD，标准/扩展 CAN 2.0 帧映射为 STD。
                                // isExt（29 位扩展 ID）现在显式写入模型，支持低 ID 扩展帧；
                                // 不再由 UI 层按 Id > 0x7FF 推断。
                                // 时间戳经首帧校准统一为"进程相对微秒"，UI 据此还原硬件级精度的墙钟时间。
                                // 方向按 TXACK 标志区分：回显帧为 Tx，其余为 Rx。
                                // 使用 OwnedData 接管刚分配的数组，避免构造期二次克隆。
                                // 时间戳：硬件 tick → 进程相对微秒（全通道统一锚点），
                                // 墙钟时间由同一锚点换算，避免“解码时刻取时钟”引入处理延迟。
                                long timestampUs = CalibrateTimestamp(rt, timestamp);
                                var model = CanMessage.CreateWithOwnedData(
                                    timestampUs: timestampUs,
                                    channel: channel,
                                    id: (uint)id,
                                    data: data,
                                    direction: isTx ? CanDirectionType.Tx : CanDirectionType.Rx,
                                    frameFormat: isCanFd ? CanFrameFormat.CANFD : CanFrameFormat.CAN,
                                    isCanFd: isCanFd,
                                    bitRateSwitch: brs,
                                    isExtended: isExt,
                                    isRemoteFrame: isRtr,
                                    systemTimestampUs: _timestamps.ToWallClockUs(timestampUs),
                                    dlc: isRtr ? dlc : (int?)null);

                                FireMessageReceived(model);
                            }
                            else if (status == Canlib.canStatus.canERR_NOMSG)
                            {
                                // 无消息：事件模式等待驱动唤醒；否则沿用 1ms 轮询。
                                // 事件等待带安全超时，防止驱动事件丢失后永久睡死。
                                if (rt.EventDriven && rt.RxSignal != null)
                                {
                                    try { await rt.RxSignal.WaitAsync(EventWaitTimeoutMs, ct); }
                                    catch (OperationCanceledException) { break; }
                                }
                                else
                                {
                                    await Task.Delay(NoMsgBackoffMs, ct);
                                }
                            }
                            else if (IsDeviceFatalError(status))
                            {
                                // 设备级致命错误（热插拔拔出 / 句柄失效 / 驱动错误）：
                                // 通道不可恢复，由驱动生命周期任务关闭句柄。
                                var reason = $"设备级错误 {GetKvaserErrorDesc((int)status)}（通道失效）";
                                _log?.Warn($"[Kvaser] 通道 {channel} {reason}");
                                MarkChannelFaulted(channel, reason);
                                errorCount = MaxReceiveErrors; // 退出循环
                            }
                            else
                            {
                                errorCount++;
                                await Task.Delay(ErrorBackoffMs, ct);
                            }
                        }
                        catch (OperationCanceledException) { break; }
                        catch (AccessViolationException ex)
                        {
                            _log?.Fatal(ex, $"[Kvaser] 接收时发生内存访问异常 (AccessViolationException) Ch{channel}");
                            errorCount = MaxReceiveErrors; // 立即退出循环
                        }
                        catch (SEHException ex)
                        {
                            _log?.Fatal(ex, $"[Kvaser] 接收时发生原生 SEH 异常 Ch{channel}");
                            errorCount = MaxReceiveErrors; // 立即退出循环
                        }
                        catch (Exception ex)
                        {
                            if (!ct.IsCancellationRequested)
                            {
                                _log?.Debug($"[Kvaser] 接收异常 Ch{channel}: {ex.Message}");
                                errorCount++;
                                await Task.Delay(RetryBackoffMs, ct);
                            }
                        }
                    }
                }
                catch (OperationCanceledException) { }

                if (!ct.IsCancellationRequested && errorCount >= MaxReceiveErrors)
                {
                    // 累积错误上限同样判定通道失效（设备拔出后驱动持续返回非致命错误的兜底路径）
                    _log?.Warn($"[Kvaser] 通道 {channel} 接收错误过多，已停止");
                    MarkChannelFaulted(channel, $"连续接收错误达上限 {MaxReceiveErrors}（通道失效）");
                }
            }, ct);

            return Task.CompletedTask;
        }

        protected override async Task StopReceiveHardwareAsync(int channel, CancellationToken ct)
        {
            ChannelRuntime? rt;
            lock (_channels)
            {
                if (!_channels.TryGetValue(channel, out rt)) return;
            }
            rt.ReceiveCts?.Cancel();
            if (rt.ReceiveTask != null)
            {
                try { await rt.ReceiveTask.ConfigureAwait(false); }
                catch (OperationCanceledException) when (rt.ReceiveCts?.IsCancellationRequested == true) { }
            }
            rt.ReceiveCts?.Dispose();
            rt.ReceiveCts = null;
            rt.ReceiveTask = null;
        }

        /// <summary>
        /// 判定 canRead 返回值是否为设备级致命错误（通道不可恢复，需标记 Faulted）。
        /// 典型场景：Bus On 状态下热插拔拔出设备——canlib 句柄随设备消失而失效，
        /// 返回 INVHANDLE / NOTFOUND / DRIVER / NOTINITIALIZED / NOCHANNELS 之一。
        /// 与总线级瞬时错误（超时、缓冲溢出等）区分：后者可重试，前者必须上报断开。
        /// </summary>
        private static bool IsDeviceFatalError(Canlib.canStatus status) =>
            status == Canlib.canStatus.canERR_INVHANDLE
            || status == Canlib.canStatus.canERR_NOTFOUND
            || status == Canlib.canStatus.canERR_DRIVER
            || status == Canlib.canStatus.canERR_NOTINITIALIZED
            || status == Canlib.canStatus.canERR_NOCHANNELS;

        protected override async Task<TransmitResult> OnTransmitAsync(
            int channel, CanMessage message, CanSendOptions options, CancellationToken ct)
        {
            if (!options.WaitForAck)
                return await base.OnTransmitAsync(channel, message, options, ct);

            return await TransmitWaitAckAsync(channel, message, options, ct);
        }

        /// <summary>
        /// 等待总线 ACK 的发送路径（canWriteWait）。
        /// 驱动/旧版 CANlib 不提供该入口时降级为 canWrite + Queued，不阻断发送。
        /// </summary>
        private async Task<TransmitResult> TransmitWaitAckAsync(
            int channel, CanMessage message, CanSendOptions options, CancellationToken ct)
        {
            ChannelRuntime? rt;
            lock (_channels)
            {
                if (!_channels.TryGetValue(channel, out rt) || !rt.IsOpen)
                    return TransmitResult.Fail("通道未连接", CanSendStatus.NotConnected);
            }

            using var lease = rt.Calls.TryAcquire();
            if (lease == null) return TransmitResult.Fail("通道正在关闭", CanSendStatus.NotConnected);
            int flags = BuildTxFlags(message);
            var (payload, dlc) = PrepareTxFrame(message);
            uint timeoutMs = (uint)Math.Clamp(options.AckTimeoutMs, 1, 60_000);

            Canlib.canStatus status;
            try
            {
                status = await Task.Run(() => RunNative(channel, () => (Canlib.canStatus)canWriteWaitNative(
                    rt.Handle, (int)message.Id, payload,
                    (uint)dlc, (uint)flags, timeoutMs)), ct);
            }
            catch (EntryPointNotFoundException)
            {
                if (Interlocked.Exchange(ref _ackFallbackLogged, 1) == 0)
                    _log?.Warn("[Kvaser] canWriteWait 不可用，WaitForAck 降级为 canWrite（Queued）");
                return await base.OnTransmitAsync(channel, message, options, ct);
            }

            if (status == Canlib.canStatus.canOK)
                return TransmitResult.Ok(CanTxDelivery.BusAck);

            return TransmitResult.Fail(
                $"等待总线 ACK 失败: {GetKvaserErrorDesc((int)status)}",
                CanDriverErrorMapper.MapKvaser((int)status),
                (int)status);
        }

        /// <summary>
        /// P2-1：把 CANlib 错误帧标志解码为粗粒度类别 + 错误子类型 + 发送方向。
        /// <para>
        /// canMSG_NERR 优先（控制器状态信号，其 ID/DLC 未定义）；其余按 canMSGERR_* 位解码。
        /// 注意包装层中 <c>canMSGERR_BUSERR</c> 是 STUFF|FORM|CRC|BIT0|BIT1 的组合掩码（0xF800），
        /// 不表示方向；发送侧错误只能由 <c>canMSG_TXNACK</c>（发送失败）判定。
        /// </para>
        /// <para>
        /// CANlib 没有 ACK 子类型位（<c>canMSGERR_*</c> 仅覆盖 STUFF/FORM/CRC/BIT/OVERRUN），
        /// 也不存在 canReadEx / CAN_ERR_*（CAN_ERR_ACK 属于 Linux SocketCAN，非 Kvaser）。
        /// 部分设备只回 canMSG_ERROR_FRAME 而不带子类型位；与 TOSUN 适配层同源处理：
        /// 无细分时归入 Ack（实车错误帧绝大多数由发送未获 ACK 引起），并标记为推断值。
        /// </para>
        /// </summary>
        private static (CanBusErrorKind Kind, CanErrorFrameKind Subtype, bool IsTransmit, bool SubtypeInferred)
            ClassifyErrorFlags(int flags)
        {
            if ((flags & (int)Canlib.canMSG_NERR) != 0)
                return (CanBusErrorKind.ControllerStatus, CanErrorFrameKind.None, false, false);

            var subtype = CanErrorFrameKind.None;
            if ((flags & (int)Canlib.canMSGERR_STUFF) != 0) subtype |= CanErrorFrameKind.Stuff;
            if ((flags & (int)Canlib.canMSGERR_FORM) != 0) subtype |= CanErrorFrameKind.Form;
            if ((flags & (int)Canlib.canMSGERR_CRC) != 0) subtype |= CanErrorFrameKind.Crc;
            if ((flags & (int)Canlib.canMSGERR_BIT) != 0) subtype |= CanErrorFrameKind.Bit;
            if ((flags & (int)Canlib.canMSGERR_OVERRUN) != 0) subtype |= CanErrorFrameKind.Overrun;

            // 无任何已知子类型位：与 TOSUN 路径一致，默认按 ACK/总线错误归类
            bool subtypeInferred = false;
            if (subtype == CanErrorFrameKind.None)
            {
                subtype = CanErrorFrameKind.Ack;
                subtypeInferred = true;
            }

            bool isTransmit = (flags & (int)Canlib.canMSG_TXNACK) != 0;

            // 只有溢出、没有总线错误子类型 → Overflow；否则是总线错误帧
            bool onlyOverrun = (subtype & ~CanErrorFrameKind.Overrun) == CanErrorFrameKind.None;
            return (onlyOverrun ? CanBusErrorKind.Overflow : CanBusErrorKind.ErrorFrame,
                subtype, isTransmit, subtypeInferred);
        }

        private static int BuildTxFlags(CanMessage message)
        {
            // 标准帧与扩展帧互斥，由显式扩展标志决定，不再按 ID 范围推断（支持低 ID 扩展帧）
            int flags = message.IsExtended ? Canlib.canMSG_EXT : Canlib.canMSG_STD;
            if (message.IsRemoteFrame)
                flags |= Canlib.canMSG_RTR; // 远程请求帧：数据段为空，DLC 表示请求长度
            if (message.IsCanFd)
            {
                flags |= Canlib.canFDMSG_FDF; // 启用 FD 格式
                if (message.BitRateSwitch)
                    flags |= Canlib.canFDMSG_BRS; // 数据段切换到更高比特率
            }
            return flags;
        }

        /// <summary>
        /// 计算发送帧的 (payload, dlc)。
        /// <para>
        /// CAN FD 的 DLC 只能取 0~8/12/16/20/24/32/48/64（CANlib canWrite 不接受 9/10/11
        /// 等非规范长度，会返回 canERR_PARAM）；而模型层允许任意 0~64 字节，因此发送边界
        /// 按规范长度向上取整并零填充，与 TOSUN 发送路径（ActualLengthToDlc + 定长缓冲）一致。
        /// 经典 CAN 不做填充，保持 0~8 原样。
        /// </para>
        /// </summary>
        private static (byte[] Payload, int Dlc) PrepareTxFrame(CanMessage message)
        {
            // 远程帧不携带数据段，DLC 即请求的数据长度（0~8）；
            // 原生仍按 DLC 读取缓冲区，故提供等长零填充缓冲而非 1 字节空缓冲。
            if (message.IsRemoteFrame)
                return (message.Dlc == 0 ? s_emptyTxBuffer : new byte[message.Dlc], message.Dlc);

            int length = message.DataLength;
            byte[] data = message.DataArray;
            if (!message.IsCanFd)
                return (length == 0 ? s_emptyTxBuffer : data, length);

            int dlc = CanDlc.LengthToDlc(length, isCanFd: true);
            int canonicalLength = CanDlc.DlcToLength(dlc);
            if (canonicalLength == length)
                return (length == 0 ? s_emptyTxBuffer : data, length);

            var payload = new byte[canonicalLength];
            if (length > 0)
                Buffer.BlockCopy(data, 0, payload, 0, length);
            return (payload, canonicalLength);
        }

        protected override async Task<TransmitResult> OnTransmitAsync(int channel, CanMessage message, CancellationToken ct)
        {
            ChannelRuntime? rt;
            lock (_channels)
            {
                if (!_channels.TryGetValue(channel, out rt) || !rt.IsOpen)
                    return TransmitResult.Fail("通道未连接", CanSendStatus.NotConnected);
            }

            using var lease = rt.Calls.TryAcquire();
            if (lease == null) return TransmitResult.Fail("通道正在关闭", CanSendStatus.NotConnected);
            int flags = BuildTxFlags(message);
            var (payload, dlc) = PrepareTxFrame(message);

            var result = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                // P0-5：canWrite 为原生调用，经 RunNative 租约门卫
                return RunNative(channel, () => _writeFrame(
                    rt.Handle, (int)message.Id, payload, dlc, flags));
            }, ct);

            if (result == Canlib.canStatus.canOK)
            {
                return TransmitResult.Ok();
            }

            if (result == Canlib.canStatus.canERR_TIMEOUT)
            {
                // 周期帧不重试：超时可能是"帧已入硬件发送队列、仅是等待确认超时"，
                // 重试会在同一周期内发出两帧（0x320 类周期帧会产生重复帧）；
                // 周期发送下一拍本来就会自然重发，单次失败由调用侧累计熔断。
                if (!message.AllowTimeoutRetry)
                    return TransmitResult.Fail($"发送超时（周期帧不重试）, 错误码={result}",
                        CanDriverErrorMapper.MapKvaser((int)result), (int)result);

                // 重试一次
                result = await Task.Run(() => RunNative(channel, () => _writeFrame(
                    rt.Handle, (int)message.Id, payload, dlc, flags)), ct);
                if (result == Canlib.canStatus.canOK)
                {
                    return TransmitResult.Ok();
                }
                return TransmitResult.Fail($"发送超时, 错误码={result}",
                    CanDriverErrorMapper.MapKvaser((int)result), (int)result);
            }

            return TransmitResult.Fail(
                $"发送失败: {GetKvaserErrorDesc((int)result)}",
                CanDriverErrorMapper.MapKvaser((int)result),
                (int)result);
        }

        /// <summary>
        /// 调用 Kvaser CANlib kvGetNumberOfChannels 原生 API 枚举实际设备。
        /// <para>
        /// <b>热插拔有效性过滤</b>：设备拔出后 <c>canGetNumberOfChannels</c> 在库未重建通道表时
        /// 可能仍返回陈旧计数，而对已消失通道索引调用 <c>canGetChannelData(CHANNEL_NAME)</c>
        /// 会返回错误。因此<b>仅当通道名查询成功且名称非空时才收录</b>该通道——
        /// 查询失败/返回空名的索引视为"无真实设备"，直接跳过（此前用 fallback 名 "Channel i"
        /// 照样收录，导致拔出后通道以改名方式残留下拉框）。
        /// </para>
        /// <para>
        /// <b>虚拟通道过滤</b>：<c>canGetNumberOfChannels</c> 把<b>物理硬件通道</b>与 Kvaser 驱动内置的
        /// <b>软件虚拟通道</b>（用于 offline replay / 仿真，名称形如 "Virtual #0"）<b>合并计数</b>，
        /// 故外接单台双通道设备时枚举结果可能是 4 条（2 物理 + 2 虚拟）。虚拟通道背后无真实总线，
        /// 不能用于连接与发送，按 <c>canCHANNELDATA_CHANNEL_CAP</c> 能力位图中的
        /// <c>canCHANNEL_CAP_VIRTUAL</c> 标志剔除。
        /// <b>仅在查询成功且明确命中该标志时才跳过</b>；查询失败视为"能力未知"而<b>保守保留</b>——
        /// 旧版驱动可能不支持该查询项，激进过滤会在这些环境上误杀真实通道。
        /// </para>
        /// DLL 缺失或调用失败时返回空列表。
        /// </summary>
        protected override IReadOnlyList<CanChannelInfo> ProbeAvailableChannels()
        {
            if (!_libraryLoaded)
                return Array.Empty<CanChannelInfo>();

            int count = 0;
            var status = RunNative(() => Canlib.canGetNumberOfChannels(out count));
            if (status != Canlib.canStatus.canOK || count <= 0 || count > MaxChannelCount)
                return Array.Empty<CanChannelInfo>();

            var result = new List<CanChannelInfo>(count);
            for (int i = 0; i < count; i++)
            {
                try
                {
                    object name = "";
                    object cardCh = 0;
                    object cap = 0;
                    var s1 = RunNative(() => Canlib.canGetChannelData(i, Canlib.canCHANNELDATA_CHANNEL_NAME, out name));
                    var s2 = RunNative(() => Canlib.canGetChannelData(i, Canlib.canCHANNELDATA_CHAN_NO_ON_CARD, out cardCh));

                    // 有效性判定：通道名查询必须成功且非空。设备拔出后该索引查询失败 → 跳过，
                    // 不再以 fallback 名收录（修复拔出后通道改名残留）。
                    var channelName = s1 == Canlib.canStatus.canOK ? name?.ToString() : null;
                    if (string.IsNullOrWhiteSpace(channelName))
                    {
                        _log?.Debug($"[Kvaser] 通道索引 {i} 无真实设备（CHANNEL_NAME 查询 status={s1}），跳过");
                        continue;
                    }

                    // 虚拟通道过滤：canGetNumberOfChannels 把物理通道与驱动内置虚拟通道合并计数，
                    // 虚拟通道无真实总线（仅用于 offline replay/仿真），按能力位图标志剔除。
                    // 仅当查询成功且明确命中 canCHANNEL_CAP_VIRTUAL 才跳过；查询失败保守保留，
                    // 避免旧驱动不支持该查询项时误杀真实通道。
                    // 查询放在名称校验之后：已判定无效的索引不必再多一次原生调用。
                    var s3 = RunNative(() => Canlib.canGetChannelData(i, Canlib.canCHANNELDATA_CHANNEL_CAP, out cap));
                    if (s3 == Canlib.canStatus.canOK
                        && TryGetChannelCapability(cap, out long capValue)
                        && (capValue & Canlib.canCHANNEL_CAP_VIRTUAL) != 0)
                    {
                        _log?.Info($"[Kvaser] 通道索引 {i} 为虚拟通道（{channelName}，cap=0x{capValue:X}），已过滤");
                        continue;
                    }

                    var info = new CanChannelInfo
                    {
                        ChannelValue = i,
                        ChannelName = channelName
                    };
                    if (s2 == Canlib.canStatus.canOK && cardCh is int cv)
                        info.ChannelValue = cv;

                    result.Add(info);
                }
                catch (Exception ex)
                {
                    // 单条通道信息读取异常视为该通道不可用，跳过（不让坏索引污染整个列表）
                    _log?.Debug($"[Kvaser] 读取通道 {i} 信息失败，跳过: {ex.Message}");
                }
            }
            return result;
        }

        /// <summary>
        /// 将 <c>canGetChannelData</c> 返回的装箱值安全转换为能力位图（long）。
        /// <para>
        /// 原生 API 按查询项返回不同宽度的整型（<c>canCHANNELDATA_CHANNEL_CAP</c> 在 canlib 中是
        /// <c>unsigned int</c> 位图），.NET 包装层封箱后的实际类型随版本可能是 int/uint/long。
        /// 这里做宽入严出：仅接受可无损表达的整型，其它一律返回 false（调用方对 false 采取
        /// 保守保留策略，避免误杀真实通道）。
        /// </para>
        /// </summary>
        /// <param name="boxed">原生 API 输出的装箱值。</param>
        /// <param name="value">转换得到的位图值；失败时为 0。</param>
        /// <returns>转换成功返回 true；类型未知返回 false。</returns>
        private static bool TryGetChannelCapability(object? boxed, out long value)
        {
            switch (boxed)
            {
                case int i:
                    value = i;
                    return true;
                case uint u:
                    value = u;
                    return true;
                case long l:
                    value = l;
                    return true;
                case short s:
                    value = s;
                    return true;
                case ushort us:
                    value = us;
                    return true;
                case byte b:
                    value = b;
                    return true;
                default:
                    value = 0;
                    return false;
            }
        }

        /// <summary>
        /// 热插拔重扫描：重建 CANlib 设备通道表后实时枚举通道。
        /// <para>
        /// CANlib 在<b>库加载时</b>枚举一次设备并建立通道表；重复调用
        /// <see cref="Canlib.canInitializeLibrary"/> 仅是引用计数，<b>不会</b>重新扫描 PnP
        /// 设备树（这是热插拔后通道数不变的根因）。要感知新插入/拔出的设备，必须
        /// <see cref="Canlib.canUnloadLibrary"/> 卸载后重新初始化——但 unload 会使既有
        /// 打开句柄失效。因此按连接状态分派（封装在驱动内部，调用方无感知）：
        /// </para>
        /// <list type="bullet">
        /// <item>无在途连接：unload + re-initialize 完整重建通道表（典型场景：启动时未接设备，插入后重扫）</item>
        /// <item>有在途连接：不能 unload，降级为仅重复 initialize + 实时枚举（尽力刷新）</item>
        /// </list>
        /// </summary>
        public IReadOnlyList<CanChannelInfo> RescanChannels()
        {
            ThrowIfDisposed();
            return ScanWithLifecycleGate(RescanIdleChannels, GetAvailableChannels);
        }

        private IReadOnlyList<CanChannelInfo> RescanIdleChannels()
        {
            try
            {
                lock (_libraryInitLock)
                {
                    try
                    {
                        // Faulted 通道可能已退出基类连接表，但仍有待释放的原生句柄。
                        int[] channels;
                        lock (_channels) channels = _channels.Keys.ToArray();
                        if (channels.Length == 0)
                        {
                            // 无在途连接：unload+re-initialize 完整重建通道表。
                            // 两步必须在同一原生临界区内完成（RebuildCanLibrary 保证），
                            // 否则"库已卸载"窗口内的其它 P/Invoke 会失败/崩溃。
                            if (RebuildCanLibrary())
                            {
                                _log?.Info("[Kvaser] CANlib 已 unload+re-initialize 重建通道表（热插拔重扫描）");
                            }
                            else
                            {
                                _log?.Info("[Kvaser] 存在其它实例共享 CANlib，未 unload，通道表未重建（尽力枚举）");
                            }
                        }
                        else
                        {
                            // 有在途连接：unload 会失效已打开句柄，仅重复 initialize（不会重建通道表，尽力而为）。
                            // 设备拔出的即时检测由接收循环的致命错误判定承担（主路径）；此处再做一次
                            // 存在性校验作为兜底（防御致命错误码未命中集合的边缘情况）：
                            // canGetChannelData 对已消失的设备通道返回错误 → 上报 Faulted 主动断开。
                            // 两个原生调用纳入同一临界区（S1：canlib 原生 API 非线程安全）。
                            RunNative(Canlib.canInitializeLibrary);
                            foreach (int connectedCh in channels)
                            {
                                var status = RunNative(() => Canlib.canGetChannelData(
                                    connectedCh, Canlib.canCHANNELDATA_CHANNEL_NAME, out _));
                                if (status != Canlib.canStatus.canOK)
                                    MarkChannelFaulted(connectedCh, $"热插拔重扫描失败（{GetKvaserErrorDesc((int)status)}）");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        _log?.Warn($"[Kvaser] CANlib 重扫描失败，降级为直接枚举：{ex.Message}");
                    }
                }

                return GetAvailableChannels();
            }
            catch (Exception ex)
            {
                _log?.Warn($"[Kvaser] 热插拔通道重扫描失败：{ex.Message}");
                return Array.Empty<CanChannelInfo>();
            }
        }
        /// <summary>
        /// 规范 bps → Kvaser CANlib 预置仲裁域波特率常量。
        /// canlib 的 canBITRATE_* 常量（如 canBITRATE_500K = -2）是"波特率 + 推荐时序参数"的组合，
        /// 不是 bps 的另一种写法；直接传裸 bps 会让驱动退回默认时序，可能改变采样点。
        /// 未命中预置项时回退裸 bps（canSetBusParams 同样接受 bit/s）。
        /// </summary>
        private static int ToCanlibBitrate(int bps) => bps switch
        {
            100_000 => Canlib.canBITRATE_100K,
            125_000 => Canlib.canBITRATE_125K,
            250_000 => Canlib.canBITRATE_250K,
            500_000 => Canlib.canBITRATE_500K,
            _ => bps
        };

        /// <summary>
        /// 规范 bps → Kvaser CANlib 预置 CAN FD 数据域波特率常量。
        /// canFD_BITRATE_*_80P 常量同时绑定 80% 采样点，直接传裸 bps 会丢失该时序配置；
        /// 未命中预置项时回退裸 bps（canSetBusParamsFd 同样接受 bit/s）。
        /// </summary>
        private static int ToCanlibFdBaudrate(int bps) => bps switch
        {
            1_000_000 => Canlib.canFD_BITRATE_1M_80P,
            2_000_000 => Canlib.canFD_BITRATE_2M_80P,
            4_000_000 => Canlib.canFD_BITRATE_4M_80P,
            _ => bps
        };

        public override IReadOnlyList<CanBaudrateInfo> GetBaudrateInfos(bool isCanFd)
        {
            // RealValue 规范单位为 bps（与 TosunCanService / CanChannelConfig / UI 显示契约一致）。
            // 不得直接使用 canlib 预置常量：它们是负值哨兵（canBITRATE_500K = -2），
            // 曾导致统计栏显示 "-2bit/s"；原生调用由 ToCanlibBitrate/ToCanlibFdBaudrate 翻译。
            var list = new List<CanBaudrateInfo>();
            if (!isCanFd)
            {
                list.Add(new(100_000, "100K"));
                list.Add(new(125_000, "125K"));
                list.Add(new(250_000, "250K"));
                list.Add(new(500_000, "500K"));
            }
            else
            {
                list.Add(new(1_000_000, "1M"));
                list.Add(new(2_000_000, "2M"));
                list.Add(new(4_000_000, "4M"));
            }
            return list;
        }

        /// <summary>
        /// 获取指定通道的 CAN 总线负载率。
        /// 通过 Kvaser CANlib 官方 <c>canRequestBusStatistics</c> + <c>canGetBusStatistics</c> API 读取
        /// 硬件统计的总线负载率，精度 0.01%。
        /// P2-12：原生调用移入后台（原实现同步执行原生调用后返回 Task.FromResult——
        /// 调用方 await 时硬件调用已阻塞当前线程）
        /// </summary>
        public override async Task<double> GetBusLoadAsync(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            try
            {
                return await Task.Run(() =>
                {
                    // 经共享采样器获取快照（与错误帧计数复用同一次 request，避免互相切薄统计窗口）
                    var stats = SampleBusStatistics(channel);
                    return stats == null ? -1.0 : stats.busLoad / 100.0;
                }, cancellationToken);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _log?.Debug($"[Kvaser] 读取总线负载率失败 (Ch{channel}): {ex.Message}");
                return -1.0;
            }
        }

        /// <summary>
        /// 获取通道 CAN 控制器状态（阶段 2B）。
        /// 数据来自与总线负载共享的采样快照（受 <see cref="MinStatsSampleIntervalMs"/> 约束，非实时）；
        /// 优先使用 canReadStatus 状态位，状态位不可用时按 TEC/REC 阈值推算。
        /// </summary>
        public override async Task<CanBusState> GetBusStateAsync(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            try
            {
                return await Task.Run(() =>
                {
                    // 复用共享采样：确保状态位/计数器来自同一份快照
                    if (SampleBusStatistics(channel) == null)
                        return CanBusState.Unknown;

                    var sampler = FindSampler(channel);
                    if (sampler == null)
                        return CanBusState.Unknown;

                    lock (sampler.Sync)
                    {
                        return ResolveBusState(sampler);
                    }
                }, cancellationToken);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _log?.Debug($"[Kvaser] 读取控制器状态失败 (Ch{channel}): {ex.Message}");
                return CanBusState.Unknown;
            }
        }

        /// <summary>
        /// 获取通道错误计数器快照（阶段 2B）。
        /// 未成功读取过（通道未连接/驱动不支持）时返回 null；数据为缓存快照，非实时。
        /// </summary>
        public override async Task<CanErrorCounters?> GetErrorCountersAsync(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            try
            {
                return await Task.Run(() =>
                {
                    if (SampleBusStatistics(channel) == null)
                        return (CanErrorCounters?)null;

                    var sampler = FindSampler(channel);
                    if (sampler == null)
                        return null;

                    lock (sampler.Sync)
                    {
                        return sampler.HasErrorCounters
                            ? new CanErrorCounters(sampler.LastTec, sampler.LastRec, sampler.LastOverrun)
                            : null;
                    }
                }, cancellationToken);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _log?.Debug($"[Kvaser] 读取错误计数器失败 (Ch{channel}): {ex.Message}");
                return null;
            }
        }

        /// <summary>优先用 canReadStatus 状态位，不可用时回退到 TEC/REC 阈值推算。</summary>
        private static CanBusState ResolveBusState(BusStatsSampler sampler)
        {
            long flags = sampler.LastStatusFlags;
            if (flags >= 0)
            {
                if ((flags & CanStatBusOff) != 0) return CanBusState.BusOff;
                if ((flags & CanStatErrorPassive) != 0) return CanBusState.ErrorPassive;
                if ((flags & CanStatErrorWarning) != 0) return CanBusState.ErrorWarning;
                if ((flags & CanStatErrorActive) != 0) return CanBusState.ErrorActive;
            }

            return DeriveBusState(sampler);
        }

        /// <summary>按 TEC/REC 阈值推算状态（状态位不可用时的兜底）：96 警告、128 被动、255 视为总线关闭。</summary>
        private static CanBusState DeriveBusState(BusStatsSampler sampler)
        {
            if (!sampler.HasErrorCounters)
                return CanBusState.Unknown;

            int tec = sampler.LastTec;
            int rec = sampler.LastRec;
            if (tec >= 255) return CanBusState.BusOff;
            if (tec >= 128 || rec >= 128) return CanBusState.ErrorPassive;
            if (tec >= 96 || rec >= 96) return CanBusState.ErrorWarning;
            return CanBusState.ErrorActive;
        }

        /// <summary>读取通道对应的统计采样器（持 _channels 锁，通道未连接返回 null）。</summary>
        private BusStatsSampler? FindSampler(int channel)
        {
            lock (_channels)
            {
                if (!_channels.TryGetValue(channel, out var rt) || !rt.IsOpen)
                    return null;
                return _busStatsSamplers.TryGetValue(channel, out var sampler) ? sampler : null;
            }
        }

        /// <summary>构造当前控制器快照（错误事件携带；TEC/REC 未读取时为 null）。</summary>
        private CanControllerSnapshot? BuildControllerSnapshot(int channel)
        {
            var sampler = FindSampler(channel);
            if (sampler == null) return null;

            lock (sampler.Sync)
            {
                return new CanControllerSnapshot(
                    ResolveBusState(sampler),
                    sampler.HasErrorCounters ? sampler.LastTec : null,
                    sampler.HasErrorCounters ? sampler.LastRec : null,
                    sampler.HasErrorCounters ? sampler.LastOverrun : null,
                    sampler.LastStatusFlags >= 0 ? unchecked((uint)sampler.LastStatusFlags) : 0u);
            }
        }

        /// <summary>
        /// 总线统计共享采样（canRequestBusStatistics + canGetBusStatistics，P0-5：原生调用
        /// 经 RunNative 租约门卫）。
        /// canlib.h：统计值自 busOn 起累计、每次 request 生成一份快照——连续两次 request
        /// 会互相切薄窗口，故 <see cref="MinStatsSampleIntervalMs"/> 内直接复用上次快照，
        /// 保证同轮询周期内总线负载与错误帧计数读到同一份数据。
        /// 每次新鲜快照同时完成 errFrame 差分累加。
        /// </summary>
        /// <returns>最新统计快照；通道未连接/采样失败返回 null（或周期内的缓存快照）</returns>
        private Canlib.canBusStatistics? SampleBusStatistics(int channel, bool force = false)
        {
            ChannelRuntime? rt;
            BusStatsSampler? sampler;
            CanChannelCounters? counters;
            lock (_channels)
            {
                if (!_channels.TryGetValue(channel, out rt) || !rt.IsOpen)
                    return null;
                _busStatsSamplers.TryGetValue(channel, out sampler);
                _channelCounters.TryGetValue(channel, out counters);
            }
            if (sampler == null)
                return null;

            using var lease = rt.Calls.TryAcquire();
            if (lease == null) return null;
            lock (sampler.Sync)
            {
                // 周期内复用：距上次成功采样不足最小间隔时直接返回缓存快照（force 时绕过）
                if (!force &&
                    sampler.Last != null &&
                    (Stopwatch.GetTimestamp() - sampler.LastSampleTicks) * 1000.0 / Stopwatch.Frequency
                        < MinStatsSampleIntervalMs)
                    return sampler.Last;

                try
                {
                    // Step 1: 请求硬件上报总线统计
                    var status = RunNative(channel, () => Canlib.canRequestBusStatistics(rt!.Handle));
                    if (status != Canlib.canStatus.canOK)
                    {
                        _log?.Debug($"[Kvaser] 通道 {channel} canRequestBusStatistics 失败: {status}");
                        return sampler.Last;
                    }

                    // Step 2: 读取总线统计（busLoad 0~10000 = 0.00%~100.00%；errFrame 为
                    // busOn 起累计的错误帧数）
                    Canlib.canBusStatistics stats = null!;
                    status = RunNative(channel, () => Canlib.canGetBusStatistics(rt.Handle, out stats));
                    if (status != Canlib.canStatus.canOK || stats == null)
                    {
                        _log?.Debug($"[Kvaser] 通道 {channel} canGetBusStatistics 失败: {status}");
                        return sampler.Last;
                    }

                    // Step 3: errFrame 差分累加——相邻快照之差即本周期新增错误帧（接收侧
                    // 错误帧）。注意：实测（2026-10-26 Hybrid，休眠唤醒场景）errFrame 不计入
                    // 自身发送未获 ACK 的错误帧，需 Step 3b 补充。
                    // 增量为负（计数被重置，如异常总线重启）时仅重置基线，不回退累计值。
                    long raw = 0;
                    long frameDelta = 0; // 本周期 errFrame 差分增量（Step 3b 判断是否重复用）
                    if (counters != null)
                    {
                        raw = Convert.ToInt64(stats.errFrame);
                        long delta = raw - counters.LastErrFrameRaw;
                        if (delta > 0)
                        {
                            frameDelta = delta;
                            Interlocked.Add(ref counters.ErrorFrames, delta);
                            // 日志延迟到 Step 3b 读取 TEC/REC 之后输出，使"新增错误帧"
                            // 同时携带发送/接收错误计数器，便于区分来源。
                        }
                        counters.LastErrFrameRaw = raw;
                    }

                    // Step 3b: canReadStatus 检测发送错误——canSTAT_TXERR"自上次读取以来
                    // 至少发生过一次 TX 错误"是 Kvaser 原生的"发送未获 ACK"信号（官方 Bus
                    // Errors 指南）。canRead 错误帧与 errFrame 统计均不覆盖自身发送 ACK 错误
                    // （实测均为 0），此为休眠唤醒场景计数的主信号源。
                    // 上升沿计数：无论锁存位是"读取清除"还是"粘滞"语义均不会重复计数。
                    try
                    {
                        // 13:22 日志复盘：canRequestChipStatus 已生效且采样心跳正常，DUT
                        // 沉睡期两帧未获 ACK，但 request 后立即 read 仍读不到 TXERR——官方
                        // candemo 示例中 'S'（请求上报）与 's'（读取）是分离操作，上报是
                        // 异步的。改为本周期先读上一周期 request 的报告、再发起新 request
                        // 供下周期消费；同时每次心跳附带 TEC/REC 错误计数器（发送错误的
                        // 独立物理证据，不依赖 TXERR 锁存位语义）。
                        // 先读错误计数器（TEC/REC）：与 canReadStatus 的上报顺序无关，
                        // 提前读取使随后的"新增错误帧"日志能带上错误计数器证据。
                        int tec = 0, rec = 0, ovr = 0;
                        bool hasErrorCounters = false;
                        try
                        {
                            int countersStatus = RunNative(channel, () => canReadErrorCountersNative(rt.Handle, out tec, out rec, out ovr));
                            // 阶段 2B：缓存到采样器，供 GetBusStateAsync / GetErrorCountersAsync 读取
                            sampler.LastTec = tec;
                            sampler.LastRec = rec;
                            sampler.LastOverrun = ovr;
                            sampler.HasErrorCounters = true;
                            // 仅在原生调用成功时把 TEC/REC 计入日志，避免失败时打印误导性的 0
                            hasErrorCounters = countersStatus == (int)Canlib.canStatus.canOK;
                        }
                        catch { /* 错误计数器读取失败仅损失附加字段 */ }

                        // errFrame 差分日志（Step 3 计算）：附带 TEC/REC——
                        // TEC>0 指向本节点近期发送错误（含未获 ACK）；TEC=REC=0
                        // 则错误帧来自其它节点或接收侧，而非本节点发送失败。
                        if (counters != null && frameDelta > 0)
                        {
                            _log?.Warn($"[Kvaser] 通道 {channel} 新增错误帧 {frameDelta}（errFrame 原始值 {raw}，累计 {Volatile.Read(ref counters.ErrorFrames)}）"
                                + (hasErrorCounters ? $" TEC={tec} REC={rec}" : " TEC/REC 不可用"));
                        }

                        long statFlags = 0;
                        var st = RunNative(channel, () => Canlib.canReadStatus(rt.Handle, out statFlags));
                        var reqSt = RunNative(channel, () => Canlib.canRequestChipStatus(rt!.Handle));
                        if (st == Canlib.canStatus.canOK)
                        {
                            // 阶段 2B：缓存状态位，BusState 映射用
                            sampler.LastStatusFlags = statFlags;
                            // 采样心跳：证明采样器在运行；statFlags 的 TXERR(0x80) 位与
                            // TEC/REC 共同构成发送错误证据
                            _log?.Debug($"[Kvaser] 通道 {channel} 总线统计采样: busLoad={stats.busLoad / 100.0:F2}% errFrame={raw} statFlags=0x{statFlags:X} TEC={tec} REC={rec}");
                            if (counters != null)
                            {
                                bool txErr = (statFlags & Canlib.canSTAT_TXERR) != 0;
                                // 互斥去重：当本轮 errFrame 差分已累加（frameDelta>0）时，说明该发
                                // 送错误产生的错误帧已计入 errFrame（总线错误帧统计/其它节点错误帧），
                                // TXERR 位仅是同一错误的标志，再次+1会造成重复计数。
                                // 仅当 errFrame 差分本轮为 0 而 TXERR 仍触发（错误帧未进入 errFrame
                                // 统计，即本节点自身发送未获 ACK 的边沿信号）时，才补 1。
                                if (txErr && !sampler.TxErrLatched)
                                {
                                    // TXERR 上升沿 = 本节点发送错误事件；与 errFrame（帧）分账统计。
                                    Interlocked.Increment(ref counters.LocalTxErrorEvents);
                                    if (frameDelta <= 0)
                                    {
                                        _log?.Warn($"[Kvaser] 通道 {channel} 检测到发送错误 canSTAT_TXERR（TEC={tec} REC={rec}，errFrame 原始值 {raw}，累计 {Volatile.Read(ref counters.LocalTxErrorEvents)}）");
                                        // 补发结构化事件：仅 TXERR 上升沿且未被 errFrame 差分覆盖时，
                                        // 才能确定是本节点发送侧错误（驱动未给细分，故 SubtypeInferred=false + None）。
                                        long nowUs = CanTime.NowProcessMicroseconds();
                                        FireBusError(new CanBusError(
                                            channel,
                                            nowUs,
                                            CanBusErrorKind.ErrorFrame,
                                            unchecked((uint)statFlags),
                                            $"本节点发送错误（canSTAT_TXERR 上升沿，TEC={tec} REC={rec}）",
                                            ErrorFrameKind: CanErrorFrameKind.None,
                                            IsTransmitError: true,
                                            Snapshot: new CanControllerSnapshot(
                                                ResolveBusState(sampler), tec, rec, sampler.LastOverrun,
                                                unchecked((uint)statFlags))));
                                    }
                                }
                                sampler.TxErrLatched = txErr;
                            }

                            // 状态迁移事件：进入 BusOff / 从 BusOff 恢复（仅状态位可信时判定）
                            var newState = ResolveBusState(sampler);
                            var transition = CanBusStateTransitions.Detect(sampler.LastBusState, newState);
                            if (transition is { } kind)
                            {
                                long stateNowUs = CanTime.NowProcessMicroseconds();
                                FireBusError(new CanBusError(
                                    channel,
                                    stateNowUs,
                                    kind,
                                    unchecked((uint)statFlags),
                                    $"状态迁移 {sampler.LastBusState} → {newState}（TEC={sampler.LastTec} REC={sampler.LastRec}）",
                                    Snapshot: new CanControllerSnapshot(
                                        newState,
                                        sampler.HasErrorCounters ? sampler.LastTec : null,
                                        sampler.HasErrorCounters ? sampler.LastRec : null,
                                        sampler.HasErrorCounters ? sampler.LastOverrun : null,
                                        unchecked((uint)statFlags))));
                            }
                            sampler.LastBusState = newState;
                        }
                        else
                        {
                            _log?.Debug($"[Kvaser] 通道 {channel} canReadStatus={st} canRequestChipStatus={reqSt}");
                        }
                    }
                    catch (Exception ex) { _log?.Debug($"[Kvaser] 通道 {channel} canReadStatus 异常: {ex.Message}"); }

                    sampler.Last = stats;
                    sampler.LastSampleTicks = Stopwatch.GetTimestamp();
                    return stats;
                }
                catch (Exception ex)
                {
                    _log?.Debug($"[Kvaser] 通道 {channel} 总线统计采样异常: {ex.Message}");
                    return sampler.Last;
                }
            }
        }

        /// <summary>
        /// 获取自本次连接起累计的总线错误帧数。
        /// 根因修复（2026-10-26 休眠唤醒场景）：Kvaser CANlib 不会为"自身发送未获 ACK"
        /// 推送 canRead 错误帧事件（canMSGERR_* 无 ACK 子类型，canIOCTL_SET_ERROR_
        /// FRAMES_REPORTING 仅影响接收侧错误帧且默认开启）——DUT 休眠停止应答时原
        /// canRead 计数路径恒为 0。改为 canBusStatistics.errFrame（硬件统计，busOn 起
        /// 累计）差分累加，与 TOSUN ACK_error（rawId=0xFFFFFFFF 幽灵帧计数）语义对齐。
        /// 本节点 TXERR 上升沿事件另由 <see cref="GetLocalTxErrorCountAsync"/> 提供，不混入本计数。
        /// </summary>
        public override async Task<long> GetErrorFrameCountAsync(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            CanChannelCounters? ack;
            lock (_channels) { _channelCounters.TryGetValue(channel, out ack); }
            if (ack == null)
                return -1;

            try
            {
                // 触发一次统计采样（与总线负载共享快照），errFrame 差分已并入 ErrorFrames
                await Task.Run(() => SampleBusStatistics(channel), cancellationToken);
                return Volatile.Read(ref ack.ErrorFrames);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _log?.Debug($"[Kvaser] 读取错误帧计数失败 (Ch{channel}): {ex.Message}");
                return Volatile.Read(ref ack.ErrorFrames);
            }
        }

        /// <summary>强制刷新诊断统计（错误发生后立即取新快照，绕过 1s 复用窗口）。</summary>
        public override async Task RefreshDiagnosticsAsync(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            await Task.Run(() => SampleBusStatistics(channel, force: true), cancellationToken);
        }

        /// <summary>
        /// 获取指定通道累计的本节点发送错误事件数（canSTAT_TXERR 上升沿）。
        /// 与 <see cref="GetErrorFrameCountAsync"/> 分账：前者单位是事件，后者是总线错误帧。
        /// </summary>
        public override async Task<long> GetLocalTxErrorCountAsync(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            CanChannelCounters? counters;
            lock (_channels) { _channelCounters.TryGetValue(channel, out counters); }
            if (counters == null)
                return -1;

            try
            {
                // 触发一次统计采样（读取 canReadStatus 更新 TXERR 锁存）
                await Task.Run(() => SampleBusStatistics(channel), cancellationToken);
                return Volatile.Read(ref counters.LocalTxErrorEvents);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _log?.Debug($"[Kvaser] 读取本节点发送错误计数失败 (Ch{channel}): {ex.Message}");
                return Volatile.Read(ref counters.LocalTxErrorEvents);
            }
        }

        /// <inheritdoc />
        protected override async Task DrainHardwareOperationsAsync()
        {
            ChannelRuntime[] channels;
            lock (_channels) channels = _channels.Values.ToArray();
            foreach (var rt in channels) rt.Cts?.Cancel();
            await Task.WhenAll(channels.Select(rt => rt.Calls.CloseAsync())).ConfigureAwait(false);
            await Task.WhenAll(channels.Select(WaitReceiveExitAsync)).ConfigureAwait(false);
            foreach (var rt in channels)
            {
                if (rt.CloseTask == null) continue;
                try { await rt.CloseTask.ConfigureAwait(false); }
                catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
                {
                    _log?.Warn($"[Kvaser] 后台关闭失败，最终释放时重试: {ex.Message}");
                }
            }
        }

        /// <summary>最终关闭未确认时保活句柄、回调和库引用，避免不安全卸载。</summary>
        protected override void DisposeCore()
        {
            KeyValuePair<int, ChannelRuntime>[] channels;
            lock (_channels) channels = _channels.ToArray();
            bool allClosed = true;
            foreach (var (channel, rt) in channels)
            {
                try
                {
                    CloseNativeHandle(rt, channel);
                    ReleaseRuntime(rt);
                    lock (_channels) _channels.Remove(channel);
                }
                catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
                {
                    allClosed = false;
                    UnconfirmedHandles.Add(rt);
                    _log?.Error(ex, $"[Kvaser] Ch{channel} 最终关闭未确认，保留句柄、回调和库引用");
                }
            }
            if (allClosed && _libraryLoaded) UnloadCanLibrary();
        }

        /// <summary>将 Kvaser CANlib 错误码翻译为可读描述</summary>
        private static string GetKvaserErrorDesc(int code) => code switch
        {
            0 => "OK",
            -1 => "canERR_PARAM: 参数错误",
            -2 => "canERR_NOMSG: 队列中无消息",
            -3 => "canERR_NOTFOUND: 未找到硬件设备（通道可能被其他应用占用，请关闭 Kvaser CanKing 等工具后重试）",
            -4 => "canERR_NOMEM: 内存不足",
            -5 => "canERR_NOCHANNELS: 无可用通道",
            -7 => "canERR_TIMEOUT: 超时",
            -8 => "canERR_NOTINITIALIZED: 库未初始化",
            -9 => "canERR_NOHANDLES: 无可用句柄",
            -10 => "canERR_INVHANDLE: 无效句柄",
            -11 => "canERR_INIFILE: INI 文件错误",
            -12 => "canERR_DRIVER: 驱动错误",
            -13 => "canERR_TXBUFOFL: 发送缓冲区溢出",
            _ => $"未知错误 ({code})"
        };
    }
}
