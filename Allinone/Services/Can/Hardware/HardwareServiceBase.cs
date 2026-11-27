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
    ///   3) _connectedChannels 改为 ConcurrentDictionary<int, bool>，O(1) 查找和删除。
    /// 修复 P2-7 增强：注入 ILogService 并转发给内部 CanMessageSubject，让硬件层观察者异常走统一日志。
    /// </summary>
    public abstract class HardwareServiceBase : ICanService, ICanTransmitter, ICanCapabilityProvider
    {
        private readonly SemaphoreSlim _connectLock = new(1, 1);
        private readonly ConcurrentDictionary<int, bool> _connectedChannels = new();
        // P0-5 修复：原生调用活跃期租约——"卸载原生库前必须无在途 P/Invoke"由本组件统一保证
        private readonly NativeCallGuard _nativeGuard = new();
        // S1 修复：原生调用串行化锁——TSMaster（Delphi DLL）/ Kvaser canlib 原生 API 均非线程安全，
        // 所有经 RunNative 的 P/Invoke 必须互斥进入；否则并发调用（如 connect 序列与热插拔重扫的
        // tsapp_get_mapping 循环）会损坏原生堆，表现为后续原生调用内 AccessViolationException。
        // 注意：原生回调路径（EnterNative/ExitNative）不持有本锁——回调由原生线程发起，
        // 阻塞回调线程可能与原生内部锁形成死锁，且回调内不调用原生 API（无需互斥）。
        private readonly SemaphoreSlim _nativeCallLock = new(1, 1);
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

        /// <summary>无参构造（向后兼容单测/老调用方）</summary>
        protected HardwareServiceBase() : this(null) { }

        /// <summary>注入构造（生产环境走 Prism 容器解析 ILogService）</summary>
        /// <param name="log">日志服务，传给 CanMessageSubject 用于观察者异常统一记录</param>
        protected HardwareServiceBase(ILogService? log)
        {
            Log = log;
            MessageSubject = new CanMessageSubject(log);
            // 修复 P1：构造函数注入 ICanTransmitter，编译期保证 TransmitImpl 不为 null。
            // this 即 ICanTransmitter 自身（OnTransmitAsync 仍由子类实现）。
            Strategies.Add(new NormalCanStrategy(this));
        }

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
        {
            if (!_connectedChannels.ContainsKey(channel))
                return Task.FromResult(TransmitResult.Fail(
                    $"通道 {channel} 未连接", CanSendStatus.NotConnected));
            return OnTransmitAsync(channel, message, ct);
        }

        public async Task<bool> ConnectAsync(CanChannelConfig config, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            if (config == null) throw new ArgumentNullException(nameof(config));

            await _connectLock.WaitAsync(ct);
            try
            {
                if (_connectedChannels.ContainsKey(config.ChannelNumber))
                {
                    if (await IsChannelConnected(config.ChannelNumber))
                        return true;
                    TryRemoveChannel(config.ChannelNumber);
                }

                var result = await ConnectHardwareAsync(config, ct);
                if (result)
                {
                    _connectedChannels.TryAdd(config.ChannelNumber, true);
                    MessageSubject.NotifyChannelStatus(this,
                        new ChannelStatusInfo(config.ChannelNumber, ChannelConnectionState.Connected));
                }
                return result;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                throw new CanServiceException($"通道 {config.ChannelNumber} 连接失败", ex,
                    hardwareType: HardwareType.ToString());
            }
            finally { _connectLock.Release(); }
        }

        public async Task DisconnectAsync(int channel, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            await _connectLock.WaitAsync(ct);
            try
            {
                await DisconnectHardwareAsync(channel, ct);
                TryRemoveChannel(channel);
                MessageSubject.NotifyChannelStatus(this,
                    new ChannelStatusInfo(channel, ChannelConnectionState.Disconnected));
            }
            catch (OperationCanceledException)
            {
                // P2-12：取消是正常流程——向上传播（AGENTS 3.4），不得包装成 CanServiceException
                throw;
            }
            catch (Exception ex)
            {
                throw new CanServiceException($"通道 {channel} 断开失败", ex,
                    hardwareType: HardwareType.ToString());
            }
            finally { _connectLock.Release(); }
        }

        public async Task<bool> TransmitAsync(CanMessage message, CancellationToken ct = default)
            => (await TransmitDetailedAsync(message, ct)).Success;

        /// <summary>
        /// 发送并返回带分类的详细结果（阶段 1：结果模型）。
        /// 校验、远程帧能力检查与策略选择都在此处完成，驱动只需在
        /// <see cref="OnTransmitAsync"/> 中标注具体失败原因。
        /// </summary>
        public async Task<TransmitResult> TransmitDetailedAsync(CanMessage message, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            if (message == null) throw new ArgumentNullException(nameof(message));
            if (!_connectedChannels.ContainsKey(message.Channel))
                throw new CanServiceException($"通道 {message.Channel} 未连接");

            // 远程帧(RTR)发送按能力位放行：当前驱动均未开放，等阶段 4 落地后再声明
            if (message.IsRemoteFrame && !Capabilities.Supports(CanCapabilities.RemoteFrame))
                throw new CanServiceException("当前驱动未开放远程帧(RTR)发送");

            // 策略选择：根据消息类型自动匹配合适的发送策略
            var strategy = SelectStrategy(message);
            if (strategy == null)
                throw new CanServiceException($"找不到适合当前报文({message})的发送策略");

            return await strategy.TransmitAsync(message.Channel, message, ct);
        }

        public async Task StartReceiveAsync(int channel, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            await StartReceiveHardwareAsync(channel, ct);
        }

        public Task StopReceiveAsync(int channel, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            return StopReceiveHardwareAsync(channel, ct);
        }

        public void AttachObserver(ICanMessageObserver observer) =>
            MessageSubject.Attach(observer);

        public void DetachObserver(ICanMessageObserver observer) =>
            MessageSubject.Detach(observer);

        public int GetConnectedChannel()
        {
            return _connectedChannels.Keys.FirstOrDefault(-1);
        }

        /// <summary>从 ConcurrentDictionary 移除一个通道（O(1) 操作）。</summary>
        private void TryRemoveChannel(int channel)
        {
            _connectedChannels.TryRemove(channel, out _);
        }

        /// <summary>
        /// 标记指定通道已失效（设备拔出 / 驱动级致命错误）。
        /// 状态变更封装在基类内部：从连接表移除该通道并经 MessageSubject 广播
        /// <see cref="ChannelConnectionState.Faulted"/> 状态（含失效原因）。
        /// 上层（VM 的 OnChannelStatusChanged Faulted 分支）接收后执行主动断开清理。
        /// 幂等：通道不在连接表时不广播（避免断开流程产生冗余 Faulted 通知）。
        /// </summary>
        /// <param name="channel">失效通道编号</param>
        /// <param name="reason">失效原因（进入状态通知的 ErrorMessage）</param>
        protected void MarkChannelFaulted(int channel, string reason)
        {
            // 仅当通道仍在连接表中才广播——正常断开（DisconnectAsync）已移除通道，
            // 重复 Faulted 会让上层重复执行断开清理
            if (!_connectedChannels.TryRemove(channel, out _))
                return;

            MessageSubject.NotifyChannelStatus(this,
                new ChannelStatusInfo(channel, ChannelConnectionState.Faulted, reason));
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

        protected void FireMessageReceived(CanMessage message) =>
            MessageSubject.NotifyMessageReceived(this, message);

        protected void ThrowIfDisposed()
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(GetType().Name);
        }

        // ──────────────────────────── P0-5：原生调用门卫 ────────────────────────────

        /// <summary>
        /// 安全执行原生调用（无返回值）：进入租约计数，调用结束后释放。
        /// 子类所有 P/Invoke 必须经此执行，确保 Dispose 卸载原生库时无在途调用。
        /// S1：进入原生层前先取 <see cref="_nativeCallLock"/> 串行化——原生 API 非线程安全。
        /// 锁获取顺序：租约（Enter）→ 串行锁（Wait）；等待串行锁期间持有租约，
        /// Dispose 会等待其完成，不会在在途调用存在时卸载原生库。
        /// </summary>
        /// <param name="nativeCall">原生调用委托</param>
        /// <exception cref="ObjectDisposedException">服务已关闭，拒绝新的原生调用</exception>
        protected void RunNative(Action nativeCall)
        {
            _nativeGuard.Enter();
            try
            {
                _nativeCallLock.Wait();
                try { nativeCall(); }
                finally { ReleaseNativeCallLock(); }
            }
            finally { _nativeGuard.Exit(); }
        }

        /// <summary>
        /// 安全执行原生调用（有返回值）：进入租约计数 + 串行化（同 <see cref="RunNative(Action)"/>），
        /// 调用结束后释放。
        /// </summary>
        /// <typeparam name="T">返回值类型</typeparam>
        /// <param name="nativeCall">原生调用委托</param>
        /// <exception cref="ObjectDisposedException">服务已关闭，拒绝新的原生调用</exception>
        protected T RunNative<T>(Func<T> nativeCall)
        {
            _nativeGuard.Enter();
            try
            {
                _nativeCallLock.Wait();
                try { return nativeCall(); }
                finally { ReleaseNativeCallLock(); }
            }
            finally { _nativeGuard.Exit(); }
        }

        /// <summary>
        /// 释放原生调用串行锁。按 AGENTS 4.1 容忍 ObjectDisposedException / SemaphoreFullException，
        /// 避免 finally 中抛异常掩盖原生调用的真实结果。
        /// </summary>
        private void ReleaseNativeCallLock()
        {
            try { _nativeCallLock.Release(); }
            catch (ObjectDisposedException) { }
            catch (SemaphoreFullException) { }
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

            // 关闭租约（拒绝新原生调用）+ 等待在途调用归零 —— 之后 DisposeCore 才能安全卸载库
            _nativeGuard.Dispose();

            try { DisposeCore(); }
            catch (Exception ex)
            {
                // 规则 6.4：Dispose 异常不向外传播（4.1），统一走 ILogService 记录
                try { Log?.Error(ex, $"[{GetType().Name}] DisposeCore 异常"); }
                catch (Exception) { } // 日志兜底：故障源即日志通道自身，无日志可写（AGENTS §5.2.1-4）
            }

            // 排空在途 Connect/Disconnect（带超时尽力而为），再释放连接锁，避免持有者 Release 抛异常
            try { _connectLock.Wait(TimeSpan.FromSeconds(2)); } catch (ObjectDisposedException) { } // 锁已释放（AGENTS §5.2.1-1）
            try { _connectLock.Release(); } catch (ObjectDisposedException) { } catch (SemaphoreFullException) { } // AGENTS §5.2.1-3
            _connectLock.Dispose();
            // 原生串行锁：_nativeGuard.Dispose 已保证在途原生调用（含等待锁者）全部归零后才走到这里
            _nativeCallLock.Dispose();
            MessageSubject.Dispose();
            _connectedChannels.Clear();
        }

        /// <summary>
        /// 子类硬件资源清理（通道句柄 + 原生库卸载）。
        /// 调用时机保证：此时已无任何在途原生调用，且新的原生调用已被拒绝——
        /// 子类可安全执行 canUnloadLibrary / FiniLibrary 等卸载操作。
        /// </summary>
        protected virtual void DisposeCore()
        {
        }
    }
}
