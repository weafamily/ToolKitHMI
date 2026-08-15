using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using ToolKitHMI.Services;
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
    /// 修复 P2-5：注入 ILogService，统一日志入口（替换 Debug.WriteLine）。
    /// </summary>
    public sealed class CanServiceManager : ICanServiceManager
    {
        private readonly ICanServiceFactory _factory;
        private readonly ILogService? _log; // 修复 P2-5：统一日志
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

        private ICanService? _currentService;
        private CanHardwareType _currentType;
        private int _disposed; // 修复 P2-2：0=未释放, 1=已释放，使用 Interlocked 保证可见性

        /// <summary>当前硬件类型</summary>
        public CanHardwareType CurrentHardwareType
        {
            get { _serviceLock.EnterReadLock(); try { return _currentType; } finally { _serviceLock.ExitReadLock(); } }
        }

        /// <summary>当前服务是否可用</summary>
        public bool IsAvailable
        {
            get
            {
                if (Volatile.Read(ref _disposed) != 0) { return false; }
                _serviceLock.EnterReadLock(); try { return _currentService != null && !_currentService.IsDisposed; } finally { _serviceLock.ExitReadLock(); }
            }
        }

        /// <summary>当前服务已连接的通道编号列表。</summary>
        public IReadOnlyList<int> ConnectedChannels
        {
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
        public int PendingSendCount => _sendChannel.Reader.Count;

        public CanServiceManager(ICanServiceFactory factory) : this(factory, null) { }

        /// <summary>支持注入日志服务（P2-5 修复）
        /// 同时把 log 注入到内部 CanMessageSubject，让硬件层观察者异常走统一日志（修复 P2-7 增强）</summary>
        public CanServiceManager(ICanServiceFactory factory, ILogService? log)
        {
            _factory = factory ?? throw new ArgumentNullException(nameof(factory));
            _log = log;
            // P2-7 增强：内部 Subject 也注入日志，硬件层 / 转发层异常统一归集
            MessageSubject = new Observer.CanMessageSubject(log);
            _currentType = CanHardwareType.KVASER;

            // 构造期获取初始服务可能抛异常（如硬件库未安装、DI 解析失败）。
            // 此处容错：失败时置空并记录，避免拖垮整个应用启动。
            // 调用方应在使用前检查 IsAvailable，或通过 SwitchHardwareAsync 重新激活。
            try
            {
                _currentService = _factory.GetOrCreate(_currentType);
            }
            catch (Exception ex)
            {
                _log?.Error($"[CAN] Manager 构造期获取初始服务失败 (type={_currentType}): {ex.Message}");
                _currentService = null;
            }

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

                // 切换前清理旧服务的转发观察者，避免泄漏（构造期失败时 oldService 可能为 null）
                if (oldService != null)
                {
                    try { oldService.DetachObserver(_internalForwarder!); } catch { }
                // 断开旧服务所有通道
                    await DisconnectAllAsync(oldService, ct);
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

                // 新服务注册事件转发
                RegisterForwarding();
            }
            finally { _switchLock.Release(); }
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

            await _switchLock.WaitAsync(ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                var svc = GetCurrentService(out _);
                if (svc == null)
                {
                    var ex = new CanServiceException("当前硬件服务不可用（构造期初始化失败），请切换硬件类型后重试");
                    _log?.Error(ex.Message);
                    return CanOperationResult.Fail(ex.Message, ex);
                }
                var ok = await svc.ConnectAsync(config, ct);
                if (!ok)
                {
                    var msg = $"通道连接失败: 通道 {config.ChannelNumber} 可能被占用或波特率 {config.Baudrate} 不支持";
                    _log?.Error(msg);
                    return CanOperationResult.Fail(msg);
                }
                await svc.StartReceiveAsync(config.ChannelNumber, ct);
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
            finally { _switchLock.Release(); }
        }

        /// <summary>断开指定通道</summary>
        public Task DisconnectChannelAsync(int channel, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            var svc = GetCurrentService(out _);
            if (svc == null)
                return Task.CompletedTask;  // 服务不可用时静默返回，断开操作无需报错
            return svc.DisconnectAsync(channel, ct);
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
                // 队列满（容量 1000），DropOldest 已丢弃最旧报文
                _log?.Warn($"[CAN] 发送队列已满(1000)，丢弃最旧报文并拒绝入队 " +
                           $"ID=0x{message.Id:X} Ch={message.Channel} DLC={message.DataLength}");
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
        /// <summary>
        /// 把 TSCAN server 当前生效的"应用逻辑通道 → 物理硬件"映射读回来，
        /// 覆盖 ProbeAvailableChannels 的"理论值"，保证 CanChannels 与 server 一致。
        /// 修复 P1：返回值改为结构化 RefreshTosunMappingsResult，VM 端可区分成功/失败/驱动不支持。
        /// </summary>
        public RefreshTosunMappingsResult RefreshTosunMappings()
        {
            try
            {
                var svc = GetCurrentService(out _);
                if (svc is Hardware.TosunCanService tosun)
                {
                    // 日志由 TosunCanService 内部输出
                    return tosun.RefreshChannelMappingsFromServer();
                }
                return RefreshTosunMappingsResult.NotSupported();
            }
            catch (Exception ex)
            {
                return RefreshTosunMappingsResult.Failed(ex.Message);
            }
        }

        /// <summary>检查当前驱动是否已加载通道映射（仅 TOSUN 驱动有效）。
        /// 用于连接前校验：若未加载映射，提示用户先刷新。</summary>
        /// <returns>true=已加载映射，false=未加载映射或非 TOSUN 驱动</returns>
        public bool IsTosunMappingLoaded()
        {
            try
            {
                var svc = GetCurrentService(out _);
                if (svc is Hardware.TosunCanService tosun)
                {
                    return tosun.IsMappingLoaded;
                }
                return true;
            }
            catch
            {
                return true;
            }
        }

        /// <summary>
        /// 弹出 TSMaster 主窗口 + 硬件配置 + 通道映射三窗口，
        /// 并把 TSCAN server 里真实生效的"应用逻辑通道 → 物理硬件"映射读回来，
        /// 覆盖 ProbeAvailableChannels 的"理论值"，保证 CanChannels 与 server 一致。
        /// 仅负责打开 GUI，不执行刷新操作。刷新由调用方按需触发。
        /// </summary>
        public async Task<bool> OpenTosunGuiAsync(CancellationToken ct = default)
        {
            var svc = GetCurrentService(out _);
            if (svc is Hardware.TosunCanService tosun)
            {
                return await tosun.OpenChannelMappingAsync();
            }
            return false;
        }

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

            // 已释放 / 构造期初始化失败（驱动加载失败降级）/ 服务已释放 → 安全默认值
            if (Volatile.Read(ref _disposed) != 0 || svc == null || svc.IsDisposed)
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
            return GetCurrentService(out _).GetBusLoadAsync(channel, ct);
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

        private ICanService GetCurrentService(out CanHardwareType type)
        {
            _serviceLock.EnterReadLock();
            try
            {
                type = _currentType;
                return _currentService ?? throw new InvalidOperationException("CAN service not initialized. Call SwitchHardwareAsync first.");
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
                    // 每 100 帧输出一次转发心跳（INFO 级），便于验证转发链路存活
                    if (cnt % 100 == 1)
                        _log?.Info($"[Mgr] FWD▸ 已转发 {cnt} 帧 (最新 ID=0x{msg.Id:X} Ch={msg.Channel}" +
                                   (msg.IsCanFd ? " FD" : "") + ")");
                    MessageSubject.NotifyMessageReceived(this, msg);
                },
                (_, status) => MessageSubject.NotifyChannelStatus(this, status));
            _currentService?.AttachObserver(_internalForwarder);
            _log?.Info($"[Mgr] 内部转发器已注册到硬件层 MessageSubject (registered={_currentService != null})");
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
            catch (Exception ex)
            {
                _log?.Fatal(ex, "[CAN Manager] 发送循环异常退出");
            }
        }

        private async Task ProcessSendEntryAsync(SendEntry entry)
        {
            try
            {
                var svc = GetCurrentService(out _);
                if (svc == null || svc.IsDisposed)
                {
                    entry.Tcs.TrySetException(new InvalidOperationException(
                        svc == null ? "CAN 服务不可用" : "CAN 服务已释放，请重新初始化"));
                    return;
                }
                var result = await svc.TransmitAsync(entry.Message, _sendLoopCts.Token);
                entry.Tcs.TrySetResult(result);
            }
            catch (OperationCanceledException)
            {
                entry.Tcs.TrySetCanceled();
            }
            catch (Exception ex)
            {
                try { entry.Tcs.TrySetException(ex); }
                catch { /* TCS 可能已完成 */ }
                _log?.Error(ex, $"[CAN Manager] 发送失败 ID=0x{entry.Message.Id:X}");
            }
            finally
            {
                try { _sendRateLimit.Release(); }
                catch (ObjectDisposedException) { /* 释放时正常 */ }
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
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            // 修复 P0：原顺序 _sendChannel.Writer.Complete() 后 _sendLoopCts.Cancel() 同步等待 GetResult()，
            // 若 Consumer 阻塞（如 ReadAllAsync 在等 ReadAsync），可能永久阻塞 Dispose。
            // 正确顺序：先 Cancel 触发 Consumer 退出，再 Complete Writer，再带超时等待。

            // 1) 先取消 Consumer 循环
            try { _sendLoopCts.Cancel(); } catch { }

            // 2) 关闭 Writer，Consumer 收到 EOF 也能退出
            _sendChannel.Writer.TryComplete();

            // 3) 带超时等待 Consumer 退出（避免永久阻塞）
            try
            {
                if (_sendLoopTask != null && !_sendLoopTask.Wait(TimeSpan.FromSeconds(3)))
                {
                    // 超时则放弃等待，Consumer 会被进程结束自然终止
                }
            }
            catch (Exception) { /* AggregateException 内部包含 OCE，吞掉 */ }

            _sendLoopCts.Dispose();

            // 释放流控信号量
            _sendRateLimit.Dispose();

            _switchLock.Dispose();
            _serviceLock.Dispose();
            MessageSubject.Dispose();
            // 注意：不释放 _factory。Factory 是 Singleton，由 DI 容器统一管理生命周期；
            // Manager 不拥有 Factory，不应主动 Dispose 它。
        }

        private void ThrowIfDisposed()
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(CanServiceManager));
        }

        #endregion
    }
}
