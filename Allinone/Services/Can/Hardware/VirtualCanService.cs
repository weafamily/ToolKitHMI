using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Models.Can;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Can.Hardware
{
    /// <summary>
    /// 虚拟 CAN 服务（Phase 0：无硬件测试基建 + 后续无硬件演示后端）。
    /// <para>
    /// 继承 <see cref="HardwareServiceBase"/>，复用生产路径的连接互斥、通道表、观察者派发
    /// 与生命周期模板，仅把"原生驱动调用"替换为进程内总线：
    /// 同 <c>sessionId</c> 的多个实例挂在 <see cref="VirtualCanBusHub"/> 上，一端发送、
    /// 另一端（已连接且已启动接收）的观察者可收到 <see cref="CanDirectionType.Rx"/> 帧。
    /// </para>
    /// <para>
    /// 设计边界（与真实硬件的差异，均有意为之）：
    /// 1. 发送方会收到自己发出的帧，方向标记为 <see cref="CanDirectionType.Tx"/>（模拟 TXACK 回显），
    ///    与 Kvaser/TOSUN 的 TxEcho 语义一致；
    /// 2. 单节点发送也返回成功（不模拟"总线上无其它节点导致 ACK 错误"）；
    /// 3. 总线负载/错误帧为可注入的测试值，不随流量变化；
    /// 4. 是否注册/出现在驱动下拉框由开发开关 <see cref="Allinone.Globals.DevFeatureFlags"/> 控制，
    ///    Release 构建默认不可见；
    /// 5. 可选"虚拟对端"演示流量（<c>enableDemoTraffic</c>）：通道进入接收状态后，
    ///    每 100 ms 注入 3 帧 Rx 演示报文，用于无硬件时驱动整页 UI；默认关闭。
    /// </para>
    /// </summary>
    public sealed class VirtualCanService : HardwareServiceBase, ICanDiagnostics, ICanBusRecovery
    {
        /// <summary>默认通道数。</summary>
        public const int DefaultChannelCount = 2;

        private readonly VirtualCanBusHub _hub;
        private readonly int _channelCount;
        private readonly ConcurrentDictionary<int, bool> _connected = new();
        private readonly ConcurrentDictionary<int, bool> _receiving = new();

        /// <summary>总线负载率（千分比，0~1000；Interlocked 访问）。</summary>
        private int _busLoadPermille;
        private long _errorFrameCount;

        /// <summary>诊断注入状态（阶段 2B）：默认健康（ErrorActive / 全 0 计数器）。</summary>
        private readonly object _diagnosticsSync = new();
        private readonly ConcurrentDictionary<int, CanBusState> _busStates = new();
        private CanErrorCounters _errorCounters = CanErrorCounters.Zero;

        /// <summary>演示流量发送周期（毫秒）。</summary>
        private const int DemoTrafficPeriodMs = 100;

        private readonly CancellationTokenSource? _demoCts;
        private int _demoTick;

        /// <summary>创建默认配置的虚拟服务（会话 "virtual-default"，2 通道）。</summary>
        public VirtualCanService() : this("virtual-default") { }

        /// <summary>创建加入指定会话的虚拟服务（默认 2 通道）。</summary>
        public VirtualCanService(string sessionId) : this(sessionId, DefaultChannelCount, null) { }

        /// <summary>
        /// 创建虚拟 CAN 服务并加入指定会话的虚拟总线。
        /// </summary>
        /// <param name="sessionId">虚拟总线会话标识；同一标识的实例互通。</param>
        /// <param name="channelCount">通道数量（1~64）。</param>
        /// <param name="log">日志服务（可空，单测场景）。</param>
        /// <param name="enableDemoTraffic">
        /// 是否启动"虚拟对端"演示流量：仅在通道进入接收状态后，按 100 ms 周期注入
        /// 3 帧 Rx 演示报文（0x100 / 0x200 / 0x18FF50E5），用于无硬件时驱动整页 UI。
        /// 默认 false，测试与真实业务路径不受影响。
        /// </param>
        public VirtualCanService(string sessionId, int channelCount, ILogService? log, bool enableDemoTraffic = false)
            : base(log)
        {
            if (string.IsNullOrWhiteSpace(sessionId))
                throw new ArgumentException("会话标识不能为空", nameof(sessionId));
            if (channelCount < 1 || channelCount > CanLimits.MaxChannelCount)
                throw new ArgumentOutOfRangeException(
                    nameof(channelCount), $"通道数量须在 1~{CanLimits.MaxChannelCount} 之间");

            SessionId = sessionId;
            _channelCount = channelCount;
            // 与真实硬件一致：标准帧走 NormalCanStrategy，FD 帧走 CanFdStrategy
            RegisterFdStrategy();
            _hub = VirtualCanBusHub.Join(sessionId, this);

            if (enableDemoTraffic)
            {
                _demoCts = new CancellationTokenSource();
                _ = Task.Run(() => RunDemoTrafficAsync(_demoCts.Token));
            }
        }

        /// <summary>虚拟总线会话标识。</summary>
        public string SessionId { get; }

        /// <summary>虚拟驱动类型；仅开发开关开启时注册到工厂与下拉框。</summary>
        public override CanHardwareType HardwareType => CanHardwareType.VIRTUAL;

        /// <summary>
        /// 虚拟后端已实现能力：经典 CAN / FD / BRS / 扩展帧 / 远程帧 / 总线负载 / 错误帧计数 /
        /// 控制器状态 / 错误计数器（阶段 2B，后两者可注入）/
        /// 软件接收过滤 / 监听模式 / 驱动层软件周期发送 / 发送回显。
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
            | CanCapabilities.ListenOnly
            | CanCapabilities.PeriodicTx
            | CanCapabilities.TxEcho;

        // ──────────────────────────── 硬件操作实现（全部为进程内操作） ────────────────────────────

        protected override Task<bool> ConnectHardwareAsync(CanChannelConfig config, CancellationToken ct)
        {
            ValidateChannel(config.ChannelNumber);
            ct.ThrowIfCancellationRequested();

            _connected[config.ChannelNumber] = true;
            return Task.FromResult(true);
        }

        protected override Task DisconnectHardwareAsync(int channel, CancellationToken ct)
        {
            _receiving.TryRemove(channel, out _);
            _connected.TryRemove(channel, out _);
            return Task.CompletedTask;
        }

        protected override Task<bool> IsChannelConnected(int channel)
            => Task.FromResult(_connected.ContainsKey(channel));

        protected override Task StartReceiveHardwareAsync(int channel, CancellationToken ct)
        {
            ValidateChannel(channel);
            ct.ThrowIfCancellationRequested();

            _receiving[channel] = true;
            return Task.CompletedTask;
        }

        protected override Task StopReceiveHardwareAsync(int channel, CancellationToken ct)
        {
            _receiving.TryRemove(channel, out _);
            return Task.CompletedTask;
        }

        protected override Task<TransmitResult> OnTransmitAsync(int channel, CanMessage message, CancellationToken ct)
        {
            if (ct.IsCancellationRequested)
                return Task.FromResult(TransmitResult.Fail("发送已取消", CanSendStatus.Canceled));

            if (!_connected.ContainsKey(channel))
                return Task.FromResult(TransmitResult.Fail(
                    $"虚拟通道 {channel} 未连接", CanSendStatus.NotConnected));

            _hub.Broadcast(this, message);

            // TXACK 回显：真实硬件会把已发送帧以 Tx 方向回送到接收链路，
            // 虚拟总线对齐该语义，UI 统一依赖回显显示 TX 行（不再乐观插入）。
            // 仅在已启动接收的通道回送，与真实驱动"接收循环运行时才有回显"一致。
            if (_receiving.ContainsKey(channel) && !IsDisposed)
            {
                FireMessageReceived(new CanMessage(
                    timestampUs: message.TimestampUs,
                    channel: channel,
                    id: message.Id,
                    data: message.DataArray,
                    direction: CanDirectionType.Tx,
                    frameFormat: message.FrameFormat,
                    isCanFd: message.IsCanFd,
                    bitRateSwitch: message.BitRateSwitch,
                    isExtended: message.IsExtended,
                    isRemoteFrame: message.IsRemoteFrame,
                    systemTimestampUs: CanTime.NowUnixMicroseconds(),
                    dlc: message.IsRemoteFrame ? message.Dlc : (int?)null));
            }

            return Task.FromResult(TransmitResult.Ok());
        }

        protected override async Task<TransmitResult> OnTransmitAsync(
            int channel, CanMessage message, CanSendOptions options, CancellationToken ct)
        {
            var result = await OnTransmitAsync(channel, message, ct);
            // 虚拟总线无真实 ACK 竞争，成功即视为已送达总线
            return result.Success ? TransmitResult.Ok(CanTxDelivery.BusAck) : result;
        }

        protected override IReadOnlyList<CanChannelInfo> ProbeAvailableChannels()
            => Enumerable.Range(0, _channelCount)
                .Select(i => new CanChannelInfo
                {
                    ChannelValue = i,
                    ChannelName = $"VIRTUAL CH{i}",
                })
                .ToList();

        public override IReadOnlyList<CanBaudrateInfo> GetBaudrateInfos(bool isCanFd)
        {
            if (!isCanFd)
            {
                return new List<CanBaudrateInfo>
                {
                    new(100_000, "100K"),
                    new(125_000, "125K"),
                    new(250_000, "250K"),
                    new(500_000, "500K"),
                };
            }

            return new List<CanBaudrateInfo>
            {
                new(1_000_000, "1M"),
                new(2_000_000, "2M"),
                new(4_000_000, "4M"),
            };
        }

        public override Task<double> GetBusLoadAsync(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            return Task.FromResult(Volatile.Read(ref _busLoadPermille) / 10.0);
        }

        public override Task<long> GetErrorFrameCountAsync(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            return Task.FromResult(Interlocked.Read(ref _errorFrameCount));
        }

        /// <summary>虚拟驱动不产生真实 TXERR 事件，固定为 0。</summary>
        public override Task<long> GetLocalTxErrorCountAsync(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            return Task.FromResult(0L);
        }

        /// <summary>虚拟驱动无缓存，无需刷新。</summary>
        public override Task RefreshDiagnosticsAsync(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            return Task.CompletedTask;
        }

        /// <summary>注入控制器状态（供 UI/测试模拟 BusOff、ErrorPassive 等）。</summary>
        public void SetBusState(CanBusState state, int channel = 0)
        {
            ValidateChannel(channel);
            _busStates[channel] = state;
        }

        /// <summary>注入错误计数器快照（TEC/REC/Overrun）。</summary>
        public void SetErrorCounters(CanErrorCounters counters)
        {
            lock (_diagnosticsSync) { _errorCounters = counters; }
        }

        /// <summary>
        /// 测试钩子：为 true 时模拟 BusOff 原地重启失败，
        /// 用于覆盖 Manager 的重试耗尽与 Faulted 上报路径。
        /// </summary>
        public bool FailBusRecovery { get; set; }

        /// <summary>P2-2：模拟 BusOff 原地重启成功（把注入状态置回 ErrorActive）。</summary>
        public Task<bool> TryRestartBusAsync(int channel, CancellationToken ct = default)
        {
            if (ct.IsCancellationRequested || FailBusRecovery) return Task.FromResult(false);
            _busStates.TryUpdate(channel, CanBusState.ErrorActive, CanBusState.BusOff);
            return Task.FromResult(true);
        }

        public override Task<CanBusState> GetBusStateAsync(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            return Task.FromResult(_busStates.TryGetValue(channel, out var state) ? state : CanBusState.ErrorActive);
        }

        public override Task<CanErrorCounters?> GetErrorCountersAsync(int channel, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            lock (_diagnosticsSync) { return Task.FromResult<CanErrorCounters?>(_errorCounters); }
        }

        // ──────────────────────────── 虚拟总线投递 ────────────────────────────

        /// <summary>
        /// 接收来自同会话其它成员的帧（由 <see cref="VirtualCanBusHub"/> 调用）。
        /// 仅对"已连接且已启动接收"的每个通道投递一份 Rx 报文；
        /// 报文经基类 <c>CanMessageSubject</c> 异步批量派发，与真实硬件路径一致。
        /// </summary>
        internal void DeliverFromBus(CanMessage message)
        {
            if (IsDisposed) return;

            foreach (var pair in _receiving)
            {
                int channel = pair.Key;
                if (!_connected.ContainsKey(channel)) continue;

                var rx = new CanMessage(
                    timestampUs: message.TimestampUs,
                    channel: channel,
                    id: message.Id,
                    data: message.DataArray,
                    direction: CanDirectionType.Rx,
                    frameFormat: message.FrameFormat,
                    isCanFd: message.IsCanFd,
                    bitRateSwitch: message.BitRateSwitch,
                    isExtended: message.IsExtended,
                    isRemoteFrame: message.IsRemoteFrame,
                    systemTimestampUs: CanTime.NowUnixMicroseconds(),
                    dlc: message.IsRemoteFrame ? message.Dlc : (int?)null);

                FireMessageReceived(rx);
            }
        }

        // ──────────────────────────── 虚拟对端演示流量 ────────────────────────────

        /// <summary>
        /// 演示流量循环：100 ms 一拍；未进入接收状态时不做任何事（不产生无谓分配），
        /// 断开/停止接收后自然静默。仅在 <c>enableDemoTraffic</c> 为 true 时启动。
        /// </summary>
        private async Task RunDemoTrafficAsync(CancellationToken ct)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(DemoTrafficPeriodMs));
            try
            {
                while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                {
                    if (IsDisposed)
                        return;

                    EmitDemoFrames();
                }
            }
            catch (OperationCanceledException)
            {
                // 正常停用
            }
            catch (Exception ex)
            {
                // 演示流量属开发辅助路径，异常不得影响驱动主流程
                Log?.Warn($"[VirtualCanService] 虚拟对端演示流量已停止: {ex.Message}");
            }
        }

        /// <summary>
        /// 生成一拍演示报文（模拟对端上行的 Rx 流量）：
        /// 0x100 计数器、0x200 转速/水温、0x18FF50E5 扩展帧电压。
        /// 直接走 <see cref="DeliverFromBus"/>，与真实接收路径一致（含观察者异步派发）。
        /// </summary>
        private void EmitDemoFrames()
        {
            if (_receiving.IsEmpty)
                return;

            long timestampUs = (long)(Stopwatch.GetTimestamp() * (1_000_000.0 / Stopwatch.Frequency));
            int tick = Interlocked.Increment(ref _demoTick);

            // 0x100：4 字节递增计数器 + 4 字节滚动填充
            DeliverFromBus(new CanMessage(
                timestampUs, 0, 0x100,
                new byte[]
                {
                    (byte)tick, (byte)(tick >> 8), (byte)(tick >> 16), (byte)(tick >> 24),
                    (byte)(tick % 7), 0x02, 0x03, 0x04,
                },
                CanDirectionType.Rx));

            // 0x200：转速（0~6000 rpm）与水温（80~100 ℃）模拟量
            ushort rpm = (ushort)(1000 + tick * 37 % 5000);
            ushort coolant = (ushort)(800 + tick % 200);
            DeliverFromBus(new CanMessage(
                timestampUs, 0, 0x200,
                new byte[] { (byte)rpm, (byte)(rpm >> 8), (byte)coolant, (byte)(coolant >> 8) },
                CanDirectionType.Rx));

            // 0x18FF50E5：29 位扩展帧，电压（mV）+ 电流（0.1 A）
            ushort voltageMv = (ushort)(12000 + tick % 800);
            short currentDeciA = (short)(tick % 300 - 100);
            DeliverFromBus(new CanMessage(
                timestampUs, 0, 0x18FF50E5,
                new byte[]
                {
                    (byte)voltageMv, (byte)(voltageMv >> 8),
                    (byte)currentDeciA, (byte)(currentDeciA >> 8),
                    (byte)(tick % 100), 0x00, 0x00, 0x00,
                },
                CanDirectionType.Rx,
                isExtended: true));
        }

        // ──────────────────────────── 测试/演示注入点 ────────────────────────────

        /// <summary>设置总线负载率（0~100），用于验证 UI 统计展示。超出范围按边界裁剪。</summary>
        public void SetBusLoad(double percent)
        {
            if (double.IsNaN(percent)) percent = 0;
            var clamped = Math.Clamp(percent, 0.0, 100.0);
            Interlocked.Exchange(ref _busLoadPermille, (int)Math.Round(clamped * 10));
        }

        /// <summary>累计注入错误帧数（用于验证错误帧统计展示）。</summary>
        public void InjectErrorFrames(long count = 1)
        {
            if (count <= 0) return;
            Interlocked.Add(ref _errorFrameCount, count);
        }

        /// <summary>
        /// 模拟通道失效（设备拔出语义）：清理本地连接/接收状态，
        /// 并经基类 <c>MarkChannelFaulted</c> 广播 <see cref="ChannelConnectionState.Faulted"/>。
        /// </summary>
        public void SimulateChannelFault(int channel, string reason = "虚拟通道故障")
        {
            ThrowIfDisposed();
            ValidateChannel(channel);

            _receiving.TryRemove(channel, out _);
            _connected.TryRemove(channel, out _);
            MarkChannelFaulted(channel, reason);
        }

        /// <summary>指定通道当前是否处于接收监听状态（测试断言用）。</summary>
        public bool IsReceiving(int channel) => _receiving.ContainsKey(channel);

        // ──────────────────────────── 生命周期 ────────────────────────────

        protected override void DisposeCore()
        {
            _receiving.Clear();
            _connected.Clear();
            _hub.Leave(this);

            if (_demoCts != null)
            {
                // 只取消不立即 Dispose：避免与等待中的 WaitForNextTickAsync 竞争导致 ObjectDisposedException；
                // CTS 无 WaitHandle 时不持有非托管资源，交由 GC 回收。
                try { _demoCts.Cancel(); }
                catch (ObjectDisposedException) { }
            }
        }

        private void ValidateChannel(int channel)
        {
            if (channel < 0 || channel >= _channelCount)
                throw new ArgumentOutOfRangeException(nameof(channel),
                    $"通道号须在 0~{_channelCount - 1} 之间");
        }
    }
}
