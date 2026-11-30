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
        /// 转发当前驱动的控制器状态查询；驱动未实现 <see cref="ICanDiagnostics"/>
        /// 或能力位不含 <see cref="CanCapabilities.BusState"/> 时返回 Unknown。
        /// </summary>
        public Task<CanBusState> GetBusStateAsync(int channel, CancellationToken cancellationToken = default)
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
                return cache.GetAsync(
                    ct => diagnostics.GetBusStateAsync(channel, ct),
                    cancellationToken);
            }
            return Task.FromResult(CanBusState.Unknown);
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

        /// <summary>当前服务已连接的通道编号列表。</summary>
        public IReadOnlyList<int> ConnectedChannels        {
            get
            {
                _serviceLock.EnterReadLock();
                try
                {
                    var ch = _currentService?.GetConnectedChannel() ?? -1;
                    return ch >= 0 ? new[] { ch } : Array.Empty<int>();
                }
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
        private sealed record RecoverySession(ICanService Service, CanChannelConfig Config);

        private volatile RecoverySession? _recoverySession;
        /// <summary>恢复进行中标志（1=暂停发送出队，避免把必然失败的报文打成 TxFailed）。</summary>
        private int _busRecovering;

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

            // 切换前清理旧服务的转发观察者，避免泄漏（构造期失败时 oldService 为空对象）
            if (!oldService.IsNullObject)
            {
                _recoverySession = null;
                foreach (var channel in _sendSessions.Keys)
                    await RetireSendSessionAsync(channel);
                // 断开失败时保留旧服务及其观察者，允许用户重试。
                await DisconnectAllAsync(oldService, ct);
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
                if (!isRecovery) _recoverySession = new RecoverySession(svc, config);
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
            ThrowIfDisposed();

            // P1-26：RAII 作用域句柄——断开期间切换/连接自动互斥
            using var gate = await _switchLock.AcquireAsync(ct);
            var svc = GetCurrentService(out _);
            if (!IsCurrentServiceAvailable)
                return;  // 服务不可用时静默返回，断开操作无需报错
            // P2-2：主动断开后不再做 BusOff 自动恢复
            if (_recoverySession?.Config.ChannelNumber == channel) _recoverySession = null;
            await RetireSendSessionAsync(channel);
            await svc.DisconnectAsync(channel, ct);
            InvalidateDiagnostics(channel);
        }

        private async Task<CanSendSession?> RetireSendSessionAsync(int channel)
        {
            if (!_sendSessions.TryRemove(channel, out var session)) return null;
            await session.Writes.CloseAsync().ConfigureAwait(false);
            return session;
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
                // 让路信号：入队即视为高优先级发送占用（排队+在途），
                // 条目无论成功、淘汰、取消还是排空，完成信号都会触发一次，在此归还。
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
        /// （Kvaser 重初始化 CANlib、TOSUN 重读 server 映射）；不支持的驱动降级为普通枚举。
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
        /// </summary>
        public Task<double> GetBusLoadAsync(int channel, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            var service = GetCurrentService(out _);
            var cache = _busLoadCaches.GetOrAdd(
                channel, _ => new SnapshotCache<double>(_diagnosticsCacheTtl));
            return cache.GetAsync(
                innerCt => service.GetBusLoadAsync(channel, innerCt),
                ct);
        }

        /// <summary>
        /// 获取指定通道自本次连接起累计收到的总线错误帧数（硬件级错误事件计数，UI 提示用）。
        /// </summary>
        public Task<long> GetErrorFrameCountAsync(int channel, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            // 错误帧计数是轻量累计值（Kvaser 读采样缓存、TOSUN 读 Volatile 计数），
            // 不做 TTL 缓存，避免上层按差值计算时出现平台期。
            return GetCurrentService(out _).GetErrorFrameCountAsync(channel, ct);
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
                    // 每 100 帧输出一次转发心跳（INFO 级），便于验证转发链路存活
                    if (cnt % 100 == 1)
                        _log?.Info($"[Mgr] FWD▸ 已转发 {cnt} 帧 (最新 ID=0x{msg.Id:X} Ch={msg.Channel}" +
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
            const int maxAttempts = 8;
            for (int i = 0; i < maxAttempts; i++)
            {
                var ch = service.GetConnectedChannel();
                if (ch < 0) { return; }
                await service.DisconnectAsync(ch, ct);
            }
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

                    // P2-2：BusOff 恢复期间不驱动发送——条目保留待恢复后继续，不判定失败
                    while (Volatile.Read(ref _busRecovering) != 0 && !_sendLoopCts.IsCancellationRequested)
                    {
                        try { await Task.Delay(20, _sendLoopCts.Token); }
                        catch (OperationCanceledException)
                        {
                            CancelEntry(entry);
                            throw;
                        }
                    }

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

                    _ = ProcessSendEntryAsync(entry);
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

        private async Task ProcessSendEntryAsync(SendEntry entry)
        {
            long startedTicks = Stopwatch.GetTimestamp();
            long ElapsedUs() => (long)((Stopwatch.GetTimestamp() - startedTicks)
                                       * 1_000_000.0 / Stopwatch.Frequency);
            try
            {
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
                try { _sendRateLimit.Release(); }
                catch (ObjectDisposedException) { /* 释放时正常 */ }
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
        /// BusOff 恢复监控循环：每 <see cref="CanBusRecoveryOptions.PollIntervalMs"/> 采样一次总线状态
        /// （复用驱动诊断缓存，不额外增加原生调用），连续两次确认 BusOff 才触发恢复。
        /// <para>
        /// 退避按 2 倍递增至 <see cref="CanBusRecoveryOptions.MaxDelayMs"/>；
        /// 任一次采样发现已脱离 BusOff 即复位尝试计数；尝试耗尽后上报 Faulted 并停止。
        /// </para>
        /// </summary>
        private async Task RunBusRecoveryLoopAsync(CancellationToken ct)
        {
            int consecutiveBusOff = 0;
            int attempt = 0;
            RecoverySession? observed = null;

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var options = BusRecoveryOptions ?? CanBusRecoveryOptions.Default;
                    int pollMs = Math.Clamp(options.PollIntervalMs, 10, 60_000);
                    await Task.Delay(pollMs, ct).ConfigureAwait(false);

                    if (Volatile.Read(ref _disposed) != 0) break;

                    var session = _recoverySession;
                    if (!ReferenceEquals(observed, session))
                    {
                        observed = session;
                        consecutiveBusOff = 0;
                        attempt = 0;
                    }
                    if (session == null) continue;

                    int channel = session.Config.ChannelNumber;
                    CanBusState state;
                    try
                    {
                        state = await GetBusStateAsync(channel, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex)
                    {
                        _log?.Debug($"[CAN] BusOff 恢复采样失败 (Ch={channel}): {ex.Message}");
                        continue;
                    }

                    if (state != CanBusState.BusOff)
                    {
                        // 已脱离 BusOff（恢复成功或本身未进入）→ 复位重试计数
                        consecutiveBusOff = 0;
                        attempt = 0;
                        continue;
                    }

                    // 两次连续确认，避免单次采样抖动误触发重启
                    if (++consecutiveBusOff < 2) continue;

                    int maxAttempts = Math.Max(0, options.MaxAttempts);
                    if (attempt >= maxAttempts)
                    {
                        using (await _switchLock.AcquireAsync(ct).ConfigureAwait(false))
                        {
                            if (!ReferenceEquals(_recoverySession, session)) continue;
                            _recoverySession = null;
                        }
                        string detail = $"BusOff 连续 {attempt} 次恢复未成功，已停止自动恢复";
                        _log?.Error($"[CAN] {detail} (Ch={channel})");
                        RaiseBusRecoveryEvent(new CanBusRecoveryEvent(
                            channel, CanBusRecoveryStatus.Exhausted, attempt, detail));

                        // 停止重试，直到用户重新连接
                        try
                        {
                            MessageSubject.NotifyChannelStatus(this, new ChannelStatusInfo(
                                channel, ChannelConnectionState.Faulted, detail, CanBusState.BusOff));
                        }
                        catch (Exception ex)
                        {
                            _log?.Warn($"[CAN] BusOff 恢复失败上报 Faulted 异常: {ex.Message}");
                        }

                        consecutiveBusOff = 0;
                        attempt = 0;
                        continue;
                    }

                    attempt++;
                    int initial = Math.Max(10, options.InitialDelayMs);
                    int cap = Math.Max(initial, options.MaxDelayMs);
                    int delayMs = (int)Math.Min((long)initial << (attempt - 1), cap);

                    _log?.Warn($"[CAN] 检测到 BusOff，第 {attempt}/{maxAttempts} 次恢复（{delayMs}ms 后重启）(Ch={channel})");
                    RaiseBusRecoveryEvent(new CanBusRecoveryEvent(
                        channel, CanBusRecoveryStatus.Recovering, attempt, $"退避 {delayMs}ms"));

                    try { await Task.Delay(delayMs, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }

                    // 恢复期间暂停发送出队（已在发送中的条目不受影响，队列条目不判失败）
                    Volatile.Write(ref _busRecovering, 1);
                    bool ok;
                    try { ok = await TryRecoverBusOffAsync(session, ct).ConfigureAwait(false); }
                    finally { Volatile.Write(ref _busRecovering, 0); }

                    if (ok)
                    {
                        _log?.Info($"[CAN] BusOff 恢复成功 (Ch={channel}, 第 {attempt} 次)");
                        RaiseBusRecoveryEvent(new CanBusRecoveryEvent(
                            channel, CanBusRecoveryStatus.Recovered, attempt));
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    // 循环必须具备自愈能力：单轮异常不得终止监控
                    _log?.Warn($"[CAN] BusOff 恢复循环异常: {ex.Message}");
                }
            }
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
            if (!ReferenceEquals(session, _recoverySession) || !ReferenceEquals(session.Service, svc)
                || !IsCurrentServiceAvailable) return false;

            var config = session.Config;
            int channel = config.ChannelNumber;

            if (svc is ICanBusRecovery recovery)
            {
                try
                {
                    if (await recovery.TryRestartBusAsync(channel, ct).ConfigureAwait(false))
                    {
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
            await RetireSendSessionAsync(channel).ConfigureAwait(false);
            try { await svc.DisconnectAsync(channel, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex)
            {
                _log?.Warn($"[CAN] BusOff 恢复断开失败 (Ch={channel}): {ex.Message}");
                return false;
            }

            var result = await ConnectChannelCoreAsync(config, CancellationToken.None, isRecovery: true).ConfigureAwait(false);
            return result.IsSuccess;
        }

        private void RaiseBusRecoveryEvent(CanBusRecoveryEvent e)
        {
            try { BusRecoveryStateChanged?.Invoke(this, e); }
            catch (Exception ex)
            {
                _log?.Warn($"[CAN] BusOff 恢复事件订阅者异常: {ex.Message}");
            }
        }

        #endregion

        #region 生命周期

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            // 修复 P0：原顺序 Writer.Complete() 后 _sendLoopCts.Cancel() 同步等待 GetResult()，
            // 若 Consumer 阻塞（如 ReadAllAsync 在等 ReadAsync），可能永久阻塞 Dispose。
            // 正确顺序：先 Cancel 触发 Consumer 退出，再关闭队列，再带超时等待。

            // 1) 先取消 Consumer 循环
            try { _sendLoopCts.Cancel(); } catch (ObjectDisposedException) { } // CTS 已释放（AGENTS §5.2.1-2）

            // 2) 带超时等待 Consumer 退出（避免永久阻塞）
            try
            {
                if (_sendLoopTask != null && !_sendLoopTask.Wait(TimeSpan.FromSeconds(3)))
                {
                    // 超时则放弃等待，Consumer 会被进程结束自然终止
                }
            }
            catch (Exception) { /* AggregateException 内部包含 OCE，吞掉 */ }

            // 2b) P2-2：停止 BusOff 恢复监控（其使用 _switchLock，必须在释放锁前退出）
            try { _recoveryCts.Cancel(); } catch (ObjectDisposedException) { }
            try
            {
                _recoveryTask?.Wait(TimeSpan.FromSeconds(3));
            }
            catch (Exception) { /* 超时/取消属正常停止 */ }

            // 3) P0-3 修复：关闭队列写入端并排空未决条目（完成其 TCS=取消），调用方不悬挂
            ReleaseOwnedResources();
        }

        /// <summary>
        /// 异步释放：与 <see cref="Dispose"/> 语义一致，但等待发送循环/派发循环/切换门闩
        /// 退出时全部使用异步等待，不阻塞调用线程。适用于 UI 线程上的关闭/切换场景。
        /// 幂等；释放路径不外抛。
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            try { _sendLoopCts.Cancel(); } catch (ObjectDisposedException) { }

            if (_sendLoopTask != null)
            {
                try
                {
                    await _sendLoopTask.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                }
                catch (TimeoutException) { /* 超时放弃等待，由进程结束回收 */ }
                catch (OperationCanceledException) { /* 取消属正常停止 */ }
                catch (Exception ex) { LogDisposeError(ex); }
            }

            // P2-2：停止 BusOff 恢复监控（异步等待，不阻塞 UI 线程）
            try { _recoveryCts.Cancel(); } catch (ObjectDisposedException) { }
            if (_recoveryTask != null)
            {
                try { await _recoveryTask.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
                catch (TimeoutException) { /* 超时放弃等待 */ }
                catch (OperationCanceledException) { /* 正常停止 */ }
                catch (Exception ex) { LogDisposeError(ex); }
            }

            await ReleaseOwnedResourcesAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// 同步释放拥有的资源（队列、CTS、信号量、锁、事件订阅、消息主题）。
        /// </summary>
        private void ReleaseOwnedResources()
        {
            ReleaseQueueResources();
            // P2-2：恢复监控已退出，CTS 可安全释放
            try { _recoveryCts.Dispose(); } catch (ObjectDisposedException) { }
            _switchLock.Dispose();
            _serviceLock.Dispose();
            DetachBusErrorSource();
            MessageSubject.Dispose();
            // 注意：不释放 _factory。Factory 是 Singleton，由 DI 容器统一管理生命周期；
            // Manager 不拥有 Factory，不应主动 Dispose 它。
        }

        /// <summary>异步释放拥有的资源；切换门闩与消息主题走异步关闭，避免阻塞调用线程。</summary>
        private async ValueTask ReleaseOwnedResourcesAsync()
        {
            try
            {
                ReleaseQueueResources();
                // P2-2：恢复监控已退出，CTS 可安全释放
                try { _recoveryCts.Dispose(); } catch (ObjectDisposedException) { }
                await _switchLock.DisposeAsync().ConfigureAwait(false);
                _serviceLock.Dispose();
                DetachBusErrorSource();
            }
            catch (Exception ex)
            {
                LogDisposeError(ex);
            }

            try
            {
                await MessageSubject.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogDisposeError(ex);
            }
        }

        /// <summary>释放发送队列与流控资源（同步/异步路径复用）。</summary>
        private void ReleaseQueueResources()
        {
            // P0-3 修复：关闭队列写入端并排空未决条目（完成其 TCS=取消），调用方不悬挂
            _sendQueue.Dispose();
            _sendLoopCts.Dispose();
            _sendRateLimit.Dispose();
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

        private void OnServiceBusError(object? sender, CanBusError error)
            => BusError?.Invoke(this, error);

        private void ThrowIfDisposed()
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(CanServiceManager));
        }

        #endregion
    }
}
