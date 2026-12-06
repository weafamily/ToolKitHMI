using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Core;
using Allinone.Services.Uds.Abstractions;
using Allinone.Tests.TestInfrastructure;
using Xunit;
using Allinone.Services.Uds.Common;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// ISO 14229 合规测试 — 阶段 2 · ISO-TP 帧层时序向量（设计文档 §5.5）。
    ///
    /// 只做 <see cref="IsoTpStateMachine"/> 行为级断言（发送/接收调用序列、FC/超时/分块处理、
    /// STmin 解码映射、序号回绕重组），帧字节级编码/解析已由 <see cref="IsoTpFrameParserTests"/>
    /// 42 例覆盖，此处不重复。帧夹具统一复用生产编码器 <see cref="IsoTpFrameEncoder"/> 构建，
    /// 不手写帧字节，避免帧级重复。
    ///
    /// 与设计文档差异（按实际行为断言，附 文件:行号）：
    ///   · FC=WT 实际抛 <see cref="UdsTransportException"/>（IsoTpStateMachine.cs:205），并非"等待后继续"；
    ///   · FC=OVFLW 抛异常（IsoTpStateMachine.cs:206），与设计"中止"一致；
    ///   · TP-BS-01 实现确实在每 BS 帧后等待后续 FC（IsoTpStateMachine.cs:247-272），并非"不重发直接收完"；
    ///   · ParseStMin 的 100μs 档（0xF1-0xF9）向上取整为 1ms（IsoTpStateMachine.cs:442-443）。
    /// </summary>
    public class UdsIso14229TransportTests
    {
        private const uint TxId = 0x725;
        private const uint RxId = 0x7A5;

        // ═══════════════════════════════════════════════════════════
        //  TP-SF：单帧边界
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task ISO14229_TP_SF_01_Classic7Bytes_SendsSingleFrame()
        {
            var probe = new AdapterProbe();
            var sm = new IsoTpStateMachine(probe.BuildMock(() => new byte[] { 0x30, 0, 0 }).Object,
                new UdsConnectionConfig { FdFrame = false, FdBrs = false }, TxId, RxId);
            var data = Enumerable.Range(1, 7).Select(i => (byte)i).ToArray();

            await sm.AsyncSend(data, CancellationToken.None);

            probe.SentFrames.Should().ContainSingle("7 字节数据应恰好发送一次单帧");
            var frame = IsoTpFrameParser.Parse(probe.SentFrames[0], false, IsoTpFrameParser.SidScope.Request);
            frame.IsSingleFrame.Should().BeTrue("经典 CAN 7 字节为单帧边界");
            frame.Data.Should().Equal(data);
            probe.ReceiveCount.Should().Be(0, "单帧发送路径不应等待响应");
        }

        [Fact]
        public async Task ISO14229_TP_SF_02_CanFd62Bytes_SendsSingleFrame()
        {
            var probe = new AdapterProbe();
            var sm = new IsoTpStateMachine(probe.BuildMock(() => new byte[] { 0x30, 0, 0 }).Object,
                new UdsConnectionConfig { FdFrame = true, FdBrs = true }, TxId, RxId);
            var data = Enumerable.Range(1, 62).Select(i => (byte)i).ToArray();

            await sm.AsyncSend(data, CancellationToken.None);

            probe.SentFrames.Should().ContainSingle("CAN FD 62 字节应恰好发送一次单帧");
            var frame = IsoTpFrameParser.Parse(probe.SentFrames[0], true, IsoTpFrameParser.SidScope.Request);
            frame.IsSingleFrame.Should().BeTrue("CAN FD 62 字节为单帧边界（SF escape）");
            frame.Data.Should().Equal(data);
        }

        // ═══════════════════════════════════════════════════════════
        //  TP-FF：多帧发送（FF → 等 FC → CF）
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task ISO14229_TP_FF_01_EightBytes_SendsFirstFrameThenConsecutiveFrame()
        {
            var probe = new AdapterProbe();
            var fc = IsoTpFrameEncoder.EncodeFlowControl(FlowStatus.ContinueToSend, 0, 0, fdFrame: false).frame;
            var sm = new IsoTpStateMachine(probe.BuildMock(() => fc).Object,
                new UdsConnectionConfig { FdFrame = false, FdBrs = false }, TxId, RxId);
            var data = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };

            await sm.AsyncSend(data, CancellationToken.None);

            probe.SentFrames.Should().HaveCount(2, "8 字节应为 FF + 1 个 CF");
            IsoTpFrameParser.Parse(probe.SentFrames[0], false, IsoTpFrameParser.SidScope.Request).IsFirstFrame.Should().BeTrue();
            IsoTpFrameParser.Parse(probe.SentFrames[1], false, IsoTpFrameParser.SidScope.Request).Kind
                .Should().Be(IsoTpFrameKind.ConsecutiveFrame);
            probe.ReceiveCount.Should().Be(1, "FF 后必须等待一次 FC 流控帧");
        }

        [Fact]
        public void ISO14229_TP_FF_02_CanFdPduOver4095_Encodes32BitEscapeFirstFrame()
        {
            // FF_DL > 4095 必须使用 32 位转义首帧：[0x10,0x00,FF_DL(4B 大端),data...]
            var data = Enumerable.Range(0, 5000).Select(i => (byte)(i & 0xFF)).ToArray();

            var (ff, isCanFd) = IsoTpFrameEncoder.EncodeFirstFrame(data, data.Length, fdFrame: true);

            isCanFd.Should().BeTrue();
            ff.Length.Should().Be(64, "转义首帧按 6 字节 PCI + 58 字节净荷取 64 字节 DLC");
            ff[0].Should().Be(0x10, "PCI=FirstFrame 且低 4 位为 0（转义标志）");
            ff[1].Should().Be(0x00, "转义首帧 byte1 必须为 0");
            ff.Skip(2).Take(4).Should().Equal(new byte[] { 0x00, 0x00, 0x13, 0x88 }, "FF_DL=5000 大端");

            var parsed = IsoTpFrameParser.Parse(ff, useCanFd: true, IsoTpFrameParser.SidScope.Request);
            parsed.IsFirstFrame.Should().BeTrue();
            parsed.TotalLen.Should().Be(5000);
            parsed.Data.Should().Equal(data.Take(58), "转义首帧净荷从 byte6 开始");
        }

        [Fact]
        public async Task ISO14229_TP_FF_03_CanFdPduOver4095_SendsEscapeFirstFrameAndAllConsecutiveFrames()
        {
            var probe = new AdapterProbe();
            var fc = IsoTpFrameEncoder.EncodeFlowControl(FlowStatus.ContinueToSend, 0, 0, fdFrame: true).frame;
            var sm = new IsoTpStateMachine(probe.BuildMock(() => fc).Object,
                new UdsConnectionConfig { FdFrame = true, FdBrs = true, STminMs = 0 }, TxId, RxId);
            var data = Enumerable.Range(0, 5000).Select(i => (byte)(i & 0xFF)).ToArray();

            await sm.AsyncSend(data, CancellationToken.None);

            // 58 字节首帧净荷 + N 个 63 字节 CF
            probe.SentFrames.Should().HaveCount(1 + (5000 - 58 + 62) / 63);
            var ff = IsoTpFrameParser.Parse(probe.SentFrames[0], useCanFd: true,
                IsoTpFrameParser.SidScope.Request);
            ff.IsFirstFrame.Should().BeTrue("超 4095 字节仍应识别为首帧");
            ff.TotalLen.Should().Be(5000);

            var reassembled = new List<byte>(ff.Data);
            for (int i = 1; i < probe.SentFrames.Count; i++)
            {
                var cf = IsoTpFrameParser.Parse(probe.SentFrames[i], useCanFd: true, IsoTpFrameParser.SidScope.Request);
                cf.Kind.Should().Be(IsoTpFrameKind.ConsecutiveFrame);
                cf.SequenceNumber.Should().Be(i & 0x0F);
                reassembled.AddRange(cf.Data);
            }
            // 全部首帧 + CF 拼接后必须与原始 PDU 一致（末帧 FD 填充在 5000 字节之后，被 Take 截掉）
            reassembled.Take(5000).Should().Equal(data);
        }

        // ═══════════════════════════════════════════════════════════
        //  TP-STMIN：STmin 解码映射（private ParseStMin）
        // ═══════════════════════════════════════════════════════════

        [Theory]
        [InlineData((byte)0x00, 0)]   // 无最小间隔要求
        [InlineData((byte)0x14, 20)]  // 20ms
        [InlineData((byte)0xF5, 1)]   // 0.5ms（100μs 档），Task.Delay 最小 1ms → 向上取整
        public void ISO14229_TP_STMIN_01_DecodesStMinToMilliseconds(byte stMin, int expectedMs)
        {
            var sm = new IsoTpStateMachine(new Mock<ICanControllerAdapter>(MockBehavior.Loose).Object,
                new UdsConnectionConfig { FdFrame = false, FdBrs = false, STminMs = 10 }, TxId, RxId);

            int actual = PrivateMethodInvoker.InvokeInstance<int>(sm, "ParseStMin", stMin);

            actual.Should().Be(expectedMs);
        }

        [Fact]
        public void ISO14229_TP_STMIN_02_ReservedStMin_FallsBackToConfigDefault()
        {
            var sm = new IsoTpStateMachine(new Mock<ICanControllerAdapter>(MockBehavior.Loose).Object,
                new UdsConnectionConfig { FdFrame = false, FdBrs = false, STminMs = 10 }, TxId, RxId);

            int actual = PrivateMethodInvoker.InvokeInstance<int>(sm, "ParseStMin", (byte)0x80);

            actual.Should().Be(10, "保留值 0x80 应回退到配置默认 STmin=10ms（IsoTpStateMachine.cs:445-446）");
        }

        // ═══════════════════════════════════════════════════════════
        //  TP-BS：块大小分块发送（每 BS 帧等待一次后续 FC）
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task ISO14229_TP_BS_01_BlockSize2_With5Cf_WaitsFlowControlPerBlock()
        {
            var probe = new AdapterProbe();
            var fc = IsoTpFrameEncoder.EncodeFlowControl(FlowStatus.ContinueToSend, 2, 0, fdFrame: false).frame;
            var sm = new IsoTpStateMachine(probe.BuildMock(() => fc).Object,
                new UdsConnectionConfig { FdFrame = false, FdBrs = false }, TxId, RxId);
            var data = Enumerable.Range(0, 41).Select(i => (byte)i).ToArray(); // FF(6) + 5×CF(7)

            await sm.AsyncSend(data, CancellationToken.None);

            probe.SentFrames.Should().HaveCount(6, "1 个 FF + 5 个 CF");
            IsoTpFrameParser.Parse(probe.SentFrames[0], false, IsoTpFrameParser.SidScope.Request).IsFirstFrame.Should().BeTrue();
            probe.SentFrames.Skip(1).Select(f => IsoTpFrameParser.Parse(f, false, IsoTpFrameParser.SidScope.Request).Kind)
                .Should().OnlyContain(k => k == IsoTpFrameKind.ConsecutiveFrame);
            // 实现确实在每 BS=2 帧后等待一次后续 FC（IsoTpStateMachine.cs:247-272）：
            // 初始 FC(1) + CF1/CF2 后(1) + CF3/CF4 后(1) = 3 次流控等待
            probe.ReceiveCount.Should().Be(3, "BS=2 时应每 2 帧等待一次 FC");
        }

        // ═══════════════════════════════════════════════════════════
        //  TP-FC：流控帧 WT / OVFLW
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task ISO14229_TP_FC_01_FlowControlWait_ThrowsTransportException()
        {
            await AssertFlowControlAborts(FlowStatus.Wait, "FC.WAIT");
        }

        [Fact]
        public async Task ISO14229_TP_FC_02_FlowControlOverflow_ThrowsTransportException()
        {
            await AssertFlowControlAborts(FlowStatus.Overflow, "FC.OVFLW");
        }

        private static async Task AssertFlowControlAborts(FlowStatus status, string expectedMessage)
        {
            var probe = new AdapterProbe();
            var fc = IsoTpFrameEncoder.EncodeFlowControl(status, 0, 0, fdFrame: false).frame;
            var sm = new IsoTpStateMachine(probe.BuildMock(() => fc).Object,
                new UdsConnectionConfig { FdFrame = false, FdBrs = false }, TxId, RxId);
            var data = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };

            var act = async () => await sm.AsyncSend(data, CancellationToken.None);

            (await act.Should().ThrowAsync<UdsTransportException>()).Which.Message.Should().Contain(expectedMessage);
            probe.SentFrames.Should().ContainSingle("发送 FF 后即中止，不得发送 CF");
        }

        // ═══════════════════════════════════════════════════════════
        //  TP-NBS：FC 超时（N_Bs=75ms）
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task ISO14229_TP_NBS_01_FlowControlTimeout_ThrowsTransportException()
        {
            var sentFrames = new List<byte[]>();
            var receiveTimeouts = new List<int>();
            int receiveCount = 0;

            var mock = new Mock<ICanControllerAdapter>(MockBehavior.Loose);
            mock.Setup(a => a.AsyncSend(It.IsAny<uint>(), It.IsAny<byte[]>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask)
                .Callback<uint, byte[], bool, bool, bool, CancellationToken>((_, data, _, _, _, _) =>
                    sentFrames.Add((byte[])data.Clone()));
            mock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Callback<uint, int, CancellationToken>((_, timeoutMs, _) =>
                {
                    receiveCount++;
                    receiveTimeouts.Add(timeoutMs);
                })
                .ThrowsAsync(new TimeoutException("N_Bs 超时 (mock)"));

            var sm = new IsoTpStateMachine(mock.Object,
                new UdsConnectionConfig { FdFrame = false, FdBrs = false }, TxId, RxId);
            var data = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };

            var act = async () => await sm.AsyncSend(data, CancellationToken.None);

            (await act.Should().ThrowAsync<UdsTransportException>()).Which.Message.Should().Contain("等待 FC 超时");
            receiveCount.Should().Be(3, "初次 + 2 次重试 = 3 次 FC 等待");
            receiveTimeouts.Should().Equal(new[] { 75, 75, 75 }, "每次 FC 等待均使用 N_Bs=75ms");
            sentFrames.Should().HaveCount(3, "FF 初次发送 + 2 次重发");
        }

        // ═══════════════════════════════════════════════════════════
        //  TP-CF：接收侧 CF 序号回绕重组
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task ISO14229_TP_CF_01_SequenceNumberWrap_ReassemblesCorrectly()
        {
            // 125 字节 = FF(6) + 17 个 CF(7)，序号 1→15→0→1，覆盖完整回绕。
            byte[] fullData = Enumerable.Range(0, 125).Select(i => (byte)i).ToArray();
            var cfQueue = new Queue<byte[]>();
            int offset = 6;
            byte seq = 1;
            while (offset < fullData.Length)
            {
                int len = Math.Min(7, fullData.Length - offset);
                cfQueue.Enqueue(IsoTpFrameEncoder.EncodeConsecutiveFrame(fullData, offset, len, seq, fdFrame: false).frame);
                offset += len;
                seq = (byte)((seq + 1) & 0x0F);
            }

            var probe = new AdapterProbe();
            var sm = new IsoTpStateMachine(probe.BuildMock(() => cfQueue.Dequeue()).Object,
                new UdsConnectionConfig { FdFrame = false, FdBrs = false }, TxId, RxId);

            byte[] ff = IsoTpFrameEncoder.EncodeFirstFrame(fullData, fullData.Length, fdFrame: false).frame;
            var result = await sm.AsyncProcessResponse(ff, timeoutMs: 100, ct: CancellationToken.None);

            result.Should().Equal(fullData, "重组按位置进行，CF 序号回绕不得影响重组结果");
            probe.ReceiveCount.Should().Be(17, "125 字节需要 17 个 CF 才能覆盖 0x0F→0x00 回绕");
            probe.SentFrames.Should().ContainSingle("接收侧仅发送一次 FC 流控帧");
        }

        // ═══════════════════════════════════════════════════════════
        //  TP-LEN：PDU 超上限
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task ISO14229_TP_LEN_01_PduOver4095_ThrowsTransportException()
        {
            var sm = new IsoTpStateMachine(new Mock<ICanControllerAdapter>(MockBehavior.Loose).Object,
                new UdsConnectionConfig { FdFrame = false, FdBrs = false }, TxId, RxId);
            var data = new byte[4096];

            var act = async () => await sm.AsyncSend(data, CancellationToken.None);

            (await act.Should().ThrowAsync<UdsTransportException>())
                .Which.Message.Should().Contain("超过上限").And.Contain("4096");
        }

        // ═══════════════════════════════════════════════════════════
        //  辅助：适配器探针（捕获发送帧 + 计数接收）
        // ═══════════════════════════════════════════════════════════

        private sealed class AdapterProbe
        {
            public List<byte[]> SentFrames { get; } = new();
            public int ReceiveCount { get; private set; }
            public List<int> ReceiveTimeouts { get; } = new();

            public Mock<ICanControllerAdapter> BuildMock(Func<byte[]> receive)
            {
                var mock = new Mock<ICanControllerAdapter>(MockBehavior.Loose);
                // 接收侧已改为「先注册等待者（BeginReceive，不启动计时）→ 发送 FC → 起算 N_Cr」，
                // 桥接句柄使既有 AsyncReceive 桩继续生效。
                mock.StubDeferredReceive();
                mock.Setup(a => a.AsyncSend(It.IsAny<uint>(), It.IsAny<byte[]>(),
                        It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                    .Returns(Task.CompletedTask)
                    .Callback<uint, byte[], bool, bool, bool, CancellationToken>((_, data, _, _, _, _) =>
                        SentFrames.Add((byte[])data.Clone()));
                mock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                    .Returns((uint canId, int timeoutMs, CancellationToken ct) =>
                    {
                        ReceiveCount++;
                        ReceiveTimeouts.Add(timeoutMs);
                        return Task.FromResult(receive());
                    });
                return mock;
            }
        }
    }
}
