using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Hardware;
using Allinone.Services.Can.Manager;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Adapter;
using Allinone.Services.Uds.Core;
using FluentAssertions;
using Moq;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 台架验证：0x28 CommunicationControl 的 communicationType=0x00 必须在客户端被拒绝，
    /// 且不得产生任何 CAN 发送（不占用总线、不改变 ECU 通信状态）。
    ///
    /// 安全闸门（AGENTS AGT-09）：
    ///   仅当 <c>ALLINONE_HIL_COMMCTRL=1</c> 与 <c>HIL_AUTORUN_ENABLED=true</c> 同时存在时才运行；
    ///   由 <c>scripts/hil/Test-CommControlCommType00.ps1</c> 在隔离台架人工确认后设置。
    ///   默认直接返回（跳过），不进入常规 CI。
    ///
    /// 台架参数（环境变量）：
    ///   ALLINONE_HIL_DRIVER   KVASER / TOSUN / VIRTUAL（默认 VIRTUAL）
    ///   ALLINONE_HIL_CHANNEL  通道号（默认 0）
    ///   ALLINONE_HIL_BAUDRATE 仲裁域波特率（默认 500000）
    ///   ALLINONE_HIL_TX_ID    请求 CAN ID（HEX，默认 7E0）
    ///   ALLINONE_HIL_RX_ID    响应 CAN ID（HEX，默认 7E8）
    ///   ALLINONE_HIL_CANFD    1=启用 CAN FD
    ///   ALLINONE_HIL_FD_BAUDRATE 数据域波特率（默认 2000000）
    ///   ALLINONE_HIL_BRS      1=启用 BRS（仅 CAN FD）
    ///   ALLINONE_HIL_SEND_CONTRAST 1=额外执行“合法参数进入发送路径”的正向对照
    /// </summary>
    [Trait("Category", "HIL")]
    public sealed class HilCommControlCommType00Tests
    {
        /// <summary>台架自动执行闸门：必须同时显式启用。</summary>
        private static bool Enabled =>
            string.Equals(Environment.GetEnvironmentVariable("ALLINONE_HIL_COMMCTRL"), "1", StringComparison.Ordinal)
            && string.Equals(Environment.GetEnvironmentVariable("HIL_AUTORUN_ENABLED"), "true",
                StringComparison.OrdinalIgnoreCase);

        /// <summary>正向对照会真实发送 0x28 请求，默认关闭。</summary>
        private static bool SendContrast =>
            string.Equals(Environment.GetEnvironmentVariable("ALLINONE_HIL_SEND_CONTRAST"), "1",
                StringComparison.Ordinal);

        [Fact]
        public async Task CommType00_IsRejectedLocally_AndNoFrameIsSent()
        {
            if (!Enabled) return;

            await using var bench = await OpenBenchAsync();

            var result = await bench.Stack.AsyncExecute(
                sid: 0x28,
                subFunction: 0x00, // enableRxAndTx：0x00 拒绝逻辑与 controlType 无关
                dataPayload: new byte[] { 0x00 });

            result.Success.Should().BeFalse("communicationType=0x00 未选择任何报文类型，必须在客户端被拒绝");
            result.ValidationError.Should().Contain("未选择任何报文类型");
            result.FrameLogs.Should().BeEmpty("请求在校验阶段即被拦截，不应产生任何 ISO-TP 帧日志");
            bench.Adapter.SendCount.Should().Be(0, "被拒绝的请求不得产生任何 CAN 发送，台架总线应保持静默");
        }

        [Fact]
        public async Task ValidCommType_ReachesSendPath()
        {
            if (!Enabled || !SendContrast) return;

            await using var bench = await OpenBenchAsync();

            var before = bench.Adapter.SendCount;
            // 28 00 01 = controlType 00（使能收发）+ communicationType 01（应用报文），
            // 正向对照用于证明台架链路正常；不会禁用 ECU 通信。
            var result = await bench.Stack.AsyncExecute(
                sid: 0x28,
                subFunction: 0x00,
                dataPayload: new byte[] { 0x01 });

            bench.Adapter.SendCount.Should().BeGreaterThan(before,
                "合法 communicationType 必须通过校验并进入发送路径；ECU 是否正响应取决于台架状态");
            result.FrameLogs.Should().NotBeEmpty("请求已进入 ISO-TP 传输层，应产生发送帧日志");
        }

        // ── 台架会话 ──

        private static async Task<BenchContext> OpenBenchAsync()
        {
            string driver = (Environment.GetEnvironmentVariable("ALLINONE_HIL_DRIVER") ?? "VIRTUAL")
                .Trim().ToUpperInvariant();

            ICanService service;
            CanHardwareType hardwareType;
            switch (driver)
            {
                case "KVASER":
                    service = new KvaserCanService();
                    hardwareType = CanHardwareType.KVASER;
                    break;
                case "TOSUN":
                    service = new TosunCanService();
                    hardwareType = CanHardwareType.TOSUN;
                    break;
                case "VIRTUAL":
                    service = new VirtualCanService();
                    hardwareType = CanHardwareType.VIRTUAL;
                    break;
                default:
                    throw new InvalidOperationException($"未知的 ALLINONE_HIL_DRIVER: {driver}");
            }

            var factory = new Mock<ICanServiceFactory>(MockBehavior.Loose);
            factory.Setup(f => f.GetOrCreate(It.IsAny<CanHardwareType>())).Returns(service);

            var manager = new CanServiceManager(factory.Object, null);
            try
            {
                await manager.AsyncSwitchHardware(hardwareType);

                bool canFd = IsSet("ALLINONE_HIL_CANFD");
                var connectResult = await manager.AsyncConnectChannelDetailed(
                    new CanChannelConfig(
                        IntEnv("ALLINONE_HIL_CHANNEL", 0),
                        IntEnv("ALLINONE_HIL_BAUDRATE", 500_000),
                        canFd ? IntEnv("ALLINONE_HIL_FD_BAUDRATE", 2_000_000) : 0,
                        canFd,
                        canFd && IsSet("ALLINONE_HIL_BRS")));
                connectResult.IsSuccess.Should().BeTrue($"台架通道连接失败: {connectResult.ErrorMessage}");

                var inner = new CanControllerAdapter(manager);
                var counting = new CountingAdapter(inner);
                var stack = new UdsProtocolStack(counting);
                bool opened = await stack.AsyncOpen(
                    IntEnv("ALLINONE_HIL_CHANNEL", 0),
                    HexEnv("ALLINONE_HIL_TX_ID", 0x7E0),
                    HexEnv("ALLINONE_HIL_RX_ID", 0x7E8),
                    canFd,
                    canFd && IsSet("ALLINONE_HIL_BRS"));
                opened.Should().BeTrue("UDS 协议栈打开失败");

                return new BenchContext(stack, counting, inner, manager, service);
            }
            catch
            {
                await manager.DisposeAsync();
                (service as IDisposable)?.Dispose();
                throw;
            }
        }

        private static bool IsSet(string name) =>
            string.Equals(Environment.GetEnvironmentVariable(name), "1", StringComparison.Ordinal);

        private static int IntEnv(string name, int fallback) =>
            int.TryParse(Environment.GetEnvironmentVariable(name), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out int value) ? value : fallback;

        private static uint HexEnv(string name, uint fallback)
        {
            string? raw = Environment.GetEnvironmentVariable(name)?.Trim();
            if (string.IsNullOrEmpty(raw)) return fallback;
            if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) raw = raw[2..];
            return uint.TryParse(raw, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value)
                ? value
                : fallback;
        }

        /// <summary>台架会话：按 协议栈 → 适配器 → Manager → 驱动服务 的顺序释放。</summary>
        private sealed class BenchContext : IAsyncDisposable
        {
            private readonly ICanService _service;

            public BenchContext(
                UdsProtocolStack stack, CountingAdapter adapter,
                CanControllerAdapter inner, CanServiceManager manager, ICanService service)
            {
                Stack = stack;
                Adapter = adapter;
                Inner = inner;
                Manager = manager;
                _service = service;
            }

            public UdsProtocolStack Stack { get; }

            public CountingAdapter Adapter { get; }

            public CanControllerAdapter Inner { get; }

            public CanServiceManager Manager { get; }

            public async ValueTask DisposeAsync()
            {
                Stack.Dispose();
                Inner.Dispose();
                await Manager.DisposeAsync();
                (_service as IDisposable)?.Dispose();
            }
        }

        /// <summary>计数装饰器：统计真正进入适配器的发送次数（验证“拒绝即零发送”）。</summary>
        private sealed class CountingAdapter : ICanControllerAdapter
        {
            private readonly ICanControllerAdapter _inner;
            private int _sendCount;

            public CountingAdapter(ICanControllerAdapter inner)
            {
                _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            }

            public int SendCount => Volatile.Read(ref _sendCount);

            public bool IsOpen => _inner.IsOpen;

            public uint TxId => _inner.TxId;

            public uint RxId => _inner.RxId;

            public void Open(int channelIndex, uint txId, uint rxId,
                bool useCanFd = false, bool bitRateSwitch = false)
                => _inner.Open(channelIndex, txId, rxId, useCanFd, bitRateSwitch);

            public void Close() => _inner.Close();

            public Task AsyncSend(uint canId, byte[] data, bool isExtended,
                bool isCanFd = false, bool bitRateSwitch = false, CancellationToken ct = default)
            {
                Interlocked.Increment(ref _sendCount);
                return _inner.AsyncSend(canId, data, isExtended, isCanFd, bitRateSwitch, ct);
            }

            public Task<byte[]> AsyncReceive(uint canId, int timeoutMs, CancellationToken ct = default)
                => _inner.AsyncReceive(canId, timeoutMs, ct);

            public ICanReceiveHandle BeginReceive(uint canId, CancellationToken ct = default)
                => _inner.BeginReceive(canId, ct);

            public void ClearFrameBuffer(uint canId) => _inner.ClearFrameBuffer(canId);

            public void ClearPendingReceivers(uint canId) => _inner.ClearPendingReceivers(canId);

            public event Action<string, Exception?, UdsErrorKind>? ErrorOccurred
            {
                add => _inner.ErrorOccurred += value;
                remove => _inner.ErrorOccurred -= value;
            }
        }
    }
}
