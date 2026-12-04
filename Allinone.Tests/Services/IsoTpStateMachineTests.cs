using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Core;
using Allinone.Services.Uds.Abstractions;
using Xunit;
using Allinone.Services.Uds.Common;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// ISO-TP 状态机测试 — 覆盖接收多帧时发送 FC 流控帧的 BlockSize/STmin 参数
    /// 是否来自 <see cref="UdsConnectionConfig"/> 配置值。
    /// </summary>
    public class IsoTpStateMachineTests
    {
        // 经典 CAN 多帧：FF 携带 6 字节数据 + 一次 CF 携带 7 字节 = 13 字节总长度，
        // 保证一次 CF 即可完成重组，避免额外 AsyncReceive 调用。
        private const int TotalLen = 13;
        private const uint TxId = 0x725;
        private const uint RxId = 0x7A5;

        [Theory]
        [InlineData(0, 10)]  // 默认值等价
        [InlineData(8, 20)]  // 自定义 BlockSize + STmin
        [InlineData(0, 0)]   // STmin = 0（无间隔）
        [InlineData(16, 5)]  // 两者均为非默认
        public async Task ReceiveMultiFrame_SendsFlowControl_WithConfiguredBlockSizeAndStMin(
            int blockSize, int stMinMs)
        {
            // Arrange
            var config = new UdsConnectionConfig
            {
                FdFrame = false,
                FdBrs = false,
                BlockSize = blockSize,
                STminMs = stMinMs
            };

            var (adapterMock, capture) = BuildAdapterMock();
            var sm = new IsoTpStateMachine(adapterMock.Object, config, TxId, RxId);

            // Act
            var result = await sm.AsyncProcessResponse(
                BuildClassicFirstFrameRaw(TotalLen), timeoutMs: 100, ct: CancellationToken.None);

            // Assert
            capture.CallCount.Should().Be(1, "接收多帧只应发送一次 FC 流控帧");
            capture.Fc.Should().NotBeNull();

            var fc = capture.Fc!;
            fc.Length.Should().Be(8, "FC 帧必须为 8 字节经典 CAN 帧");
            fc[0].Should().Be(0x30, "PCI=FlowControl(0x3) + ContinueToSend(0x0)");
            fc[1].Should().Be((byte)blockSize, "FC.BlockSize 应来自配置值");
            fc[2].Should().Be((byte)stMinMs, "FC.STmin 应来自配置值");

            capture.IsCanFd.Should().BeFalse("FC 帧必须以经典 CAN 格式发送");
            result.Length.Should().Be(TotalLen, "多帧重组应返回完整响应");
        }

        [Fact]
        public async Task ReceiveMultiFrame_DefaultConfig_UsesDefaultBlockSizeAndStMin()
        {
            // Arrange：不显式设置 BlockSize/STminMs，验证使用 UdsConnectionConfig 默认值（0/10）
            var config = new UdsConnectionConfig { FdFrame = false, FdBrs = false };
            var (adapterMock, capture) = BuildAdapterMock();
            var sm = new IsoTpStateMachine(adapterMock.Object, config, TxId, RxId);

            // Act
            await sm.AsyncProcessResponse(
                BuildClassicFirstFrameRaw(TotalLen), timeoutMs: 100, ct: CancellationToken.None);

            // Assert
            var fc = capture.Fc!;
            fc[1].Should().Be(0x00, "默认 BlockSize = 0");
            fc[2].Should().Be(0x0A, "默认 STmin = 10ms");
        }

        [Fact]
        public async Task ReceiveMultiFrame_FdFrame_StillSends8ByteClassicFlowControl()
        {
            // Arrange：CAN FD 模式下，FC 帧仍固定 8 字节经典 CAN 且不带 FD/BRS 标志
            var config = new UdsConnectionConfig
            {
                FdFrame = true,
                FdBrs = true,
                BlockSize = 8,
                STminMs = 20
            };

            var (adapterMock, capture) = BuildAdapterMock();
            var sm = new IsoTpStateMachine(adapterMock.Object, config, TxId, RxId);

            // Act
            await sm.AsyncProcessResponse(
                BuildClassicFirstFrameRaw(TotalLen), timeoutMs: 100, ct: CancellationToken.None);

            // Assert
            var fc = capture.Fc!;
            fc.Length.Should().Be(8, "CAN FD 模式下 FC 帧仍应为 8 字节经典 CAN 帧");
            fc[1].Should().Be(0x08, "FC.BlockSize 应来自配置值");
            fc[2].Should().Be(0x14, "FC.STmin 应来自配置值（20ms）");
            capture.IsCanFd.Should().BeFalse("FC 帧不能带 CAN FD 标志");
        }

        [Fact]
        public async Task ProcessResponseAsync_UnexpectedFrame_ThrowsTransportException()
        {
            // P1-11 ④：孤立 CF 帧（无前置 FF）属于非预期帧——
            // 旧实现把原始帧当响应返回（假响应）；新实现抛传输异常由重试逻辑处理
            var config = new UdsConnectionConfig { FdFrame = false, FdBrs = false };
            var adapterMock = new Mock<ICanControllerAdapter>(MockBehavior.Loose);
            var sm = new IsoTpStateMachine(adapterMock.Object, config, TxId, RxId);

            var act = () => sm.AsyncProcessResponse(
                BuildClassicConsecutiveFrameRaw(seqNum: 1), timeoutMs: 100, ct: CancellationToken.None);
            await act.Should().ThrowAsync<UdsTransportException>();
        }

        [Fact]
        public async Task SendMultiFrame_FlowControlWait_IsRetriedUntilContinueToSend()
        {
            // P0-3：FC.WAIT 是正常流控，不能直接失败；每个 WAIT 重新开 N_Bs 窗口。
            var config = new UdsConnectionConfig
            {
                FdFrame = false,
                FdBrs = false,
                BlockSize = 0,
                STminMs = 0,
                N_BsTimeoutMs = 100
            };

            int receiveCalls = 0;
            var adapterMock = new Mock<ICanControllerAdapter>();
            adapterMock
                .Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => receiveCalls++ == 0
                    ? BuildFlowControlRaw(0x31) // WAIT
                    : BuildFlowControlRaw(0x30)); // CTS

            var sent = new List<byte[]>();
            adapterMock
                .Setup(a => a.AsyncSend(
                    It.IsAny<uint>(), It.IsAny<byte[]>(), It.IsAny<bool>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Callback<uint, byte[], bool, bool, bool, CancellationToken>(
                    (_, data, _, _, _, _) => sent.Add(data))
                .Returns(Task.CompletedTask);

            var sm = new IsoTpStateMachine(adapterMock.Object, config, TxId, RxId);

            await sm.AsyncSend(new byte[20], CancellationToken.None);

            receiveCalls.Should().Be(2, "应先收到 WAIT，再收到 CTS");
            sent.Should().HaveCount(3, "20 字节 = FF + 2 个 CF，FF 不能因 WAIT 被重发");
            sent[0][0].Should().Be(0x10, "首帧 PCI");
        }

        [Fact]
        public async Task ReceiveMultiFrame_WrongSequenceNumber_AbortsAndClearsPendingReceivers()
        {
            // P0-4：CF 序号错误必须立即中止，不能把错误帧拼进响应。
            var config = new UdsConnectionConfig { FdFrame = false, FdBrs = false };
            var adapterMock = new Mock<ICanControllerAdapter>();
            adapterMock
                .Setup(a => a.AsyncSend(
                    It.IsAny<uint>(), It.IsAny<byte[]>(), It.IsAny<bool>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);
            adapterMock
                .Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(BuildClassicConsecutiveFrameRaw(seqNum: 2)); // 期望 1

            var sm = new IsoTpStateMachine(adapterMock.Object, config, TxId, RxId);

            var act = () => sm.AsyncProcessResponse(
                BuildClassicFirstFrameRaw(TotalLen), timeoutMs: 100, ct: CancellationToken.None);

            (await act.Should().ThrowAsync<UdsTransportException>())
                .WithMessage("*序列号*");
            adapterMock.Verify(
                a => a.ClearPendingReceivers(RxId), Times.AtLeastOnce,
                "中止后必须清掉预注册的接收器，避免污染下一次请求");
        }

        [Fact]
        public async Task ReceiveMultiFrame_UsesConfiguredNCrTimeoutForConsecutiveFrames()
        {
            // N_Cr（相邻 CF 等待）必须来自连接配置并按帧重新计时，
            // 不能沿用调用方的 P2* 响应超时。
            var config = new UdsConnectionConfig
            {
                FdFrame = false,
                FdBrs = false,
                BlockSize = 0,
                STminMs = 0,
                N_CrTimeoutMs = 123
            };

            var timeouts = new List<int>();
            var adapterMock = new Mock<ICanControllerAdapter>();
            adapterMock
                .Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Callback<uint, int, CancellationToken>((_, timeout, _) => timeouts.Add(timeout))
                .ReturnsAsync(BuildClassicConsecutiveFrameRaw(seqNum: 1));
            adapterMock
                .Setup(a => a.AsyncSend(
                    It.IsAny<uint>(), It.IsAny<byte[]>(), It.IsAny<bool>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            var sm = new IsoTpStateMachine(adapterMock.Object, config, TxId, RxId);

            await sm.AsyncProcessResponse(
                BuildClassicFirstFrameRaw(TotalLen), timeoutMs: 9999, ct: CancellationToken.None);

            timeouts.Should().NotBeEmpty();
            timeouts.Should().OnlyContain(t => t == 123,
                "CF 等待必须使用配置的 N_Cr 值（每帧重新起算），而不是 P2* 超时");
        }

        [Fact]
        public async Task ReceiveMultiFrame_BlockSize_ResendsFlowControlAtBlockBoundary()
        {
            // P0-5：接收方向必须按 BlockSize 续发 FC，否则 ECU 发完一块就停住。
            var config = new UdsConnectionConfig
            {
                FdFrame = false,
                FdBrs = false,
                BlockSize = 1,
                STminMs = 0,
                N_CrTimeoutMs = 100
            };

            int receiveCalls = 0;
            var adapterMock = new Mock<ICanControllerAdapter>();
            adapterMock
                .Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => receiveCalls++ == 0
                    ? BuildClassicConsecutiveFrameRaw(seqNum: 1)
                    : BuildClassicConsecutiveFrameRaw(seqNum: 2));

            var sentFrames = new List<byte[]>();
            adapterMock
                .Setup(a => a.AsyncSend(
                    It.IsAny<uint>(), It.IsAny<byte[]>(), It.IsAny<bool>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Callback<uint, byte[], bool, bool, bool, CancellationToken>(
                    (_, data, _, _, _, _) => sentFrames.Add(data))
                .Returns(Task.CompletedTask);

            var sm = new IsoTpStateMachine(adapterMock.Object, config, TxId, RxId);

            // 14 字节 = FF(6) + CF1(7) + CF2(1)，BlockSize=1 需要 2 次 FC
            var result = await sm.AsyncProcessResponse(
                BuildClassicFirstFrameRaw(14), timeoutMs: 100, ct: CancellationToken.None);

            result.Should().HaveCount(14);
            sentFrames.Should().HaveCount(2, "初始 FC + 块边界 FC");
            sentFrames[0][0].Should().Be(0x30);
            sentFrames[1][0].Should().Be(0x30);
            sentFrames[1][1].Should().Be(0x01, "续发 FC 的 BlockSize 应保持配置值");
        }

        // ═══════════════════════════════════════════════════════════
        //  辅助方法
        //═══════════════════════════════════════════════════════════

        private static byte[] BuildFlowControlRaw(byte pci, byte blockSize = 0, byte stMin = 0)
        {
            var raw = new byte[8];
            raw[0] = pci;
            raw[1] = blockSize;
            raw[2] = stMin;
            return raw;
        }

        /// <summary>构造经典 CAN 首帧（8 字节），携带 totalLen 指定的多帧总长度。</summary>
        private static byte[] BuildClassicFirstFrameRaw(int totalLen)
        {
            var raw = new byte[8];
            raw[0] = (byte)(0x10 | ((totalLen >> 8) & 0x0F)); // PCI=FirstFrame + lenHi
            raw[1] = (byte)(totalLen & 0xFF);                 // lenLo
            for (int i = 2; i < 8; i++)
                raw[i] = (byte)(0xA0 + i);
            return raw;
        }

        /// <summary>构造经典 CAN 连续帧（8 字节），携带 7 字节数据。</summary>
        private static byte[] BuildClassicConsecutiveFrameRaw(byte seqNum)
        {
            var raw = new byte[8];
            raw[0] = (byte)(0x20 | (seqNum & 0x0F)); // PCI=ConsecutiveFrame + seq
            for (int i = 1; i < 8; i++)
                raw[i] = (byte)(0xB0 + i);
            return raw;
        }

        /// <summary>
        /// 构造 mock 适配器：AsyncReceive 返回一个 CF 帧，AsyncSend 捕获发送的 FC 帧参数。
        /// 捕获结果放入引用类型 <see cref="FlowControlCapture"/>，避免闭包值类型陷阱。
        /// </summary>
        private static (Mock<ICanControllerAdapter> AdapterMock, FlowControlCapture Capture) BuildAdapterMock()
        {
            var cfRaw = BuildClassicConsecutiveFrameRaw(seqNum: 1);
            var capture = new FlowControlCapture();

            var adapterMock = new Mock<ICanControllerAdapter>();
            adapterMock
                .Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(cfRaw);

            adapterMock
                .Setup(a => a.AsyncSend(
                    It.IsAny<uint>(),
                    It.IsAny<byte[]>(),
                    It.IsAny<bool>(),
                    It.IsAny<bool>(),
                    It.IsAny<bool>(),
                    It.IsAny<CancellationToken>()))
                .Callback<uint, byte[], bool, bool, bool, CancellationToken>(
                    (canId, data, isExtended, isCanFd, bitRateSwitch, ct) =>
                    {
                        capture.Fc = data;
                        capture.IsCanFd = isCanFd;
                        capture.CallCount++;
                    })
                .Returns(Task.CompletedTask);

            return (adapterMock, capture);
        }

        private sealed class FlowControlCapture
        {
            public byte[]? Fc { get; set; }
            public bool IsCanFd { get; set; }
            public int CallCount { get; set; }
        }
    }
}
