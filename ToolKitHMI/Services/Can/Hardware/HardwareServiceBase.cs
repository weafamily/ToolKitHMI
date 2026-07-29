using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Services;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Common;
using ToolKitHMI.Services.Can.Strategy;
using ToolKitHMI.Services.Can.Observer;
using ToolKitHMI.Models;

namespace ToolKitHMI.Services.Can.Hardware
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
    public abstract class HardwareServiceBase : ICanService, ICanTransmitter
    {
        private readonly SemaphoreSlim _connectLock = new(1, 1);
        private readonly ConcurrentDictionary<int, bool> _connectedChannels = new();
        protected readonly CanMessageSubject MessageSubject;
        protected readonly List<ITransmissionStrategy> Strategies = new();
        private int _disposed;

        public abstract CanHardwareType HardwareType { get; }
        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        /// <summary>无参构造（向后兼容单测/老调用方）</summary>
        protected HardwareServiceBase() : this(null) { }

        /// <summary>注入构造（生产环境走 Prism 容器解析 ILogService）</summary>
        /// <param name="log">日志服务，传给 CanMessageSubject 用于观察者异常统一记录</param>
        protected HardwareServiceBase(ILogService? log)
        {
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
                return Task.FromResult(TransmitResult.Fail($"通道 {channel} 未连接"));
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
            catch (Exception ex)
            {
                throw new CanServiceException($"通道 {channel} 断开失败", ex,
                    hardwareType: HardwareType.ToString());
            }
            finally { _connectLock.Release(); }
        }

        public async Task<bool> TransmitAsync(CanMessage message, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            if (message == null) throw new ArgumentNullException(nameof(message));
            if (!_connectedChannels.ContainsKey(message.Channel))
                throw new CanServiceException($"通道 {message.Channel} 未连接");

            // 策略选择：根据消息类型自动匹配合适的发送策略
            var strategy = SelectStrategy(message);
            if (strategy == null)
                throw new CanServiceException($"找不到适合当前报文({message})的发送策略");

            var result = await strategy.TransmitAsync(message.Channel, message, ct);
            return result.Success;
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
        /// 枚举可用通道信息列表。虚方法 —— 子类可重写以调用硬件 API 扫描实际设备。
        /// </summary>
        public virtual IReadOnlyList<CanChannelInfo> GetAvailableChannels()
        {
            try
            {
                return ProbeAvailableChannels();
            }
            catch
            {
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

        public virtual void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _connectLock.Dispose();
            MessageSubject.Dispose();
            _connectedChannels.Clear();
        }
    }
}
