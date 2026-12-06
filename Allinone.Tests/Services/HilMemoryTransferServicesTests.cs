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
    /// 台架验证：0x34 / 0x35 / 0x36 / 0x37 / 0x87 服务的请求编码、正响应解析与回显校验。
    ///
    /// 覆盖点：
    ///   1. 非法参数矩阵（ALFID、长度、块序号、linkControlType）必须客户端拒绝且零发送；
    ///   2. 0x34 / 0x35 单帧请求的线上字节与 maxNumberOfBlockLength 解析；
    ///   3. 0x34 多帧请求（4 字节地址 + 2 字节大小）的 FC/FF/CF 流控；
    ///   4. 0x36 块序号回显一致/不一致；多帧块传输的 FC/CF；
    ///   5. 0x37 无参数与可选参数记录；
    ///   6. 0x87 linkControlType 回显一致/不一致。
    ///
    /// 安全闸门（AGENTS AGT-09）：仅当 <c>ALLINONE_HIL_MEMXFER=1</c> 与
    /// <c>HIL_AUTORUN_ENABLED=true</c> 同时存在时才运行，由
    /// <c>scripts/hil/Test-MemoryTransferServices.ps1</c> 在隔离台架确认后设置。
    ///
    /// ECU 侧使用<b>脚本化应答</b>（适配器边界注入 FC/响应），测试端 TX 仍走真实驱动/总线。
    /// </summary>
    [Trait("Category", "HIL")]
    public sealed class HilMemoryTransferServicesTests
    {
        private static bool Enabled =>
            string.Equals(Environment.GetEnvironmentVariable("ALLINONE_HIL_MEMXFER"), "1", StringComparison.Ordinal)
            && string.Equals(Environment.GetEnvironmentVariable("HIL_AUTORUN_ENABLED"), "true",
                StringComparison.OrdinalIgnoreCase);

        // ── 参数拒绝（零发送） ──

        [Fact]
        public async Task MemoryTransfer_InvalidRequests_AreRejectedWithoutSending()
        {
            if (!Enabled) return;

            await using var bench = await HilBench.OpenAsync();

            var cases = new (byte Sid, byte? Sub, byte[]? Payload, string Expected)[]
            {
                (0x34, null, new byte[] { 0x00, 0x20, 0x12, 0x34, 0x00, 0x10 }, "内存地址长度不能为 0"),
                (0x35, null, new byte[] { 0x00, 0x24, 0x12 }, "参数长度不匹配"),
                (0x36, null, null, "blockSequenceCounter"),
                (0x87, (byte)0x04, null, "无效"),
                (0x87, null, null, "必须指定 linkControlType")
            };

            foreach (var item in cases)
            {
                var result = await bench.Stack.AsyncExecute(
                    sid: item.Sid, subFunction: item.Sub, dataPayload: item.Payload);

                result.Success.Should().BeFalse();
                result.ValidationError.Should().Contain(item.Expected,
                    $"sid=0x{item.Sid:X2} 的非法参数必须被客户端拒绝");
            }

            bench.SendCount.Should().Be(0, "所有非法请求都必须在发送前被拦截，总线保持静默");
        }

        // ── 0x34 / 0x35 ──

        [Fact]
        public async Task RequestDownload_SingleFrame_TransmitsExactBytesAndParsesMaxBlockLength()
        {
            if (!Enabled) return;

            await using var bench = await HilBench.OpenAsync();
            // 正响应：74 10 40（LFI=0x10，maxNumberOfBlockLength=64）
            bench.ScriptResponse(BuildResponse(0x74, 0x10, 0x40));

            var result = await bench.Stack.AsyncExecute(
                sid: 0x34,
                // dataFormatIdentifier=00，ALFID=0x11（地址 1 字节 / 大小 1 字节），地址 20，大小 10
                dataPayload: new byte[] { 0x00, 0x11, 0x20, 0x10 });

            result.Success.Should().BeTrue();
            result.Message.Should().Contain("64");

            bench.SentFrames.Should().ContainSingle("0x34 短参数为单帧请求");
            bench.SentFrames[0].Should().StartWith(new byte[] { 0x05, 0x34, 0x00, 0x11, 0x20, 0x10 },
                "线上字节必须为 SF PCI + 34 00 11 20 10（超出部分仅为 CAN FD 填充）");
        }

        [Fact]
        public async Task RequestDownload_MultiFrame_UsesFlowControlAndReceivesResponse()
        {
            if (!Enabled) return;

            await using var bench = await HilBench.OpenAsync();
            bench.ScriptResponse(BuildFlowControl(blockSize: 0, stMin: 0x00));
            bench.ScriptResponse(BuildResponse(0x74, 0x20, 0x04, 0x00)); // maxNumberOfBlockLength=1024

            var result = await bench.Stack.AsyncExecute(
                sid: 0x34,
                // dataFormatIdentifier=00，ALFID=0x24（地址 4 字节 / 大小 2 字节）
                dataPayload: new byte[] { 0x00, 0x24, 0x12, 0x34, 0x56, 0x78, 0x00, 0x10 });

            result.Success.Should().BeTrue();
            result.Message.Should().Contain("1024");

            bench.ReceiveCount.Should().Be(2, "1 次 FC 等待 + 1 次正响应接收");
            bench.SentFrames.Should().HaveCount(2, "9 字节请求 = FF + 1 个 CF");
            bench.SentFrames[0][0].Should().Be(0x10, "FF PCI 高半字节");
            bench.SentFrames[0][1].Should().Be(0x09, "FF_DL 为 9 字节");
            bench.SentFrames[1][0].Should().Be(0x21, "CF 序号必须为 1");
        }

        [Fact]
        public async Task RequestUpload_SingleFrame_TransmitsExactBytesAndParsesMaxBlockLength()
        {
            if (!Enabled) return;

            await using var bench = await HilBench.OpenAsync();
            bench.ScriptResponse(BuildResponse(0x75, 0x10, 0x40));

            var result = await bench.Stack.AsyncExecute(
                sid: 0x35,
                dataPayload: new byte[] { 0x00, 0x11, 0x20, 0x10 });

            result.Success.Should().BeTrue();
            result.Message.Should().Contain("64");

            bench.SentFrames.Should().ContainSingle();
            bench.SentFrames[0].Should().StartWith(new byte[] { 0x05, 0x35, 0x00, 0x11, 0x20, 0x10 });
        }

        // ── 0x36 ──

        [Fact]
        public async Task TransferData_BlockSequenceEchoMismatch_IsRejected()
        {
            if (!Enabled) return;

            await using var bench = await HilBench.OpenAsync();
            bench.ScriptResponse(BuildResponse(0x76, 0x02)); // 请求 BSC=0x01，响应回显 0x02

            var result = await bench.Stack.AsyncExecute(
                sid: 0x36,
                dataPayload: new byte[] { 0x01, 0xDE, 0xAD, 0xBE, 0xEF });

            result.Success.Should().BeFalse();
            result.ValidationError.Should().Contain("回显不一致").And.Contain("期望 01，实际 02");
            bench.SentFrames.Should().ContainSingle("响应异常不得触发自动重发");
        }

        [Fact]
        public async Task TransferData_MultiFrame_TransmitsBlocksAndEchoesSequence()
        {
            if (!Enabled) return;

            await using var bench = await HilBench.OpenAsync();
            bench.ScriptResponse(BuildFlowControl(blockSize: 0, stMin: 0x00));
            bench.ScriptResponse(BuildResponse(0x76, 0x01));

            // 0x36 + BSC + 39 字节 = 41 字节 → FF + 5 个 CF
            var payload = new byte[40];
            payload[0] = 0x01;
            for (int i = 1; i < payload.Length; i++) payload[i] = (byte)i;

            var result = await bench.Stack.AsyncExecute(sid: 0x36, dataPayload: payload);

            result.Success.Should().BeTrue();
            bench.ReceiveCount.Should().Be(2, "1 次 FC 等待 + 1 次正响应接收");
            bench.SentFrames.Should().HaveCount(6, "FF + 5 个 CF");
            bench.SentFrames[0][2].Should().Be(0x36);
            bench.SentFrames[0][3].Should().Be(0x01, "FF 首字节必须为块序号");
            for (int i = 1; i <= 5; i++)
                bench.SentFrames[i][0].Should().Be((byte)(0x20 + i), "CF 序号必须连续递增");
        }

        // ── 0x37 ──

        [Fact]
        public async Task RequestTransferExit_WithAndWithoutRecord_Succeeds()
        {
            if (!Enabled) return;

            await using var bench = await HilBench.OpenAsync();
            bench.ScriptResponse(BuildResponse(0x77));
            bench.ScriptResponse(BuildResponse(0x77, 0xAA));

            var noRecord = await bench.Stack.AsyncExecute(sid: 0x37);
            noRecord.Success.Should().BeTrue();
            bench.SentFrames[0].Should().StartWith(new byte[] { 0x01, 0x37 });

            var withRecord = await bench.Stack.AsyncExecute(sid: 0x37, dataPayload: new byte[] { 0xBB, 0xCC });
            withRecord.Success.Should().BeTrue();
            bench.SentFrames[1].Should().StartWith(new byte[] { 0x03, 0x37, 0xBB, 0xCC });
            bench.SentFrames.Should().HaveCount(2);
        }

        // ── 0x87 ──

        [Fact]
        public async Task LinkControl_ValidAndMismatchedEcho_AreHandled()
        {
            if (!Enabled) return;

            await using var bench = await HilBench.OpenAsync();
            bench.ScriptResponse(BuildResponse(0xC7, 0x01));
            bench.ScriptResponse(BuildResponse(0xC7, 0x02));

            var ok = await bench.Stack.AsyncExecute(sid: 0x87, subFunction: 0x01);
            ok.Success.Should().BeTrue(
                $"0x87 正响应应成功；ValidationError={ok.ValidationError}；" +
                $"TransportError={ok.TransportError}；Message={ok.Message}");
            bench.SentFrames[0].Should().StartWith(new byte[] { 0x02, 0x87, 0x01 });

            var mismatch = await bench.Stack.AsyncExecute(sid: 0x87, subFunction: 0x01);
            mismatch.Success.Should().BeFalse();
            mismatch.ValidationError.Should().Contain("回显不一致").And.Contain("期望 01，实际 02");
            bench.SentFrames.Should().HaveCount(2);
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

            public IReadOnlyList<byte[]> SentFrames => Adapter.SentFrames;

            public void ScriptResponse(byte[] frame) =>
                Adapter.ScriptReceive(() => Task.FromResult(frame));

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
        /// 适配器装饰器：统计发送次数，并把 ECU 侧 FC/响应按脚本注入。
        /// 未编排的接收请求直接失败，避免脚本顺序错误被真实总线帧掩盖。
        /// </summary>
        private sealed class ScriptedAdapter : ICanControllerAdapter
        {
            private readonly ICanControllerAdapter _inner;
            private readonly Queue<Func<Task<byte[]>>> _script = new();
            private readonly List<byte[]> _sentFrames = new();
            private int _sendCount;
            private int _receiveCount;

            public ScriptedAdapter(ICanControllerAdapter inner)
            {
                _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            }

            public int SendCount => Volatile.Read(ref _sendCount);

            public int ReceiveCount => Volatile.Read(ref _receiveCount);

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

            public void ClearPendingReceivers(uint canId) => _inner.ClearPendingReceivers(canId);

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
