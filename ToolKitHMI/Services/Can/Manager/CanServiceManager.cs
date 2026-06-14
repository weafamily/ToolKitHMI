using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Common;
using ToolKitHMI.Models;
using ToolKitHMI.Services.Can.Factory;

namespace ToolKitHMI.Services.Can.Manager
{
    /// <summary>
    /// CAN 服务管理器（门面模式）。
    /// 协调多个硬件服务实例的切换、事件转发、生命周期管理，
    /// 提供带队列缓冲和流控的可靠发送。
    /// 线程安全，支持运行时动态切换硬件类型。
    /// </summary>
    public sealed class CanServiceManager : ICanServiceManager
    {
        private readonly CanServiceFactory _factory;
        private readonly SemaphoreSlim _switchLock = new(1, 1);
        private readonly ReaderWriterLockSlim _serviceLock = new(LockRecursionPolicy.SupportsRecursion);

        // ── 发送队列与流控 ──
        private readonly Channel<SendEntry> _sendChannel = Channel.CreateBounded<SendEntry>(
            new BoundedChannelOptions(1000)
            {
                FullMode = BoundedChannelFullMode.DropOldest
            });
        private readonly SemaphoreSlim _sendRateLimit = new(10, 10);
        private readonly CancellationTokenSource _sendLoopCts = new();
        private readonly Task _sendLoopTask;

        private ICanService _currentService;
        private CanHardwareType _currentType;
        private bool _disposed;

        /// <summary>当前硬件类型</summary>
        public CanHardwareType CurrentHardwareType
        {
            get { _serviceLock.EnterReadLock(); try { return _currentType; } finally { _serviceLock.ExitReadLock(); } }
        }

        /// <summary>当前服务是否可用</summary>
        public bool IsAvailable
        {
            get { _serviceLock.EnterReadLock(); try { return _currentService != null && !_currentService.IsDisposed; } finally { _serviceLock.ExitReadLock(); } }
        }

        /// <summary>当前服务已连接的通道编号列表。</summary>
        public IReadOnlyList<int> ConnectedChannels
        {
            get
            {
                _serviceLock.EnterReadLock();
                try
                {
                    var ch = _currentService.GetConnectedChannel();
                    return ch >= 0 ? new[] { ch } : Array.Empty<int>();
                }
                finally { _serviceLock.ExitReadLock(); }
            }
        }

        /// <summary>观察者主题，所有硬件实例的报文/状态变更均通过此主题分发</summary>
        public Observer.CanMessageSubject MessageSubject { get; } = new();

        /// <summary>发送队列当前积压数量（监控用）</summary>
        public int PendingSendCount => _sendChannel.Reader.Count;

        public CanServiceManager(CanServiceFactory factory)
        {
            _factory = factory ?? throw new ArgumentNullException(nameof(factory));
            _currentType = CanHardwareType.KVASER;
            _currentService = _factory.GetOrCreate(_currentType);
            RegisterForwarding();

            // 启动后台发送消费者
            _sendLoopTask = Task.Run(RunSendLoopAsync);
        }

        #region 硬件切换

        /// <summary>
        /// 运行时切换 CAN 硬件类型。
        /// 会先断开旧服务的所有连接并清理转发观察者，再激活新服务。
        /// </summary>
        public async Task SwitchHardwareAsync(CanHardwareType newType, CancellationToken ct = default)
        {
            ThrowIfDisposed();

            await _switchLock.WaitAsync(ct);
            try
            {
                ct.ThrowIfCancellationRequested();

                var oldService = GetCurrentService(out _);

                // 切换前清理旧服务的转发观察者，避免泄漏
                try { oldService.DetachObserver(_internalForwarder!); } catch { }

                // 断开旧服务所有通道
                await DisconnectAllAsync(oldService, ct);

                // 切换到新服务
                var newService = _factory.GetOrCreate(newType);

                _serviceLock.EnterWriteLock();
                try
                {
                    _currentService = newService;
                    _currentType = newType;
                }
                finally { _serviceLock.ExitWriteLock(); }

                // 新服务注册事件转发
                RegisterForwarding();
            }
            finally { _switchLock.Release(); }
        }

        #endregion

        #region CAN 操作

        /// <summary>连接指定通道并启动接收监听</summary>
        public async Task<bool> ConnectChannelAsync(CanChannelConfig config, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            var svc = GetCurrentService(out _);
            var ok = await svc.ConnectAsync(config, ct);
            if (ok) await svc.StartReceiveAsync(config.ChannelNumber, ct);
            return ok;
        }

