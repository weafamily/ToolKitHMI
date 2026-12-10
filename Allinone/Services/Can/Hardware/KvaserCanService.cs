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
    /// <para>
    /// 线程模型遵循 canlib 官方《Threads》指南：单句柄可跨线程使用，但
    /// 1) 任何时刻不得有两个线程同时调用 CANlib（由基类 RunNative 串行锁保证）；
    /// 2) 不得在原生临界区内执行阻塞调用。因此 WaitForAck 不使用 canWriteWait，
    ///    改为「非阻塞 canWrite + TXACK 回送匹配」，等待发生在临界区之外。
    /// </para>
    /// </summary>
    public sealed class KvaserCanService : HardwareServiceBase, ICanDeviceScanner, ICanDiagnostics, ICanBusRecovery
    {
        public override CanHardwareType HardwareType => CanHardwareType.KVASER;

        // 不再按通道拆分原生锁：同一驱动服务内的原生调用统一走基类全局串行锁。
        // 原因：本适配层存在同句柄的跨线程调用（RX 的 canRead、发送、统计采样、canBusOn），
        // 官方文档要求"同一句柄不得被两个线程同时调用"；双锁（全局 + 按通道）混用会留下
        // 同句柄并发的窗口，曾在长时间运行中触发驱动内部内存损坏。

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
        /// canSetBusParams 的 noSamp 合法显式值（canlib.h L582：can be 1 or 3）。
        /// 仅在使用库预置常量时传 0，表示由库按常量补全（官方样例 thread.c L78 用法）。
        /// </summary>
        private const int CanSamplesPerBit = 1;

        /// <summary>自定义码率（无可用的 canlib 预置常量）时的默认位时序：80% 采样点。</summary>
        private static readonly CanBitTiming DefaultBitTiming = CanBitTiming.FromSamplePoint();

        /// <summary>
        /// 消息级错误位（canstat.h L442-455 的官方组合）：
        /// <c>canMSGERR_BUSERR(0xF800) | canMSGERR_OVERRUN(0x0600) = 0xFE00</c>。
        /// 不得直接使用 canMSGERR_MASK(0xFF00)：其中 0x0100 与 canMSG_DELAY_MSG 重叠，
        /// 会把“延迟发送”标志误判为错误。
        /// </summary>
        private const int MessageErrorFlagsMask = 0xFE00;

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
        // 注销后仍无法确认驱动侧回调已静默时，把委托与信号量永久保活（进程级，数量有界）。
        private static readonly List<(CanNotifyDelegate Callback, SemaphoreSlim Signal)> RetiredRxCallbacks = new();
        private static readonly object _retiredRxCallbacksLock = new();
        /// <summary>注销 RX 回调后等待在途回调退出的上限（毫秒）。</summary>
        private const int CallbackQuiesceTimeoutMs = 200;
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

            /// <summary>正在驱动回调线程上执行的委托数（关闭时等待静默，Interlocked 访问）。</summary>
            public long InFlightCallbacks;

            /// <summary>事件句柄模式：驱动 RX 事件句柄（只等待，不得关闭）。</summary>
            public IntPtr RxEventHandle;

            /// <summary>事件句柄模式：等待线程（每通道一条，只做 WaitForSingleObject + 释放信号量）。</summary>
            public Thread? RxEventThread;

            /// <summary>事件句柄模式：等待线程停止源（Stop/Close 时取消；不释放，避免超时窗口内的竞态）。</summary>
            public CancellationTokenSource? RxEventCts;

            /// <summary>
            /// 注销后未确认回调静默：ReleaseRuntime 不得释放委托/信号量，
            /// 否则驱动高优先级线程可能回调到已回收对象。
            /// </summary>
            public bool CallbackMustBeRetained;

            // ── 硬件时间戳刻度（每通道可回读实际值；换算统一交给 CanTimestampMapper）──
            /// <summary>本通道硬件时间戳刻度（微秒/计数），默认 1000；连接时按实际回读值覆盖。</summary>
            public int TimerScaleUs = DefaultTimerScaleUs;

            /// <summary>时间戳修正告警最近一次落盘的 Stopwatch 时刻（告警按 10 秒限频）。</summary>
            public long LastTimestampWarnTicks;

            // ── WaitForAck：TXACK 回送匹配（等待在原生临界区之外进行）──
            /// <summary>连接时 canIOCTL_SET_TXACK 是否成功；失败则 WaitForAck 降级为 Queued。</summary>
            public bool TxAckEnabled { get; set; }

            /// <summary>错误帧事件上报开关是否失败（失败时只有统计计数，没有错误帧条目）。</summary>
            public bool ErrorFrameReportingSuppressed;

            /// <summary>是否已加入服务级 Kvaser Time Domain（关闭时需移出）。</summary>
            public bool InTimeDomain { get; set; }

            /// <summary>
            /// NERR 锁存（canstat.h L400：NERR 表示“该消息期间收发器报线束故障”）。
            /// NERR 可能持续出现在每条正常消息上，只在上升沿上报一次，避免逐帧刷屏，
            /// 同时不得因此丢弃承载数据的消息。
            /// </summary>
            public bool NerrLatched { get; set; }

            /// <summary>
            /// 字段未定义的普通消息条目计数（每句柄自连接起累计）。
            /// 实测错误/状态场景下 canRead 可能返回自相矛盾的字段组合
            ///（如未定义/保留位置位、RTR+STD+EXT 并存、TXRQ 无 TXACK、id 超出格式上限），
            /// 这些条目不是有效报文，也不应计入总线错误事件；
            /// 计数与 badErrEntry 一起写入统计采样日志，便于与硬件 errFrame 对账。
            /// </summary>
            public long MalformedMessages;

            /// <summary>已上报的错误帧条目数（本次连接，用于与硬件 errFrame 对账）。</summary>
            public long ErrorFrameEntriesReported;

            /// <summary>已丢弃的字段不自洽错误帧条目数（本次连接，诊断用）。</summary>
            public long MalformedErrorEntries;

            /// <summary>本次连接已投递的普通消息条目数（诊断：启动窗口/低 ID 取证的序列号）。</summary>
            public long ReceivedFrames;

            /// <summary>因硬件时间戳为 0/负值被丢弃的普通消息条目数（诊断：与 errFrame 对账）。</summary>
            public long InvalidTimestampMessages;

            /// <summary>低 ID（≤0x00F）投递条目数（有界全量日志用：定位 0x000/0x003 来源）。</summary>
            public long LowIdFrames;

            /// <summary>空载荷（dlc=0）投递条目数（有界全量日志用：定位总线上不存在的 phantom ID）。</summary>
            public long EmptyPayloadFrames;

            /// <summary>硬件时间戳回退超过 1 秒、改用到达时刻修正后投递的条目数（诊断）。</summary>
            public long TimestampCorrections;

            /// <summary>
            /// 跳变幅度达到 32 位回绕半区（>5.96h@10µs）的条目数：与"回绕 + 长间隔"不可区分，
            /// 按回绕处理并重锚，不计入 <see cref="TimestampCorrections"/>。
            /// </summary>
            public long TimestampWrapSuspects;

            /// <summary>时间戳前跳超过 1 小时的条目数（疑似回绕/长间隔，不修正，仅记录）。</summary>
            public long TimestampGapSuspects;

            /// <summary>上一帧硬件时间戳（ticks），用于回退检测。</summary>
            public long LastMessageTimestampTicks;

            /// <summary>最近成功投递帧的环形缓冲（错误帧发生时输出前序帧，定位哪一帧出错）。</summary>
            public readonly RecentFrameEntry[] RecentFrames = new RecentFrameEntry[32];
            public int RecentFrameNext;
            public int RecentFrameCount;

            /// <summary>最近成功提交到驱动的发送请求（进程微秒）：错误帧发生时判断是否由本节点发送引起。</summary>
            public readonly long[] RecentTxUs = new long[8];
            public int RecentTxNext;
            public int RecentTxCount;

            private readonly object _pendingAckLock = new();
            private readonly List<PendingAck> _pendingAcks = new();

            public void RegisterPendingAck(PendingAck ack)
            {
                lock (_pendingAckLock) _pendingAcks.Add(ack);
            }

            public void UnregisterPendingAck(PendingAck ack)
            {
                lock (_pendingAckLock) _pendingAcks.Remove(ack);
            }

            /// <summary>TXACK 回送到达：按 id/扩展标志/数据/DLC 匹配最早的一笔等待。</summary>
            public void CompletePendingAck(uint id, bool isExtended, byte[] data, int dlc)
            {
                lock (_pendingAckLock)
                {
                    for (int i = 0; i < _pendingAcks.Count; i++)
                    {
                        var ack = _pendingAcks[i];
                        if (ack.Id == id && ack.IsExtended == isExtended && ack.Dlc == dlc
                            && ack.Data.Length == data.Length
                            && ack.Data.AsSpan().SequenceEqual(data))
                        {
                            _pendingAcks.RemoveAt(i);
                            ack.Tcs.TrySetResult(true);
                            return;
                        }
                    }
                }
            }

            /// <summary>断开时唤醒所有等待者（TXACK 不会再到达）。</summary>
            public void FailPendingAcks()
            {
                lock (_pendingAckLock)
                {
                    foreach (var ack in _pendingAcks)
                        ack.Tcs.TrySetResult(false);
                    _pendingAcks.Clear();
                }
            }
        }

        /// <summary>最近投递帧（错误帧上下文取证用）。</summary>
        private readonly struct RecentFrameEntry
        {
            public RecentFrameEntry(int id, int flags, long ts)
            {
                Id = id;
                Flags = flags;
                Ts = ts;
            }

            public readonly int Id;
            public readonly int Flags;
            public readonly long Ts;
        }

        /// <summary>WaitForAck 等待中的一笔发送（TXACK 回送匹配用）。</summary>
        private sealed class PendingAck        {
            public required uint Id { get; init; }
            public required bool IsExtended { get; init; }
            public required byte[] Data { get; init; }
            public required int Dlc { get; init; }
            public TaskCompletionSource<bool> Tcs { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private readonly Dictionary<int, ChannelRuntime> _channels = new();

        /// <summary>
        /// 每通道监控计数（仅统计与 UI 提示，不做自动恢复）。
        /// 错误帧计数：canBusStatistics.errFrame 差分累加（硬件统计，覆盖自身发送未获
        /// ACK 产生的错误帧——canRead 路径无此事件，见 AsyncGetErrorFrameCount）。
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
        /// canlib.h L4502-4507：request 与 canGetBusStatistics 之间数据可用时间未定义，
        /// 官方建议“按固定频率 request，并在下一轮按相同频率 get”。本采样器据此错位一轮：
        /// 本轮读取上一轮 request 的快照，随后立即发起下一轮 request。
        /// 同一轮询周期内总线负载与错误帧计数共享同一份快照。
        /// </summary>
        private sealed class BusStatsSampler
        {
            public readonly object Sync = new();
            public long LastAttemptTicks;                   // 上次采样尝试时刻（Stopwatch 时钟，用于 1s 去重）
            public Canlib.canBusStatistics? Last;           // 上次成功采样快照（锁内读写）
            public bool StatsRequestPending;                // 已发起 request，等待下一轮 get
            public bool TxErrLatched;                       // 上次 canReadStatus 的 canSTAT_TXERR 位（上升沿计数用）
            public long LastInfoLogTicks;                   // 上次 Info 采样日志时刻（诊断 errFrame 是否冻结）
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
        // 官方 Bus Errors 指南明确：并非所有 CAN 控制器都开放错误计数器，CANlib 可能
        // 返回推算值（educated guess），且没有 API 能区分真假。因此本适配层把
        // TEC/REC 仅当作“驱动返回值”展示，不得据此推断错误来源或本节点是否发送失败。
        [DllImport("canlib32.dll", EntryPoint = "canReadErrorCounters")]
        private static extern int canReadErrorCountersNative(int handle, out int txErr, out int rxErr, out int overErr);

        // ── 原生 canIOCTL_GET_EVENTHANDLE 直通（P/Invoke）──
        // buf 需接收一个 HANDLE（指针宽度），不能复用上面 4 字节 ref int 的直通签名。
        // 官方文档：该句柄只能传给 WaitForXXX，不得自行 Set/Reset，也不得 CloseHandle。
        [DllImport("canlib32.dll", EntryPoint = "canIoCtl")]
        private static extern int canIoCtlGetEventHandleNative(int handle, uint func, out IntPtr buf, uint buflen);

        // ── 驱动 RX 事件句柄的直接等待（事件句柄接收模式）──
        // 等待线程只阻塞在 WaitForSingleObject，驱动高优先级线程不进入托管代码。
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

        private static readonly uint CanIoctlGetEventHandle = (uint)Canlib.canIOCTL_GET_EVENTHANDLE;
        private const uint WaitObject0 = 0x00000000;
        private const uint WaitTimeout = 0x00000102;
        /// <summary>事件等待线程单次阻塞上限：用于周期性检查取消，保证 Stop/Close 能及时退出。</summary>
        private const int RxEventWaitTimeoutMs = 100;
        /// <summary>停止事件等待线程时的 Join 上限。</summary>
        private const int RxEventThreadJoinTimeoutMs = 1000;

        /// <summary>DLC=0 时用于原生封送的非空缓冲（避免空数组指针语义差异）。</summary>
        private static readonly byte[] s_emptyTxBuffer = new byte[1];

        /// <summary>WaitForAck 降级告警只记一次。</summary>
        private int _ackFallbackLogged;

        // canIOCTL_SET_ERROR_FRAMES_REPORTING（canlib.h L2984，包装层未封装此成员）：
        // 仅控制"接收到的错误帧"是否进入 canRead 队列（canMSG_ERROR_FRAME），且官方
        // 默认已开启。注意：自身发送未获 ACK 不产生 canRead 错误帧事件（canMSGERR_*
        // 无 ACK 子类型）——错误帧计数信号源是 canBusStatistics.errFrame，见
        // AsyncGetErrorFrameCount。此处显式设置仅排除设备/驱动版本差异。
        private static readonly uint CANIOCTL_SET_ERROR_FRAMES_REPORTING =
            (uint)Canlib.canIOCTL_SET_ERROR_FRAMES_REPORTING;

        // canIOCTL_SET_TXACK：开启后已发送帧会带 canMSG_TXACK 标志回送到 canRead 队列，
        // 用于获取真实发送时刻。常量必须取自包装层：历史硬编码 4 是早期头文件编号，
        // 当前 canlib 为 7，错误编号会被驱动以 canERR_PARAM(-1) 拒绝。
        private static readonly uint CANIOCTL_SET_TXACK = (uint)Canlib.canIOCTL_SET_TXACK;

        // canIOCTL_SET_RX_QUEUE_SIZE（canlib.h L2896-L2904）：设置当前句柄接收缓冲的报文条数。
        // 文档要求必须在通道 on bus 之前调用；本服务 1ms 轮询/批量读 64 帧，默认队列在
        // 高负载或 CAN FD 突发时更容易溢出（canMSGERR_OVERRUN 会被当作错误帧丢弃）。
        // 2048 与官方样例 CSdumpall 一致；每通道占用约 2048×单帧缓冲，成本可接受。
        private static readonly uint CANIOCTL_SET_RX_QUEUE_SIZE =
            (uint)Canlib.canIOCTL_SET_RX_QUEUE_SIZE;
        private const int RxQueueSizeMessages = 2048;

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

        // ── Kvaser Time Domain：保证多通道/多设备共享同一时基 ──
        // 依据 canlib《Time Measurement》：time domain 用于把一组设备归入公共时间；
        // 创建域并加入句柄后需调用 kvTimeDomainResetTime。这样 CanTimestampMapper 的
        // “单锚点 + 同时基”假设才成立（跨设备是否持续同步取决于 MagiSync 硬件）。
        private readonly object _timeDomainLock = new();
        private object? _timeDomain;
        private int _timeDomainMembers;

        // Time Domain 原生入口注入点（单测用；生产为 CANlib 原生实现）。
        private Func<object?> _timeDomainCreate = static () =>
        {
            var status = Canlib.kvTimeDomainCreate(out var domain);
            return status == Canlib.canStatus.canOK ? domain : null;
        };
        private Func<object, int, Canlib.canStatus> _timeDomainAdd =
            static (domain, handle) => Canlib.kvTimeDomainAddHandle(domain, handle);
        private Func<object, int, Canlib.canStatus> _timeDomainRemove =
            static (domain, handle) => Canlib.kvTimeDomainRemoveHandle(domain, handle);
        private Func<object, Canlib.canStatus> _timeDomainReset =
            static domain => Canlib.kvTimeDomainResetTime(domain);
        private Func<object, Canlib.canStatus> _timeDomainDelete =
            static domain => Canlib.kvTimeDomainDelete(domain);

        // 总线统计原生入口注入点（单测用）。canlib.h L4502-4507：request 后数据可用时间未定义。
        private Func<int, Canlib.canStatus> _requestBusStatistics =
            static handle => Canlib.canRequestBusStatistics(handle);
        private Func<int, (Canlib.canStatus Status, Canlib.canBusStatistics? Stats)> _readBusStatistics =
            static handle =>
            {
                var status = Canlib.canGetBusStatistics(handle, out var stats);
                return (status, stats);
            };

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
        /// canEnumHardwareEx 注入点（单测用；生产恒为 CANlib 原生入口）。
        /// 该 API 会重建通道表且不影响已打开句柄，是热插拔重扫描的官方推荐入口。
        /// </summary>
        private Func<Canlib.canStatus> _enumHardware = () => Canlib.canEnumHardwareEx(out _);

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

        protected override async Task<bool> AsyncConnectHardware(CanChannelConfig config, CancellationToken ct)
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
                // CAN FD 模式需要在打开通道时就指定标志。
                // 不带 canOPEN_ACCEPT_VIRTUAL：物理通道不可用时必须显式失败，
                // 避免静默回落到同号虚拟通道（虚拟路径与物理路径的时基/队列语义不同）。
                int flags = 0;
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

                    // 设置仲裁域波特率。
                    // 预置常量由库补全 tseg/sjw/noSamp（canlib.h L551-560，传 0 即“用默认”）；
                    // 裸 bps 时库不提供任何默认值（canlib.h L554-556），必须传完整时序，
                    // 否则全 0 会触发 canERR_PARAM。
                    var arb = ResolveClassicBusParams(config);
                    var status = RunNative(() => Canlib.canSetBusParams(
                        handle, arb.Freq, arb.Tseg1, arb.Tseg2, arb.Sjw, arb.NoSamp));
                    if (status != Canlib.canStatus.canOK)
                        throw new CanServiceException($"SetBusParams failed: {status}",
                            errorCode: (int)status,
                            hardwareType: "Kvaser",
                            domain: CanErrorDomain.Kvaser);

                    // CAN FD 设置数据域波特率
                    if (config.IsCanFdEnabled)
                    {
                        var fd = ResolveFdDataBusParams(config);
                        bool tdcApplied = false;

                        // TDC 需要 canSetBusParamsFdTq + arbitration.prescaler<=2 才真正生效
                        // （canlib.h L620）；Kvaser 不会“自动处理”。
                        if (config.FdBitTiming != null && config.FdBitTiming.Tdc)
                            tdcApplied = TryApplyFdTimingWithTdc(handle, config);

                        if (!tdcApplied)
                        {
                            status = RunNative(() => Canlib.canSetBusParamsFd(
                                handle, fd.Freq, fd.Tseg1, fd.Tseg2, fd.Sjw));
                            if (status != Canlib.canStatus.canOK)
                                throw new CanServiceException($"SetBusParamsFd failed: {status}",
                                    errorCode: (int)status,
                                    hardwareType: "Kvaser",
                                    domain: CanErrorDomain.Kvaser);
                        }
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

                    // 接收队列大小（canIOCTL_SET_RX_QUEUE_SIZE，必须在 canBusOn 之前）：
                    // 官方样例使用 2048 条；放大缓冲以覆盖 1ms 轮询间隔内的高负载/FD 突发，
                    // 降低驱动侧溢出（溢出帧进入 canRead 时会被当作错误帧丢弃）。
                    // 失败仅告警不阻断连接（仅影响突发承载能力）。
                    int rxQueueArg = RxQueueSizeMessages;
                    var rxQueueResult = canIoCtlNative(
                        handle, CANIOCTL_SET_RX_QUEUE_SIZE, ref rxQueueArg, sizeof(int));
                    if (rxQueueResult != (int)Canlib.canStatus.canOK)
                        _log?.Warn($"[Kvaser] 通道 {config.ChannelNumber} 设置接收队列大小失败: {rxQueueResult}（高负载下可能溢出）");

                    // 显式开启驱动层错误帧上报（canIOCTL_SET_ERROR_FRAMES_REPORTING，arg=1）：
                    // 仅影响"接收到的错误帧"进入 canRead 队列（用于接收侧异常告警日志），
                    // 官方默认即开启，此处经原生 P/Invoke 显式设置以排除设备/驱动版本差异。
                    // 注意：RX ACK Error 计数的信号源是 canBusStatistics.errFrame 差分
                    // （自身发送未获 ACK 无 canRead 事件），见 AsyncGetErrorFrameCount。
                    // 失败仅告警不阻断连接（不影响收发主流程）。
                    int errFramesArg = 1;
                    var errFramesResult = canIoCtlNative(
                        handle, CANIOCTL_SET_ERROR_FRAMES_REPORTING, ref errFramesArg, sizeof(int));
                    if (errFramesResult != (int)Canlib.canStatus.canOK)
                        _log?.Warn($"[Kvaser] 通道 {config.ChannelNumber} 开启错误帧事件上报失败: {errFramesResult}"
                            + "（统计 errFrame 仍可用，但不会产生错误帧条目/Last Bus Error 事件）");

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
                        TimerScaleUs = timerScaleUs,
                        // TXACK 同时用于 UI 发送回显与 WaitForAck 确认；开启失败则 WaitForAck 降级 Queued。
                        TxAckEnabled = txackResult == (int)Canlib.canStatus.canOK,
                        // 上报开关失败：统计计数仍可用，但不会产生错误帧条目/Last Bus Error 事件。
                        ErrorFrameReportingSuppressed = errFramesResult != (int)Canlib.canStatus.canOK
                    };
                    int ch = config.ChannelNumber;
                    lock (_channels)
                    {
                        _channels[ch] = rt;
                        _channelCounters[ch] = new CanChannelCounters();
                        _busStatsSamplers[ch] = new BusStatsSampler();
                    }

                    // 统一时间基：加入失败仅告警，不阻断连接（时间戳质量降级）。
                    JoinTimeDomain(rt, ch);

                    // 立即发起首轮总线统计 request：采样为“本轮取上轮、随后发下轮”的错位模式，
                    // 提前发起可让连接后的第一次 UI 轮询直接读到有效快照。
                    SampleBusStatistics(ch, force: true);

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
        /// 把通道加入服务级 Kvaser Time Domain，并在成员变化后重置域时间。
        /// 官方《Time Measurement》：time domain 将一组设备归入公共时间，加入句柄后应调用
        /// kvTimeDomainResetTime；跨设备持续同步依赖 MagiSync 硬件。
        /// </summary>
        private void JoinTimeDomain(ChannelRuntime rt, int channel)
        {
            lock (_timeDomainLock)
            {
                try
                {
                    if (_timeDomain == null)
                    {
                        var domain = RunNative(() => _timeDomainCreate());
                        if (domain == null)
                        {
                            _log?.Warn($"[Kvaser] Ch{channel} 创建 Time Domain 失败，跨设备时间戳可能无法对齐");
                            return;
                        }
                        _timeDomain = domain;
                    }

                    var added = RunNative(() => _timeDomainAdd(_timeDomain!, rt.Handle));
                    if (added != Canlib.canStatus.canOK)
                    {
                        _log?.Warn($"[Kvaser] Ch{channel} 加入 Time Domain 失败: {added}");
                        return;
                    }

                    rt.InTimeDomain = true;
                    _timeDomainMembers++;

                    var reset = RunNative(() => _timeDomainReset(_timeDomain!));
                    if (reset != Canlib.canStatus.canOK)
                        _log?.Warn($"[Kvaser] Ch{channel} 重置 Time Domain 时间失败: {reset}");

                    // 时间基被统一/重置：清空共享锚点，下一帧按新时基重建，避免时间戳跳变。
                    _timestamps.Reset();
                }
                catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
                {
                    _log?.Warn($"[Kvaser] Ch{channel} Time Domain 配置异常: {ex.Message}");
                }
            }
        }

        /// <summary>把通道移出 Time Domain；最后一名成员移出后删除域。</summary>
        private void LeaveTimeDomain(ChannelRuntime rt, int channel)
        {
            if (!rt.InTimeDomain) return;

            lock (_timeDomainLock)
            {
                rt.InTimeDomain = false;
                if (_timeDomain != null)
                {
                    try
                    {
                        var removed = RunNative(() => _timeDomainRemove(_timeDomain!, rt.Handle));
                        if (removed != Canlib.canStatus.canOK)
                            _log?.Warn($"[Kvaser] Ch{channel} 移出 Time Domain 失败: {removed}");
                    }
                    catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
                    {
                        _log?.Warn($"[Kvaser] Ch{channel} 移出 Time Domain 异常: {ex.Message}");
                    }
                }

                _timeDomainMembers = Math.Max(0, _timeDomainMembers - 1);
                if (_timeDomainMembers == 0)
                    DeleteTimeDomainLocked();
            }
        }

        /// <summary>删除 Time Domain（调用方必须持有 <see cref="_timeDomainLock"/>）。</summary>
        private void DeleteTimeDomainLocked()
        {
            if (_timeDomain == null) return;

            try
            {
                var deleted = RunNative(() => _timeDomainDelete(_timeDomain!));
                if (deleted != Canlib.canStatus.canOK)
                    _log?.Warn($"[Kvaser] 删除 Time Domain 失败: {deleted}");
            }
            catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
            {
                _log?.Warn($"[Kvaser] 删除 Time Domain 异常: {ex.Message}");
            }
            finally
            {
                _timeDomain = null;
                _timeDomainMembers = 0;
            }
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
        public Task<bool> AsyncTryRestartBus(int channel, CancellationToken ct = default)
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

        protected override Task AsyncDisconnectHardware(int channel, CancellationToken ct)
            => AsyncDisconnectHardwareTracked(channel, null, ct);

        protected override async Task AsyncDisconnectHardwareTracked(int channel, Action<CanCloseStage>? report, CancellationToken ct)
        {
            ChannelRuntime? rt;
            lock (_channels)
            {
                if (!_channels.TryGetValue(channel, out rt))
                    return;
            }

            // 断开后 TXACK 不会再到达，立即唤醒仍在等待总线确认的发送方。
            rt.FailPendingAcks();

            // 超时只能停止观察；持有原生租约期间绝不并发执行 canBusOff/canClose。
            var drained = rt.Calls.AsyncClose();
            rt.Cts?.Cancel();
            var stage = CanCloseStage.DrainingNativeCalls;
            async Task AsyncObserve(Task task)
            {
                if (report == null) await task.WaitAsync(_receiveExitTimeout, CancellationToken.None).ConfigureAwait(false);
                else await task.ConfigureAwait(false);
            }
            try
            {
                report?.Invoke(stage);
                await AsyncObserve(drained).ConfigureAwait(false);
                stage = CanCloseStage.WaitingForReceiveExit;
                report?.Invoke(stage);
                await AsyncObserve(AsyncWaitReceiveExit(rt)).ConfigureAwait(false);
                stage = CanCloseStage.DisconnectingDriver;
                report?.Invoke(stage);
                await AsyncObserve(GetOrStartCloseTask(rt, channel, report)).ConfigureAwait(false);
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
                // 必须在句柄仍有效时移出时间域；最后一名成员移出后删除域。
                LeaveTimeDomain(rt, channel);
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

        private async Task AsyncWaitReceiveExit(ChannelRuntime rt)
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
            // 事件句柄模式：必须在注销/关闭句柄之前停止等待线程，避免句柄销毁后仍有 WaitForSingleObject 挂起。
            StopRxEventWait(rt, $"close ch{channel}");

            if (rt.NotifyCallback != null)
            {
                // 官方示例注销时使用与注册相同的 notifyFlags。
                int unregisterCode = -1;
                try
                {
                    unregisterCode = SetNotifyCallbackNative(rt.Handle, null, IntPtr.Zero, CanNotifyRx);
                    if (unregisterCode != 0)
                        _log?.Warn($"[Kvaser] Ch{channel} 注销 RX 返回 {unregisterCode}，继续关闭句柄");
                }
                catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
                {
                    _log?.Warn($"[Kvaser] Ch{channel} 注销 RX 异常: {ex.Message}，继续关闭句柄");
                }

                // 驱动不保证注销返回时回调线程已静默：等待在途回调退出；
                // 未确认（注销失败或仍有余量）时保留委托与信号量，避免原生线程回调到已回收对象。
                if (unregisterCode != 0 || !WaitForCallbacksQuiescent(rt))
                {
                    rt.CallbackMustBeRetained = true;
                    _log?.Warn($"[Kvaser] Ch{channel} 注销 RX 后仍有在途回调 " +
                               $"{Interlocked.Read(ref rt.InFlightCallbacks)} 个，保留回调对象防止悬空");
                }
            }
            TryCleanup("canBusOff", () => (int)_busOff(rt.Handle));
            report?.Invoke(CanCloseStage.ClosingHandle);
            var status = _closeHandle(rt.Handle);
            if (status == Canlib.canStatus.canERR_INVHANDLE)
                _log?.Warn($"[Kvaser] Ch{channel} 句柄 {rt.Handle} 已失效 ({status})");
            else if (status != Canlib.canStatus.canOK)
                throw new CanServiceException($"[Kvaser] Ch{channel} canClose({rt.Handle}) 未确认: {status}",
                    (int)status, "Kvaser", CanErrorDomain.Kvaser);
        }

        /// <summary>
        /// 注销回调后等待驱动侧在途回调归零（有界自旋）。
        /// 返回 false 表示超时仍有回调在执行，调用方必须保留委托对象。
        /// </summary>
        private static bool WaitForCallbacksQuiescent(ChannelRuntime rt)
        {
            long deadline = Stopwatch.GetTimestamp()
                + (long)(CallbackQuiesceTimeoutMs / 1000.0 * Stopwatch.Frequency);
            while (Interlocked.Read(ref rt.InFlightCallbacks) > 0)
            {
                if (Stopwatch.GetTimestamp() >= deadline)
                    return false;
                Thread.Sleep(1);
            }
            return true;
        }

        private static void ReleaseRuntime(ChannelRuntime rt)
        {
            if (rt.CallbackMustBeRetained)
            {
                // 驱动可能仍持有回调函数指针：委托与信号量保活到进程退出，不释放、不 Dispose。
                var callback = rt.NotifyCallback;
                if (callback != null)
                {
                    lock (_retiredRxCallbacksLock)
                        RetiredRxCallbacks.Add((callback, rt.RxSignal!));
                    rt.NotifyCallback = null;
                    rt.RxSignal = null;
                }
            }
            else
            {
                GC.KeepAlive(rt.NotifyCallback);
                rt.NotifyCallback = null;
                rt.RxSignal?.Dispose();
            }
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

                    // 仅真正的错误帧其 id/DLC/data 未定义，需要清空数据；
                    // NERR / canMSGERR_*（含 overrun）是附带在普通消息上的标志，数据仍然有效。
                    bool isErrorFrame = (flags & (int)Canlib.canMSG_ERROR_FRAME) != 0;
                    bool isCanFd = (flags & (int)Canlib.canFDMSG_FDF) != 0;
                    bool isRtr = (flags & (int)Canlib.canMSG_RTR) != 0;

                    int effectiveDlc = dlc;
                    byte[] data;

                    if (isErrorFrame || isRtr || dlc < 0 || dlc > buffer.Length)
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
        /// 计算相邻两帧硬件时间戳的有符号差值（tick，正数=前进，负数=回退）。
        /// <para>
        /// 先按 64 位比较前后值，避免"单次前进超过 2^31 tick"被 32 位有符号差值误判为回退
        /// （10µs 刻度下 2^31 tick 仅约 5.96 小时，实测虚拟驱动会发生这种跳变）；
        /// 仅当新值确实小于基准时，才按 32 位回绕规则区分"计数器回绕"与"真回退"。
        /// </para>
        /// </summary>
        internal static long ComputeTimestampDeltaTicks(long timestamp, long previous)
        {
            if (timestamp >= previous)
                return timestamp - previous;

            // 新值小于基准：无符号 32 位差值落在高半区视为回退，落在低半区视为计数器回绕。
            uint wrapDelta = unchecked((uint)timestamp - (uint)previous);
            return wrapDelta < 0x80000000u
                ? wrapDelta
                : -(long)((uint)previous - (uint)timestamp);
        }

        /// <summary>时间戳跳变分类结果，供接收循环决定是否修正、重锚与计数。</summary>
        internal readonly record struct TimestampJumpVerdict(
            bool CorrectToArrival,
            bool ResetMapperAnchor,
            bool WrapSuspect,
            bool GapSuspect);

        /// <summary>
        /// 分类硬件时间戳跳变（<paramref name="deltaTicks"/> 正=前进、负=回退）：
        /// <list type="bullet">
        /// <item>回退幅度 ≥ 2³¹ 计数：与"回绕 + 长间隔"不可区分，按回绕处理并重锚；</item>
        /// <item>回退 &gt; 1 秒：按回退用到达时刻修正；≥60 秒视为时基重置，重置映射锚点；</item>
        /// <item>前跳 &gt; 1 小时：疑似回绕/长间隔，不修正，仅记录。</item>
        /// </list>
        /// </summary>
        internal static TimestampJumpVerdict ClassifyTimestampJump(long deltaTicks, int tickScaleUs)
        {
            const long HalfRangeTicks = 0x80000000L;   // 32 位回绕半区（10µs 刻度约 5.96h）
            const long RegressionThresholdUs = 1_000_000L;
            const long ResetAnchorThresholdUs = 60_000_000L;
            const long GapThresholdUs = 3_600_000_000L;

            long deltaUs = deltaTicks * (tickScaleUs > 0 ? tickScaleUs : 1);
            if (deltaTicks <= -HalfRangeTicks)
                return new TimestampJumpVerdict(true, true, true, false);
            if (deltaUs < -RegressionThresholdUs)
                return new TimestampJumpVerdict(true, deltaUs <= -ResetAnchorThresholdUs, false, false);
            if (deltaUs > GapThresholdUs)
                return new TimestampJumpVerdict(false, false, false, true);
            return default;
        }

        /// <summary>
        /// P1-3：启用 RX 唤醒。按 <c>ALLINONE_KVASER_RX_MODE</c> 选择：
        /// <c>event</c>（默认，驱动事件句柄 + WaitForSingleObject，驱动线程不进入托管代码）、
        /// <c>callback</c>（kvSetNotifyCallback）、<c>poll</c>（1ms 轮询，兼容旧开关）。
        /// 成功返回 true；失败/单测注入时返回 false 并回退轮询。
        /// </summary>
        private bool TryEnableRxNotify(int channel, ChannelRuntime rt)
        {
            if (_frameReader != null)
                return false; // 单测脚本帧源没有真实事件，保持轮询路径

            if (rt.RxEventThread is { IsAlive: true })
                return true; // 同一句柄重复 StartReceive：复用已有等待线程

            string mode = CanDiagnosticsOptions.KvaserRxNotifyDisabled
                ? CanDiagnosticsOptions.KvaserRxModePoll
                : CanDiagnosticsOptions.KvaserRxMode;

            if (mode == CanDiagnosticsOptions.KvaserRxModePoll)
            {
                _log?.Info($"[Kvaser] 通道 {channel} RX 唤醒模式=轮询（1ms），未注册驱动事件");
                return false;
            }

            if (mode != CanDiagnosticsOptions.KvaserRxModeCallback && TryEnableRxEventWait(channel, rt))
                return true;

            return TryEnableRxCallback(channel, rt);
        }

        /// <summary>
        /// 事件句柄模式：<c>canIOCTL_GET_EVENTHANDLE</c> 取得驱动事件，
        /// 专用后台线程阻塞等待后释放信号量（驱动高优先级线程不进入托管代码）。
        /// </summary>
        private bool TryEnableRxEventWait(int channel, ChannelRuntime rt)
        {
            IntPtr evt = IntPtr.Zero;
            try
            {
                int code = RunNative(channel, () =>
                {
                    int rc = canIoCtlGetEventHandleNative(
                        rt.Handle, CanIoctlGetEventHandle, out IntPtr handle, (uint)IntPtr.Size);
                    evt = handle;
                    return rc;
                });

                if (code != 0 || evt == IntPtr.Zero)
                {
                    _log?.Warn($"[Kvaser] 通道 {channel} 获取 RX 事件句柄失败(code={code}, handle=0x{evt:X})，回退回调模式");
                    return false;
                }
            }
            catch (EntryPointNotFoundException)
            {
                _log?.Warn($"[Kvaser] canIOCTL_GET_EVENTHANDLE 不可用，通道 {channel} 回退回调模式");
                return false;
            }
            catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
            {
                _log?.Warn($"[Kvaser] 通道 {channel} 获取 RX 事件句柄异常: {ex.Message}，回退回调模式");
                return false;
            }

            var signal = new SemaphoreSlim(0, 1);
            var cts = new CancellationTokenSource();
            var thread = new Thread(() =>
            {
                try
                {
                    while (!cts.IsCancellationRequested)
                    {
                        uint waitResult = WaitForSingleObject(evt, RxEventWaitTimeoutMs);
                        if (cts.IsCancellationRequested)
                            break;

                        if (waitResult == WaitObject0)
                        {
                            try { signal.Release(); }
                            catch (SemaphoreFullException) { /* 已有未消费唤醒，合并即可 */ }
                            catch (ObjectDisposedException) { break; }
                        }
                        else if (waitResult != WaitTimeout)
                        {
                            // WAIT_FAILED / WAIT_ABANDONED：句柄失效，事件不再可用。
                            _log?.Warn($"[Kvaser] 通道 {channel} RX 事件等待返回 0x{waitResult:X}，等待线程退出");
                            break;
                        }
                    }
                }
                catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
                {
                    _log?.Warn($"[Kvaser] 通道 {channel} RX 事件等待线程异常退出: {ex.Message}");
                }
            })
            {
                IsBackground = true,
                Name = $"KvaserRxEvent{channel}",
            };

            rt.RxEventHandle = evt;
            rt.RxEventCts = cts;
            rt.RxEventThread = thread;
            rt.RxSignal = signal;
            rt.EventDriven = true;

            thread.Start();
            _log?.Info($"[Kvaser] 通道 {channel} RX 唤醒模式=事件句柄（canIOCTL_GET_EVENTHANDLE + WaitForSingleObject）");
            return true;
        }

        /// <summary>停止事件句柄等待线程（关闭句柄前必须调用，句柄销毁后不得再等待）。</summary>
        private void StopRxEventWait(ChannelRuntime rt, string reason)
        {
            var thread = rt.RxEventThread;
            var cts = rt.RxEventCts;
            if (thread == null && cts == null)
                return;

            try { cts?.Cancel(); }
            catch (ObjectDisposedException) { }

            if (thread != null && thread.IsAlive)
            {
                try
                {
                    if (!thread.Join(RxEventThreadJoinTimeoutMs))
                    {
                        _log?.Warn($"[Kvaser] RX 事件等待线程未在 {RxEventThreadJoinTimeoutMs}ms 内退出（{reason}），" +
                                   "继续关闭存在句柄失效风险");
                    }
                }
                catch (ThreadStateException) { }
            }

            rt.RxEventThread = null;
            rt.RxEventCts = null;
            rt.RxEventHandle = IntPtr.Zero;
        }

        /// <summary>回调模式：kvSetNotifyCallback 注册托管回调，回调只释放信号量。</summary>
        private bool TryEnableRxCallback(int channel, ChannelRuntime rt)
        {
            var signal = new SemaphoreSlim(0, 1);
            CanNotifyDelegate callback = (_, __, ___) =>
            {
                // 统计在途回调数：关闭时先注销再等待归零，未归零则永久保活委托。
                Interlocked.Increment(ref rt.InFlightCallbacks);
                try
                {
                    try { signal.Release(); }
                    catch (SemaphoreFullException) { /* 已有未消费唤醒，合并即可 */ }
                    catch (ObjectDisposedException) { /* 通道关闭与回调竞态 */ }
                }
                finally
                {
                    Interlocked.Decrement(ref rt.InFlightCallbacks);
                }
            };

            try
            {
                int status = RunNative(channel, () => SetNotifyCallbackNative(rt.Handle, callback, IntPtr.Zero, CanNotifyRx));
                if (status == 0)
                {
                    rt.RxSignal = signal;
                    rt.NotifyCallback = callback;
                    rt.EventDriven = true;
                    return true;
                }

                _log?.Warn($"[Kvaser] 通道 {channel} kvSetNotifyCallback 失败({status})，回退 1ms 轮询");
            }
            catch (EntryPointNotFoundException)
            {
                _log?.Warn($"[Kvaser] kvSetNotifyCallback 不可用，通道 {channel} 回退 1ms 轮询");
            }
            catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
            {
                _log?.Debug($"[Kvaser] 通道 {channel} 注册 RX 事件异常: {ex.Message}");
            }

            signal.Dispose();
            return false;
        }

        protected override Task AsyncStartReceiveHardware(int channel, CancellationToken ct)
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
                                bool hasMessageError = (flags & MessageErrorFlagsMask) != 0;
                                bool isTx = (flags & (int)Canlib.canMSG_TXACK) != 0;
                                bool isCanFd = (flags & (int)Canlib.canFDMSG_FDF) != 0;
                                bool isRtr = (flags & (int)Canlib.canMSG_RTR) != 0;
                                bool isExt = (flags & (int)Canlib.canMSG_EXT) != 0;
                                bool brs = (flags & (int)Canlib.canFDMSG_BRS) != 0;

                                // RTR 仅适用于经典 CAN：FD 帧携带 RTR 标志在物理层不可能成立，
                                // 实测同族异常条目 flags=0xF64C9（含未定义 FD 位 + RTR + TXRQ/TXACK）时
                                // 硬件 errFrame/TEC/REC 均无变化，属于驱动异常条目而非总线错误。
                                // 因此只计数丢弃并记录原始字段，不再上报为 BusError（避免虚增 UI 错误事件）。
                                if (!isErrorFrame && isRtr && isCanFd)
                                {
                                    long badMsg = Interlocked.Increment(ref rt.MalformedMessages);
                                    if (badMsg == 1 || badMsg % 64 == 0)
                                    {
                                        _log?.Warn($"[Kvaser] 通道 {channel} 丢弃 RTR+CAN FD 非法条目（第 {badMsg} 条）" +
                                                   $" | flags=0x{flags:X} id=0x{id:X} dlc={dlc} ts={timestamp}");
                                    }
                                    continue;
                                }

                                // 字段一致性 + 时间戳有效性校验（仅普通消息；错误帧的 id/DLC/data 官方定义为未定义，不校验）：
                                // 实测驱动在错误/状态场景会返回自相矛盾的条目（STD/EXT 都不置位或同时置位、
                                // RTR+FD 并存、TXRQ 无 TXACK、id 超出格式上限、硬件时间戳为 0 等）。
                                // 这类条目既不是有效报文，也不能作为 NERR/溢出等错误事件的证据，必须直接忽略并采样告警。
                                // 关键实测样本：flags=0x0 id=0x0 dlc=0 ts=126（无 STD/EXT），旧校验未要求格式位，
                                // 该条目曾被当作 0x000 报文投递。
                                // 时间戳回退（>1s）与字段校验不同：条目字段完全合法（实测 flags=0x30002 id=0x5FF dlc=64），
                                // 只是驱动计数瞬间回跳，属于真实帧的时间戳缺陷，改为“用到达时刻修正后投递”，不丢数据。
                                bool useArrivalTime = false;
                                if (!isErrorFrame)
                                {
                                    long prevTs = Interlocked.Read(ref rt.LastMessageTimestampTicks);
                                    bool invalidTs = timestamp <= 0;
                                    bool implausible = !IsPlausibleMessage(flags, id);

                                    if (implausible || invalidTs)
                                    {
                                        long badMsg = Interlocked.Increment(ref rt.MalformedMessages);
                                        if (invalidTs)
                                            Interlocked.Increment(ref rt.InvalidTimestampMessages);
                                        if (badMsg == 1 || badMsg % 64 == 0)
                                        {
                                            _log?.Warn($"[Kvaser] 通道 {channel} 丢弃异常普通消息条目（第 {badMsg} 条）" +
                                                       $" | flags=0x{flags:X} id=0x{id:X} dlc={dlc} ts={timestamp} prev={prevTs}");
                                        }
                                        continue;
                                    }

                                    // 时间戳前跳/回退判定：
                                    //  • 64 位比较前后值，避免"单次前进 > 2^31 tick"被误判为回退；
                                    //  • 真回退时重锚基准，驱动计数可能已切到新时间基——继续冻结旧基准
                                    //    会让后续所有帧被永久判为回退（实测长会话中持续数小时）。
                                    long deltaTicks = prevTs > 0
                                        ? ComputeTimestampDeltaTicks(timestamp, prevTs)
                                        : 0;
                                    var jump = ClassifyTimestampJump(deltaTicks, rt.TimerScaleUs);
                                    if (jump.CorrectToArrival)
                                    {
                                        useArrivalTime = true;
                                        Interlocked.Exchange(ref rt.LastMessageTimestampTicks, timestamp);
                                        if (jump.WrapSuspect)
                                            Interlocked.Increment(ref rt.TimestampWrapSuspects);
                                        else
                                            Interlocked.Increment(ref rt.TimestampCorrections);
                                        // 幅度 ≥60 秒的回退或回绕半区跳变：驱动时基已不连续（含休眠唤醒、驱动重置），
                                        // 重置映射锚点，让后续帧以当前时刻重新折算，避免整段时间永久偏移。
                                        if (jump.ResetMapperAnchor)
                                            _timestamps.Reset();

                                        // 告警限频：每 10 秒最多一条（原按每 64 条输出，跳变期间仍会刷屏）。
                                        long warnNowTicks = Stopwatch.GetTimestamp();
                                        bool warnDue = rt.LastTimestampWarnTicks == 0
                                            || (warnNowTicks - rt.LastTimestampWarnTicks) * 1000.0 / Stopwatch.Frequency >= 10_000;
                                        if (warnDue)
                                        {
                                            rt.LastTimestampWarnTicks = warnNowTicks;
                                            string what = jump.WrapSuspect
                                                ? $"时间戳跳变 {deltaTicks * rt.TimerScaleUs}us 超出 32 位回绕半区，按回绕处理并重锚"
                                                : $"时间戳回退 {deltaTicks * rt.TimerScaleUs}us，已用到达时刻修正并投递";
                                            _log?.Warn($"[Kvaser] 通道 {channel} {what}" +
                                                       $"（修正累计 {Interlocked.Read(ref rt.TimestampCorrections)}" +
                                                       $" / 回绕疑似 {Interlocked.Read(ref rt.TimestampWrapSuspects)}）" +
                                                       $" | flags=0x{flags:X} id=0x{id:X} dlc={dlc} ts={timestamp} prev={prevTs}");
                                        }
                                    }
                                    else
                                    {
                                        if (jump.GapSuspect)
                                        {
                                            long gaps = Interlocked.Increment(ref rt.TimestampGapSuspects);
                                            long gapNow = Stopwatch.GetTimestamp();
                                            bool gapDue = rt.LastTimestampWarnTicks == 0
                                                || (gapNow - rt.LastTimestampWarnTicks) * 1000.0 / Stopwatch.Frequency >= 10_000;
                                            if (gapDue)
                                            {
                                                rt.LastTimestampWarnTicks = gapNow;
                                                _log?.Info($"[Kvaser] 通道 {channel} 时间戳前跳 {deltaTicks * rt.TimerScaleUs}us（>1h，疑似回绕或长间隔，不修正；累计 {gaps} 条）" +
                                                           $" | flags=0x{flags:X} id=0x{id:X} dlc={dlc} ts={timestamp} prev={prevTs}");
                                            }
                                        }
                                        Interlocked.Exchange(ref rt.LastMessageTimestampTicks, timestamp);
                                    }
                                }

                                // WaitForAck：TXACK 回送即总线确认；在原生临界区之外按 FIFO 匹配唤醒等待者。
                                if (isTx)
                                    rt.CompletePendingAck((uint)id, isExt, receivedData, dlc);

                                // 官方《Bus Errors》：
                                //  • 只有 canMSG_ERROR_FRAME 是“错误帧”，其 id/DLC/data 未定义，必须丢弃；
                                //  • canMSG_NERR 是“该消息期间 NERR 有效”（canstat.h L400），消息本身仍有效；
                                //  • canMSGERR_* 是消息级错误位（HW/SW overrun、stuff/form/crc/bit），
                                //    官方规定 overrun 位附加在“溢出后读到的第一条普通消息”上，同样不能丢帧。
                                if (isErrorFrame)
                                {
                                    // 错误帧条目的 flags 也必须是合法组合：
                                    // 官方《Bus Errors》只保证“ERROR_FRAME 置位、id/DLC/data 未定义”，
                                    // 但 canstat.h 对 canMSG_* / canMSGERR_* 各位的语义有互斥约束。
                                    // 驱动可能返回同时置位 FD/TX 专用位/多个错误类型位的条目；这类组合
                                    // 按位定义不自洽，丢弃并计数（badErrEntry），但不据此推断总线是否
                                    // 发生错误（错误计数器可能是推算值，见官方 Bus Errors 指南）。
                                    if (!IsPlausibleErrorFrame(flags))
                                    {
                                        long bad = Interlocked.Increment(ref rt.MalformedErrorEntries);
                                        if (bad == 1 || bad % 64 == 0)
                                        {
                                            _log?.Warn($"[Kvaser] 通道 {channel} 丢弃字段不自洽的错误帧条目（第 {bad} 条）" +
                                                       $" | flags=0x{flags:X} id=0x{id:X} dlc={dlc} ts={timestamp}");
                                        }
                                        continue;
                                    }

                                    // NERR 锁存跟随实际状态，避免只出现在错误帧上的 NERR 让锁存永远无法复位。
                                    rt.NerrLatched = isNerr;
                                    // 仅告警不再计数：errFrame 差分累加（AsyncGetErrorFrameCount）
                                    // 已覆盖全部错误帧。日志由基类 FireBusError 统一采样
                                    //（首次 + 每 256 次一条 Warn），避免故障总线刷屏。
                                    long seq = Interlocked.Increment(ref rt.ErrorFrameEntriesReported);
                                    if (seq <= 32 || seq % 64 == 0)
                                    {
                                        _log?.Info($"[Kvaser] 通道 {channel} 错误帧条目 #{seq}" +
                                                   $" | flags=0x{flags:X} id=0x{id:X} dlc={dlc} ts={timestamp}");
                                    }
                                    if (seq <= 64 || seq % 64 == 0)
                                    {
                                        DumpRecentFrames(channel, rt, timestamp,
                                            ResolveEventTimestampUs(rt, timestamp), seq);
                                    }
                                    var classified = ClassifyErrorFrame(flags, unchecked((uint)id));
                                    FireBusError(new CanBusError(
                                        channel,
                                        ResolveEventTimestampUs(rt, timestamp),
                                        CanBusErrorKind.ErrorFrame,
                                        unchecked((uint)flags),
                                        classified.Detail,
                                        ErrorFrameKind: classified.Subtype,
                                        IsTransmitError: classified.IsTransmit,
                                        SubtypeInferred: classified.SubtypeInferred,
                                        Snapshot: BuildControllerSnapshot(channel),
                                        RawId: unchecked((uint)id)));
                                    continue;
                                }

                                // NERR：只在上升沿上报一次；NERR 清除后重新武装。不得丢帧。
                                if (isNerr && !rt.NerrLatched)
                                {
                                    rt.NerrLatched = true;
                                    FireBusError(new CanBusError(
                                        channel,
                                        ResolveEventTimestampUs(rt, timestamp),
                                        CanBusErrorKind.ControllerStatus,
                                        unchecked((uint)flags),
                                        "NERR 激活（收发器/线束故障信号）；消息仍按正常帧处理",
                                        Snapshot: BuildControllerSnapshot(channel)));
                                }
                                else if (!isNerr)
                                {
                                    rt.NerrLatched = false;
                                }

                                // 普通消息上的错误位（典型为 overrun）：上报事件，但保留该帧继续投递。
                                if (hasMessageError)
                                {
                                    var messageError = ClassifyMessageErrorFlags(flags);
                                    // 文本只描述驱动实际给出的位，不再断言“通常为接收溢出”：
                                    // 同一分支也可能是 STUFF/FORM/CRC/BIT，或驱动未细分的未知位。
                                    string messageErrorDetail = messageError.Subtype == CanErrorFrameKind.None
                                        ? $"消息标志含错误位（flags=0x{unchecked((uint)flags):X}，驱动未细分）；该帧仍按正常报文处理"
                                        : $"消息标志含错误位（{messageError.Subtype}，驱动值）；该帧仍按正常报文处理";
                                    FireBusError(new CanBusError(
                                        channel,
                                        ResolveEventTimestampUs(rt, timestamp),
                                        messageError.Kind,
                                        unchecked((uint)flags),
                                        messageErrorDetail,
                                        ErrorFrameKind: messageError.Subtype,
                                        Snapshot: BuildControllerSnapshot(channel),
                                        RawId: unchecked((uint)id)));
                                }

                                // TXACK echo 帧以 Tx 方向投递（不再丢弃）：
                                // 应用层仅在驱动未声明 TxEcho 时才乐观插入 TX 行，回显帧与乐观行不会重复；
                                // 时间戳为硬件发送时刻，驱动延迟派发不会影响时间语义。
                                // 注：错误帧/状态帧/非法 RTR+FD 已在上面优先过滤，回显帧不参与该分支。

                                // 防御性校验：dlc 必须在合理范围内
                                if (dlc < 0 || dlc > ReceiveBufferSize)
                                {
                                    _log?.Warn($"[Kvaser] 接收异常 DLC={dlc}，丢弃");
                                    errorCount++;
                                    continue;
                                }

                                // ── 取证：启动窗口 / 低 ID / 空载荷 / 时间戳回退 ──
                                // 低 ID（0x000/0x003 等）与空载荷（dlc=0）都有界全量记录：
                                // 这两类最有可能是“总线上没有的报文”，保证每次出现都留下原始 flags/id/dlc/ts。
                                long seqRx = Interlocked.Increment(ref rt.ReceivedFrames);
                                bool isLowId = id <= 0x00F;
                                bool isEmptyPayload = dlc == 0;
                                if (seqRx <= 32 || isLowId || isEmptyPayload)
                                {
                                    bool logDue = seqRx <= 32;
                                    long lowCount = 0;
                                    long emptyCount = 0;
                                    if (isLowId)
                                    {
                                        lowCount = Interlocked.Increment(ref rt.LowIdFrames);
                                        logDue |= lowCount <= 200 || lowCount % 64 == 0;
                                    }
                                    if (isEmptyPayload)
                                    {
                                        emptyCount = Interlocked.Increment(ref rt.EmptyPayloadFrames);
                                        logDue |= emptyCount <= 200 || emptyCount % 64 == 0;
                                    }

                                    if (logDue)
                                    {
                                        _log?.Info($"[Kvaser] 通道 {channel} 接收条目 #{seqRx} | flags=0x{flags:X} id=0x{id:X} " +
                                                   $"dlc={dlc} ts={timestamp} dir={(isTx ? "Tx" : "Rx")} fd={isCanFd} ext={isExt} " +
                                                   $"arrival={useArrivalTime} low={lowCount} empty={emptyCount}");
                                    }
                                }

                                // 记录到前序帧环：错误帧发生时输出，用来判断错误前正在传输哪一帧
                                RememberRecentFrame(rt, id, flags, timestamp);

                                // 时间戳跳变已在投递前完成判定：回退/回绕条目改用到达时刻并计数，
                                // 原始驱动 tick 随帧导出（RawTimestampTicks），供 CSV 取证。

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
                                long timestampUs = useArrivalTime
                                    ? CanTime.NowProcessMicroseconds()
                                    : CalibrateTimestamp(rt, timestamp);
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
                                    dlc: isRtr ? dlc : (int?)null,
                                    rawTimestampTicks: timestamp,
                                    timestampCorrected: useArrivalTime);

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

        protected override async Task AsyncStopReceiveHardware(int channel, CancellationToken ct)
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
            // 停止接收时一并结束事件等待线程，避免其在下一次 Start 前继续占用信号量。
            StopRxEventWait(rt, $"stop-receive ch{channel}");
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

        protected override async Task<TransmitResult> AsyncOnTransmit(
            int channel, CanMessage message, CanSendOptions options, CancellationToken ct)
        {
            if (!options.WaitForAck)
                return await base.AsyncOnTransmit(channel, message, options, ct);

            return await AsyncTransmitWaitAck(channel, message, options, ct);
        }

        /// <summary>
        /// 等待总线 ACK 的发送路径：非阻塞 canWrite + TXACK 回送匹配。
        /// <para>
        /// 不使用 canWriteWait：该 API 在等待期间是阻塞的，而 canlib 官方《Threads》
        /// 指南要求不得在原生临界区（同一句柄的互斥区）内执行阻塞调用；持锁等待会
        /// 饿死接收线程并抬高溢出风险。改为 canWrite 入队后，在锁外等待驱动回送的
        /// TXACK 帧（canIOCTL_SET_TXACK 已开启），确认到达才返回 BusAck。
        /// TXACK 未开启时降级为 canWrite + Queued，不阻断发送。
        /// </summary>
        private async Task<TransmitResult> AsyncTransmitWaitAck(
            int channel, CanMessage message, CanSendOptions options, CancellationToken ct)
        {
            ChannelRuntime? rt;
            lock (_channels)
            {
                if (!_channels.TryGetValue(channel, out rt) || !rt.IsOpen)
                    return TransmitResult.Fail("通道未连接", CanSendStatus.NotConnected);
            }

            if (!rt.TxAckEnabled)
            {
                if (Interlocked.Exchange(ref _ackFallbackLogged, 1) == 0)
                    _log?.Warn("[Kvaser] 通道未启用 TXACK 回送，WaitForAck 降级为 canWrite（Queued）");
                return await base.AsyncOnTransmit(channel, message, options, ct);
            }

            int flags = BuildTxFlags(message);
            var (payload, dlc) = PrepareTxFrame(message);
            int timeoutMs = Math.Clamp(options.AckTimeoutMs, 1, 60_000);

            var pending = new PendingAck
            {
                Id = message.Id,
                IsExtended = message.IsExtended,
                Data = payload,
                Dlc = dlc
            };

            var lease = rt.Calls.TryAcquire();
            if (lease == null) return TransmitResult.Fail("通道正在关闭", CanSendStatus.NotConnected);

            // 先登记再入队，避免驱动回送过快导致 TXACK 先于登记到达而漏匹配。
            rt.RegisterPendingAck(pending);
            Canlib.canStatus status;
            try
            {
                status = await Task.Run(() => RunNative(channel, () => _writeFrame(
                    rt.Handle, (int)message.Id, payload, dlc, flags)), ct);
            }
            catch (OperationCanceledException)
            {
                rt.UnregisterPendingAck(pending);
                return TransmitResult.Fail("发送已取消", CanSendStatus.Canceled);
            }
            finally
            {
                // 只把非阻塞 canWrite 放进原生临界区；TXACK 等待在锁外进行。
                lease.Dispose();
            }

            if (status != Canlib.canStatus.canOK)
            {
                rt.UnregisterPendingAck(pending);
                return TransmitResult.Fail(
                    $"发送失败: {GetKvaserErrorDesc((int)status)}",
                    CanDriverErrorMapper.MapKvaser((int)status),
                    (int)status);
            }

            RememberTx(rt);

            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(timeoutMs);
                bool acked = await pending.Tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
                if (!acked)
                    return TransmitResult.Fail("通道已断开", CanSendStatus.NotConnected);
                return TransmitResult.Ok(CanTxDelivery.BusAck);
            }
            catch (OperationCanceledException)
            {
                if (ct.IsCancellationRequested)
                    return TransmitResult.Fail("发送已取消", CanSendStatus.Canceled);
                return TransmitResult.Fail(
                    $"等待总线 ACK 超时（{timeoutMs}ms）",
                    CanDriverErrorMapper.MapKvaser((int)Canlib.canStatus.canERR_TIMEOUT),
                    (int)Canlib.canStatus.canERR_TIMEOUT);
            }
            finally
            {
                rt.UnregisterPendingAck(pending);
            }
        }

        /// <summary>最近投递帧环形缓冲：每帧覆盖写入（接收任务单线程，无需加锁）。</summary>
        private static void RememberRecentFrame(ChannelRuntime rt, int id, int flags, long ts)
        {
            rt.RecentFrames[rt.RecentFrameNext] = new RecentFrameEntry(id, flags, ts);
            rt.RecentFrameNext = (rt.RecentFrameNext + 1) % rt.RecentFrames.Length;
            if (rt.RecentFrameCount < rt.RecentFrames.Length)
                rt.RecentFrameCount++;
        }

        /// <summary>记录一次成功提交到驱动的发送请求（进程微秒），供错误帧归因。</summary>
        private static void RememberTx(ChannelRuntime rt)
        {
            lock (rt.RecentTxUs)
            {
                rt.RecentTxUs[rt.RecentTxNext] = CanTime.NowProcessMicroseconds();
                rt.RecentTxNext = (rt.RecentTxNext + 1) % rt.RecentTxUs.Length;
                if (rt.RecentTxCount < rt.RecentTxUs.Length)
                    rt.RecentTxCount++;
            }
        }

        /// <summary>
        /// 错误帧上下文：输出错误帧之前最近 8 帧（含 Tx 回显）与本机最近 4 次发送请求，
        /// 以及相对错误时刻的时间差，用于判断错误发生瞬间总线上正在传输哪一帧
        ///（canlib 不提供错误子类型与出错 ID）。
        /// </summary>
        private void DumpRecentFrames(int channel, ChannelRuntime rt, long errorTs, long errorUs, long seq)
        {
            int take = Math.Min(8, rt.RecentFrameCount);
            var text = new System.Text.StringBuilder();
            for (int i = take; i >= 1; i--)
            {
                int idx = (rt.RecentFrameNext - i + rt.RecentFrames.Length * 2) % rt.RecentFrames.Length;
                var f = rt.RecentFrames[idx];
                long deltaUs = (errorTs > 0 && f.Ts > 0) ? (f.Ts - errorTs) * rt.TimerScaleUs : 0;
                text.Append($" | id=0x{f.Id:X} flags=0x{f.Flags:X} Δ={deltaUs}us");
            }

            lock (rt.RecentTxUs)
            {
                int takeTx = Math.Min(4, rt.RecentTxCount);
                if (takeTx > 0)
                {
                    text.Append(" || 本机发送:");
                    for (int i = takeTx; i >= 1; i--)
                    {
                        int idx = (rt.RecentTxNext - i + rt.RecentTxUs.Length * 2) % rt.RecentTxUs.Length;
                        text.Append($" Δ={rt.RecentTxUs[idx] - errorUs}us");
                    }
                }
            }

            _log?.Info($"[Kvaser] 通道 {channel} 错误帧上下文（#{seq} ts={errorTs}，错误前 {take} 帧）：{text}");
        }

        /// <summary>
        /// 普通消息字段一致性校验（错误帧不适用：官方定义其 id/DLC/data 未定义）。
        /// 依据 canstat.h L370-459 的标志语义：
        ///  • 只允许已定义位：0x00FF（canMSG_*）、0xFE00（canMSGERR_*，0x0100 为 DELAY_MSG 重叠位故排除）、
        ///    FDF/BRS/ESI（0x070000）、LOCAL_TXACK/SINGLE_SHOT/TXNACK/ABL；
        ///    其余为未定义/保留位，出现即判定为驱动异常条目；
        ///  • STD/EXT 必须且只能置位一个；RTR 不能与 CAN FD 并存；
        ///  • ABL 只会随 TXNACK 出现；LOCAL_TXACK 只会随 TXACK 出现；
        ///  • TXRQ 是发送请求回显，必须伴随 TXACK/TXNACK/LOCAL_TXACK；
        ///  • STUFF/FORM/CRC/位错误只能出现在 ERROR_FRAME 条目；普通消息只允许 overrun 位
        ///    （官方《Overruns》：overrun 标志附加在溢出后读到的第一条普通消息上）；
        ///  • ID 必须落在对应格式的合法范围（标准 11 位、扩展 29 位）。
        /// 实测错误/状态场景会出现违反上述关系的未定义条目，用于这里剔除。
        /// </summary>
        private static bool IsPlausibleMessage(int flags, int id)
        {
            // 已定义标志位：canMSG_*(0x00FF，不含 0x0100 DELAY_MSG）、canMSGERR_*(0xFE00)、
            // FD 帧位 FDF/BRS/ESI(0x070000)、扩展 TX 位 LOCAL_TXACK/SINGLE_SHOT/TXNACK/ABL。
            const int definedFlags = 0x00FF | 0xFE00 | 0x070000 | 0x17000000;
            if ((flags & ~definedFlags) != 0) return false;

            // 错误类型位（STUFF/FORM/CRC/BIT）只能随 ERROR_FRAME 上报；普通消息仅允许 overrun。
            const int errorTypeBits = (int)(Canlib.canMSGERR_STUFF | Canlib.canMSGERR_FORM
                | Canlib.canMSGERR_CRC | Canlib.canMSGERR_BIT);
            if ((flags & errorTypeBits) != 0) return false;

            bool isStd = (flags & (int)Canlib.canMSG_STD) != 0;
            bool isExt = (flags & (int)Canlib.canMSG_EXT) != 0;
            bool isRtr = (flags & (int)Canlib.canMSG_RTR) != 0;
            bool isFd = (flags & (int)Canlib.canFDMSG_FDF) != 0;
            bool isTxAck = (flags & (int)Canlib.canMSG_TXACK) != 0;
            bool isTxRq = (flags & (int)Canlib.canMSG_TXRQ) != 0;
            bool isTxNack = (flags & (int)Canlib.canMSG_TXNACK) != 0;
            bool isAbl = (flags & (int)Canlib.canMSG_ABL) != 0;
            bool isLocalTxAck = (flags & (int)Canlib.canMSG_LOCAL_TXACK) != 0;

            // 收到/回显的报文必须且只能带一种格式位（实测真实帧均为 0x2 或 0x30002）；
            // flags=0x0 id=0x0 dlc=0 ts=126 这类无格式位的条目是驱动异常条目。
            if (isStd == isExt) return false;
            if (isRtr && isFd) return false;
            if (isAbl && !isTxNack) return false;
            if (isLocalTxAck && !isTxAck) return false;
            if (isTxRq && !(isTxAck || isTxNack || isLocalTxAck)) return false;

            if (isExt)
            {
                if ((uint)id > 0x1FFFFFFF) return false;
            }
            else if ((uint)id > 0x7FF)
            {
                return false;
            }

            return true;
        }

        /// <summary>
        /// 错误帧条目的 flags 合法性校验（canstat.h 位定义）。
        /// <para>
        /// 官方《Bus Errors》只说明错误帧条目的 id/DLC/data 未定义、ERROR_FRAME 置位；
        /// 但 canstat.h 对 flags 各位有明确语义约束，以下组合不可能是真实总线错误：
        ///  • FD 位（FDF/BRS/ESI，0xFF0000）：错误帧不是数据帧；
        ///  • 发送专用位：TXRQ(0x80)、SINGLE_SHOT(0x01000000)；
        ///  • 只能随 TXNACK 出现的 ABL(0x04000000)、只能随 TXACK 出现的 LOCAL_TXACK(0x10000000)；
        ///  • 未定义位 0x00800000 / 0x40000000 / 0x80000000，以及 SWC 唤醒位 0x8；
        ///  • 多个互斥错误类型同时置位（STUFF/FORM/CRC/位错误至多一个；overrun 位与其正交可共存）。
        /// 驱动返回的条目若同时置位上述多位，按位定义不自洽，丢弃并计入 badErrEntry，
        /// 避免 UI 事件虚增；该过滤不用于推断总线是否发生错误（计数器可能是推算值）。
        /// </para>
        /// </summary>
        private static bool IsPlausibleErrorFrame(int flags)
        {
            // 允许：ERROR_FRAME、NERR、canMSGERR_*（含 overrun）、STD/EXT（id 未定义但驱动可能保留格式位）
            const int allowedFlags = (int)(Canlib.canMSG_ERROR_FRAME | Canlib.canMSG_NERR
                | Canlib.canMSGERR_BUSERR | Canlib.canMSGERR_OVERRUN
                | Canlib.canMSG_STD | Canlib.canMSG_EXT);
            if ((flags & ~allowedFlags) != 0) return false;

            // 错误类型互斥：STUFF / FORM / CRC / 位错误（BIT0|BIT1）至多一个
            int nonBitTypes = flags & (int)(Canlib.canMSGERR_STUFF | Canlib.canMSGERR_FORM | Canlib.canMSGERR_CRC);
            bool hasBitError = (flags & (int)Canlib.canMSGERR_BIT) != 0;
            if (hasBitError && nonBitTypes != 0) return false;
            // STUFF/FORM/CRC 中多位并存同样不可能是单个错误帧
            if (nonBitTypes != 0 && (nonBitTypes & (nonBitTypes - 1)) != 0) return false;

            return true;
        }

        /// <summary>
        /// 事件时间戳：驱动对错误/未定义条目可能返回 0 或回退值，
        /// 直接映射会得到 T+0/负值。原始值为 0 时不进入共享时间轴（避免污染其它通道），
        /// 改用到达时刻；映射结果为非正时同样回退到到达时刻。
        /// </summary>
        private long ResolveEventTimestampUs(ChannelRuntime rt, long rawTimestamp)
        {
            if (rawTimestamp <= 0)
                return CanTime.NowProcessMicroseconds();

            long mapped = CalibrateTimestamp(rt, rawTimestamp);
            return mapped >= 0 ? mapped : CanTime.NowProcessMicroseconds();
        }

        /// <summary>
        /// 解码 <c>canMSG_ERROR_FRAME</c>。
        /// <para>
        /// 1) 先按 canMSGERR_* 位取子类型（canstat.h L442-455）；
        /// 2) 若 ID 落在 SJA1000 错误码区间 [0x800,0x8FF]，按官方《Bus Errors》错误码表
        ///    解码类型/方向/位置（官方声明该特性仅适用于 SJA1000 硬件，仅建议用于排障）；
        /// 3) 无任何子类型信息时归入 Other 并标记 inferred，不再臆测为 Ack。
        /// </para>
        /// <para>
        /// canMSG_TXNACK 只用于 SINGLE_SHOT 发送失败（canstat.h L410），本适配层未启用
        /// SINGLE_SHOT，故不再作为发送方向判据；本节点发送错误由 canSTAT_TXERR 路径上报。
        /// </para>
        /// </summary>
        private static (CanErrorFrameKind Subtype, bool IsTransmit, bool SubtypeInferred, string? Detail)
            ClassifyErrorFrame(int flags, uint errorFrameId)
        {
            var bitSubtype = DecodeMessageErrorBits(flags);

            if (TryDecodeSja1000ErrorCode(errorFrameId, out var sjaSubtype, out bool sjaTransmit, out string sjaDetail))
            {
                // 官方错误码优先；overrun 位与错误类型正交，保留
                if ((flags & (int)Canlib.canMSGERR_OVERRUN) != 0)
                    sjaSubtype |= CanErrorFrameKind.Overrun;
                return (sjaSubtype, sjaTransmit, false, sjaDetail);
            }

            if (bitSubtype != CanErrorFrameKind.None)
                return (bitSubtype, false, false, null);

            return (CanErrorFrameKind.Other, false, true,
                "驱动未提供错误子类型（canlib 无 ACK 子类型位）；请结合总线物理层与对端状态排查");
        }

        /// <summary>解码普通消息上的 canMSGERR_* 位；仅溢出时归类 Overflow，其余为 ErrorFrame。</summary>
        private static (CanBusErrorKind Kind, CanErrorFrameKind Subtype)
            ClassifyMessageErrorFlags(int flags)
        {
            var subtype = DecodeMessageErrorBits(flags);
            if (subtype == CanErrorFrameKind.None)
                return (CanBusErrorKind.ErrorFrame, CanErrorFrameKind.Other);

            bool onlyOverrun = (subtype & ~CanErrorFrameKind.Overrun) == CanErrorFrameKind.None;
            return (onlyOverrun ? CanBusErrorKind.Overflow : CanBusErrorKind.ErrorFrame, subtype);
        }

        private static CanErrorFrameKind DecodeMessageErrorBits(int flags)
        {
            var subtype = CanErrorFrameKind.None;
            if ((flags & (int)Canlib.canMSGERR_STUFF) != 0) subtype |= CanErrorFrameKind.Stuff;
            if ((flags & (int)Canlib.canMSGERR_FORM) != 0) subtype |= CanErrorFrameKind.Form;
            if ((flags & (int)Canlib.canMSGERR_CRC) != 0) subtype |= CanErrorFrameKind.Crc;
            if ((flags & (int)Canlib.canMSGERR_BIT) != 0) subtype |= CanErrorFrameKind.Bit;
            if ((flags & (int)Canlib.canMSGERR_OVERRUN) != 0) subtype |= CanErrorFrameKind.Overrun;
            return subtype;
        }

        /// <summary>
        /// 官方《Bus Errors》SJA1000 错误码：错误帧 ID = 0x800 + errorCode，DLC=0。
        /// errorCode：bit7-6 类型（00 bit / 01 form / 10 stuff / 11 other），
        /// bit5 方向（0 TX / 1 RX），bit4-0 出错位置（0x19 = ACK 槽）。
        /// 官方声明该特性仅适用于 SJA1000 硬件、仅建议用于排障，不保证后续版本保留。
        /// </summary>
        private static bool TryDecodeSja1000ErrorCode(
            uint id, out CanErrorFrameKind subtype, out bool isTransmit, out string detail)
        {
            subtype = CanErrorFrameKind.None;
            isTransmit = false;
            detail = string.Empty;
            if (id < 0x800 || id > 0x8FF) return false;

            int code = (int)(id - 0x800);
            int type = (code >> 6) & 0x03;
            int position = code & 0x1F;
            isTransmit = (code & 0x20) == 0;

            subtype = type switch
            {
                0 => CanErrorFrameKind.Bit,
                1 => CanErrorFrameKind.Form,
                2 => CanErrorFrameKind.Stuff,
                _ => position == 0x19 ? CanErrorFrameKind.Ack : CanErrorFrameKind.Other,
            };

            string typeText = type switch
            {
                0 => "位错误",
                1 => "格式错误",
                2 => "填充错误",
                _ => "其它错误",
            };
            detail = $"SJA1000 错误码 0x{code:X2}：{typeText}，方向={(isTransmit ? "TX" : "RX")}，位置=0x{position:X2}"
                + (position == 0x19 ? "（ACK 槽）" : string.Empty);
            return true;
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

        protected override async Task<TransmitResult> AsyncOnTransmit(int channel, CanMessage message, CancellationToken ct)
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
                RememberTx(rt);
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
                    RememberTx(rt);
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
                    object cap = 0;
                    var s1 = RunNative(() => Canlib.canGetChannelData(i, Canlib.canCHANNELDATA_CHANNEL_NAME, out name));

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

                    // 稳定身份信息（不用于打开通道）：
                    // 全局通道编号在热插拔/重枚举后可能变化（canlib.h L461-462），
                    // 上层按「序列号 + 卡内通道号」保持选中状态；两者查询失败时退化为按通道名匹配。
                    int cardChannel = -1;
                    string serial = "";
                    object cardCh = 0;
                    var s2 = RunNative(() => Canlib.canGetChannelData(i, Canlib.canCHANNELDATA_CHAN_NO_ON_CARD, out cardCh));
                    if (s2 == Canlib.canStatus.canOK && cardCh is int cv)
                        cardChannel = cv;

                    object serialObj = 0;
                    var s4 = RunNative(() => Canlib.canGetChannelData(i, Canlib.canCHANNELDATA_CARD_SERIAL_NO, out serialObj));
                    if (s4 == Canlib.canStatus.canOK)
                    {
                        var serialText = serialObj?.ToString();
                        if (!string.IsNullOrWhiteSpace(serialText) && serialText != "0")
                            serial = serialText;
                    }

                    // canOpenChannel 与 canGetChannelData 使用同一套全局通道编号（0..N-1），
                    // 必须保留枚举下标 i；不能用 CHAN_NO_ON_CARD（卡内通道号）覆盖——
                    // 多卡场景下卡内编号会与全局编号错位（如第二块卡 Ch0 的卡内号为 0）。
                    var info = new CanChannelInfo
                    {
                        ChannelValue = i,
                        ChannelName = channelName,
                        Serial = serial,
                        HardwareChannel = cardChannel
                    };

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
        /// 热插拔重扫描：通过 canEnumHardwareEx 重建 CANlib 设备通道表后实时枚举通道。
        /// <para>
        /// canlib.h L458-459 与包装层文档均明确：canEnumHardwareEx “recreates the channel
        /// table” 且 “while not affecting already opened channel handles”，因此无论是否有
        /// 在途连接都可直接调用。不再使用 canUnloadLibrary + canInitializeLibrary：
        /// unload 会使既有句柄失效，而重复 initialize 只是一次性初始化，不会重新枚举
        /// （这正是热插拔后通道数不变的根因）。
        /// </para>
        /// </summary>
        public IReadOnlyList<CanChannelInfo> RescanChannels()
        {
            ThrowIfDisposed();
            return ScanWithLifecycleGate(RescanChannelsCore, GetAvailableChannels);
        }

        private IReadOnlyList<CanChannelInfo> RescanChannelsCore()
        {
            try
            {
                var status = RunNative(() => _enumHardware());
                if (status == Canlib.canStatus.canOK)
                {
                    _log?.Info("[Kvaser] 已通过 canEnumHardwareEx 重建通道表（热插拔重扫描）");
                }
                else
                {
                    _log?.Warn($"[Kvaser] canEnumHardwareEx 失败: {status}，沿用现有通道表");
                }

                // 兜底：已连接通道若已从设备树消失，canGetChannelData 会返回错误 → 主动标记 Faulted。
                // canEnumHardwareEx 不影响已打开句柄，拔出检测仍由这里与接收循环的致命错误判定承担。
                int[] channels;
                lock (_channels) channels = _channels.Keys.ToArray();
                foreach (int connectedCh in channels)
                {
                    var probe = RunNative(() => Canlib.canGetChannelData(
                        connectedCh, Canlib.canCHANNELDATA_CHANNEL_NAME, out _));
                    if (probe != Canlib.canStatus.canOK)
                        MarkChannelFaulted(connectedCh, $"热插拔重扫描失败（{GetKvaserErrorDesc((int)probe)}）");
                }
            }
            catch (Exception ex)
            {
                _log?.Warn($"[Kvaser] 热插拔通道重扫描失败：{ex.Message}");
            }

            return GetAvailableChannels();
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

        /// <summary>
        /// 解析经典 CAN 仲裁域 canSetBusParams 入参。
        /// <para>
        /// canlib.h L551-560：freq 为预置常量时，库会补全 tseg1/tseg2/sjw/noSamp，
        /// 传 0 即“使用库默认”（官方样例 thread.c L78、candump.c L105 均传全 0）；
        /// canlib.h L554-556：freq 为裸 bps 时库不提供任何默认值，必须自带完整时序。
        /// 因此自定义码率按默认 80% 采样点求解，并以合法显式 noSamp=1 下发。
        /// </para>
        /// </summary>
        private static (int Freq, int Tseg1, int Tseg2, int Sjw, int NoSamp)
            ResolveClassicBusParams(CanChannelConfig config)
        {
            int freq = ToCanlibBitrate(config.Baudrate);

            if (config.BitTiming != null)
            {
                var resolved = BitTimingSolver.Resolve(config.BitTiming, config.Baudrate, isFd: false);
                return (config.Baudrate, resolved.Tseg1, resolved.Tseg2, resolved.Sjw, CanSamplesPerBit);
            }

            if (freq > 0)
            {
                var resolved = BitTimingSolver.Resolve(DefaultBitTiming, config.Baudrate, isFd: false);
                return (freq, resolved.Tseg1, resolved.Tseg2, resolved.Sjw, CanSamplesPerBit);
            }

            return (freq, 0, 0, 0, 0);
        }

        /// <summary>
        /// 解析 CAN FD 数据域 canSetBusParamsFd 入参，规则同 <see cref="ResolveClassicBusParams"/>：
        /// 预置常量交由库补全（全 0），裸 bps 必须自带完整时序。
        /// </summary>
        private static (int Freq, int Tseg1, int Tseg2, int Sjw)
            ResolveFdDataBusParams(CanChannelConfig config)
        {
            int freq = ToCanlibFdBaudrate(config.FdBaudrate);

            if (config.FdBitTiming != null)
            {
                var resolved = BitTimingSolver.Resolve(config.FdBitTiming, config.FdBaudrate, isFd: true);
                return (config.FdBaudrate, resolved.Tseg1, resolved.Tseg2, resolved.Sjw);
            }

            if (freq > 0)
            {
                var resolved = BitTimingSolver.Resolve(DefaultBitTiming, config.FdBaudrate, isFd: true);
                return (freq, resolved.Tseg1, resolved.Tseg2, resolved.Sjw);
            }

            return (freq, 0, 0, 0);
        }

        /// <summary>
        /// 用 canSetBusParamsFdTq 落实 CAN FD TDC。
        /// canlib.h L607-L627：CAN FD 下 arbitration.prescaler &lt;= 2 才会启用 TDC，
        /// 且 data.prescaler 必须等于 arbitration.prescaler；Kvaser 不会“自动处理”。
        /// canlib 未提供设备时钟查询，故先用 kvBitrateToBusParamsFdTq 取推荐参数
        /// （含真实预分频），反算时钟后按 prescaler=2 重算 tq/段并一次性下发两域参数。
        /// 任一步失败都回退原有 canSetBusParamsFd（TDC 不保证），不阻断连接。
        /// </summary>
        private bool TryApplyFdTimingWithTdc(int handle, CanChannelConfig config)
        {
            try
            {
                int freqA = ToCanlibBitrate(config.Baudrate);
                int freqD = ToCanlibFdBaudrate(config.FdBaudrate);
                if (freqA >= 0 || freqD >= 0)
                {
                    _log?.Warn($"[Kvaser] 通道 {config.ChannelNumber} TDC 需预置码率常量，自定义码率无法换算，回退默认 FD 时序");
                    return false;
                }

                Canlib.kvBusParamsTq arb = default, data = default;
                var recStatus = RunNative(() => Canlib.kvBitrateToBusParamsFdTq(
                    handle, freqA, freqD, out arb, out data));
                if (recStatus != Canlib.canStatus.canOK || arb.tq <= 0 || arb.prescaler <= 0)
                {
                    _log?.Warn($"[Kvaser] 通道 {config.ChannelNumber} 获取 FD 推荐时序失败: {recStatus}，回退默认 FD 时序");
                    return false;
                }

                // 设备时钟 = 码率 × tq × prescaler（推荐参数已含实际预分频）。
                double clockHz = (double)config.Baudrate * arb.tq * arb.prescaler;
                if (!TryComputeTq(clockHz, config.Baudrate, out int arbTq)
                    || !TryComputeTq(clockHz, config.FdBaudrate, out int dataTq))
                {
                    _log?.Warn($"[Kvaser] 通道 {config.ChannelNumber} TDC 反算时序失败（clock≈{clockHz:F0}Hz），回退默认 FD 时序");
                    return false;
                }

                var arbParams = BuildTqParams(config.BitTiming, arbTq, 2, isData: false, arb);
                var dataParams = BuildTqParams(config.FdBitTiming, dataTq, 2, isData: true, data);

                var setStatus = RunNative(() => Canlib.canSetBusParamsFdTq(handle, arbParams, dataParams));
                if (setStatus != Canlib.canStatus.canOK)
                {
                    _log?.Warn($"[Kvaser] 通道 {config.ChannelNumber} canSetBusParamsFdTq 失败: {setStatus}，回退默认 FD 时序（TDC 未启用）");
                    return false;
                }

                _log?.Info($"[Kvaser] 通道 {config.ChannelNumber} CAN FD TDC 已启用：prescaler=2, arb.tq={arbTq}, data.tq={dataTq}");
                return true;
            }
            catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
            {
                _log?.Warn($"[Kvaser] 通道 {config.ChannelNumber} TDC 配置异常: {ex.Message}，回退默认 FD 时序");
                return false;
            }
        }

        /// <summary>按 prescaler=2 反算每位量化数；实际码率与目标偏差须 ≤0.5%。</summary>
        private static bool TryComputeTq(double clockHz, int bitrate, out int tq)
        {
            tq = 0;
            if (clockHz <= 0 || bitrate <= 0) return false;

            tq = (int)Math.Round(clockHz / (bitrate * 2.0));
            if (tq < 3) return false;

            double actualBitrate = clockHz / (tq * 2.0);
            return Math.Abs(actualBitrate - bitrate) / bitrate <= 0.005;
        }

        /// <summary>
        /// 按采样点把 tq 拆成 prop/phase1/phase2（canlib.h L617-L626 约束）：
        /// 仲裁域 tq = 1 + prop + phase1 + phase2；数据域 prop=0 且 tq = 1 + phase1 + phase2。
        /// </summary>
        private static Canlib.kvBusParamsTq BuildTqParams(
            CanBitTiming? timing, int tq, int prescaler, bool isData, Canlib.kvBusParamsTq recommendation)
        {
            double samplePoint = timing?.SamplePointPercent ?? RecommendationSamplePoint(recommendation);
            samplePoint = Math.Clamp(samplePoint, 1.0, 99.0);

            int tsegTotal = tq - 1;
            int phase2 = (int)Math.Round(tsegTotal * (1.0 - samplePoint / 100.0), MidpointRounding.AwayFromZero);
            phase2 = Math.Clamp(phase2, 1, tsegTotal - 1);
            int tseg1 = tsegTotal - phase2;

            int prop = 0;
            if (!isData)
            {
                // 保留推荐参数的传播段占比，余下归 phase1（phase1 至少 1 个量化）。
                int recTseg1 = recommendation.prop + recommendation.phase1;
                double propRatio = recTseg1 > 0 ? (double)recommendation.prop / recTseg1 : 0.5;
                prop = Math.Clamp((int)Math.Round(tseg1 * propRatio), 0, Math.Max(0, tseg1 - 1));
            }

            int maxSjw = Math.Max(1, Math.Min(tseg1 - prop, phase2));
            int sjw = Math.Clamp(timing?.Sjw ?? Math.Min(4, maxSjw), 1, maxSjw);

            return new Canlib.kvBusParamsTq
            {
                tq = tq,
                phase1 = tseg1 - prop,
                phase2 = phase2,
                sjw = sjw,
                prop = prop,
                prescaler = prescaler
            };
        }

        private static double RecommendationSamplePoint(Canlib.kvBusParamsTq p)
            => p.tq > 0 ? 100.0 * (1 + p.prop + p.phase1) / p.tq : 80.0;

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
        public override async Task<double> AsyncGetBusLoad(int channel, CancellationToken cancellationToken = default)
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
        public override async Task<CanBusState> AsyncGetBusState(int channel, CancellationToken cancellationToken = default)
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
        public override async Task<CanErrorCounters?> AsyncGetErrorCounters(int channel, CancellationToken cancellationToken = default)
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

        /// <summary>
        /// 总线状态只由 canReadStatus 的状态位决定（官方唯一状态来源）。
        /// 状态位不可用、或未包含任何已知状态位时返回 <see cref="CanBusState.Unknown"/>，
        /// 不再用 TEC/REC 阈值反推——计数器可能是推算值（官方 Bus Errors 指南）。
        /// </summary>
        internal static CanBusState ResolveBusStateFromFlags(long statusFlags)
        {
            if (statusFlags < 0)
                return CanBusState.Unknown;
            if ((statusFlags & CanStatBusOff) != 0) return CanBusState.BusOff;
            if ((statusFlags & CanStatErrorPassive) != 0) return CanBusState.ErrorPassive;
            if ((statusFlags & CanStatErrorWarning) != 0) return CanBusState.ErrorWarning;
            if ((statusFlags & CanStatErrorActive) != 0) return CanBusState.ErrorActive;
            return CanBusState.Unknown;
        }

        private static CanBusState ResolveBusState(BusStatsSampler sampler) =>
            ResolveBusStateFromFlags(sampler.LastStatusFlags);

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
        /// 总线统计共享采样（请求/读取错位一拍，P0-5：原生调用经 RunNative 租约门卫）。
        /// canlib.h L4502-4507：request 与结果可用之间时间未定义；官方建议周期性 request、
        /// 下一轮再 get。因此本轮先读取上一轮 request 的快照，再发起下一轮 request；
        /// 首轮只 request，返回缓存（null → UI 显示 --）。<see cref="MinStatsSampleIntervalMs"/>
        /// 内直接复用缓存，保证同轮询周期内负载/错误帧计数读到同一份数据。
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
                // 周期内复用：距上次采样尝试不足最小间隔时直接返回缓存快照（force 时绕过）。
                // 以“尝试时刻”而非“成功时刻”计，避免首轮失败时被并发调用者立即重复 request/get。
                if (!force &&
                    sampler.LastAttemptTicks != 0 &&
                    (Stopwatch.GetTimestamp() - sampler.LastAttemptTicks) * 1000.0 / Stopwatch.Frequency
                        < MinStatsSampleIntervalMs)
                    return sampler.Last;

                try
                {
                    sampler.LastAttemptTicks = Stopwatch.GetTimestamp();

                    // 本轮先取上一轮 request 的结果，再发起下一轮 request（错位一拍）。
                    Canlib.canBusStatistics? stats = null;
                    if (sampler.StatsRequestPending)
                    {
                        var (getStatus, fetched) = RunNative(() => _readBusStatistics(rt!.Handle));
                        sampler.StatsRequestPending = false;
                        if (getStatus == Canlib.canStatus.canOK && fetched != null)
                            stats = fetched;
                        else
                            _log?.Debug($"[Kvaser] 通道 {channel} canGetBusStatistics 失败: {getStatus}");
                    }

                    var requestStatus = RunNative(channel, () => _requestBusStatistics(rt!.Handle));
                    if (requestStatus == Canlib.canStatus.canOK)
                        sampler.StatsRequestPending = true;
                    else
                        _log?.Debug($"[Kvaser] 通道 {channel} canRequestBusStatistics 失败: {requestStatus}");

                    if (stats == null)
                    {
                        // 首轮（或本轮读取失败）尚无可用快照：保留缓存，等待下一轮。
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
                        // 物理设备上 canReadStatus 直接返回当前控制器状态，无需 canRequestChipStatus
                        // （该请求主要面向虚拟通道，且会额外压驱动上报路径）。
                        // 先读错误计数器（TEC/REC）：使随后的"新增错误帧"日志能带上错误计数器证据。
                        int tec = 0, rec = 0, ovr = 0;
                        bool hasErrorCounters = false;
                        try
                        {
                            int countersStatus = RunNative(channel, () => canReadErrorCountersNative(rt.Handle, out tec, out rec, out ovr));
                            // 只有原生调用成功才缓存并标记可用；失败时保留上次值但本次按不可用处理，
                            // 避免把局部默认值 0 当成“确认无错误”送达 UI/日志。
                            hasErrorCounters = countersStatus == (int)Canlib.canStatus.canOK;
                            if (hasErrorCounters)
                            {
                                sampler.LastTec = tec;
                                sampler.LastRec = rec;
                                sampler.LastOverrun = ovr;
                                sampler.HasErrorCounters = true;
                            }
                        }
                        catch { /* 错误计数器读取失败仅损失附加字段 */ }

                        // errFrame 差分日志（Step 3 计算）：TEC/REC 是驱动返回值，仅作参考。
                        // 官方 Bus Errors 指南说明计数器可能是推算值（educated guess），
                        // 因此不得据此推断“错误帧来自其它节点”或“本节点未发送失败”。
                        if (counters != null && frameDelta > 0)
                        {
                            _log?.Warn($"[Kvaser] 通道 {channel} 新增错误帧 {frameDelta}（errFrame 原始值 {raw}，累计 {Volatile.Read(ref counters.ErrorFrames)}）"
                                + (hasErrorCounters ? $" TEC={tec} REC={rec}（驱动值，可能为推算）" : " TEC/REC=NA（本次读取失败）"));
                        }

                        long statFlags = 0;
                        var st = RunNative(channel, () => Canlib.canReadStatus(rt.Handle, out statFlags));
                        if (st == Canlib.canStatus.canOK)
                        {
                            // 阶段 2B：缓存状态位，BusState 映射用
                            sampler.LastStatusFlags = statFlags;
                            // 采样心跳：证明采样器在运行；statFlags 的 TXERR(0x80) 位与
                            // TEC/REC 共同构成发送错误证据
                            // 诊断采样：每 10 秒落一条 Info（含 errFrame 原始值与 TEC/REC/TXERR），
                            // 用于确认错误帧统计是否冻结、TXERR 是否真的未置位；其余周期仍走 Debug。
                            long nowTicks = Stopwatch.GetTimestamp();
                            bool infoDue = sampler.LastInfoLogTicks == 0
                                || (nowTicks - sampler.LastInfoLogTicks) * 1000.0 / Stopwatch.Frequency >= 10_000;
                            if (infoDue)
                            {
                                sampler.LastInfoLogTicks = nowTicks;
                                // ctr=OK 表示本轮 canReadErrorCounters 成功返回；NA 表示读取失败，
                                // 此时不得把局部默认值 0 当成“确认无错误”。
                                string countersText = hasErrorCounters
                                    ? $"TEC={tec} REC={rec} ovr={ovr} ctr=OK"
                                    : "TEC=NA REC=NA ovr=NA ctr=NA";
                                _log?.Info($"[Kvaser] 通道 {channel} 统计采样: busLoad={stats.busLoad / 100.0:F2}% " +
                                           $"errFrame={raw} statFlags=0x{statFlags:X} {countersText} " +
                                           $"canReadErr={Interlocked.Read(ref rt.ErrorFrameEntriesReported)} " +
                                           $"badErrEntry={Interlocked.Read(ref rt.MalformedErrorEntries)} " +
                                           $"badMsgEntry={Interlocked.Read(ref rt.MalformedMessages)} " +
                                           $"tsInvalid={Interlocked.Read(ref rt.InvalidTimestampMessages)} " +
                                           $"tsCorrect={Interlocked.Read(ref rt.TimestampCorrections)} " +
                                           $"tsWrap={Interlocked.Read(ref rt.TimestampWrapSuspects)} " +
                                           $"tsGap={Interlocked.Read(ref rt.TimestampGapSuspects)}");
                            }
                            else
                            {
                                _log?.Debug($"[Kvaser] 通道 {channel} 总线统计采样: busLoad={stats.busLoad / 100.0:F2}% errFrame={raw} statFlags=0x{statFlags:X} TEC={tec} REC={rec}");
                            }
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
                                            0,
                                            $"本节点发送错误（canSTAT_TXERR 上升沿，TEC={tec} REC={rec}）",
                                            ErrorFrameKind: CanErrorFrameKind.None,
                                            IsTransmitError: true,
                                            Snapshot: new CanControllerSnapshot(
                                                ResolveBusState(sampler), tec, rec, sampler.LastOverrun,
                                                unchecked((uint)statFlags)),
                                            RawStatusFlags: unchecked((uint)statFlags)));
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
                                    0,
                                    $"状态迁移 {sampler.LastBusState} → {newState}（TEC={sampler.LastTec} REC={sampler.LastRec}）",
                                    Snapshot: new CanControllerSnapshot(
                                        newState,
                                        sampler.HasErrorCounters ? sampler.LastTec : null,
                                        sampler.HasErrorCounters ? sampler.LastRec : null,
                                        sampler.HasErrorCounters ? sampler.LastOverrun : null,
                                        unchecked((uint)statFlags)),
                                    RawStatusFlags: unchecked((uint)statFlags)));
                            }
                            sampler.LastBusState = newState;
                        }
                        else
                        {
                            _log?.Debug($"[Kvaser] 通道 {channel} canReadStatus={st}");
                        }
                    }
                    catch (Exception ex) { _log?.Debug($"[Kvaser] 通道 {channel} canReadStatus 异常: {ex.Message}"); }

                    sampler.Last = stats;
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
        /// 累计）差分累加。TOSUN 仅提供 cbsAllErrorFrame 累计错误帧（不区分 ACK/位/CRC），
        /// 因此这里只对齐“累计错误帧计数”口径，不能等同为 ACK_error。
        /// 本节点 TXERR 上升沿事件另由 <see cref="AsyncGetLocalTxErrorCount"/> 提供，不混入本计数。
        /// </summary>
        public override async Task<long> AsyncGetErrorFrameCount(int channel, CancellationToken cancellationToken = default)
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

        /// <summary>
        /// Kvaser 的计数来自 <c>canBusStatistics.errFrame</c> 硬件统计差分，
        /// 正常路径即为 Statistics；未连接时沿用旧方法的 -1 并标记 Unknown。
        /// </summary>
        public override async Task<CanErrorFrameCount> AsyncGetErrorFrameCountDetail(
            int channel,
            CancellationToken cancellationToken = default)
        {
            long count = await AsyncGetErrorFrameCount(channel, cancellationToken).ConfigureAwait(false);
            bool suppressed;
            lock (_channels)
            {
                suppressed = _channels.TryGetValue(channel, out var rt)
                    && rt.IsOpen
                    && rt.ErrorFrameReportingSuppressed;
            }

            return new CanErrorFrameCount(
                count,
                count < 0 ? CanErrorFrameCountSource.Unknown : CanErrorFrameCountSource.Statistics,
                suppressed);
        }

        /// <summary>强制刷新诊断统计（错误发生后立即取新快照，绕过 1s 复用窗口）。</summary>
        public override async Task AsyncRefreshDiagnostics(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            await Task.Run(() => SampleBusStatistics(channel, force: true), cancellationToken);
        }

        /// <summary>
        /// 获取指定通道累计的本节点发送错误事件数（canSTAT_TXERR 上升沿）。
        /// 与 <see cref="AsyncGetErrorFrameCount"/> 分账：前者单位是事件，后者是总线错误帧。
        /// </summary>
        public override async Task<long> AsyncGetLocalTxErrorCount(int channel, CancellationToken cancellationToken = default)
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
        protected override async Task AsyncDrainHardwareOperations()
        {
            ChannelRuntime[] channels;
            lock (_channels) channels = _channels.Values.ToArray();
            foreach (var rt in channels) rt.Cts?.Cancel();
            await Task.WhenAll(channels.Select(rt => rt.Calls.AsyncClose())).ConfigureAwait(false);
            await Task.WhenAll(channels.Select(AsyncWaitReceiveExit)).ConfigureAwait(false);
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
                    LeaveTimeDomain(rt, channel);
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
            if (allClosed)
            {
                lock (_timeDomainLock) DeleteTimeDomainLocked();
                if (_libraryLoaded) UnloadCanLibrary();
            }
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
