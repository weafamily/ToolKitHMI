using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
    /// </summary>
    public abstract class HardwareServiceBase : ICanService
    {
        private readonly SemaphoreSlim _connectLock = new(1, 1);
        private readonly ConcurrentDictionary<int, bool> _connectedChannels = new();
        protected readonly CanMessageSubject MessageSubject = new();
        protected readonly List<ITransmissionStrategy> Strategies = new();
        private bool _disposed;

        public abstract CanHardwareType HardwareType { get; }
        public bool IsDisposed => _disposed;

        protected HardwareServiceBase()
        {
            // 默认注册标准 CAN 策略
            var normal = new NormalCanStrategy();
            normal.TransmitImpl = OnTransmitAsync;
            Strategies.Add(normal);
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
                    _connectedChannels.TryRemove(config.ChannelNumber, out _);
                }

                var result = await ConnectHardwareAsync(config, ct);
                if (result)
                {
                    _connectedChannels[config.ChannelNumber] = true;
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
                _connectedChannels.TryRemove(channel, out _);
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

        public int GetConnectedChannel() =>
            _connectedChannels.Keys.FirstOrDefault(-1);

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
            if (_disposed) throw new ObjectDisposedException(GetType().Name);
        }

        public virtual void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _connectLock.Dispose();
            MessageSubject.Dispose();
            _connectedChannels.Clear();
        }
    }
}
