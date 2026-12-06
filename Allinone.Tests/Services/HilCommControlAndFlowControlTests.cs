using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
    /// 台架验证：0x28 服务参数约束，以及 0x31/0x36 多帧请求的 ISO-TP 流控处理。
    ///
    /// 覆盖点：
    ///   1. 0x28 非法参数矩阵（communicationType=0x00 / 保留位 / 多余字节 / 增强寻址缺参 /
    ///      非法 controlType）必须客户端拒绝且零发送；
    ///   2. 0x28 增强寻址 0x04/0x05 的线上编码（28 05 03 F0 00）；
    ///   3. 0x31 多帧请求：接收方在后续 FC 中修改 BS/STmin 时必须采用最新值；
    ///   4. 0x31 多帧请求：FC 超时重试前必须清理残留接收器并能成功恢复；
    ///   5. 0x36（原始命令路径）多帧请求的 FC/CF 发送与响应接收。
    ///
    /// 安全闸门（AGENTS AGT-09）：仅当 <c>ALLINONE_HIL_COMMCTRL=1</c> 与
    /// <c>HIL_AUTORUN_ENABLED=true</c> 同时存在时才运行，由
    /// <c>scripts/hil/Test-CommControlAndFlowControl.ps1</c> 在隔离台架确认后设置。
    ///
    /// ECU 侧使用<b>脚本化应答</b>（在适配器边界注入 FC/响应），因此无需 ECU 配合即可
    /// 确定性验证测试端流控行为；测试端的 TX 仍走真实驱动/总线。
    /// </summary>
    [Trait("Category", "HIL")]
    public sealed class HilCommControlAndFlowControlTests
    {
        private static bool Enabled =>
            string.Equals(Environment.GetEnvironmentVariable("ALLINONE_HIL_COMMCTRL"), "1", StringComparison.Ordinal)
            && string.Equals(Environment.GetEnvironmentVariable("HIL_AUTORUN_ENABLED"), "true",
                StringComparison.OrdinalIgnoreCase);

        // ── 0x28 参数矩阵 ──

        [Fact]
        public async Task CommControl_InvalidParameters_AreRejectedWithoutSending()
        {
            if (!Enabled) return;

            await using var bench = await HilBench.OpenAsync();

            var cases = new (byte Sub, byte[]? Payload, string Expected)[]
            {
                (0x01, new byte[] { 0x00 }, "未选择任何报文类型"),
                (0x01, new byte[] { 0x04 }, "保留位"),
                (0x01, new byte[] { 0x01, 0x00 }, "仅提供 1 字节"),
                (0x05, new byte[] { 0x03 }, "3 字节"),
                (0x06, new byte[] { 0x01 }, "控制类型")
            };

            foreach (var item in cases)
            {
                var result = await bench.Stack.AsyncExecute(
                    sid: 0x28, subFunction: item.Sub, dataPayload: item.Payload);

                result.Success.Should().BeFalse();
                result.ValidationError.Should().Contain(item.Expected,
                    $"sub=0x{item.Sub:X2} payload={Format(item.Payload)} 应被客户端拒绝");
            }

            bench.SendCount.Should().Be(0, "所有非法 0x28 参数都必须在发送前被拦截，总线保持静默");
        }

        [Fact]
        public async Task CommControl_EnhancedAddressing_TransmitsExactBytes()
        {
            if (!Enabled) return;

            await using var bench = await HilBench.OpenAsync();
            // 脚本化正响应：68 05
            bench.ScriptResponse(new byte[] { 0x02, 0x68, 0x05 });

            var result = await bench.Stack.AsyncExecute(
                sid: 0x28,
                subFunction: 0x05, // enableRxAndTxWithEnhancedAddressInformation
                dataPayload: new byte[] { 0x03, 0xF0, 0x00 });

            result.Success.Should().BeTrue();
            bench.SentFrames.Should().ContainSingle("0x28 增强寻址为单帧请求");
            bench.SentFrames[0].Should().Equal(new byte[] { 0x05, 0x28, 0x05, 0x03, 0xF0, 0x00 },
                "线上字节必须为 28 05 03 F0 00（SF PCI + 5 字节请求）");
        }

        // ── 0x31 / 0x36 流控 ──

        [Fact]
        public async Task RoutineControl_MultiFrame_AppliesUpdatedBlockSizeAndStmin()
        {
            if (!Enabled) return;

            await using var bench = await HilBench.OpenAsync();

            // 初始 FC：BS=2 / STmin=0；后续 FC：BS=1 / STmin=0x28(40ms)
            bench.ScriptResponse(BuildFlowControl(blockSize: 2, stMin: 0x00));
            bench.ScriptResponse(BuildFlowControl(blockSize: 1, stMin: 0x28));
            bench.ScriptResponse(BuildFlowControl(blockSize: 1, stMin: 0x28));
            bench.ScriptResponse(BuildFlowControl(blockSize: 1, stMin: 0x28));
            bench.ScriptResponse(BuildResponse(0x71, 0x01, 0xFF, 0x00));

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var result = await bench.Stack.AsyncExecute(
                sid: 0x31,
                subFunction: 0x01,
                dataIdentifier: new byte[] { 0xFF, 0x00 },
                dataPayload: new byte[37]); // 合计 41 字节 → FF + 5 个 CF
            sw.Stop();

            result.Success.Should().BeTrue();

            bench.ReceiveCount.Should().Be(5, "4 次 FC 等待 + 1 次响应接收");
            bench.SentFrames.Should().HaveCount(6, "FF + 5 个 CF");
            bench.SentFrames[0][2].Should().Be(0x31);
            bench.SentFrames[0][3].Should().Be(0x01);
            bench.SentFrames[0][4].Should().Be(0xFF);
            bench.SentFrames[0][5].Should().Be(0x00);
            for (int i = 1; i <= 5; i++)
            {
                bench.SentFrames[i][0].Should().Be((byte)(0x20 + i),
                    "CF 序号必须连续递增");
            }

            // 后续 FC 的 STmin=40ms 在 CF3、CF4 之后各生效一次
            sw.ElapsedMilliseconds.Should().BeGreaterThanOrEqualTo(60,
                "后续 FC 的新 STmin 必须生效（若沿用初始 0 则不会产生延时）");
        }

        [Fact]
        public async Task RoutineControl_FlowControlTimeout_RetriesAfterClearingStaleReceivers()
        {
            if (!Enabled) return;

            await using var bench = await HilBench.OpenAsync();

            bench.ScriptResponse(() => throw new TimeoutException("模拟 ECU 未在 N_Bs 内返回 FC"));
            bench.ScriptResponse(BuildFlowControl(blockSize: 0, stMin: 0x00));
            bench.ScriptResponse(BuildResponse(0x71, 0x01, 0xFF, 0x00));

            var result = await bench.Stack.AsyncExecute(
                sid: 0x31,
                subFunction: 0x01,
                dataIdentifier: new byte[] { 0xFF, 0x00 },
                dataPayload: new byte[37]);

            result.Success.Should().BeTrue("FC 超时后重发 FF 并收到 FC，应能恢复");
            bench.ClearPendingCount.Should().BeGreaterThanOrEqualTo(2,
                "每次（重）等待 FC 前都必须清理残留接收器");
            bench.SentFrames.Should().HaveCount(7, "初始 FF + 重发 FF + 5 个 CF");
        }

        [Fact]
        public async Task TransferData_RawMultiFrame_UsesFlowControlAndReceivesResponse()
        {
            if (!Enabled) return;

            await using var bench = await HilBench.OpenAsync();

            bench.ScriptResponse(BuildFlowControl(blockSize: 0, stMin: 0x00));
            bench.ScriptResponse(BuildResponse(0x76, 0x01));

            // 0x36 未实现服务 Handler，走原始命令路径：36 01 + 39 字节 = 41 字节
            var request = new byte[41];
            request[0] = 0x36;
            request[1] = 0x01;
            for (int i = 2; i < request.Length; i++) request[i] = (byte)i;

            var result = await bench.Stack.AsyncExecuteRaw(request, expectedSid: 0x36);

            result.Success.Should().BeTrue();
            bench.ReceiveCount.Should().Be(2, "1 次 FC 等待 + 1 次响应接收");
            bench.SentFrames.Should().HaveCount(6, "FF + 5 个 CF");
            bench.SentFrames[0][2].Should().Be(0x36);
            bench.SentFrames[0][3].Should().Be(0x01);
        }

        // ── 帧构造 ──

        /// <summary>构造 ISO-TP 流控帧（CTS，BS/STmin 可指定）。</summary>
        private static byte[] BuildFlowControl(byte blockSize, byte stMin) =>
            new byte[] { 0x30, blockSize, stMin, 0x00, 0x00, 0x00, 0x00, 0x00 };

        /// <summary>构造单帧正响应：PCI + UDS 响应数据。</summary>
        private static byte[] BuildResponse(params byte[] udsData)
        {
            var frame = new byte[udsData.Length + 1];
            frame[0] = (byte)(udsData.Length & 0x0F);
            Array.Copy(udsData, 0, frame, 1, udsData.Length);
            return frame;
        }

        private static string Format(byte[]? data) =>
            data == null ? "<null>" : BitConverter.ToString(data).Replace("-", " ");

        // ══════════════════════════════════════════════════════════════
        //  台架会话（真实驱动 + 脚本化 ECU 应答）
        // ══════════════════════════════════════════════════════════════

        private sealed class HilBench : IAsyncDisposable
        {
            private readonly ICanService _service;

            private HilBench(UdsProtocolStack stack, ScriptedAdapter adapter,
                CanControllerAdapter inner, CanServiceManager manager, ICanService service)
            {
                Stack = stack;
                Adapter = adapter;
                Inner = inner;
                Manager = manager;
                _service = service;
            }

            public UdsProtocolStack Stack { get; }

            public ScriptedAdapter Adapter { get; }

            public CanControllerAdapter Inner { get; }

            public CanServiceManager Manager { get; }

            public int SendCount => Adapter.SendCount;

            public int ReceiveCount => Adapter.ReceiveCount;

            public int ClearPendingCount => Adapter.ClearPendingCount;

            public IReadOnlyList<byte[]> SentFrames => Adapter.SentFrames;

            public void ScriptResponse(byte[] frame) =>
                Adapter.ScriptReceive(() => Task.FromResult(frame));

            public void ScriptResponse(Func<byte[]> factory) =>
                Adapter.ScriptReceive(() => Task.FromResult(factory()));

            public static async Task<HilBench> OpenAsync()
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
                    var scripted = new ScriptedAdapter(inner);
                    var stack = new UdsProtocolStack(scripted);
                    bool opened = await stack.AsyncOpen(
                        IntEnv("ALLINONE_HIL_CHANNEL", 0),
                        HexEnv("ALLINONE_HIL_TX_ID", 0x7E0),
                        HexEnv("ALLINONE_HIL_RX_ID", 0x7E8),
                        canFd,
                        canFd && IsSet("ALLINONE_HIL_BRS"));
                    opened.Should().BeTrue("UDS 协议栈打开失败");

                    return new HilBench(stack, scripted, inner, manager, service);
                }
                catch
                {
                    await manager.DisposeAsync();
                    (service as IDisposable)?.Dispose();
                    throw;
                }
            }

            public async ValueTask DisposeAsync()
            {
                Stack.Dispose();
                Inner.Dispose();
                await Manager.DisposeAsync();
                (_service as IDisposable)?.Dispose();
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
                return uint.TryParse(raw, NumberStyles.HexNumber, CultureInfo.InvariantCulture,
                    out uint value) ? value : fallback;
            }
        }

        /// <summary>
        /// 适配器装饰器：统计发送/清理次数，并把 ECU 侧 FC/响应按脚本注入。
        /// 未编排的接收请求直接失败，避免脚本顺序错误被真实总线帧掩盖。
        /// </summary>
        private sealed class ScriptedAdapter : ICanControllerAdapter
        {
            private readonly ICanControllerAdapter _inner;
            private readonly Queue<Func<Task<byte[]>>> _script = new();
            private readonly List<byte[]> _sentFrames = new();
            private int _sendCount;
            private int _receiveCount;
            private int _clearPendingCount;

            public ScriptedAdapter(ICanControllerAdapter inner)
            {
                _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            }

            public int SendCount => Volatile.Read(ref _sendCount);

            public int ReceiveCount => Volatile.Read(ref _receiveCount);

            public int ClearPendingCount => Volatile.Read(ref _clearPendingCount);

            public IReadOnlyList<byte[]> SentFrames => _sentFrames;

            public void ScriptReceive(Func<Task<byte[]>> next) => _script.Enqueue(next);

            private Task<byte[]> NextScripted()
            {
                Interlocked.Increment(ref _receiveCount);
                if (_script.Count == 0)
                    throw new InvalidOperationException("收到未编排的接收请求：请检查脚本化 ECU 的帧顺序");

                return _script.Dequeue()();
            }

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
                _sentFrames.Add(data.ToArray());
                return _inner.AsyncSend(canId, data, isExtended, isCanFd, bitRateSwitch, ct);
            }

            public Task<byte[]> AsyncReceive(uint canId, int timeoutMs, CancellationToken ct = default)
            {
                if (_script.Count > 0) return NextScripted();
                throw new InvalidOperationException("收到未编排的接收请求：请检查脚本化 ECU 的帧顺序");
            }

            public ICanReceiveHandle BeginReceive(uint canId, CancellationToken ct = default)
                => new ScriptedHandle(this, _inner.BeginReceive(canId, ct));

            public void ClearFrameBuffer(uint canId) => _inner.ClearFrameBuffer(canId);

            public void ClearPendingReceivers(uint canId)
            {
                Interlocked.Increment(ref _clearPendingCount);
                _inner.ClearPendingReceivers(canId);
            }

            public event Action<string, Exception?, UdsErrorKind>? ErrorOccurred
            {
                add => _inner.ErrorOccurred += value;
                remove => _inner.ErrorOccurred -= value;
            }

            private sealed class ScriptedHandle : ICanReceiveHandle
            {
                private readonly ScriptedAdapter _owner;
                private readonly ICanReceiveHandle _inner;

                public ScriptedHandle(ScriptedAdapter owner, ICanReceiveHandle inner)
                {
                    _owner = owner;
                    _inner = inner;
                }

                public Task<byte[]> AsyncWait(int timeoutMs, CancellationToken ct = default)
                {
                    if (_owner._script.Count > 0) return _owner.NextScripted();
                    return _inner.AsyncWait(timeoutMs, ct);
                }

                public void Dispose() => _inner.Dispose();
            }
        }
    }
}
