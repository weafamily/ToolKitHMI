using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Globals;
using Allinone.Services;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Models;
using Allinone.Services.Can.Factory;
using Allinone.Services.Logging.Abstractions;
using Allinone.Models.Can;

namespace Allinone.Services.Can.Manager
{
    /// <summary>
    /// CAN 服务管理器（门面模式）。
    /// 协调多个硬件服务实例的切换、事件转发、生命周期管理，
    /// 提供带队列缓冲和流控的可靠发送。
    /// 线程安全，支持运行时动态切换硬件类型。
    /// 修复 P2-5：注入 ILogService，统一日志入口。
    /// </summary>
    public sealed class CanServiceManager : ICanServiceManager
    {
        private readonly ICanServiceFactory _factory;
        private readonly ILogService? _log; // 修复 P2-5：统一日志
        // P1-26 修复：切换/连接/断开互斥 + 优雅关闭升级为 AsyncExecutionGate（RAII 作用域句柄，
        // 手工 WaitAsync/Release 配对消除；Dispose 自动排空在途；Release 关闭后幂等）
        private readonly Globals.AsyncExecutionGate _switchLock = new();
        private readonly ReaderWriterLockSlim _serviceLock = new(LockRecursionPolicy.SupportsRecursion);

        // ── 发送队列与流控 ──
        // P0-3 修复：发送队列封装为 CanSendQueue（显式淘汰 + 条目 TCS 生命周期完整管理），
        // 消除 Channel.DropOldest 静默丢弃条目导致 SendAsync 永久挂起的缺陷。
        private readonly CanSendQueue _sendQueue;
        private readonly ConcurrentDictionary<int, CanSendSession> _sendSessions = new();
        private readonly SemaphoreSlim _sendRateLimit = new(10, 10);

        /// <summary>每通道发送闸（容量 1）：同通道严格串行，跨通道仍可并行。</summary>
        private readonly ConcurrentDictionary<int, SemaphoreSlim> _channelSendGates = new();
        private readonly CancellationTokenSource _sendLoopCts = new();
        private readonly Task _sendLoopTask;

        // ── P1-0 指标（Interlocked，热路径无锁） ──
        private long _queueEnqueued;
        private long _queueDequeued;
        private long _queueSucceeded;
        private long _queueFailed;
        private long _queueRejected;
        private long _queueCanceled;
        private long _queueWaitTicks;
        private long _dispatchForwarded;

        // ── P1-1 诊断缓存：TTL + 单飞，避免 UI 轮询阻塞/重复打驱动 ──
        private readonly TimeSpan _diagnosticsCacheTtl;
        private readonly ConcurrentDictionary<int, SnapshotCache<CanBusState>> _busStateCaches = new();
        private readonly ConcurrentDictionary<int, SnapshotCache<CanErrorCounters?>> _errorCountersCaches = new();
        private readonly ConcurrentDictionary<int, SnapshotCache<double>> _busLoadCaches = new();

        // P1-26 修复：构造失败不再置 null——以 NullCanService 空对象替代（查询路径零判空，
        // 降级策略归属空对象类型；连接路径由显式可用性检查给出精确错误信息）
        private ICanService _currentService = NullCanService.Instance;
        private CanHardwareType _currentType;
        private int _disposed; // 修复 P2-2：0=未释放, 1=已释放，使用 Interlocked 保证可见性

        // ── 发送让路：高优先级（手动/诊断）发送的排队+在途数量，推送当前驱动供周期任务让路 ──
        private int _highPriorityTxPending;
        private volatile ICanTxFlowSignal? _txFlowSignal;

        /// <summary>当前硬件类型</summary>
        public CanHardwareType CurrentHardwareType
        {
            get { _serviceLock.EnterReadLock(); try { return _currentType; } finally { _serviceLock.ExitReadLock(); } }
        }

        /// <summary>
        /// 当前驱动的能力声明：仅识别实现了 <see cref="ICanCapabilityProvider"/> 的服务，
        /// 其余（含空对象）按 None 处理，调用方据此降级，不影响收发主路径。
        /// </summary>
        public CanCapabilities Capabilities
        {
            get
            {
                _serviceLock.EnterReadLock();
                try
                {
                    return _currentService is ICanCapabilityProvider provider
                        ? provider.Capabilities
                        : CanCapabilities.None;
                }
                finally { _serviceLock.ExitReadLock(); }
            }
        }

        /// <summary>
        /// 转发当前驱动的控制器状态查询（走 Manager 快照缓存）；驱动未实现 <see cref="ICanDiagnostics"/>
        /// 或能力位不含 <see cref="CanCapabilities.BusState"/> 时返回 Unknown。
        /// BusOff 恢复等时效敏感路径改用 <see cref="SampleRecoveryBusStateAsync"/> 直接采样驱动。
        /// </summary>
        public async Task<CanBusState> GetBusStateAsync(int channel, CancellationToken cancellationToken = default)
        {
            ICanService service;
            _serviceLock.EnterReadLock();
            try { service = _currentService; }
            finally { _serviceLock.ExitReadLock(); }

            if (service is ICanDiagnostics diagnostics
                && service is ICanCapabilityProvider provider
                && provider.Capabilities.Supports(CanCapabilities.BusState))
            {
                var cache = _busStateCaches.GetOrAdd(
                    channel, _ => new SnapshotCache<CanBusState>(_diagnosticsCacheTtl));
                return await cache.GetAsync(
                    ct => diagnostics.GetBusStateAsync(channel, ct),
                    cancellationToken,
                    forceRefresh: false).ConfigureAwait(false);
            }
            return CanBusState.Unknown;
        }

        /// <summary>
        /// 转发当前驱动的错误计数器查询；驱动未实现 <see cref="ICanDiagnostics"/>
        /// 或能力位不含 <see cref="CanCapabilities.ErrorCounters"/> 时返回 null。
        /// </summary>
        public Task<CanErrorCounters?> GetErrorCountersAsync(int channel, CancellationToken cancellationToken = default)
        {
            ICanService service;
            _serviceLock.EnterReadLock();
            try { service = _currentService; }
            finally { _serviceLock.ExitReadLock(); }

            if (service is ICanDiagnostics diagnostics
                && service is ICanCapabilityProvider provider
                && provider.Capabilities.Supports(CanCapabilities.ErrorCounters))
            {
                var cache = _errorCountersCaches.GetOrAdd(
                    channel, _ => new SnapshotCache<CanErrorCounters?>(_diagnosticsCacheTtl));
                return cache.GetAsync(
                    ct => diagnostics.GetErrorCountersAsync(channel, ct),
                    cancellationToken);
            }
            return Task.FromResult<CanErrorCounters?>(null);
        }

        /// <summary>指定通道当前是否可提供控制器状态（驱动实现精确能力接口时按其结果）。</summary>
        public bool IsBusStateSupported(int channel)
        {
            _serviceLock.EnterReadLock();
            try
            {
                return _currentService is not ICanChannelDiagnostics diagnostics
                    || diagnostics.IsBusStateSupported(channel);
            }
            finally { _serviceLock.ExitReadLock(); }
        }

        /// <summary>指定通道当前是否可提供 TEC/REC 错误计数器（驱动实现精确能力接口时按其结果）。</summary>
        public bool IsErrorCountersSupported(int channel)
        {
            _serviceLock.EnterReadLock();
            try
            {
                return _currentService is not ICanChannelDiagnostics diagnostics
                    || diagnostics.IsErrorCountersSupported(channel);
            }
            finally { _serviceLock.ExitReadLock(); }
        }

        /// <summary>当前服务是否可用（空对象 / 已释放视为不可用）</summary>
        public bool IsAvailable
        {
            get
            {
                if (Volatile.Read(ref _disposed) != 0) { return false; }
                _serviceLock.EnterReadLock();
                try
                {
                    return !_currentService.IsNullObject
                        && !_currentService.IsDisposed;
                }
                finally { _serviceLock.ExitReadLock(); }
            }
        }

        /// <summary>
        /// P1-26：当前服务是否可用（连接路径的显式可用性检查——空对象/已释放时返回 false）。
        /// 读锁保护，与 IsAvailable 语义一致但供需要精确分支的交互操作使用。
        /// </summary>
        private bool IsCurrentServiceAvailable
        {
            get
            {
                _serviceLock.EnterReadLock();
                try
                {
                    return !_currentService.IsNullObject
                        && !_currentService.IsDisposed;
                }
                finally { _serviceLock.ExitReadLock(); }
            }
        }

        /// <summary>
        /// 设置指定通道的接收过滤规则（阶段 4）。
        /// 软件过滤由硬件服务基类统一实现，因此所有硬件驱动均支持。
        /// </summary>
        public bool SetReceiveFilters(int channel, IReadOnlyList<CanFilter> filters)
        {
            try
            {
                var svc = GetCurrentService(out _);
                if (svc is ICanFilterControl control)
                {
                    control.SetReceiveFilters(channel, filters);
                    return true;
                }
                return false;
            }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw;
                _log?.Warn($"[CAN] 设置通道 {channel} 接收过滤失败: {ex.Message}");
                return false;
            }
        }