        /// <summary>断开指定通道</summary>
        public Task DisconnectChannelAsync(int channel, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            return GetCurrentService(out _).DisconnectAsync(channel, ct);
        }

        /// <summary>
        /// 异步发送 CAN 报文（带队列缓冲和流控）。
        /// 将报文写入有界通道（容量 1000，满时丢弃最旧），
        /// 由后台消费者线程限流发送。
        /// 返回 true 表示报文已进入发送队列（不等同于硬件确认）。
        /// </summary>
        public async Task<bool> SendAsync(CanMessage message, CancellationToken ct = default)
        {
            ThrowIfDisposed();

            var entry = new SendEntry(message, new TaskCompletionSource<bool>());
            var written = _sendChannel.Writer.TryWrite(entry);
            if (!written)
            {
                // 队列满，丢弃最旧的报文
                return false;
            }
            return await entry.Tcs.Task;
        }

        #endregion

        #region 信息查询

        /// <summary>获取当前服务支持的波特率</summary>
        public IReadOnlyList<CanBaudrateInfo> GetBaudrates(bool isCanFd)
        {
            ThrowIfDisposed();
            return GetCurrentService(out _).GetBaudrateInfos(isCanFd);
        }

        /// <summary>枚举当前硬件驱动可用的通道编号</summary>
        public IReadOnlyList<CanChannelInfo> GetAvailableChannels()
        {
            ThrowIfDisposed();
            return GetCurrentService(out _).GetAvailableChannels();
        }

        /// <summary>获取当前已连接的有效通道</summary>
        public int GetConnectedChannel()
        {
            ThrowIfDisposed();
            return GetCurrentService(out _).GetConnectedChannel();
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

        private ICanService GetCurrentService(out CanHardwareType type)
        {
            _serviceLock.EnterReadLock();
            try
            {
                type = _currentType;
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
            _internalForwarder = Observer.ObserverExtensions.CreateMessageObserver(
                "ManagerForwarder",
                (_, msg) => MessageSubject.NotifyMessageReceived(this, msg),
                (_, status) => MessageSubject.NotifyChannelStatus(this, status));
            _currentService.AttachObserver(_internalForwarder);
        }

        /// <summary>断开指定服务的所有已连接通道</summary>
        private static async Task DisconnectAllAsync(ICanService service, CancellationToken ct)
        {
            const int maxAttempts = 8;
            for (int i = 0; i < maxAttempts; i++)
            {
                var ch = service.GetConnectedChannel();
                if (ch < 0) return;
                await service.DisconnectAsync(ch, ct);
            }
        }

        #endregion

        #region 发送队列消费者

        /// <summary>
        /// 后台发送消费者循环。
        /// 从 Channel 中读取待发送报文，通过 SemaphoreSlim 控制并发度（最多 10 个并发发送）。
        /// </summary>
        private async Task RunSendLoopAsync()
        {
            var reader = _sendChannel.Reader;
            try
            {
                await foreach (var entry in reader.ReadAllAsync(_sendLoopCts.Token))
                {
                    // 并发限流：最多 10 个发送同时进行
                    await _sendRateLimit.WaitAsync(_sendLoopCts.Token);
                    _ = ProcessSendEntryAsync(entry);
                }
            }
            catch (OperationCanceledException) { }
        }

        private async Task ProcessSendEntryAsync(SendEntry entry)
        {
            try
            {
                var svc = GetCurrentService(out _);
                var result = await svc.TransmitAsync(entry.Message, _sendLoopCts.Token);
                entry.Tcs.TrySetResult(result);
            }
            catch (Exception ex)
            {
                entry.Tcs.TrySetException(ex);
            }
            finally
            {
                _sendRateLimit.Release();
            }
        }

        /// <summary>发送队列条目</summary>
        private readonly struct SendEntry
        {
            public CanMessage Message { get; }
            public TaskCompletionSource<bool> Tcs { get; }

            public SendEntry(CanMessage message, TaskCompletionSource<bool> tcs)
            {
                Message = message;
                Tcs = tcs;
            }
        }

        #endregion

        #region 生命周期

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            // 关闭发送通道，通知生产者停止写入
            _sendChannel.Writer.Complete();

            // 取消发送消费者循环
            _sendLoopCts.Cancel();
            try { _sendLoopTask.GetAwaiter().GetResult(); } catch { }
            _sendLoopCts.Dispose();

            // 释放流控信号量
            _sendRateLimit.Dispose();

            _switchLock.Dispose();
            _serviceLock.Dispose();
            MessageSubject.Dispose();
            _factory.Dispose();
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(CanServiceManager));
        }

        #endregion
    }
}
