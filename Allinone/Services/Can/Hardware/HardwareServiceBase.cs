using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Globals;
using Allinone.Services;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Strategy;
using Allinone.Services.Can.Observer;
using Allinone.Models;
using Allinone.Services.Logging.Abstractions;
using Allinone.Models.Can;

namespace Allinone.Services.Can.Hardware
{
    /// <summary>
    /// 硬件服务基类，封装线程同步、观察者管理、生命周期等公共逻辑。
    /// 具体硬件实现（Kvaser、TOSUN）继承此类，仅需实现硬件相关操作。
    /// 修复 P1：
    ///   1) 实现 ICanTransmitter 接口并构造时注入到 Normal/FD Strategy，编译期保证；
    ///   2) _disposed 改 Volatile.Write / Interlocked.Exchange 内存可见性；
    ///   3) 按通道保存已应用的配置，用于校验重复连接。
    /// 修复 P2-7 增强：注入 ILogService 并转发给内部 CanMessageSubject，让硬件层观察者异常走统一日志。
    /// </summary>
    public abstract class HardwareServiceBase : ICanService, ICanTransmitter, ICanCapabilityProvider,
        ICanFilterControl, ICyclicTx, ICanBusErrorSource, ICanTxFlowSignal, ICanCloseProgress
    {
        private readonly SemaphoreSlim _connectLock = new(1, 1);
        private readonly ConcurrentDictionary<int, SemaphoreSlim> _channelLifecycleLocks = new();
        // 进行中或等待门闩的关闭数量（含全局串行驱动）；非零时热插拔重扫只枚举、不重建运行库。
        private int _activeCloses;

        /// <inheritdoc />
        public virtual bool SupportsIndependentChannelClose => false;

        // 独立句柄驱动按通道串行；仅打开额外与重扫互斥，先取通道锁再取重扫锁。
        private SemaphoreSlim LifecycleGate(int channel) => SupportsIndependentChannelClose
            ? _channelLifecycleLocks.GetOrAdd(channel, static _ => new SemaphoreSlim(1, 1)) : _connectLock;
        /// <summary>独立的连接代次：相同配置重开时旧故障任务不能清理新句柄。</summary>
        private sealed class Connection(CanChannelConfig config)
        {
            internal CanChannelConfig Config { get; } = config;
            internal NativeCallGuard Writes { get; } = new();
            internal int Faulted;
        }

        private readonly ConcurrentDictionary<int, Connection> _connectedChannels = new();

        /// <summary>
        /// 每通道接收过滤规则（阶段 4：软件过滤，驱动无关）。
        /// 空集合表示全部接收；规则之间为“或”关系。
        /// </summary>
        private readonly ConcurrentDictionary<int, IReadOnlyList<CanFilter>> _receiveFilters = new();
        private readonly CanChannelMetricsCollector _channelMetrics = new();

        /// <summary>每通道是否为只听模式（阶段 4）。只听模式下发送入口直接拒绝。</summary>
        private readonly ConcurrentDictionary<int, bool> _listenOnlyChannels = new();

        /// <summary>每通道的驱动层周期发送任务（阶段 4）。</summary>
        /// <summary>每通道的驱动层周期发送任务（按报文标识区分，同通道可并存多条）。</summary>
        private readonly ConcurrentDictionary<CyclicTxKey, CyclicTxState> _cyclicTasks = new();

        /// <summary>
        /// 高优先级（手动/诊断）发送的排队+在途数量，由 Manager 通过 <see cref="ICanTxFlowSignal"/> 推送。
        /// 大于 0 时周期发送任务跳过当拍，避免与诊断请求争抢总线。
        /// </summary>
        private int _highPriorityTxPending;

        /// <summary>单条周期发送任务的状态容器（每条报文一个）。</summary>
        private sealed class CyclicTxState
        {
            private int _ctsDisposed;

            public CyclicTxState(CyclicTxKey key, CanMessage frame, TimeSpan period, CyclicTxScheduler scheduler)
            {
                Key = key;
                Frame = frame;
                Period = period;
                Scheduler = scheduler;
            }

            public CyclicTxKey Key { get; }
            public CanMessage Frame { get; }
            public TimeSpan Period { get; }
            public CyclicTxScheduler Scheduler { get; }
            public CancellationTokenSource Cts { get; } = new();
            public Task? Loop { get; set; }

            public void DisposeCts()
            {
                if (Interlocked.Exchange(ref _ctsDisposed, 1) == 0)
                    Cts.Dispose();
            }
        }
        // P0-5 修复：原生调用活跃期租约——"卸载原生库前必须无在途 P/Invoke"由本组件统一保证
        private readonly NativeCallGuard _nativeGuard = new();
        // 生命周期事务可能跨越多个 P/Invoke，先让其完成（含失败回滚），再关闭原生入口。
        private readonly NativeCallGuard _transactions = new();
        // S1 修复：原生调用串行化锁——TSMaster（Delphi DLL）/ Kvaser canlib 原生 API 均非线程安全，
        // 所有经 RunNative 的 P/Invoke 必须互斥进入；否则并发调用（如 connect 序列与热插拔重扫的
        // tsapp_get_mapping 循环）会损坏原生堆，表现为后续原生调用内 AccessViolationException。
        // 注意：原生回调路径（EnterNative/ExitNative）不持有本锁——回调由原生线程发起，
        // 阻塞回调线程可能与原生内部锁形成死锁，且回调内不调用原生 API（无需互斥）。
        private readonly SemaphoreSlim _nativeCallLock = new(1, 1);
        private readonly ConcurrentDictionary<int, SemaphoreSlim> _channelNativeLocks = new();

        /// <summary>
        /// 是否允许不同通道并行进入原生层（P1-2）。
        /// 默认 false（保守串行）；仅在确认厂商 API 支持多句柄并发后由驱动覆盖。
        /// </summary>
        protected virtual bool SupportsConcurrentChannelNativeCalls => false;
        protected readonly CanMessageSubject MessageSubject;
        protected readonly List<ITransmissionStrategy> Strategies = new();

        /// <summary>日志服务（可空）：基类 DisposeCore 等异常统一走 ILogService（规则 6.4）</summary>
        protected readonly ILogService? Log;

        private int _disposed;

        public abstract CanHardwareType HardwareType { get; }

        /// <summary>
        /// 驱动层能力声明：基类默认不声明任何能力，由具体驱动按"已实现功能"覆盖。
        /// 只声明已实现能力，硬件支持但适配层未开放的功能不得置位。
        /// </summary>
        public virtual CanCapabilities Capabilities => CanCapabilities.None;

        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        /// <summary>真实硬件服务不是空对象。</summary>
        public bool IsNullObject => false;

        /// <summary>
        /// 获取通道指标快照（P1-0）。纯内存读取，无原生调用、无锁等待。
        /// 队列/派发指标由 Manager 层补充，驱动层返回空值。
        /// </summary>
        public CanMetricsSnapshot GetMetricsSnapshot()
        {
            var channels = _channelMetrics.Snapshot();
            // 已连接但尚无流量的通道也纳入快照，便于 UI 显示零值而不是"通道缺失"
            if (_connectedChannels.Count > 0)
            {
                var merged = new Dictionary<int, CanChannelMetrics>(channels);
                foreach (var channel in _connectedChannels.Keys)
                {
                    if (!merged.ContainsKey(channel))
                        merged[channel] = new CanChannelMetrics(
                            channel, 0, 0, 0, 0, 0, 0, 0, 0, 0);
                }
                channels = merged;
            }

            return new CanMetricsSnapshot(
                DateTimeOffset.Now,
                channels,
                CanQueueMetrics.Empty,
                CanDispatchMetrics.Empty);
        }

        /// <summary>无参构造（向后兼容单测/老调用方）</summary>
        protected HardwareServiceBase() : this(null, null) { }

        /// <summary>注入构造（生产环境走 Prism 容器解析 ILogService）</summary>
        /// <param name="log">日志服务，传给 CanMessageSubject 用于观察者异常统一记录</param>
        protected HardwareServiceBase(ILogService? log) : this(log, null) { }

        /// <summary>注入构造：日志服务 + 统一时钟源（单测可注入假时钟）。</summary>
        protected HardwareServiceBase(ILogService? log, ICanTimeSource? timeSource)
        {
            Log = log;
            TimeSource = timeSource ?? SystemCanTimeSource.Instance;
            MessageSubject = new CanMessageSubject(log);
            // 修复 P1：构造函数注入 ICanTransmitter，编译期保证 TransmitImpl 不为 null。
            // this 即 ICanTransmitter 自身（OnTransmitAsync 仍由子类实现）。
            Strategies.Add(new NormalCanStrategy(this));
        }

        /// <summary>驱动层统一时钟源：接收时间戳与发送时间戳必须共用同一基准。</summary>
        protected ICanTimeSource TimeSource { get; }

        /// <summary>
        /// 供子类在构造 FD 策略时使用：把自己的 ICanTransmitter 引用传过去。
        /// </summary>
        protected void RegisterFdStrategy()
        {
            Strategies.Add(new CanFdStrategy(this));
        }

        // ICanTransmitter 实现：直接转发到子类实现的 OnTransmitAsync。
        // 增加 P1 修复：二次校验通道仍处于连接状态（TOCTOU 防护）。
        Task<TransmitResult> ICanTransmitter.TransmitAsync(int channel, CanMessage message, CancellationToken ct)
            => ((ICanTransmitter)this).TransmitAsync(channel, message, CanSendOptions.Default, ct);

        async Task<TransmitResult> ICanTransmitter.TransmitAsync(
            int channel, CanMessage message, CanSendOptions options, CancellationToken ct)
        {
            _channelMetrics.OnTxAttempt(channel);

            TransmitResult result;
            try
            {
                _connectedChannels.TryGetValue(channel, out var active);
                using var write = active?.Writes.TryAcquire();
                if (write == null || Volatile.Read(ref active!.Faulted) != 0)
                {
                    result = TransmitResult.Fail(
                        $"通道 {channel} 未连接", CanSendStatus.NotConnected);
                }
                else if (IsListenOnlyChannel(channel))
                {
                    result = TransmitResult.Fail(
                        "只听模式(ListenOnly)下禁止发送", CanSendStatus.NotSupported);
                }
                else
                {
                    result = await OnTransmitAsync(channel, message, options, ct);
                }
            }
            catch
            {
                _channelMetrics.OnTxFailed(channel);
                throw;
            }

            if (result.Success)
                _channelMetrics.OnTxSucceeded(channel, result.Delivery == CanTxDelivery.BusAck);
            else
                _channelMetrics.OnTxFailed(channel);

            return result;
        }

        /// <summary>
        /// 带发送选项的驱动实现扩展点。默认忽略选项，转发到既有
        /// <see cref="OnTransmitAsync(int, CanMessage, CancellationToken)"/>；
        /// 支持 ACK 等待的驱动可覆盖此方法。
        /// </summary>
        protected virtual Task<TransmitResult> OnTransmitAsync(
            int channel, CanMessage message, CanSendOptions options, CancellationToken ct)
            => OnTransmitAsync(channel, message, ct);

        public async Task<bool> ConnectAsync(CanChannelConfig config, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            if (config == null) throw new ArgumentNullException(nameof(config));

            // 能力契约：未声明 ListenOnly 的驱动不得接受只听模式连接，
            // 避免"软件层禁发但硬件仍发 ACK"的伪只听状态。
            if (config.IsListenOnly && !Capabilities.Supports(CanCapabilities.ListenOnly))
                throw new CanServiceException(
                    $"当前驱动 {HardwareType} 不支持只听模式(ListenOnly)",
                    hardwareType: HardwareType.ToString(),
                    domain: CanErrorDomain.Manager);

            using var transaction = _transactions.Acquire();
            var channelGate = LifecycleGate(config.ChannelNumber);
            await channelGate.WaitAsync(ct);
            bool scanExcluded = false;
            try
            {
                if (SupportsIndependentChannelClose)
                {
                    await _connectLock.WaitAsync(ct).ConfigureAwait(false);
                    scanExcluded = true;
                }
                ThrowIfDisposed();
                if (_connectedChannels.TryGetValue(config.ChannelNumber, out var active))
                {
                    if (Volatile.Read(ref active.Faulted) != 0)
                        throw new CanServiceException("故障通道尚未清理，请先断开", domain: CanErrorDomain.Manager);
                    if (await IsChannelConnected(config.ChannelNumber))
                    {
                        var effective = active.Config.WithReceiveFilters(GetReceiveFilters(config.ChannelNumber));
                        if (!effective.Equals(config))
                            throw new CanChannelConfigurationConflictException(config.ChannelNumber);
                        return true;
                    }
                    TryRemoveChannel(config.ChannelNumber);
                }

                var result = await ConnectHardwareAsync(config, ct);
                if (result)
                {
                    // 独立对象也作为连接代次，复用调用方配置对象不会混淆异步故障清理。
                    _connectedChannels.TryAdd(config.ChannelNumber, new Connection(config));
                    // 连接时下发该通道的接收过滤（空集合等价于全部接收）
                    _receiveFilters[config.ChannelNumber] = config.ReceiveFilters;
                    OnReceiveFiltersChanged(config.ChannelNumber, config.ReceiveFilters);
                    _listenOnlyChannels[config.ChannelNumber] = config.IsListenOnly;
                    MessageSubject.NotifyChannelStatus(this,
                        new ChannelStatusInfo(config.ChannelNumber, ChannelConnectionState.Connected));
                }
                return result;
            }
            catch (OperationCanceledException) { throw; }
            catch (CanServiceException) { throw; }
            catch (Exception ex)
            {
                throw new CanServiceException($"通道 {config.ChannelNumber} 连接失败", ex,
                    hardwareType: HardwareType.ToString(),
                    domain: CanErrorDomain.Manager);
            }
            finally
            {
                if (scanExcluded) _connectLock.Release();
                channelGate.Release();
            }
        }

        public Task DisconnectAsync(int channel, CancellationToken ct = default)
            => DisconnectCoreAsync(channel, null, ct);

        /// <inheritdoc />
        public Task DisconnectWithProgressAsync(int channel, Action<CanCloseStage> report, CancellationToken ct)
            => DisconnectCoreAsync(channel, report, ct);

        private async Task DisconnectCoreAsync(int channel, Action<CanCloseStage>? report, CancellationToken ct)
        {
            ThrowIfDisposed();
            using var transaction = _transactions.Acquire();
            // 先声明“关闭进行中”再等待门闩：避免重扫在拿到门闩与计数之间的窗口内重建运行库。
            Interlocked.Increment(ref _activeCloses);
            var gate = LifecycleGate(channel);
            bool gateHeld = false;
            try
            {
                await gate.WaitAsync(ct);
                gateHeld = true;
                await StopCyclicAsync(channel).ConfigureAwait(false);
                if (_connectedChannels.TryGetValue(channel, out var active))
                {
                    Interlocked.Exchange(ref active.Faulted, 1);
                    report?.Invoke(CanCloseStage.DrainingWrites);
                    await active.Writes.CloseAsync().ConfigureAwait(false);
                }
                report?.Invoke(CanCloseStage.DisconnectingDriver);
                await DisconnectHardwareTrackedAsync(channel, report, ct).ConfigureAwait(false);
                TryRemoveChannel(channel);
                MessageSubject.NotifyChannelStatus(this,
                    new ChannelStatusInfo(channel, ChannelConnectionState.Disconnected));
            }
            catch (OperationCanceledException)
            {
                // P2-12：取消是正常流程——向上传播（AGENTS 3.4），不得包装成 CanServiceException
                throw;
            }
            catch (CanServiceException) { throw; }
            catch (Exception ex)
            {
                throw new CanServiceException($"通道 {channel} 断开失败", ex,
                    hardwareType: HardwareType.ToString(),
                    domain: CanErrorDomain.Manager);
            }
            finally
            {
                if (gateHeld) gate.Release();
                Interlocked.Decrement(ref _activeCloses);
            }
        }

        public async Task<bool> TransmitAsync(CanMessage message, CancellationToken ct = default)
            => (await TransmitDetailedAsync(message, ct)).Success;

        /// <summary>
        /// 发送并返回带分类的详细结果（阶段 1：结果模型）。
        /// 校验、远程帧能力检查与策略选择都在此处完成，驱动只需在
        /// <see cref="OnTransmitAsync"/> 中标注具体失败原因。
        /// </summary>
        public Task<TransmitResult> TransmitDetailedAsync(CanMessage message, CancellationToken ct = default)
            => TransmitDetailedAsync(message, CanSendOptions.Default, ct);

        /// <summary>
        /// 发送并返回带分类与投递语义的详细结果。
        /// <paramref name="options"/> 可请求等待总线 ACK；默认保持“已入队”语义。
        /// </summary>
        public async Task<TransmitResult> TransmitDetailedAsync(
            CanMessage message, CanSendOptions options, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            if (message == null) throw new ArgumentNullException(nameof(message));
            if (!_connectedChannels.TryGetValue(message.Channel, out var active) || Volatile.Read(ref active.Faulted) != 0)
                throw new CanServiceException(
                    $"通道 {message.Channel} 未连接",
                    domain: CanErrorDomain.Manager,
                    sendStatus: CanSendStatus.NotConnected);

            // 只听模式：不进入发送策略，直接返回不可发送（不抛异常，保持结果模型语义）
            if (IsListenOnlyChannel(message.Channel))
                return TransmitResult.Fail(
                    "只听模式(ListenOnly)下禁止发送", CanSendStatus.NotSupported);

            // 远程帧(RTR)发送按能力位放行：Kvaser/TOSUN/Virtual 已声明 RemoteFrame；
            // 未声明能力的驱动直接返回 NotSupported，避免下发驱动不认识的帧。
            if (message.IsRemoteFrame && !Capabilities.Supports(CanCapabilities.RemoteFrame))
                throw new CanServiceException(
                    "当前驱动未开放远程帧(RTR)发送",
                    domain: CanErrorDomain.Manager,
                    sendStatus: CanSendStatus.NotSupported);

            // 策略选择：根据消息类型自动匹配合适的发送策略
            var strategy = SelectStrategy(message);
            if (strategy == null)
                throw new CanServiceException(
                    $"找不到适合当前报文({message})的发送策略",
                    domain: CanErrorDomain.Manager,
                    sendStatus: CanSendStatus.InvalidFrame);

            return await strategy.TransmitAsync(message.Channel, message, options, ct);
        }

        public async Task StartReceiveAsync(int channel, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            using var transaction = _transactions.Acquire();
            var gate = LifecycleGate(channel);
            await gate.WaitAsync(ct);
            try { await StartReceiveHardwareAsync(channel, ct); }
            finally { gate.Release(); }
        }

        /// <summary>重扫与整个打开/关闭事务互斥；事务进行中仅执行不会重建运行库的枚举。</summary>
        protected T ScanWithLifecycleGate<T>(Func<T> rescan, Func<T> enumerate)
        {
            using var transaction = _transactions.Acquire();
            if (!_connectLock.Wait(0)) return enumerate();
            try { return Volatile.Read(ref _activeCloses) == 0 ? rescan() : enumerate(); }
            finally { _connectLock.Release(); }
        }

        public async Task StopReceiveAsync(int channel, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            using var transaction = _transactions.Acquire();
            var gate = LifecycleGate(channel);
            await gate.WaitAsync(ct);
            try { await StopReceiveHardwareAsync(channel, ct); }
            finally { gate.Release(); }
        }

        public void AttachObserver(ICanMessageObserver observer) =>
            MessageSubject.Attach(observer);

        public void DetachObserver(ICanMessageObserver observer) =>
            MessageSubject.Detach(observer);

        public int GetConnectedChannel()
        {
            // 单通道语义：恰好 1 个通道时返回它；0 个或 ≥2 个返回 -1。
            // 多通道下返回任意一个会让 UDS/手动发送等误落到未预期通道，
            // 调用方必须改用 GetConnectedChannels() 显式选择。
            var keys = _connectedChannels.Keys;
            if (keys.Count != 1)
                return -1;

            foreach (int channel in keys)
                return channel;

            return -1;
        }

        /// <inheritdoc />
        public virtual IReadOnlyList<int> GetConnectedChannels() => _connectedChannels.Keys.ToArray();

        /// <summary>从 ConcurrentDictionary 移除一个通道（O(1) 操作）。</summary>
        private void TryRemoveChannel(int channel)
        {
            _connectedChannels.TryRemove(channel, out _);
            _receiveFilters.TryRemove(channel, out _);
            _listenOnlyChannels.TryRemove(channel, out _);
        }

        /// <summary>
        /// 标记指定通道已失效（设备拔出 / 驱动级致命错误）。
        /// 退出回调栈后，在生命周期门内清理同一次连接；不依赖 UI 接收状态。
        /// 幂等：通道不在连接表时不广播（避免断开流程产生冗余 Faulted 通知）。
        /// </summary>
        /// <param name="channel">失效通道编号</param>
        /// <param name="reason">失效原因（进入状态通知的 ErrorMessage）</param>
        protected void MarkChannelFaulted(int channel, string reason) => CaptureChannelFault(channel, reason)?.Invoke();

        /// <summary>捕获当前连接代次；原生回调离开通道表锁后再触发。</summary>
        protected Action? CaptureChannelFault(int channel, string reason) =>
            _connectedChannels.TryGetValue(channel, out var generation)
                ? () => ScheduleFaultCleanup(channel, reason, generation) : null;

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
            Justification = "lease 所有权转移给后台任务，由 using 释放。")]
        private void ScheduleFaultCleanup(int channel, string reason, Connection generation)
        {
            if (Interlocked.Exchange(ref generation.Faulted, 1) != 0) return;
            var lease = _transactions.TryAcquire();
            if (lease == null) return;
            _ = Task.Run(async () =>
            {
                using (lease)
                {
                    Interlocked.Increment(ref _activeCloses);
                    var gate = LifecycleGate(channel);
                    bool gateHeld = false;
                    try
                    {
                        await gate.WaitAsync().ConfigureAwait(false);
                        gateHeld = true;
                        if (!_connectedChannels.TryGetValue(channel, out var current) ||
                            !ReferenceEquals(current, generation)) return;
                        bool pending = false;
                        try
                        {
                            await StopCyclicAsync(channel).ConfigureAwait(false);
                            await generation.Writes.CloseAsync().ConfigureAwait(false);
                            await DisconnectHardwareAsync(channel, CancellationToken.None).ConfigureAwait(false);
                            TryRemoveChannel(channel);
                        }
                        catch (Exception ex)
                        {
                            Log?.Error(ex, $"通道 {channel} 故障清理失败，保留断开重试入口");
                            pending = true;
                            reason += $"；断开未确认: {ex.Message}";
                        }
                        MessageSubject.NotifyChannelStatus(this,
                            new ChannelStatusInfo(channel, ChannelConnectionState.Faulted, reason, isDisconnectPending: pending));
                    }
                    finally
                    {
                        if (gateHeld) gate.Release();
                        Interlocked.Decrement(ref _activeCloses);
                    }
                }
            }, CancellationToken.None);
        }

        /// <summary>
        /// 枚举可用通道信息列表。虚方法 —— 子类可重写以调用硬件 API 扫描实际设备。
        /// </summary>
        public virtual IReadOnlyList<CanChannelInfo> GetAvailableChannels()
        {
            try
            {
                return ProbeAvailableChannels();
            }
            catch (Exception ex)
            {
                // 硬件枚举失败降级为空列表，不阻断调用方：致命异常仍向上传播（AGENTS §5.2）
                if (FatalExceptionClassifier.IsFatal(ex)) throw;
                try { Log?.Warn($"[{GetType().Name}] 枚举可用通道失败，返回空列表: {ex.Message}"); }
                catch (Exception) { } // 日志兜底：故障源即日志通道自身，无日志可写（AGENTS §5.2.1-4）
                return Array.Empty<CanChannelInfo>();
            }
        }

        /// <summary>子类重写此方法以调用具体硬件 API 扫描通道。</summary>
        protected virtual IReadOnlyList<CanChannelInfo> ProbeAvailableChannels()
            => Array.Empty<CanChannelInfo>();

        public abstract IReadOnlyList<CanBaudrateInfo> GetBaudrateInfos(bool isCanFd);

        /// <summary>
        /// 获取指定通道的总线负载率。默认返回 -1（不支持）。
        /// 子类可重写以提供硬件特定的实现。
        /// </summary>
        public virtual Task<double> GetBusLoadAsync(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            return Task.FromResult(-1.0);
        }

        /// <summary>
        /// 获取指定通道自本次连接起累计收到的总线错误帧数。默认返回 -1（不支持）。
        /// </summary>
        public virtual Task<long> GetErrorFrameCountAsync(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            return Task.FromResult(-1L);
        }

        /// <summary>
        /// 获取错误帧计数及其来源。默认实现沿用旧计数并标记 Unknown，由驱动按实际口径覆盖。
        /// </summary>
        public virtual async Task<CanErrorFrameCount> GetErrorFrameCountDetailAsync(
            int channel,
            CancellationToken cancellationToken = default)
        {
            long count = await GetErrorFrameCountAsync(channel, cancellationToken).ConfigureAwait(false);
            return new CanErrorFrameCount(count, CanErrorFrameCountSource.Unknown);
        }

        /// <summary>
        /// 获取指定通道自本次连接起累计的本节点发送错误事件数。默认返回 -1（不支持）。
        /// </summary>
        public virtual Task<long> GetLocalTxErrorCountAsync(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            return Task.FromResult(-1L);
        }

        /// <summary>强制刷新诊断缓存。不支持时为空操作。</summary>
        public virtual Task RefreshDiagnosticsAsync(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            return Task.CompletedTask;
        }

        /// <summary>
        /// 获取通道控制器状态。默认返回 Unknown（不支持）。
        /// 阶段 2：诊断能力纳入基础接口后提供默认实现，避免未实现诊断的驱动/测试替身被迫补齐。
        /// </summary>
        public virtual Task<CanBusState> GetBusStateAsync(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            return Task.FromResult(CanBusState.Unknown);
        }

        /// <summary>获取通道错误计数器。默认返回 null（不支持）。</summary>
        public virtual Task<CanErrorCounters?> GetErrorCountersAsync(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            return Task.FromResult<CanErrorCounters?>(null);
        }

        // ---- 子类需实现的硬件操作 ----
        protected abstract Task<bool> ConnectHardwareAsync(CanChannelConfig config, CancellationToken ct);
        protected abstract Task DisconnectHardwareAsync(int channel, CancellationToken ct);
        protected virtual Task DisconnectHardwareTrackedAsync(int channel, Action<CanCloseStage>? report, CancellationToken ct)
            => DisconnectHardwareAsync(channel, ct);
        protected abstract Task<bool> IsChannelConnected(int channel);
        protected abstract Task StartReceiveHardwareAsync(int channel, CancellationToken ct);
        protected abstract Task StopReceiveHardwareAsync(int channel, CancellationToken ct);
        protected abstract Task<TransmitResult> OnTransmitAsync(int channel, CanMessage message, CancellationToken ct);

        /// <summary>根据报文自动选择策略</summary>
        private ITransmissionStrategy? SelectStrategy(CanMessage message)
        {
            if (message.IsCanFd)
                return Strategies.FirstOrDefault(s => s.SupportsCanFd);
            return Strategies.FirstOrDefault(s => !s.SupportsCanFd);
        }

        /// <summary>当前通道是否处于只听模式。</summary>
        private bool IsListenOnlyChannel(int channel)
            => _listenOnlyChannels.TryGetValue(channel, out var listenOnly) && listenOnly;

        /// <inheritdoc />
        public bool IsListenOnly(int channel) => IsListenOnlyChannel(channel);

        /// <summary>结构化总线错误事件（驱动在丢弃错误帧/状态帧时发布）。</summary>
        public event EventHandler<CanBusError>? BusError;

        /// <summary>总线错误 Warn 日志采样间隔：首次必记，此后每 N 次记一条。</summary>
        private const int BusErrorLogInterval = 256;
        private long _busErrorLogCount;

        /// <summary>BusError 订阅者抛异常的次数（用于采样日志与异常定位）。</summary>
        private long _busErrorSubscriberFailures;

        /// <summary>发布一条结构化总线错误；无订阅者时开销可忽略。</summary>
        /// <remarks>
        /// 日志采样：首次出现与每 <see cref="BusErrorLogInterval"/> 次各写一条 Warn，
        /// 即使 UI 未展示错误帧，也能从日志追溯类型/通道/时间/原始错误码。
        /// </remarks>
        protected void FireBusError(CanBusError error)
        {
            if (error == null) return;

            long total = Interlocked.Increment(ref _busErrorLogCount);
            if (total == 1 || total % BusErrorLogInterval == 0)
            {
                string raw = $"消息标志=0x{error.RawMessageFlags:X}"
                    + (error.RawStatusFlags != 0 ? $" 状态标志=0x{error.RawStatusFlags:X}" : string.Empty)
                    + (error.RawId is uint rawId ? $" 错误帧ID=0x{rawId:X}" : string.Empty);
                Log?.Warn($"[{GetType().Name}] 总线错误累计 {total} 次 | 类型={error.Kind} " +
                          (error.ErrorFrameKind == CanErrorFrameKind.None ? string.Empty
                              : $"子类型={error.ErrorFrameKindText} ") +
                          (error.IsTransmitError ? "方向=TX " : string.Empty) +
                          $"通道={error.Channel} 时间戳={error.TimestampUs}us " +
                          raw +
                          (string.IsNullOrEmpty(error.Detail) ? string.Empty : $" 详情={error.Detail}"));
            }

            // P2-1：同时按子类型累计，便于指标快照区分 ACK/CRC/位错误等
            _channelMetrics.OnBusError(error.Channel, error.ErrorFrameKind);

            // 订阅者隔离：UI/脚本订阅者抛异常不得打断接收线程或影响其它订阅者。
            SafeEventInvoker.Invoke(BusError, this, error, ex =>
            {
                long failures = Interlocked.Increment(ref _busErrorSubscriberFailures);
                if (failures == 1 || failures % BusErrorLogInterval == 0)
                    Log?.Warn($"[{GetType().Name}] BusError 订阅者异常累计 {failures} 次: {ex.Message}");
            });
        }

        /// <summary>派发接收帧到观察者。阶段 4：在此统一执行软件接收过滤。
        /// <para>
        /// 过滤只看帧自身属性（ID / IsExtended），与发送侧的 SendIsExtended 无关。
        /// 过滤发生在观察者分发之前，因此 UI、日志、统计看到的都是过滤后的流量。
        /// </para>
        /// </summary>
        protected void FireMessageReceived(CanMessage message)
        {
            if (message == null) return;
            // 软件接收过滤只作用于接收方向；TXACK/回显帧属于发送侧回执，不能被接收过滤屏蔽
            if (message.Direction == CanDirectionType.Rx)
            {
                _channelMetrics.OnRxFrame(message.Channel);
                if (!PassesReceiveFilter(message))
                {
                    _channelMetrics.OnRxFilteredOut(message.Channel);
                    return;
                }
                _channelMetrics.OnRxDelivered(message.Channel);
            }
            else
            {
                _channelMetrics.OnTxEcho(message.Channel);
            }

            MessageSubject.NotifyMessageReceived(this, message);
        }

        /// <summary>接收过滤判定：规则集合为空表示全部接收，多条规则为“或”关系。</summary>
        private bool PassesReceiveFilter(CanMessage message)
        {
            if (!_receiveFilters.TryGetValue(message.Channel, out var filters) || filters.Count == 0)
                return true;

            for (var i = 0; i < filters.Count; i++)
            {
                if (filters[i].Matches(message)) return true;
            }
            return false;
        }

        /// <summary>设置指定通道的接收过滤规则（空集合表示全部接收）。</summary>
        public void SetReceiveFilters(int channel, IReadOnlyList<CanFilter> filters)
        {
            ThrowIfDisposed();
            if (filters == null) throw new ArgumentNullException(nameof(filters));
            if (!_connectedChannels.ContainsKey(channel))
                throw new InvalidOperationException($"通道 {channel} 未连接，无法设置接收过滤");

            var snapshot = filters.ToArray();
            _receiveFilters[channel] = snapshot;
            OnReceiveFiltersChanged(channel, snapshot);
        }

        /// <summary>
        /// 接收过滤规则变更回调（P1-6）：默认无操作——软件过滤已由 <see cref="PassesReceiveFilter"/> 保证正确性。
        /// <para>
        /// 驱动可覆盖此方法把规则下沉到硬件验收过滤器，减少无效帧进入接收循环。
        /// 实现约束：硬件过滤必须是软件过滤的<b>超集</b>（宁可多收，不可漏收）；
        /// 无法无损表达时保持"全部接收"，由软件过滤精确裁剪。
        /// </para>
        /// </summary>
        protected virtual void OnReceiveFiltersChanged(int channel, IReadOnlyList<CanFilter> filters) { }

        /// <summary>读取指定通道当前生效的接收过滤规则（返回副本）。</summary>
        public IReadOnlyList<CanFilter> GetReceiveFilters(int channel)
        {
            ThrowIfDisposed();
            return _receiveFilters.TryGetValue(channel, out var filters)
                ? filters.ToArray()
                : Array.Empty<CanFilter>();
        }

        // ──────────────────────────── 阶段 4：驱动层周期发送 ────────────────────────────

        /// <inheritdoc />
        public async Task StartCyclicAsync(CanMessage frame, TimeSpan period, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (period < TimeSpan.FromMilliseconds(1))
                throw new ArgumentOutOfRangeException(nameof(period), "周期发送间隔不得小于 1ms");
            if (!_connectedChannels.ContainsKey(frame.Channel))
                throw new CanServiceException(
                    $"通道 {frame.Channel} 未连接，无法启动周期发送",
                    domain: CanErrorDomain.Manager,
                    sendStatus: CanSendStatus.NotConnected);

            var key = CyclicTxKey.From(frame);

            // 仅替换同一报文（通道 + ID + 帧格式）；同通道上的其它周期报文继续运行。
            await StopCyclicAsync(key).ConfigureAwait(false);

            var scheduler = new CyclicTxScheduler(
                frame,
                period,
                (message, token) => TransmitDetailedAsync(message, token),
                TimeSource,
                new SystemCyclicDelay(TimeSource),
                () => Volatile.Read(ref _highPriorityTxPending) > 0,
                Log,
                $"{GetType().Name} {key}");
            var state = new CyclicTxState(key, frame, period, scheduler);

            if (!_cyclicTasks.TryAdd(key, state))
            {
                state.DisposeCts();
                throw new CanServiceException(
                    $"周期发送任务冲突：{key}",
                    domain: CanErrorDomain.Manager);
            }

            state.Loop = Task.Run(() => RunCyclicAsync(state), CancellationToken.None);
        }

        /// <inheritdoc />
        public async Task StopCyclicAsync(int channel)
        {
            CyclicTxKey[] keys = _cyclicTasks.Keys
                .Where(k => k.Channel == channel)
                .ToArray();
            foreach (var key in keys)
                await StopCyclicAsync(key).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task StopCyclicAsync(CyclicTxKey key)
        {
            if (!_cyclicTasks.TryRemove(key, out var state)) return;

            state.Cts.Cancel();
            if (state.Loop != null)
            {
                try
                {
                    await state.Loop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                }
                catch (TimeoutException) { }          // 驱动阻塞时尽力而为，不阻塞调用方
                catch (OperationCanceledException) { } // 取消是正常停止路径
            }
            state.DisposeCts();
        }

        /// <inheritdoc />
        public void StopAllCyclic() => StopAllCyclic(TimeSpan.FromSeconds(2));

        private void StopAllCyclic(TimeSpan timeout)
        {
            var states = _cyclicTasks.ToArray();
            if (states.Length == 0) return;

            foreach (var kv in states)
            {
                _cyclicTasks.TryRemove(kv.Key, out _);
                kv.Value.Cts.Cancel();
            }

            var loops = states.Select(kv => kv.Value.Loop)
                .Where(t => t != null)
                .Cast<Task>()
                .ToArray();
            if (loops.Length > 0)
            {
                try { Task.WaitAll(loops, timeout); }
                catch (AggregateException) { } // 取消/超时不向上传播（Dispose 路径）
            }

            foreach (var kv in states)
                kv.Value.DisposeCts();
        }

        /// <inheritdoc />
        public bool IsCyclicActive(int channel) => _cyclicTasks.Keys.Any(k => k.Channel == channel);

        /// <inheritdoc />
        public bool IsCyclicActive(CyclicTxKey key) => _cyclicTasks.ContainsKey(key);

        /// <inheritdoc />
        public IReadOnlyList<CyclicTxKey> GetActiveCyclicKeys() => _cyclicTasks.Keys.ToArray();

        /// <inheritdoc />
        public void SetHighPriorityPendingCount(int count)
            => Volatile.Write(ref _highPriorityTxPending, count < 0 ? 0 : count);

        /// <summary>周期发送循环：交给单报文调度器，退出时清理自身状态。</summary>
        private async Task RunCyclicAsync(CyclicTxState state)
        {
            try
            {
                await state.Scheduler.RunAsync(state.Cts.Token).ConfigureAwait(false);
            }
            finally
            {
                if (_cyclicTasks.TryGetValue(state.Key, out var current) && ReferenceEquals(current, state))
                    _cyclicTasks.TryRemove(state.Key, out _);
            }
        }

        protected void ThrowIfDisposed()
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(GetType().Name);
        }

        // ──────────────────────────── P0-5：原生调用门卫 ────────────────────────────

        /// <summary>
        /// 安全执行原生调用（无返回值）：进入租约计数，调用结束后释放。
        /// 子类所有 P/Invoke 必须经此执行，确保 Dispose 卸载原生库时无在途调用。
        /// S1：进入原生层前先取串行锁——原生 API 非线程安全。
        /// 锁获取顺序：租约（Enter）→ 串行锁（Wait）；等待串行锁期间持有租约，
        /// Dispose 会等待其完成，不会在在途调用存在时卸载原生库。
        /// P1-2：支持并发的驱动可传入 <paramref name="channel"/>，按通道串行、跨通道并行。
        /// </summary>
        /// <param name="nativeCall">原生调用委托</param>
        /// <exception cref="ObjectDisposedException">服务已关闭，拒绝新的原生调用</exception>
        protected void RunNative(Action nativeCall)
            => RunNativeCore(nativeCall, null);

        /// <summary>按通道串行的原生调用（P1-2；仅对支持并发的驱动生效）。</summary>
        protected void RunNative(int channel, Action nativeCall)
            => RunNativeCore(nativeCall, channel);

        /// <summary>
        /// 安全执行原生调用（有返回值）：进入租约计数 + 串行化（同 <see cref="RunNative(Action)"/>），
        /// 调用结束后释放。
        /// </summary>
        /// <typeparam name="T">返回值类型</typeparam>
        /// <param name="nativeCall">原生调用委托</param>
        /// <exception cref="ObjectDisposedException">服务已关闭，拒绝新的原生调用</exception>
        protected T RunNative<T>(Func<T> nativeCall)
            => RunNativeCore(nativeCall, null);

        /// <summary>按通道串行的原生调用（P1-2；仅对支持并发的驱动生效）。</summary>
        protected T RunNative<T>(int channel, Func<T> nativeCall)
            => RunNativeCore(nativeCall, channel);

        private void RunNativeCore(Action nativeCall, int? channel)
        {
            _nativeGuard.Enter();
            var gate = GetNativeGate(channel);
            try
            {
                gate.Wait();
                try { nativeCall(); }
                finally { ReleaseNativeCallLock(gate); }
            }
            finally { _nativeGuard.Exit(); }
        }

        private T RunNativeCore<T>(Func<T> nativeCall, int? channel)
        {
            _nativeGuard.Enter();
            var gate = GetNativeGate(channel);
            try
            {
                gate.Wait();
                try { return nativeCall(); }
                finally { ReleaseNativeCallLock(gate); }
            }
            finally { _nativeGuard.Exit(); }
        }

        private SemaphoreSlim GetNativeGate(int? channel)
        {
            if (channel is int ch && SupportsConcurrentChannelNativeCalls)
                return _channelNativeLocks.GetOrAdd(ch, static _ => new SemaphoreSlim(1, 1));
            return _nativeCallLock;
        }

        /// <summary>
        /// 释放原生调用串行锁。按 AGENTS 4.1 容忍 ObjectDisposedException / SemaphoreFullException，
        /// 避免 finally 中抛异常掩盖原生调用的真实结果。
        /// </summary>
        private static void ReleaseNativeCallLock(SemaphoreSlim gate)
        {
            try { gate.Release(); }
            catch (ObjectDisposedException) { }
            catch (SemaphoreFullException) { }
        }

        /// <summary>
        /// 关闭阶段执行原生调用。此时 <see cref="_nativeGuard"/> 已在 <c>FinishDisposeAsync</c> 中关闭，
        /// 保证无在途调用且拒绝新调用，因此不能再进入租约；仅获取串行锁，保证与延迟完成的原生访问不重叠。
        /// 仅限 <see cref="DisposeCore"/>（此时 <see cref="_nativeCallLock"/> 尚未释放）使用；
        /// 关闭阶段的 P/Invoke 也必须经由此入口，禁止直接调用厂商 API。
        /// </summary>
        protected void RunNativeAtShutdown(Action nativeCall)
        {
            _nativeCallLock.Wait();
            try { nativeCall(); }
            finally { ReleaseNativeCallLock(_nativeCallLock); }
        }

        /// <summary>关闭阶段执行原生调用（有返回值），语义同 <see cref="RunNativeAtShutdown(Action)"/>。</summary>
        protected T RunNativeAtShutdown<T>(Func<T> nativeCall)
        {
            _nativeCallLock.Wait();
            try { return nativeCall(); }
            finally { ReleaseNativeCallLock(_nativeCallLock); }
        }

        /// <summary>
        /// 手动进入原生调用租约。用于无法用 <see cref="RunNative(Action)"/> 包裹的上下文
        /// （如原生回调入口——回调签名含 ref 参数，无法闭包捕获）。必须与 <see cref="ExitNative"/> 成对。
        /// </summary>
        /// <exception cref="ObjectDisposedException">服务已关闭，拒绝新的原生调用</exception>
        protected void EnterNative() => _nativeGuard.Enter();

        /// <summary>手动退出原生调用租约，与 <see cref="EnterNative"/> 成对。</summary>
        protected void ExitNative() => _nativeGuard.Exit();

        // ──────────────────────────── 生命周期（模板方法模式） ────────────────────────────

        /// <summary>
        /// 释放服务（模板方法，P0-5 修复）：流程固化且不可被子类覆盖——
        /// 1) 原子置位拒绝新操作；
        /// 2) 关闭原生调用租约并等待在途 P/Invoke 归零（卸载库前的硬性前置条件）；
        /// 3) 调用 <see cref="DisposeCore"/>（子类清理通道句柄 + 卸载原生库，此时可安全执行）；
        /// 4) 释放基类资源。
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            // 先停止周期发送，避免其继续调用原生 API 与后续卸载竞争
            StopAllCyclic(TimeSpan.FromMilliseconds(500));

            var cleanup = FinishDisposeAsync();
            try
            {
                if (!cleanup.Wait(TimeSpan.FromSeconds(3)))
                {
                    Log?.Warn($"[{GetType().Name}] 原生操作未退出，保留资源，排空后自动完成释放");
                    // 调用方已返回，后台失败也必须被观察，避免未观察异常。
                    _ = cleanup.ContinueWith(t =>
                    {
                        try { Log?.Error(t.Exception!, $"[{GetType().Name}] 延迟释放失败"); }
                        catch (Exception) { } // 日志兜底：故障源即日志通道自身
                    }, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                }
            }
            catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
            {
                // 规则 6.4：释放路径不外抛；非致命异常记录后返回，致命异常继续上抛。
                try { Log?.Error(ex, $"[{GetType().Name}] 释放过程异常"); }
                catch (Exception) { }
            }
        }

        private async Task FinishDisposeAsync()
        {
            await _transactions.CloseAsync().ConfigureAwait(false);
            await DrainHardwareOperationsAsync().ConfigureAwait(false);
            await _nativeGuard.CloseAsync().ConfigureAwait(false);

            try { DisposeCore(); }
            catch (Exception ex)
            {
                // 规则 6.4：Dispose 异常不向外传播（4.1），统一走 ILogService 记录
                try { Log?.Error(ex, $"[{GetType().Name}] DisposeCore 异常"); }
                catch (Exception) { } // 日志兜底：故障源即日志通道自身，无日志可写（AGENTS §5.2.1-4）
            }

            _connectLock.Dispose();
            foreach (var gate in _channelLifecycleLocks.Values) gate.Dispose();
            _channelLifecycleLocks.Clear();
            // 原生串行锁：_nativeGuard.Dispose 已保证在途原生调用（含等待锁者）全部归零后才走到这里
            _nativeCallLock.Dispose();
            foreach (var gate in _channelNativeLocks.Values)
            {
                try { gate.Dispose(); } catch (ObjectDisposedException) { }
            }
            _channelNativeLocks.Clear();
            MessageSubject.Dispose();
            _connectedChannels.Clear();
            _receiveFilters.Clear();
            _listenOnlyChannels.Clear();
            _cyclicTasks.Clear();
            BusError = null;
        }

        /// <summary>
        /// 子类硬件资源清理（通道句柄 + 原生库卸载）。
        /// 调用时机保证：此时已无任何在途原生调用，且新的原生调用已被拒绝——
        /// 子类可安全执行 canUnloadLibrary / FiniLibrary 等卸载操作。
        /// </summary>
        protected virtual void DisposeCore()
        {
        }

        /// <summary>停止按句柄接纳新操作，等待已接纳的跨调用事务结束，再关闭原生入口。</summary>
        protected virtual Task DrainHardwareOperationsAsync() => Task.CompletedTask;
    }
}