        /// <summary>读取指定通道当前生效的接收过滤规则；不支持时返回空集合。</summary>
        public IReadOnlyList<CanFilter> GetReceiveFilters(int channel)
        {
            try
            {
                var svc = GetCurrentService(out _);
                if (svc is ICanFilterControl control)
                {
                    return control.GetReceiveFilters(channel);
                }
                return Array.Empty<CanFilter>();
            }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw;
                _log?.Debug($"[CAN] 读取通道 {channel} 接收过滤失败: {ex.Message}");
                return Array.Empty<CanFilter>();
            }
        }

        /// <summary>指定通道是否处于只听模式（未连接/普通模式返回 false）。</summary>
        public bool IsListenOnly(int channel)
        {
            try
            {
                var svc = GetCurrentService(out _);
                return !svc.IsNullObject && !svc.IsDisposed && svc.IsListenOnly(channel);
            }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw;
                _log?.Debug($"[CAN] 查询通道 {channel} 只听模式失败: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 启动/替换驱动层周期发送（阶段 4）。
        /// 调度器位于服务层，不依赖 UI 线程；关闭页面不会隐式停止。
        /// </summary>
        public async Task<bool> StartCyclicAsync(CanMessage frame, TimeSpan period)
        {
            try
            {
                ThrowIfDisposed();
                using var gate = await _switchLock.AcquireAsync().ConfigureAwait(false);
                if (GetCloseStatus(frame.Channel) is { Stage: not CanCloseStage.Closed }) return false;
                var svc = GetCurrentService(out _);
                if (svc is ICyclicTx cyclic)
                {
                    await cyclic.StartCyclicAsync(frame, period);
                    return true;
                }
                return false;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw;
                _log?.Warn($"[CAN] 启动通道 {frame?.Channel} 周期发送失败: {ex.Message}");
                return false;
            }
        }

        /// <summary>停止指定通道的驱动层周期发送。</summary>
        public async Task<bool> StopCyclicAsync(int channel)
        {
            try
            {
                ThrowIfDisposed();
                using var gate = await _switchLock.AcquireAsync().ConfigureAwait(false);
                var svc = GetCurrentService(out _);
                if (svc is ICyclicTx cyclic)
                {
                    await cyclic.StopCyclicAsync(channel);
                    return true;
                }
                return false;
            }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw;
                _log?.Warn($"[CAN] 停止通道 {channel} 周期发送失败: {ex.Message}");
                return false;
            }
        }

        /// <summary>停止所有通道的驱动层周期发送。</summary>
        public void StopAllCyclic()
        {
            try
            {
                var svc = GetCurrentService(out _);
                if (svc is ICyclicTx cyclic)
                {
                    cyclic.StopAllCyclic();
                }
            }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw;
                _log?.Warn($"[CAN] 停止全部周期发送失败: {ex.Message}");
            }
        }

        /// <summary>指定通道是否存在活动的驱动层周期任务。</summary>
        public bool IsCyclicActive(int channel)
        {
            try
            {
                var svc = GetCurrentService(out _);
                return svc is ICyclicTx cyclic && cyclic.IsCyclicActive(channel);
            }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw;
                return false;
            }
        }

        /// <summary>当前服务已连接的通道编号列表（多通道场景完整返回）。</summary>
        public IReadOnlyList<int> ConnectedChannels
        {
            get
            {
                _serviceLock.EnterReadLock();
                try { return _currentService?.GetConnectedChannels() ?? Array.Empty<int>(); }
                finally { _serviceLock.ExitReadLock(); }
            }
        }

        /// <summary>观察者主题，所有硬件实例的报文/状态变更均通过此主题分发</summary>
        public Observer.CanMessageSubject MessageSubject { get; }

        /// <summary>发送队列当前积压数量（监控用）</summary>
        public int PendingSendCount => _sendQueue.Count;

        /// <summary>
        /// 获取 CAN 指标快照（P1-0）：驱动通道计数 + 发送队列 + 派发层。
        /// 纯内存读取，不触发原生调用，可在 UI 线程低频轮询。
        /// </summary>
        public CanMetricsSnapshot GetMetricsSnapshot()
        {
            CanMetricsSnapshot serviceSnapshot;
            try
            {
                serviceSnapshot = GetCurrentService(out _).GetMetricsSnapshot();
            }
            catch
            {
                serviceSnapshot = CanMetricsSnapshot.Empty;
            }

            long dequeued = Interlocked.Read(ref _queueDequeued);
            double avgWaitMs = dequeued == 0
                ? 0
                : Interlocked.Read(ref _queueWaitTicks) * 1000.0
                  / Stopwatch.Frequency / dequeued;

            return new CanMetricsSnapshot(
                DateTimeOffset.Now,
                serviceSnapshot.Channels,
                new CanQueueMetrics(
                    _sendQueue.Count,
                    CanSendQueue.MaxCapacity,
                    Interlocked.Read(ref _queueEnqueued),
                    dequeued,
                    Interlocked.Read(ref _queueSucceeded),
                    Interlocked.Read(ref _queueFailed),
                    _sendQueue.EvictedCount,
                    Interlocked.Read(ref _queueRejected),
                    Interlocked.Read(ref _queueCanceled),
                    avgWaitMs),
                new CanDispatchMetrics(
                    Interlocked.Read(ref _dispatchForwarded),
                    MessageSubject.DroppedCount,
                    MessageSubject.PendingCount,
                    MessageSubject.ObserverCount));
        }

        // ── P2-2：BusOff 自动恢复 ──
        private readonly CancellationTokenSource _recoveryCts = new();
        private Task? _recoveryTask;
        /// <summary>每次用户连接创建独立实例；即使复用配置和驱动也能识别过期恢复任务。</summary>
        private sealed class RecoverySession(ICanService service, CanChannelConfig config)
        {
            internal ICanService Service { get; } = service;
            internal CanChannelConfig Config { get; } = config;
            // 只由单个监控循环推进；退避保存到期时刻，不阻塞其他通道采样。
            internal int Samples;
            internal int Attempt;
            internal long? Due;
            internal bool RetryFailedRecovery;
            /// <summary>上次强制驱动刷新诊断缓存的时刻（TickCount64），用于 P0-2 节流。</summary>
            internal long LastForcedRefreshTick;
        }

        private readonly ConcurrentDictionary<int, RecoverySession> _recoverySessions = new();

        /// <summary>
        /// BusOff 自动恢复策略（P2-2）。始终启用有限重试，仅可调整次数/退避/采样周期。
        /// </summary>
        public CanBusRecoveryOptions BusRecoveryOptions { get; set; } = CanBusRecoveryOptions.Default;

        /// <summary>BusOff 恢复进展事件（Recovering/Recovered/Exhausted）。</summary>
        public event EventHandler<CanBusRecoveryEvent>? BusRecoveryStateChanged;

        public CanServiceManager(ICanServiceFactory factory) : this(factory, null) { }

        /// <summary>支持注入日志服务（P2-5 修复）
        /// 同时把 log 注入到内部 CanMessageSubject，让硬件层观察者异常走统一日志（修复 P2-7 增强）</summary>
        public CanServiceManager(ICanServiceFactory factory, ILogService? log)
            : this(factory, log, null)
        {
        }

        /// <summary>支持注入日志服务与诊断缓存 TTL（P1-1；TTL 默认取 <see cref="CanDiagnosticsOptions.SampleIntervalMs"/>）。</summary>
        public CanServiceManager(
            ICanServiceFactory factory, ILogService? log, TimeSpan? diagnosticsCacheTtl)
        {
            _factory = factory ?? throw new ArgumentNullException(nameof(factory));
            _log = log;
            _diagnosticsCacheTtl = diagnosticsCacheTtl
                ?? TimeSpan.FromMilliseconds(CanDiagnosticsOptions.SampleIntervalMs);
            _sendQueue = new CanSendQueue(log);
            // P2-7 增强：内部 Subject 也注入日志，硬件层 / 转发层异常统一归集
            MessageSubject = new Observer.CanMessageSubject(log);
            _currentType = CanHardwareType.KVASER;

            // 构造期获取初始服务可能抛异常（如硬件库未安装、DI 解析失败）。
            // P1-26 修复：失败时以 NullCanService 空对象降级（查询零判空），
            // 调用方经 IsAvailable / IsCurrentServiceAvailable 感知，或通过 SwitchHardwareAsync 重新激活。
            try
            {
                _currentService = _factory.GetOrCreate(_currentType);
            }
            catch (Exception ex)
            {
                _log?.Error($"[CAN] Manager 构造期获取初始服务失败 (type={_currentType}): {ex.Message}");
                _currentService = NullCanService.Instance;
            }

            AttachTxFlowSignal(_currentService);
            RegisterForwarding();

            // 启动后台发送消费者
            _sendLoopTask = Task.Run(RunSendLoopAsync);

            // 启动 BusOff 恢复监控（P2-2；仅在已连接时采样，始终启用有限重试）
            _recoveryTask = Task.Run(() => RunBusRecoveryLoopAsync(_recoveryCts.Token));
        }

        #region 硬件切换

        /// <summary>
        /// 运行时切换 CAN 硬件类型。
        /// 会先断开旧服务的所有连接并清理转发观察者，再激活新服务，
        /// 最后<b>在激活点强制新驱动重枚举设备通道</b>（见方法内注释：非激活驱动收不到
        /// 设备插拔事件，其设备视图可能停留在上次激活时刻）。
        /// </summary>
        public async Task SwitchHardwareAsync(CanHardwareType newType, CancellationToken ct = default)
        {
            ThrowIfDisposed();

            // P1-26：RAII 作用域句柄——切换期间连接/断开自动互斥，作用域结束自动释放
            using var gate = await _switchLock.AcquireAsync(ct);
            ct.ThrowIfCancellationRequested();

            var oldService = GetCurrentService(out _);
            // 不在全局门闩内等待慢关闭：拒绝本次切换，让其它通道仍能操作。
            if (oldService is ICanCloseProgress { SupportsIndependentChannelClose: true })
            {
                lock (_closeState)
                    if (_closeOperations.Values.Any(op => IsCloseUnconfirmed(op.Status.Stage)))
                        throw new CanServiceException("旧驱动存在未确认关闭的通道，请确认断开后再切换",
                            domain: CanErrorDomain.Manager);
            }

            // 切换前清理旧服务的转发观察者，避免泄漏（构造期失败时 oldService 为空对象）
            if (!oldService.IsNullObject)
            {
                var retiredChannels = new List<int>(_sendSessions.Keys);
                foreach (var channel in retiredChannels)
                    await RetireSendSessionAsync(channel);
                // 断开失败时保留旧服务及其观察者，允许用户重试。
                // P1-4：旧服务仍在位，必须回滚已摘除的发送会话与恢复会话，
                // 否则所有通道会被误判为“未连接或正在关闭”，既无法发送也无法自动恢复。
                try
                {
                    await DisconnectAllAsync(oldService, ct);
                }
                catch
                {
                    RestoreSendSessions(oldService, retiredChannels);
                    throw;
                }
                _recoverySessions.Clear();
                try { oldService.DetachObserver(_internalForwarder!); }
                catch (Exception ex)
                {
                    // 切换清理路径不外抛：致命异常仍向上传播（AGENTS §5.2），其余记日志（§5.2.1-1）
                    if (FatalExceptionClassifier.IsFatal(ex)) throw;
                    _log?.Debug($"[CAN] 切换硬件时注销旧服务转发观察者失败: {ex.Message}");
                }
                UnsubscribeBusErrorSource(oldService);
            }

                // 切换到新服务
                var newService = _factory.GetOrCreate(newType);

                _serviceLock.EnterWriteLock();
                try
                {
                    _currentService = newService;
                    _currentType = newType;
                }
                finally { _serviceLock.ExitWriteLock(); }

                lock (_closeState)
                {
                    _closeHardware = newType;
                    _closeOperations.Clear();
                    _generations.Clear();
                }
                // 切换驱动后旧快照立即失效，避免短暂返回上一驱动的诊断值
                InvalidateAllDiagnostics();

                // 让路信号随服务切换重挂，并同步当前占用数
                AttachTxFlowSignal(newService);

                // 新服务注册事件转发
                RegisterForwarding();

                // 激活点强制重枚举设备通道（跨类型热插拔缺陷修复）：
                // 设备插拔事件（WM_DEVICECHANGE → VM 重扫描）只重扫"当前激活驱动"，
                // 非激活驱动在此期间收不到任何重扫，其设备视图会停留在上次激活时刻——
                // Kvaser 的 CANlib 通道表在库加载时建立，不随 PnP 变化自动更新；
                // TOSUN 的 server 映射缓存同理。表现为"TOSUN 激活时插入 Kvaser 设备，
                // 再切回 Kvaser 通道列表为空"。在此强制新驱动重扫描即可覆盖所有切换入口
                // （驱动下拉、打开 TSMaster GUI 前的自动切换等），无需调用点逐个打补丁。
                // 硬件 IO 放后台线程（P1-15），复用 RefreshAvailableChannels 的多态分派与降级日志。
                await Task.Run(() => RefreshAvailableChannels(), ct);
            // P1-26：RAII 作用域句柄自动释放执行权（不再需要 finally Release）
        }

        #endregion

        #region CAN 操作

        /// <summary>
        /// 连接指定通道并启动接收监听。
        /// 内部委托给 ConnectChannelDetailedAsync 获取详细结果后转换为 bool。
        /// </summary>
        public async Task<bool> ConnectChannelAsync(CanChannelConfig config, CancellationToken ct = default)
        {
            var result = await ConnectChannelDetailedAsync(config, ct);
            return result.IsSuccess;
        }

        /// <summary>
        /// 连接指定通道并返回详细操作结果。
        /// 内部在 _switchLock 保护下执行获取服务 → 连接 → 启动接收的原子操作。
        /// </summary>
        public async Task<CanOperationResult> ConnectChannelDetailedAsync(CanChannelConfig config, CancellationToken ct = default)
        {
            ThrowIfDisposed();

            // P1-26：RAII 作用域句柄——连接期间切换/断开自动互斥，作用域结束自动释放
            using var gate = await _switchLock.AcquireAsync(ct);
            return await ConnectChannelCoreAsync(config, ct);
        }

        /// <summary>
        /// 连接原子性模板（P1-26）：获取服务 → 连接 → 启动接收；任一步失败即回滚已建立连接。
        /// 回滚不变量单一归属：连接绝不半途而废（通道已打开却返回失败）。
        /// </summary>
        private async Task<CanOperationResult> ConnectChannelCoreAsync(CanChannelConfig config, CancellationToken ct,
            bool isRecovery = false)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                var svc = GetCurrentService(out _);

                // P1-26：连接路径显式可用性检查（空对象/已释放 → 精确错误信息）
                if (!IsCurrentServiceAvailable)
                {
                    var ex = new CanServiceException(
                        "当前硬件服务不可用（驱动加载失败），请切换硬件类型后重试",
                        domain: CanErrorDomain.Manager,
                        sendStatus: CanSendStatus.NotConnected);
                    _log?.Error(ex.Message);
                    return CanOperationResult.Fail(ex.Message, ex);
                }

                // 即使打开失败也可能留下回滚待清理的句柄，不能复用上次的 Closed 快照。
                lock (_closeState)
                {
                    if (_closeOperations.TryGetValue(config.ChannelNumber, out var closing)
                        && closing.Status.Stage != CanCloseStage.Closed)
                        return CanOperationResult.Fail($"Ch{config.ChannelNumber} 关闭未确认，请先完成断开");
                    _generations[config.ChannelNumber] = ++_nextGeneration;
                    _closeOperations.Remove(config.ChannelNumber);
                }
                var previous = await RetireSendSessionAsync(config.ChannelNumber);
                bool ok;
                try { ok = await svc.ConnectAsync(config, ct); }
                catch (CanChannelConfigurationConflictException)
                {
                    // 驱动明确保证原连接未被改动；旧队列已失效，只重新开放新的发送。
                    if (previous != null) _sendSessions[config.ChannelNumber] = new CanSendSession(svc);
                    throw;
                }
                if (!ok)
                {
                    var msg = $"通道连接失败: 通道 {config.ChannelNumber} 可能被占用或波特率 {config.Baudrate} 不支持";
                    _log?.Error(msg);
                    return CanOperationResult.Fail(msg);
                }

                try
                {
                    await svc.StartReceiveAsync(config.ChannelNumber, ct);
                }
                catch (Exception ex)
                {
                    // P1-26：启动接收失败 → 回滚已建立的连接（避免通道占用悬挂）
                    _log?.Error(ex, $"[CAN] 通道 {config.ChannelNumber} 启动接收失败，回滚连接");
                    try { await svc.DisconnectAsync(config.ChannelNumber, CancellationToken.None); }
                    catch (Exception rollbackEx)
                    {
                        _log?.Warn($"[CAN] 回滚断开失败 (Ch={config.ChannelNumber}): {rollbackEx.Message}");
                    }
                    return CanOperationResult.Fail($"启动接收失败: {ex.Message}", ex,
                        (ex as CanServiceException)?.ErrorCode ?? 0);
                }

                InvalidateDiagnostics(config.ChannelNumber);
                _sendSessions[config.ChannelNumber] = new CanSendSession(svc);
                // P2-2：记录“当前连接配置”，供 BusOff 恢复重连使用
                if (!isRecovery) _recoverySessions[config.ChannelNumber] = new RecoverySession(svc, config);
                return CanOperationResult.Success;
            }
            catch (OperationCanceledException)
            {
                _log?.Warn($"[CAN] 通道连接已取消 (Ch={config.ChannelNumber})");
                return CanOperationResult.Fail("操作已取消");
            }
            catch (CanServiceException ex)
            {
                _log?.Error($"[CAN] 通道连接失败 (Code={ex.ErrorCode}): {ex.Message}");
                return CanOperationResult.Fail(ex.Message, ex, ex.ErrorCode);
            }
            catch (Exception ex)
            {
                _log?.Error(ex, $"[CAN] 通道连接异常 (Ch={config.ChannelNumber}): {ex.Message}");
                return CanOperationResult.Fail($"通道连接异常: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// 断开指定通道（P1-26：纳入切换串行化——与 Switch/Connect 互斥）。
        /// </summary>
        public async Task DisconnectChannelAsync(int channel, CancellationToken ct = default)
        {
            var op = StartClose(channel, ct);
            await op.Done.Task.WaitAsync(ct).ConfigureAwait(false);
            if (op.Status.Error is { } error) ExceptionDispatchInfo.Capture(error).Throw();
        }

        /// <summary>一次连接的关闭尝试；单个后台任务写入阶段，读取者只取不可变快照。</summary>
        private sealed class CloseOperation(CanHardwareType hardware, int channel, long generation)
        {
            private readonly long _started = Stopwatch.GetTimestamp();
            internal readonly TaskCompletionSource Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private volatile CanCloseSnapshot _status = new(hardware, channel, generation, CanCloseStage.WaitingForGate, TimeSpan.Zero);
            internal CanCloseSnapshot Status
            {
                get
                {
                    var state = _status;
                    return state.Stage is CanCloseStage.Closed or CanCloseStage.Failed ? state
                        : state with { Elapsed = Stopwatch.GetElapsedTime(_started) };
                }
            }
            internal void Report(CanCloseStage stage) => Set(stage, null);
            internal void Set(CanCloseStage stage, Exception? error)
            {
                var current = _status;
                if (current.Stage is CanCloseStage.Closed or CanCloseStage.Failed) return;
                _status = current with { Stage = stage, Elapsed = Stopwatch.GetElapsedTime(_started), Error = error };
            }
        }

        // 只保护连接代次及其唯一关闭操作。查询不获取切换门闩或驱动锁。
        private readonly object _closeState = new();
        private CanHardwareType _closeHardware = CanHardwareType.KVASER;
        private long _nextGeneration;
        private readonly Dictionary<int, long> _generations = new();
        private readonly Dictionary<int, CloseOperation> _closeOperations = new();

        /// <inheritdoc />
        public CanCloseSnapshot? GetCloseStatus(int channel)
        {
            lock (_closeState) return _closeOperations.GetValueOrDefault(channel)?.Status;
        }

        /// <inheritdoc />
        public async Task<CanCloseSnapshot> CloseChannelAsync(int channel, TimeSpan wait, CancellationToken ct = default)
        {
            if (wait < TimeSpan.Zero || wait.TotalMilliseconds > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(wait));
            var op = StartClose(channel, ct);
            try { await op.Done.Task.WaitAsync(wait, ct).ConfigureAwait(false); }
            catch (TimeoutException) { return op.Status; }
            return op.Status;
        }

        private CloseOperation StartClose(int channel, CancellationToken ct)
        {
            ThrowIfDisposed();
            ct.ThrowIfCancellationRequested();
            CloseOperation op;
            lock (_closeState)
            {
                if (_closeOperations.TryGetValue(channel, out var previous) &&
                    (!previous.Done.Task.IsCompleted || previous.Status.Stage != CanCloseStage.Failed)) return previous;
                op = NewCloseOperation(channel);
                _closeOperations[channel] = op;
            }
            _ = ExecuteCloseAsync(channel, op);
            return op;
        }

        // 在 _closeState 锁内调用。未通过 Manager 打开的句柄在首次观察时取得代次。
        private CloseOperation NewCloseOperation(int channel)
        {
            if (!_generations.TryGetValue(channel, out var generation))
                _generations[channel] = generation = ++_nextGeneration;
            return new(_closeHardware, channel, generation);
        }

        private async Task ExecuteCloseAsync(int channel, CloseOperation op)
        {
            try
            {
                using var gate = await _switchLock.AcquireAsync().ConfigureAwait(false);
                bool superseded;
                lock (_closeState)
                    superseded = !ReferenceEquals(_closeOperations.GetValueOrDefault(channel), op);
                if (superseded)
                {
                    // 通道已被切换或重连流程收尾，关闭目标已不存在；按完成处理，避免向调用方报告假失败。
                    op.Set(CanCloseStage.Closed, null);
                    op.Done.TrySetResult();
                    return;
                }
                _recoverySessions.TryRemove(channel, out _);
                op.Report(CanCloseStage.DrainingWrites);
                var svc = _currentService;
                _sendSessions.TryRemove(channel, out var session);
                var drained = session?.Writes.CloseAsync() ?? Task.CompletedTask;
                // 关闭标记和发送入口已在门内提交。全局连接型驱动仍持门到真实断开。
                if (svc is ICanCloseProgress { SupportsIndependentChannelClose: true }) gate.Dispose();
                await drained.ConfigureAwait(false);
                await CloseDriverAsync(svc, channel, op).ConfigureAwait(false);
                InvalidateDiagnostics(channel);
                op.Report(CanCloseStage.Closed);
            }
            catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex)) { op.Set(CanCloseStage.Failed, ex); }
            catch (Exception ex)
            {
                // 致命异常同样落 Failed，保证查询方看到终态；异常本身继续上抛。
                op.Set(CanCloseStage.Failed, ex);
                op.Done.TrySetException(ex);
                return;
            }
            op.Done.TrySetResult();
        }

        // WaitingForGate 表示关闭尚未开始（正排队等切换门闩），由切换前的 DisconnectAll 收尾，不算未确认。
        private static bool IsCloseUnconfirmed(CanCloseStage stage) => stage is
            CanCloseStage.DrainingWrites or CanCloseStage.DisconnectingDriver
            or CanCloseStage.DrainingNativeCalls or CanCloseStage.WaitingForReceiveExit
            or CanCloseStage.ClosingHandle or CanCloseStage.Failed;

        private static Task CloseDriverAsync(ICanService svc, int channel, CloseOperation op)
        {
            op.Report(CanCloseStage.DisconnectingDriver);
            return Task.Run(() => svc is ICanCloseProgress driver
                ? driver.DisconnectWithProgressAsync(channel, op.Report, CancellationToken.None)
                : svc.DisconnectAsync(channel, CancellationToken.None), CancellationToken.None);
        }

        // 退出已排空并永久关闭切换门闩，不能再通过 StartClose 重新获取它。
        private async Task CloseDuringShutdownAsync(int channel)
        {
            CloseOperation op;
            lock (_closeState) _closeOperations[channel] = op = NewCloseOperation(channel);
            try
            {
                await CloseDriverAsync(_currentService, channel, op).ConfigureAwait(false);
                op.Report(CanCloseStage.Closed);
            }
            catch (Exception ex)
            {
                op.Set(CanCloseStage.Failed, ex);
                throw;
            }
            finally { op.Done.TrySetResult(); }
        }

        private async Task<CanSendSession?> RetireSendSessionAsync(int channel)
        {
            if (!_sendSessions.TryRemove(channel, out var session)) return null;
            await session.Writes.CloseAsync().ConfigureAwait(false);
            return session;
        }

        /// <summary>
        /// P1-4：硬件切换在断开阶段失败时回滚发送会话。
        /// 只为旧服务上仍处于连接状态的通道重建会话——已成功断开的通道不得重新开放发送。
        /// 探测失败时按保守策略全部恢复，宁可让驱动回报发送失败，也不让通道永久失去发送能力。
        /// </summary>
        private void RestoreSendSessions(ICanService service, IReadOnlyCollection<int> channels)
        {
            HashSet<int>? connected = null;
            try { connected = new HashSet<int>(service.GetConnectedChannels()); }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw;
                _log?.Warn($"[CAN] 断开失败回滚时探测连接通道失败，恢复全部发送会话: {ex.Message}");
            }

            int restored = 0;
            foreach (int channel in channels)
            {
                if (connected != null && !connected.Contains(channel)) continue;
                _sendSessions[channel] = new CanSendSession(service);
                restored++;
            }
            if (restored > 0)
                _log?.Warn($"[CAN] 硬件切换断开失败，已回滚 {restored} 个通道的发送会话");
        }

        /// <summary>
        /// 异步发送 CAN 报文（带队列缓冲和流控）。
        /// 将报文写入有界队列（容量 1000，满时按淘汰策略丢弃最旧报文），
        /// 由后台消费者线程限流发送，并<b>等待该条目的完成信号</b>：
        /// 返回 true 表示硬件发送成功；false 表示入队被拒绝、条目被淘汰或硬件发送失败；
        /// 队列排空（Dispose）时抛出 TaskCanceledException，硬件发送异常时向上传播。
        /// P0-3 修复：队列保证每个条目的完成信号必定被触发（发送/淘汰/排空），调用方不会永久挂起。
        /// </summary>
        public async Task<bool> SendAsync(CanMessage message, CancellationToken ct = default)
        {
            var result = await SendFrameAsync(message, ct);
            // 保持旧契约：硬件发送异常向上传播；入队拒绝/淘汰/驱动返回失败仍返回 false
            if (!result.IsSuccess && result.Exception is { } ex)
                ExceptionDispatchInfo.Capture(ex).Throw();

            return result.IsSuccess;
        }

        /// <summary>
        /// 异步发送 CAN 报文（指定优先级/投递语义，P1-5）。
        /// High 优先级进入独立保留通道，不会被主通道周期帧洪峰淘汰；
        /// 保留通道满时返回 false（QueueFull，可重试），硬件异常仍向上传播。
        /// </summary>
        public async Task<bool> SendAsync(CanMessage message, CanSendOptions options, CancellationToken ct = default)
        {
            var result = await SendFrameAsync(message, options, ct);
            if (!result.IsSuccess && result.Exception is { } ex)
                ExceptionDispatchInfo.Capture(ex).Throw();

            return result.IsSuccess;
        }

        /// <summary>
        /// 异步发送单帧并返回带失败分类的详细结果（阶段 1：结果模型）。
        /// <para>
        /// 与 <see cref="SendAsync"/> 共用同一条队列与流控路径，区别仅在返回值：
        /// 入队拒绝/满队淘汰/驱动超时/未连接等失败原因通过 <see cref="CanSendStatus"/> 区分，
        /// 供批量发送、重试策略与统计归因。取消与释放语义保持不变。
        /// </para>
        /// </summary>
        public Task<CanSendResult> SendFrameAsync(CanMessage message, CancellationToken ct = default)
            => SendFrameAsync(message, CanSendOptions.Default, ct);

        /// <summary>
        /// 异步发送单帧并返回带失败分类与投递语义的详细结果。
        /// <para>
        /// <paramref name="options"/> 可请求等待总线 ACK；默认选项保持“已入队”语义。
        /// 等待 ACK 的超时会被限制在 1~60000 ms。
        /// </para>
        /// </summary>
        public async Task<CanSendResult> SendFrameAsync(
            CanMessage message, CanSendOptions options, CancellationToken ct = default)
        {
            ThrowIfDisposed();

            ct.ThrowIfCancellationRequested();
            if (!_sendSessions.TryGetValue(message.Channel, out var session))
            {
                var error = new CanServiceException($"通道 {message.Channel} 未连接或正在关闭",
                    domain: CanErrorDomain.Manager, sendStatus: CanSendStatus.NotConnected);
                return CanSendResult.Fail(CanSendStatus.NotConnected, error.Message, exception: error);
            }
            if (options.WaitForAck)
            {
                if (options.AckTimeoutMs <= 0)
                    options = options with { AckTimeoutMs = 1000 };
                else if (options.AckTimeoutMs > 60_000)
                    options = options with { AckTimeoutMs = 60_000 };
            }

            var entry = new SendEntry(message, options,
                new TaskCompletionSource<CanSendResult>(TaskCreationOptions.RunContinuationsAsynchronously)) { Session = session };
            using var registration = ct.Register(() => entry.CancelPending(ct));
            var completion = entry.Tcs.Task;
            if (_sendQueue.TryEnqueue(entry))
            {
                Interlocked.Increment(ref _queueEnqueued);
                // P1-5：只有高优先级发送才占用让路信号；普通/批量发送若也计数，
                // 会让周期报文在普通流量期间被持续跳拍（周期被无限拉长）。
                if (options.Priority == CanSendPriority.High)
                {
                    Interlocked.Increment(ref _highPriorityTxPending);
                    NotifyTxFlowSignal();
                    _ = completion.ContinueWith(
                        _ =>
                        {
                            Interlocked.Decrement(ref _highPriorityTxPending);
                            NotifyTxFlowSignal();
                        },
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }
                return await completion;
            }

            _log?.Warn($"[CAN] 发送队列不可用（已关闭或拒绝策略），拒绝入队 ID=0x{message.Id:X} Ch={message.Channel}");
            Interlocked.Increment(ref _queueRejected);
            // 队列已立即完成（QueueClosed / QueueFull），直接返回原因
            return await completion;
        }

        /// <summary>
        /// 重挂让路信号目标并同步当前占用数。服务不支持该能力（如 NullCanService）时静默跳过。
        /// </summary>
        private void AttachTxFlowSignal(ICanService service)
        {
            // 旧服务可能仍保留切换前的高占用计数，归零避免切回后周期任务永久让路
            _txFlowSignal?.SetHighPriorityPendingCount(0);
            _txFlowSignal = service as ICanTxFlowSignal;
            NotifyTxFlowSignal();
        }

        /// <summary>把当前高优先级发送占用数推送给驱动层；非阻塞、可并发调用。</summary>
        private void NotifyTxFlowSignal()
            => _txFlowSignal?.SetHighPriorityPendingCount(Volatile.Read(ref _highPriorityTxPending));

        #endregion

        #region 信息查询

        /// <summary>获取当前服务支持的波特率</summary>
        public IReadOnlyList<CanBaudrateInfo> GetBaudrates(bool isCanFd)
        {
            ThrowIfDisposed();
            return GetCurrentService(out _).GetBaudrateInfos(isCanFd);
        }

        /// <summary>枚举当前硬件驱动可用的通道编号</summary>
        /// <summary>
        /// 从厂商 server 重新读取"应用逻辑通道 → 物理硬件"映射。
        /// 阶段 2：只依赖 <see cref="ICanChannelMapping"/> 能力接口，不再判断具体驱动类型。
        /// </summary>
        public CanMappingRefreshResult RefreshTosunMappings()
        {
            try
            {
                var svc = GetCurrentService(out _);
                if (svc is ICanChannelMapping mapping)
                {
                    // 日志由驱动实现内部输出
                    return mapping.RefreshMappings();
                }
                return CanMappingRefreshResult.NotSupported();
            }
            catch (Exception ex)
            {
                return CanMappingRefreshResult.Failed(ex.Message);
            }
        }

        /// <summary>
        /// 应用 TOSUN 映射查询设置（应用名 + 全量映射要求），并使已加载的映射缓存失效。
        /// 阶段 2：只依赖 <see cref="ICanVendorSettings"/> 能力接口，不判断具体驱动类型。
        /// </summary>
        public CanOperationResult ApplyTosunMappingSettings(string? appName, bool requireFullChannelMapping)
        {
            try
            {
                var svc = GetCurrentService(out _);
                if (svc is ICanVendorSettings settings)
                {
                    string? error = settings.ApplyMappingSettings(appName, requireFullChannelMapping);
                    return error == null
                        ? CanOperationResult.Success
                        : CanOperationResult.Fail(error);
                }

                return CanOperationResult.Fail("当前驱动不支持 TOSUN 映射设置");
            }
            catch (CanServiceException ex)
            {
                return CanOperationResult.Fail(ex.Message, ex, ex.ErrorCode);
            }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw;
                return CanOperationResult.Fail($"应用 TOSUN 映射设置失败: {ex.Message}", ex);
            }
        }

        /// <summary>检查当前驱动是否已加载通道映射。
        /// 阶段 2：按 <see cref="ICanChannelMapping"/> 能力接口判断；不支持的驱动视为已加载。</summary>
        /// <returns>true=已加载映射，false=未加载映射或驱动不提供该能力</returns>
        public bool IsTosunMappingLoaded()
        {
            try
            {
                var svc = GetCurrentService(out _);
                if (svc is ICanChannelMapping mapping)
                {
                    return mapping.IsMappingLoaded;
                }
                return true;
            }
            catch (Exception ex)
            {
                // 查询失败按“视为已加载映射”降级（避免误提示用户刷新）：致命异常仍向上传播（AGENTS §5.2）
                if (FatalExceptionClassifier.IsFatal(ex)) throw;
                _log?.Debug($"[CAN] 查询通道映射状态失败，降级视为已加载: {ex.Message}");
                return true;
            }
        }

        /// <summary>
        /// 弹出厂商主窗口 + 硬件配置 + 通道映射窗口，并把 server 里真实生效的映射读回来。
        /// 阶段 2：只依赖 <see cref="ICanVendorGui"/> 能力接口，不判断具体驱动类型。
        /// 仅负责打开 GUI，不执行刷新操作；刷新由调用方按需触发。
        /// </summary>
        public async Task<bool> OpenTosunGuiAsync(CancellationToken ct = default)
        {
            var svc = GetCurrentService(out _);
            if (svc is ICanVendorGui gui)
            {
                return await gui.OpenMappingGuiAsync(ct);
            }
            return false;
        }

        public IReadOnlyList<CanChannelInfo> GetAvailableChannels()
        {
            ThrowIfDisposed();
            return GetCurrentService(out _).GetAvailableChannels();
        }

        /// <summary>
        /// 热插拔重扫描：强制当前硬件驱动重新枚举设备通道。
        /// 多态分派——驱动实现 <see cref="Abstractions.ICanDeviceScanner"/> 则调用其重扫描
        /// （Kvaser 走 canEnumHardwareEx 重建通道表、TOSUN 重读 server 映射）；不支持的驱动降级为普通枚举。
        /// 类型判定封装在 Manager 内，调用方（ViewModel）无硬件类型分支。
        /// </summary>
        public IReadOnlyList<CanChannelInfo> RefreshAvailableChannels()
        {
            ThrowIfDisposed();
            var svc = GetCurrentService(out _);
            try
            {
                return svc is Abstractions.ICanDeviceScanner scanner
                    ? scanner.RescanChannels()
                    : svc.GetAvailableChannels();
            }
            catch (Exception ex)
            {
                _log?.Warn($"[CAN] 热插拔通道重扫描失败：{ex.Message}");
                return Array.Empty<CanChannelInfo>();
            }
        }

        /// <summary>
        /// 处理 OS 层设备到达/移除事件，按物理在位精准裁剪通道（热插拔修复）。
        /// 物理在位裁剪已下沉到各驱动的通道枚举（基于 OS 层 USB 在线查询），
        /// 此处统一走重扫描，保留接口以兼容调用方。
        /// </summary>
        /// <param name="e">设备变更事件（含 Kind / Vid / Serial）。</param>
        /// <returns>裁剪后的当前通道列表。</returns>
        public IReadOnlyList<CanChannelInfo> ApplyPhysicalDeviceRemoval(DeviceChangeEventArgs e)
        {
            ThrowIfDisposed();
            // 物理在位裁剪已下沉到各驱动的 GetCurrentChannelMappings（基于 OS 层 USB 在线查询，
            // 不再依赖 WM_DEVICECHANGE 的具体移除事件）。此处统一走重扫描即可，保留接口以兼容调用方。
            return RefreshAvailableChannels();
        }

        /// <summary>获取当前已连接的有效通道</summary>
        public int GetConnectedChannel()
        {
            ThrowIfDisposed();
            return GetCurrentService(out _).GetConnectedChannel();
        }

        /// <summary>
        /// 获取当前 CAN 连接状态快照（安全的单一查询入口）。
        /// 封装内部降级：服务未初始化（构造失败置空）/ 已释放 / 查询失败时
        /// 返回安全默认值，不向调用方抛出异常。
        /// </summary>
        public CanConnectionSnapshot GetConnectionSnapshot()
        {
            // 单次读锁同时读取类型与服务引用，避免 SwitchHardwareAsync 并发切换期间的撕裂读取
            CanHardwareType type;
            ICanService? svc;
            _serviceLock.EnterReadLock();
            try
            {
                type = _currentType;
                svc = _currentService;
            }
            finally { _serviceLock.ExitReadLock(); }

            // P1-26：空对象/已释放/构造失败降级 → 安全默认值（快照标记不可用）
            if (Volatile.Read(ref _disposed) != 0
                || svc.IsNullObject
                || svc.IsDisposed)
                return CanConnectionSnapshot.Unavailable(type);

            try
            {
                int ch = svc.GetConnectedChannel();
                if (ch < 0)
                    return new CanConnectionSnapshot(type, isAvailable: true, channel: -1, channelName: "—");

                var channelName = svc.GetAvailableChannels()
                    .FirstOrDefault(c => c.ChannelValue == ch)?.ChannelName ?? $"CH{ch}";
                return new CanConnectionSnapshot(type, isAvailable: true, channel: ch, channelName: channelName);
            }
            catch (Exception ex)
            {
                // 查询失败只影响状态展示，不影响调用方主流程：记录并返回安全默认值
                _log?.Error(ex, "[CAN] 获取连接状态快照失败，返回安全默认值");
                return new CanConnectionSnapshot(type, isAvailable: true, channel: -1, channelName: "—");
            }
        }

        /// <summary>
        /// 获取指定通道的 CAN 总线负载率。
        /// 未声明 <see cref="CanCapabilities.BusUsage"/> 时返回 -1 且不查询驱动（P2：与诊断契约一致）。
        /// </summary>
        public Task<double> GetBusLoadAsync(int channel, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            var service = GetCurrentService(out _);
            if (!service.Capabilities.Supports(CanCapabilities.BusUsage))
                return Task.FromResult(-1d);

            var cache = _busLoadCaches.GetOrAdd(
                channel, _ => new SnapshotCache<double>(_diagnosticsCacheTtl));
            return cache.GetAsync(
                innerCt => service.GetBusLoadAsync(channel, innerCt),
                ct);
        }

        /// <summary>
        /// 获取指定通道自本次连接起累计收到的总线错误帧数（硬件级错误事件计数，UI 提示用）。
        /// 未声明 <see cref="CanCapabilities.ErrorFrameCount"/> 时返回 -1 且不查询驱动（P2）。
        /// </summary>
        public Task<long> GetErrorFrameCountAsync(int channel, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            var service = GetCurrentService(out _);
            if (!service.Capabilities.Supports(CanCapabilities.ErrorFrameCount))
                return Task.FromResult(-1L);

            // 错误帧计数是轻量累计值：Kvaser 读采样缓存，TOSUN 在驱动内部对 cbsAllErrorFrame
            // 做 150ms TTL 复用（避免高频轮询重复触发原生统计调用），Manager 层不再叠加缓存。
            return service.GetErrorFrameCountAsync(channel, ct);
        }

        /// <summary>
        /// 获取错误帧计数及其实际来源，供 UI 标注“官方统计 / 回调兜底”。
        /// </summary>
        public Task<CanErrorFrameCount> GetErrorFrameCountDetailAsync(int channel, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            var service = GetCurrentService(out _);
            if (!service.Capabilities.Supports(CanCapabilities.ErrorFrameCount))
                return Task.FromResult(new CanErrorFrameCount(-1L, CanErrorFrameCountSource.Unknown));

            return service.GetErrorFrameCountDetailAsync(channel, ct);
        }

        /// <summary>
        /// 获取指定通道自本次连接起累计的本节点发送错误事件数（TXERR 上升沿，单位为事件）。
        /// 能力位没有独立的"本节点发送错误"声明，是否可取得由驱动自行判定（不支持返回 -1）。
        /// </summary>
        public Task<long> GetLocalTxErrorCountAsync(int channel, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            return GetCurrentService(out _).GetLocalTxErrorCountAsync(channel, ct);
        }

        /// <summary>强制刷新通道诊断缓存（错误事件后立即取新快照）。</summary>
        public Task RefreshDiagnosticsAsync(int channel, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            return GetCurrentService(out _).RefreshDiagnosticsAsync(channel, ct);
        }

        #endregion

        #region 观察者管理

        /// <summary>
        /// 注册观察者到 Manager 统一主题（仅此一层，避免双重通知）。
        /// 硬件层消息已通过内部转发通道汇总到本层 MessageSubject。
        /// </summary>
        public void AttachObserver(ICanMessageObserver observer)
        {
            ThrowIfDisposed();
            // 只注册到 Manager 层 MessageSubject，不直接注册到硬件层
            // 硬件层消息已通过 RegisterForwarding() 内部的 _internalForwarder 转发到此
            MessageSubject.Attach(observer);
            _log?.Info($"[Mgr] 观察者已注册: {observer.ObserverId} (当前总数={MessageSubject.ObserverCount})");
        }

        /// <summary>注销观察者</summary>
        public void DetachObserver(ICanMessageObserver observer)
        {
            ThrowIfDisposed();
            MessageSubject.Detach(observer);
        }

        #endregion

        #region 内部方法

        private ICanMessageObserver? _internalForwarder;
        private ICanBusErrorSource? _busErrorSource;

        /// <inheritdoc />
        public event EventHandler<CanBusError>? BusError;

        private ICanService GetCurrentService(out CanHardwareType type)
        {
            _serviceLock.EnterReadLock();
            try
            {
                type = _currentType;
                // P1-26：永不为 null——构造失败/切换失败时为 NullCanService 空对象（查询零判空）
                return _currentService;
            }
            finally { _serviceLock.ExitReadLock(); }
        }

        /// <summary>
        /// 注册内部事件转发：硬件层 MessageSubject → Manager 统一 MessageSubject。
        /// 上层消费者只注册到 Manager 层，避免每帧重复通知。
        /// </summary>
        private void RegisterForwarding()
        {
            int fwdCount = 0;
            _internalForwarder = Observer.ObserverExtensions.CreateMessageObserver(
                "ManagerForwarder",
                (_, msg) =>
                {
                    var cnt = Interlocked.Increment(ref fwdCount);
                    Interlocked.Increment(ref _dispatchForwarded);
                    // 转发心跳：降为 Debug（P1-7，默认不落盘）；仅 Debug 启用时插值，避免热路径无谓分配。
                    if (cnt % 100 == 1 && _log?.IsDebugEnabled == true)
                        _log?.Debug($"[Mgr] FWD▸ 已转发 {cnt} 帧 (最新 ID=0x{msg.Id:X} Ch={msg.Channel}" +
                                    (msg.IsCanFd ? " FD" : "") + ")");
                    MessageSubject.NotifyMessageReceived(this, msg);
                },
                (_, status) => MessageSubject.NotifyChannelStatus(this, status));
            _currentService.AttachObserver(_internalForwarder);
            SubscribeBusErrorSource(_currentService);
            _log?.Info($"[Mgr] 内部转发器已注册到硬件层 MessageSubject (registered={!_currentService.IsNullObject})");
        }

        /// <summary>断开指定服务的所有已连接通道</summary>
        private static async Task DisconnectAllAsync(ICanService service, CancellationToken ct)
        {
            foreach (int ch in service.GetConnectedChannels())
                await service.DisconnectAsync(ch, ct);
            var remaining = service.GetConnectedChannels();
            if (remaining.Count > 0)
                throw new CanServiceException(
                    $"通道 {string.Join(",", remaining)} 仍未断开，已中止硬件切换");
        }

        #endregion

        #region 发送队列消费者

        /// <summary>
        /// 后台发送消费者循环。
        /// 从发送队列中读取待发送报文，通过 SemaphoreSlim 控制并发度（最多 10 个并发发送）。
        /// </summary>
        private async Task RunSendLoopAsync()
        {
            try
            {
                await foreach (var entry in _sendQueue.ReadAllAsync(_sendLoopCts.Token))
                {
                    RecordDequeue(entry);

                    try
                    {
                        // 并发限流：最多 10 个发送同时进行
                        await _sendRateLimit.WaitAsync(_sendLoopCts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        // P0-3：已出队但尚未开始发送的条目不得遗弃——取消时完成其 TCS 后退出
                        CancelEntry(entry);
                        throw;
                    }

#pragma warning disable CA2000 // worker 租约所有权转移给 ProcessSendEntryAsync，由其 finally 释放
                    _ = ProcessSendEntryAsync(entry, _workers.Acquire());
#pragma warning restore CA2000
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _log?.Fatal(ex, "[CAN Manager] 发送循环异常退出");
                // P0-3 修复：循环异常退出后排空并完成未决条目，避免调用方永久挂起
                _sendQueue.DrainAndCompleteCanceled();
            }
        }

        private async Task ProcessSendEntryAsync(SendEntry entry, IDisposable worker)
        {
            long startedTicks = Stopwatch.GetTimestamp();
            long ElapsedUs() => (long)((Stopwatch.GetTimestamp() - startedTicks)
                                       * 1_000_000.0 / Stopwatch.Frequency);

            // P1-4：同一通道的报文严格按入队顺序逐一上总线；跨通道仍由全局限流并发。
            // 等待顺序与消费循环分发顺序一致（首个 await 前已注册），因此该通道内 FIFO。
            var channelGate = _channelSendGates.GetOrAdd(entry.Message.Channel, static _ => new SemaphoreSlim(1, 1));
            bool gateAcquired = false;
            try
            {
                try
                {
                    await channelGate.WaitAsync(_sendLoopCts.Token);
                    gateAcquired = true;
                }
                catch (OperationCanceledException)
                {
                    CancelEntry(entry);
                    return;
                }

                if (entry.Tcs.Task.IsCompleted) return;
                var session = entry.Session!;
                using var lease = session.Writes.TryAcquire();
                if (lease == null)
                {
                    CompleteEntry(entry, CanSendResult.Fail(CanSendStatus.NotConnected, "报文所属连接已关闭"));
                    return;
                }
                if (!entry.TrySubmit()) return;
                var svc = session.Service;
                // P1-26：空对象/已释放 → 以明确结果完成条目（不悬挂）
                if (svc.IsNullObject || svc.IsDisposed)
                {
                    bool isNull = svc.IsNullObject;
                    var ex = new InvalidOperationException(
                        isNull ? "CAN 服务不可用（驱动未加载）" : "CAN 服务已释放，请重新初始化");
                    CompleteEntry(entry, CanSendResult.Fail(
                        CanSendStatus.NotConnected,
                        ex.Message,
                        elapsedMicroseconds: ElapsedUs(),
                        exception: ex));
                    return;
                }

                // 阶段 1：优先使用详细发送结果，让驱动在边界处标注超时/仲裁丢失/未连接；
                // 兼容仅实现 ICanService.TransmitAsync 的旧实现。
                // 默认路径沿用旧接口（保持既有 mock/第三方实现兼容）；
                // 仅显式请求 ACK 时才走带选项的新接口。
                var detailed = entry.Options.WaitForAck
                    ? await svc.TransmitDetailedAsync(entry.Message, entry.Options, _sendLoopCts.Token)
                    : await svc.TransmitDetailedAsync(entry.Message, _sendLoopCts.Token);
                CompleteEntry(entry, detailed.ToSendResult(ElapsedUs()));
            }
            catch (OperationCanceledException)
            {
                CancelEntry(entry);
            }
            catch (Exception ex)
            {
                try { CompleteEntry(entry, CanDriverErrorMapper.Classify(ex, ElapsedUs())); }
                catch (InvalidOperationException) { /* TCS 已被并发完成，竞态容忍 */ }
                _log?.Error(ex, $"[CAN Manager] 发送失败 ID=0x{entry.Message.Id:X}");
            }
            finally
            {
                if (gateAcquired) channelGate.Release();
                _sendRateLimit.Release();
                worker.Dispose();
            }
        }

        private void InvalidateDiagnostics(int channel)
        {
            _busStateCaches.TryRemove(channel, out _);
            _errorCountersCaches.TryRemove(channel, out _);
            _busLoadCaches.TryRemove(channel, out _);
        }

        private void InvalidateAllDiagnostics()
        {
            _busStateCaches.Clear();
            _errorCountersCaches.Clear();
            _busLoadCaches.Clear();
        }

        private void RecordDequeue(SendEntry entry)
        {
            Interlocked.Increment(ref _queueDequeued);
            Interlocked.Add(ref _queueWaitTicks,
                Stopwatch.GetTimestamp() - entry.EnqueuedTimestamp);
        }

        private void CompleteEntry(SendEntry entry, CanSendResult result)
        {
            if (!entry.Tcs.TrySetResult(result)) return;
            if (result.IsSuccess)
                Interlocked.Increment(ref _queueSucceeded);
            else
                Interlocked.Increment(ref _queueFailed);
        }

        private void CancelEntry(SendEntry entry)
        {
            if (entry.Tcs.TrySetCanceled())
                Interlocked.Increment(ref _queueCanceled);
        }

        /// <summary>发送队列条目（定义见 CanSendQueue.cs，TCS 生命周期由队列管理）</summary>

        #endregion

        #region BusOff 自动恢复（P2-2）

        /// <summary>
        /// BusOff 恢复监控循环：每 <see cref="CanBusRecoveryOptions.PollIntervalMs"/> 采样一次总线状态，
        /// 连续两次确认 BusOff 才触发恢复。
        /// <para>
        /// P0-2：采样默认复用驱动诊断缓存；仅当距上次强制刷新超过
        /// <see cref="CanBusRecoveryOptions.RefreshIntervalMs"/> 时才绕过驱动内部采样缓存。
        /// 这样既避免 BusOff 检出被拖到秒级，也不会在 20ms 轮询下对每个通道持续打满原生统计调用。
        /// </para>
        /// <para>
        /// 退避按 2 倍递增至 <see cref="CanBusRecoveryOptions.MaxDelayMs"/>；
        /// 任一次采样发现已脱离 BusOff 即复位尝试计数；尝试耗尽后上报 Faulted 并停止。
        /// </para>
        /// </summary>
        private async Task RunBusRecoveryLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var options = BusRecoveryOptions ?? CanBusRecoveryOptions.Default;
                    int pollMs = Math.Clamp(options.PollIntervalMs, 10, 60_000);
                    await Task.Delay(pollMs, ct).ConfigureAwait(false);

                    if (Volatile.Read(ref _disposed) != 0) break;

                    foreach (var session in _recoverySessions.Values)
                        await PollRecoveryAsync(session, options, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    // 循环必须具备自愈能力：单轮异常不得终止监控
                    _log?.Warn($"[CAN] BusOff 恢复循环异常: {ex.Message}");
                }
            }
        }

        private bool IsCurrentRecovery(RecoverySession session) =>
            _recoverySessions.TryGetValue(session.Config.ChannelNumber, out var current) && ReferenceEquals(current, session);

        private async Task PollRecoveryAsync(RecoverySession session, CanBusRecoveryOptions options, CancellationToken ct)
        {
            int channel = session.Config.ChannelNumber;
            if (!session.RetryFailedRecovery)
            {
                // P0-2：强制刷新按 RefreshIntervalMs 节流；采样本身仍按 PollIntervalMs 进行。
                int refreshIntervalMs = Math.Clamp(options.RefreshIntervalMs, 10, 60_000);
                long nowTick = Environment.TickCount64;
                bool forceRefresh = session.LastForcedRefreshTick == 0
                    || nowTick - session.LastForcedRefreshTick >= refreshIntervalMs;
                if (forceRefresh) session.LastForcedRefreshTick = nowTick;

                CanBusState state;
                try { state = await SampleRecoveryBusStateAsync(channel, forceRefresh, ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log?.Debug($"[CAN] Ch{channel} 恢复采样失败: {ex.Message}");
                    return;
                }
                if (state == CanBusState.Unknown)
                {
                    session.Samples = 0;
                    return;
                }
                if (state != CanBusState.BusOff)
                {
                    session.Samples = session.Attempt = 0;
                    session.Due = null;
                    return;
                }
                if (++session.Samples < 2) return;
            }
            if (!IsCurrentRecovery(session)) return;
            if (session.Due is long due)
            {
                if (Environment.TickCount64 < due) return;
                session.Due = null;
                bool ok = await TryRecoverBusOffAsync(session, ct).ConfigureAwait(false);
                session.RetryFailedRecovery = !ok;
                if (ok && IsCurrentRecovery(session))
                    RaiseBusRecoveryEvent(new(channel, CanBusRecoveryStatus.Recovered, session.Attempt));
                return;
            }
            if (session.Attempt >= options.MaxAttempts)
            {
                string detail = $"BusOff 连续 {session.Attempt} 次恢复未成功，已停止自动恢复";
                using (await _switchLock.AcquireAsync(ct).ConfigureAwait(false))
                {
                    if (!IsCurrentRecovery(session)) return;
                    _recoverySessions.TryRemove(channel, out _);
                    await RetireSendSessionAsync(channel).ConfigureAwait(false);
                    bool pending = false;
                    try { await session.Service.DisconnectAsync(channel, ct).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        detail += $"；断开未确认: {ex.Message}";
                        pending = true;
                    }
                    MessageSubject.NotifyChannelStatus(this, new(channel, ChannelConnectionState.Faulted, detail, CanBusState.BusOff, pending));
                }
                _log?.Error($"[CAN] Ch{channel}: {detail}");
                RaiseBusRecoveryEvent(new(channel, CanBusRecoveryStatus.Exhausted, session.Attempt, detail));
                return;
            }
            int initial = Math.Max(10, options.InitialDelayMs);
            int delay = (int)Math.Min((long)initial << Math.Min(session.Attempt, 30), Math.Max(initial, options.MaxDelayMs));
            session.Due = Environment.TickCount64 + delay;
            RaiseBusRecoveryEvent(new(channel, CanBusRecoveryStatus.Recovering, ++session.Attempt, $"退避 {delay}ms"));
        }

        /// <summary>
        /// BusOff 恢复专用采样：直接读驱动诊断，绕过 Manager 的 <see cref="SnapshotCache{T}"/>。
        /// <para>
        /// 原因（P0-2）：强制刷新只更新驱动内部缓存，不会写回 Manager 快照缓存；
        /// 若采样再走 Manager 缓存，可能读回比强制刷新更旧的快照，导致 BusOff 永远无法被连续两次确认。
        /// 驱动内部缓存由 <paramref name="forceRefresh"/> 按节流周期刷新，两次强制刷新之间的读取仍是亚秒级新鲜。
        /// </para>
        /// </summary>
        private async Task<CanBusState> SampleRecoveryBusStateAsync(
            int channel, bool forceRefresh, CancellationToken cancellationToken)
        {
            ICanService service;
            _serviceLock.EnterReadLock();
            try { service = _currentService; }
            finally { _serviceLock.ExitReadLock(); }

            if (service is ICanDiagnostics diagnostics
                && service is ICanCapabilityProvider provider
                && provider.Capabilities.Supports(CanCapabilities.BusState))
            {
                if (forceRefresh)
                {
                    var refresh = diagnostics.RefreshDiagnosticsAsync(channel, cancellationToken);
                    if (refresh is not null)
                        await refresh.ConfigureAwait(false);
                }
                return await diagnostics.GetBusStateAsync(channel, cancellationToken).ConfigureAwait(false);
            }
            return CanBusState.Unknown;
        }

        /// <summary>
        /// 执行一次 BusOff 恢复：优先原地重启（<see cref="ICanBusRecovery"/>），
        /// 否则回退为“断开 + 按原配置重连”。与连接/断开/切换共用 <c>_switchLock</c> 串行化。
        /// </summary>
        private async Task<bool> TryRecoverBusOffAsync(RecoverySession session, CancellationToken ct)
        {
            using var gate = await _switchLock.AcquireAsync(ct).ConfigureAwait(false);
            if (Volatile.Read(ref _disposed) != 0) return false;

            var svc = GetCurrentService(out _);
            if (!IsCurrentRecovery(session) || !ReferenceEquals(session.Service, svc)
                || !IsCurrentServiceAvailable) return false;

            var config = session.Config;
            int channel = config.ChannelNumber;
            await RetireSendSessionAsync(channel).ConfigureAwait(false);

            if (svc is ICanBusRecovery recovery)
            {
                try
                {
                    if (await recovery.TryRestartBusAsync(channel, ct).ConfigureAwait(false))
                    {
                        _sendSessions[channel] = new CanSendSession(svc);
                        InvalidateDiagnostics(channel);
                        return true;
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    _log?.Warn($"[CAN] BusOff 原地重启异常 (Ch={channel}): {ex.Message}");
                }
            }

            // 回退路径：TOSUN 等未提供原地重启的驱动 → 断开后按原配置重连
            _log?.Warn($"[CAN] BusOff 原地重启不可用，回退为断开重连 (Ch={channel})");
            try { await svc.DisconnectAsync(channel, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex)
            {
                _log?.Warn($"[CAN] BusOff 恢复断开失败 (Ch={channel}): {ex.Message}");
                return false;
            }

            var result = await ConnectChannelCoreAsync(config, CancellationToken.None, isRecovery: true).ConfigureAwait(false);
            return result.IsSuccess;
        }

        /// <summary>BusRecoveryStateChanged 订阅者抛异常次数（采样日志用）。</summary>
        private long _busRecoverySubscriberFailures;

        private void RaiseBusRecoveryEvent(CanBusRecoveryEvent e)
        {
            // 总线状态变化同样逐订阅者隔离：UI 订阅者异常不得阻断其它订阅者。
            SafeEventInvoker.Invoke(BusRecoveryStateChanged, this, e, ex =>
            {
                long failures = Interlocked.Increment(ref _busRecoverySubscriberFailures);
                if (failures == 1 || failures % 256 == 0)
                    _log?.Warn($"[CAN] BusOff 恢复事件订阅者异常累计 {failures} 次: {ex.Message}");
            });
        }

        #endregion

        #region 生命周期

        private readonly NativeCallGuard _workers = new();
        private readonly object _shutdownLock = new();
        private Task? _shutdown;
        // 仅一个 ShutdownCoreAsync 消费。保留队首直到该步骤成功，不回放已释放资源的步骤。
        private Queue<Func<Task>>? _shutdownSteps;

        /// <summary>同步最多等待两秒；未结束的关闭流程继续持有资源。</summary>
        public void Dispose()
        {
            try
            {
                if (!BeginShutdown().Wait(TimeSpan.FromSeconds(2)))
                    _log?.Warn("[CAN] 关闭仍在进行，等待在途操作实际退出");
            }
            catch (AggregateException ex) when (!FatalExceptionClassifier.IsFatal(ex.GetBaseException()))
            {
                LogDisposeError(ex.GetBaseException());
            }
        }

        /// <summary>并发调用共享实际收尾任务。通道断开失败会向调用方报告，再次调用可重试。</summary>
        public ValueTask DisposeAsync() => new(BeginShutdown());

        private Task BeginShutdown()
        {
            lock (_shutdownLock)
            {
                if (_shutdown != null && !_shutdown.IsFaulted && !_shutdown.IsCanceled) return _shutdown;
                Volatile.Write(ref _disposed, 1);
                return _shutdown = Task.Run(ShutdownCoreAsync, CancellationToken.None);
            }
        }

        private async Task ShutdownCoreAsync()
        {
            _shutdownSteps ??= CreateShutdownSteps();
            while (_shutdownSteps.TryPeek(out var step))
            {
                await step().ConfigureAwait(false);
                _shutdownSteps.Dequeue();
            }
        }

        private Queue<Func<Task>> CreateShutdownSteps()
        {
            var steps = new Queue<Func<Task>>();
            void Add(Action action) => steps.Enqueue(() =>
            {
                action();
                return Task.CompletedTask;
            });
            Add(_recoveryCts.Cancel);
            Add(_sendLoopCts.Cancel);
            Add(_sendQueue.Dispose);
            steps.Enqueue(() => _switchLock.DisposeAsync().AsTask());
            steps.Enqueue(() =>
            {
                // 门闩排空不再等于各独立关闭已完成。先加入它们，再枚举剩余句柄。
                Task[] closing;
                lock (_closeState) closing = _closeOperations.Values.Select(op => op.Done.Task).ToArray();
                return Task.WhenAll(closing);
            });

            // 门闩排空前仍可能切换驱动，因此在执行快照步骤时才读取当前驱动和通道。
            List<int> toStop = new(), toClose = new();
            Add(() =>
            {
                toClose = _currentService.GetConnectedChannels().Distinct().ToList();
                toStop = new(toClose);
            });
            steps.Enqueue(() => _currentService is ICyclicTx cyclic
                ? RunPendingChannelsAsync(toStop, cyclic.StopCyclicAsync, "停止周期发送")
                : Task.CompletedTask);
            steps.Enqueue(() => Task.WhenAll(_sendLoopTask!, _recoveryTask!));
            steps.Enqueue(_workers.CloseAsync);
            steps.Enqueue(async () =>
            {
                _recoverySessions.Clear();
                foreach (int channel in _sendSessions.Keys)
                    await RetireSendSessionAsync(channel).ConfigureAwait(false);
            });
            steps.Enqueue(() => RunPendingChannelsAsync(toClose, CloseDuringShutdownAsync, "断开通道"));
            Add(() =>
            {
                if (_internalForwarder != null) _currentService.DetachObserver(_internalForwarder);
            });
            Add(DetachBusErrorSource);
            steps.Enqueue(() => MessageSubject.DisposeAsync().AsTask());
            Add(_sendLoopCts.Dispose);
            Add(_sendRateLimit.Dispose);
            Add(_recoveryCts.Dispose);
            Add(_serviceLock.Dispose);
            return steps;
        }

        private async Task RunPendingChannelsAsync(List<int> pending, Func<int, Task> action, string operation)
        {
            List<Exception> failures = new();
            foreach (int channel in pending.ToArray())
            {
                try { await action(channel).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException && !FatalExceptionClassifier.IsFatal(ex))
                {
                    failures.Add(new InvalidOperationException($"{_currentType} Ch{channel} {operation}未确认：{ex.Message}", ex));
                    continue;
                }
                pending.Remove(channel);
                try { _log?.Info($"[CAN] {_currentType} Ch{channel} {operation}完成"); }
                catch (Exception) { } // 日志兜底，不得改变已确认的关闭结果。
            }
            if (failures.Count != 0) throw new AggregateException($"CAN {operation}未确认", failures);
        }

        /// <summary>释放路径日志兜底：日志通道自身失败不得中断关闭（AGENTS §5.2.1-4）。</summary>
        private void LogDisposeError(Exception ex)
        {
            try { _log?.Error(ex, "[CAN] Manager 异步释放异常"); }
            catch (Exception) { }
        }

        private void SubscribeBusErrorSource(ICanService service)
        {
            DetachBusErrorSource();
            if (service is ICanBusErrorSource source)
            {
                _busErrorSource = source;
                source.BusError += OnServiceBusError;
            }
        }

        private void UnsubscribeBusErrorSource(ICanService service)
        {
            if (ReferenceEquals(_busErrorSource, service))
                DetachBusErrorSource();
        }

        private void DetachBusErrorSource()
        {
            if (_busErrorSource == null) return;
            _busErrorSource.BusError -= OnServiceBusError;
            _busErrorSource = null;
        }

        /// <summary>BusError 订阅者抛异常的次数（采样日志用）。</summary>
        private long _busErrorSubscriberFailures;

        private void OnServiceBusError(object? sender, CanBusError error)
        {
            // 与硬件层一致：任一上层订阅者异常不得阻断其它订阅者，更不得反噬驱动回调。
            SafeEventInvoker.Invoke(BusError, this, error, ex =>
            {
                long failures = Interlocked.Increment(ref _busErrorSubscriberFailures);
                if (failures == 1 || failures % 256 == 0)
                    _log?.Warn($"[CanServiceManager] BusError 订阅者异常累计 {failures} 次: {ex.Message}");
            });
        }

        private void ThrowIfDisposed()
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(CanServiceManager));
        }

        #endregion
    }
}
