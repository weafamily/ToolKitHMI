using System;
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
            adapterMock.StubDeferredReceive();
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
            adapterMock.StubDeferredReceive();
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
            adapterMock.StubDeferredReceive();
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

        [Fact]
        public async Task ReceiveMultiFrame_LengthExceedsMaxPduSize_SendsOverflowFlowControlAndThrows()
        {
            // ISO 15765-2：接收缓冲不足时必须先发送 FC.OVFLW，再终止接收
            var config = new UdsConnectionConfig { FdFrame = true, FdBrs = false };
            var adapterMock = new Mock<ICanControllerAdapter>();
            var sentFrames = new List<byte[]>();
            adapterMock
                .Setup(a => a.AsyncSend(
                    It.IsAny<uint>(), It.IsAny<byte[]>(), It.IsAny<bool>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Callback<uint, byte[], bool, bool, bool, CancellationToken>(
                    (_, data, _, _, _, _) => sentFrames.Add(data))
                .Returns(Task.CompletedTask);

            var sm = new IsoTpStateMachine(adapterMock.Object, config, TxId, RxId);

            // 32 位转义 FF_DL=2,000,000 > CAN FD 上限 1MiB
            var act = () => sm.AsyncProcessResponse(
                BuildFdEscapeFirstFrameRaw(2_000_000), timeoutMs: 100, ct: CancellationToken.None);

            await act.Should().ThrowAsync<UdsTransportException>()
                .WithMessage("*FC.OVFLW*");
            sentFrames.Should().HaveCount(1, "超限时只发送一次 FC.OVFLW");
            sentFrames[0][0].Should().Be(0x32, "PCI=FlowControl(0x3) + OVFLW(0x02)");
            sentFrames[0][1].Should().Be(0x00, "OVFLW 的 BlockSize 固定 0");
            sentFrames[0][2].Should().Be(0x00, "OVFLW 的 STmin 固定 0");
        }

        [Fact]
        public async Task SendMultiFrame_FlowControlBlockSizeZero_TreatsAsUnlimited()
        {
            // ISO 15765-2：ECU 流控帧 BlockSize=0 表示后续 CF 不再需要流控，
            // 必须按无限块处理，不得回退为本地配置的 BlockSize（否则会多等 FC）。
            var config = new UdsConnectionConfig
            {
                FdFrame = false,
                FdBrs = false,
                BlockSize = 2, // 本地配置值——不得覆盖 ECU 的 BS=0
                STminMs = 0,
                N_BsTimeoutMs = 100
            };

            int receiveCalls = 0;
            var adapterMock = new Mock<ICanControllerAdapter>();
            adapterMock
                .Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() =>
                {
                    receiveCalls++;
                    return BuildFlowControlRaw(0x30, blockSize: 0);
                });

            var sent = new List<byte[]>();
            adapterMock
                .Setup(a => a.AsyncSend(
                    It.IsAny<uint>(), It.IsAny<byte[]>(), It.IsAny<bool>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Callback<uint, byte[], bool, bool, bool, CancellationToken>(
                    (_, data, _, _, _, _) => sent.Add(data))
                .Returns(Task.CompletedTask);

            var sm = new IsoTpStateMachine(adapterMock.Object, config, TxId, RxId);

            // 41 字节 = FF(6) + 5 个 CF(7)；本地 BlockSize=2 会额外等待 2 次 FC
            await sm.AsyncSend(new byte[41], CancellationToken.None);

            receiveCalls.Should().Be(1, "BS=0 表示无限块，只应在初始 FF 后等待一次 FC");
            sent.Should().HaveCount(6, "FF + 5 个 CF 应全部发送");
        }

        [Fact]
        public async Task SendMultiFrame_SubsequentFlowControl_AppliesUpdatedBlockSizeAndStmin()
        {
            // ISO 15765-2：接收方可在每个 FC 中重新指定 BS 与 STmin，发送方必须采用最新值。
            // 初始 FC：BS=2 / STmin=0；后续 FC：BS=1 / STmin=0x28(40ms)。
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
                .ReturnsAsync(() =>
                {
                    receiveCalls++;
                    return receiveCalls == 1
                        ? BuildFlowControlRaw(0x30, blockSize: 2, stMin: 0x00)
                        : BuildFlowControlRaw(0x30, blockSize: 1, stMin: 0x28);
                });
            adapterMock
                .Setup(a => a.AsyncSend(
                    It.IsAny<uint>(), It.IsAny<byte[]>(), It.IsAny<bool>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            var sm = new IsoTpStateMachine(adapterMock.Object, config, TxId, RxId);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            // 41 字节 = FF(6) + 5 个 CF；BS=2 后改为 BS=1：初始 + 3 次后续 FC 等待
            await sm.AsyncSend(new byte[41], CancellationToken.None);
            sw.Stop();

            receiveCalls.Should().Be(4, "后续 FC 的新 BS=1 必须生效（旧实现会沿用 2，只等待 3 次）");
            // 后续 STmin=40ms 在 CF3、CF4 之后各生效一次 → 至少 80ms
            sw.ElapsedMilliseconds.Should().BeGreaterThanOrEqualTo(60,
                "后续 FC 的新 STmin 必须生效（旧实现沿用 0 将不会产生延时）");
        }

        [Fact]
        public async Task SendMultiFrame_FlowControlTimeout_ClearsStaleReceiversBeforeRetry()
        {
            // FC 等待超时后残留的已取消接收器会把下一帧当作「迟到帧」丢弃，
            // 因此每次（重）等待 FC 前都必须清理待接收队列。
            var config = new UdsConnectionConfig
            {
                FdFrame = false,
                FdBrs = false,
                BlockSize = 0,
                STminMs = 0,
                N_BsTimeoutMs = 50
            };

            var order = new List<string>();
            int receiveCalls = 0;
            var adapterMock = new Mock<ICanControllerAdapter>();
            adapterMock
                .Setup(a => a.ClearPendingReceivers(It.IsAny<uint>()))
                .Callback<uint>(_ => order.Add("clear"));
            adapterMock
                .Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    order.Add("receive");
                    if (receiveCalls++ == 0)
                        throw new TimeoutException("FC 超时");
                    return Task.FromResult(BuildFlowControlRaw(0x30, blockSize: 0, stMin: 0));
                });

            int sendCount = 0;
            adapterMock
                .Setup(a => a.AsyncSend(
                    It.IsAny<uint>(), It.IsAny<byte[]>(), It.IsAny<bool>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Callback<uint, byte[], bool, bool, bool, CancellationToken>(
                    (_, _, _, _, _, _) => sendCount++)
                .Returns(Task.CompletedTask);

            var sm = new IsoTpStateMachine(adapterMock.Object, config, TxId, RxId);

            await sm.AsyncSend(new byte[13], CancellationToken.None);

            order.Should().Equal(new[] { "clear", "receive", "clear", "receive" },
                "首次等待与超时重试前都应清理残留接收器");
            sendCount.Should().Be(3, "初始 FF + FC 超时重发的 FF + 1 个 CF");
        }

        [Fact]
        public async Task SendSingleFrame_NoConfirmationWithinNAs_ThrowsTransportException()
        {
            // N_As：SF 的发送确认必须在窗口内完成；驱动迟迟不确认时应中止传输，
            // 而不是沿用驱动默认的 1000ms 发送超时。
            var config = new UdsConnectionConfig { FdFrame = false, FdBrs = false };
            var adapterMock = new Mock<ICanControllerAdapter>();
            adapterMock
                .Setup(a => a.AsyncSend(
                    It.IsAny<uint>(), It.IsAny<byte[]>(), It.IsAny<bool>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Returns((uint canId, byte[] data, bool isExtended, bool isCanFd, bool brs,
                    CancellationToken token) => Task.Delay(Timeout.Infinite, token));

            var sm = new IsoTpStateMachine(adapterMock.Object, config, TxId, RxId);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var act = () => sm.AsyncSend(new byte[] { 0x10, 0x03 }, CancellationToken.None);

            (await act.Should().ThrowAsync<UdsTransportException>())
                .Which.Message.Should().Contain("发送确认超时");
            sw.ElapsedMilliseconds.Should().BeLessThan(2000, "应使用 N_As 窗口而非驱动默认 1000ms");
        }

        [Fact]
        public async Task ReceiveMultiFrame_RegistersBeforeFlowControl_AndStartsNCrAfterFlowControlSent()
        {
            // 预注册接收者必须先于 FC 发送（消除响应早到竞态），
            // 但 N_Cr 计时必须自 FC 发送完成之后起算。
            var config = new UdsConnectionConfig
            {
                FdFrame = false,
                FdBrs = false,
                BlockSize = 0,
                STminMs = 0,
                N_CrTimeoutMs = 77
            };

            var order = new List<string>();
            int waitTimeoutMs = 0;
            var adapterMock = new Mock<ICanControllerAdapter>();
            adapterMock
                .Setup(a => a.BeginReceive(It.IsAny<uint>(), It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    order.Add("register");
                    return new RecordingReceiveHandle(
                        () =>
                        {
                            order.Add("wait");
                            return BuildClassicConsecutiveFrameRaw(seqNum: 1);
                        },
                        timeoutMs => waitTimeoutMs = timeoutMs);
                });
            adapterMock
                .Setup(a => a.AsyncSend(
                    It.IsAny<uint>(), It.IsAny<byte[]>(), It.IsAny<bool>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Callback<uint, byte[], bool, bool, bool, CancellationToken>(
                    (_, _, _, _, _, _) => order.Add("send-fc"))
                .Returns(Task.CompletedTask);

            var sm = new IsoTpStateMachine(adapterMock.Object, config, TxId, RxId);

            await sm.AsyncProcessResponse(
                BuildClassicFirstFrameRaw(TotalLen), timeoutMs: 100, ct: CancellationToken.None);

            order.Should().ContainInOrder("register", "send-fc", "wait");
            waitTimeoutMs.Should().Be(77, "N_Cr 使用配置值，并自 FC 发送完成后起算");
        }

        // ═══════════════════════════════════════════════════════════
        //  扩展寻址（N_TA）
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task SendSingleFrame_ExtendedAddressing_PrependsNta()
        {
            var config = new UdsConnectionConfig
            {
                FdFrame = false,
                FdBrs = false,
                AddressingMode = nameof(UdsAddressingMode.Extended),
                AddressExtension = 0xDA
            };

            var sent = new List<byte[]>();
            var adapterMock = new Mock<ICanControllerAdapter>();
            adapterMock
                .Setup(a => a.AsyncSend(
                    It.IsAny<uint>(), It.IsAny<byte[]>(), It.IsAny<bool>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Callback<uint, byte[], bool, bool, bool, CancellationToken>(
                    (_, data, _, _, _, _) => sent.Add(data))
                .Returns(Task.CompletedTask);

            var sm = new IsoTpStateMachine(adapterMock.Object, config, TxId, RxId);
            await sm.AsyncSend(new byte[] { 0x22, 0xF1, 0x90 }, CancellationToken.None);

            sent.Should().ContainSingle();
            sent[0].Should().Equal(new byte[] { 0xDA, 0x03, 0x22, 0xF1, 0x90 },
                "扩展寻址单帧：N_TA + PCI + 数据");
        }

        [Fact]
        public async Task Send_ExtendedAddressing_SevenBytes_UsesMultiFrame()
        {
            // 经典 CAN 扩展寻址 SF 上限为 6 字节，7 字节请求必须走多帧
            var config = new UdsConnectionConfig
            {
                FdFrame = false,
                FdBrs = false,
                AddressingMode = nameof(UdsAddressingMode.Extended),
                AddressExtension = 0xDA,
                BlockSize = 0,
                STminMs = 0,
                N_BsTimeoutMs = 100
            };

            var sent = new List<byte[]>();
            var adapterMock = new Mock<ICanControllerAdapter>();
            adapterMock
                .Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new byte[] { 0xDA, 0x30, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });
            adapterMock
                .Setup(a => a.AsyncSend(
                    It.IsAny<uint>(), It.IsAny<byte[]>(), It.IsAny<bool>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Callback<uint, byte[], bool, bool, bool, CancellationToken>(
                    (_, data, _, _, _, _) => sent.Add(data))
                .Returns(Task.CompletedTask);

            var sm = new IsoTpStateMachine(adapterMock.Object, config, TxId, RxId);
            await sm.AsyncSend(new byte[] { 0x2E, 0xF1, 0x90, 0x01, 0x02, 0x03, 0x04 },
                CancellationToken.None);

            sent.Should().HaveCount(2, "7 字节 = FF + 1 个 CF");
            sent[0].Should().StartWith(new byte[] { 0xDA, 0x10, 0x07 },
                "FF：N_TA + PCI + FF_DL=7");
            sent[1].Should().StartWith(new byte[] { 0xDA, 0x21 },
                "CF：N_TA + PCI(SN=1)");
        }

        [Fact]
        public async Task ReceiveMultiFrame_ExtendedAddressing_SendsNtaFlowControlAndParsesNta()
        {
            var config = new UdsConnectionConfig
            {
                FdFrame = false,
                FdBrs = false,
                AddressingMode = nameof(UdsAddressingMode.Extended),
                AddressExtension = 0xDA,
                BlockSize = 0,
                STminMs = 0,
                N_CrTimeoutMs = 100
            };

            var sentFrames = new List<byte[]>();
            var adapterMock = new Mock<ICanControllerAdapter>();
            adapterMock
                .Setup(a => a.BeginReceive(It.IsAny<uint>(), It.IsAny<CancellationToken>()))
                .Returns(new RecordingReceiveHandle(
                    () => new byte[] { 0xDA, 0x21, 0xB1, 0xB2, 0xB3, 0xB4, 0xB5, 0xB6 },
                    _ => { }));
            adapterMock
                .Setup(a => a.AsyncSend(
                    It.IsAny<uint>(), It.IsAny<byte[]>(), It.IsAny<bool>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Callback<uint, byte[], bool, bool, bool, CancellationToken>(
                    (_, data, _, _, _, _) => sentFrames.Add(data))
                .Returns(Task.CompletedTask);

            // FF：N_TA + PCI + FF_DL(11) + 5 字节净荷；CF 携带剩余 6 字节
            var ffRaw = new byte[] { 0xDA, 0x10, 0x0B, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4 };
            var sm = new IsoTpStateMachine(adapterMock.Object, config, TxId, RxId);
            var result = await sm.AsyncProcessResponse(ffRaw, timeoutMs: 100, ct: CancellationToken.None);

            result.Should().HaveCount(11);
            sentFrames.Should().ContainSingle("接收多帧只需发送一次 FC");
            sentFrames[0].Should().StartWith(new byte[] { 0xDA, 0x30 }, "FC 必须携带 N_TA");
        }

        [Fact]
        public async Task ProcessResponse_ExtendedAddressing_MismatchedNta_Throws()
        {
            var config = new UdsConnectionConfig
            {
                FdFrame = false,
                FdBrs = false,
                AddressingMode = nameof(UdsAddressingMode.Extended),
                AddressExtension = 0xDA
            };

            var sm = new IsoTpStateMachine(
                new Mock<ICanControllerAdapter>(MockBehavior.Loose).Object, config, TxId, RxId);

            var act = () => sm.AsyncProcessResponse(
                new byte[] { 0xDB, 0x03, 0x62, 0xF1, 0x90, 0x00, 0x00, 0x00 },
                timeoutMs: 100, ct: CancellationToken.None);

            await act.Should().ThrowAsync<UdsTransportException>(
                "地址不匹配的帧不能被当作本连接的响应");
        }

        // ═══════════════════════════════════════════════════════════
        //  辅助方法
        //═══════════════════════════════════════════════════════════

        /// <summary>构造 CAN FD 32 位转义首帧（64 字节），FF_DL 位于 byte2-5。</summary>
        private static byte[] BuildFdEscapeFirstFrameRaw(int totalLen)
        {
            var raw = new byte[64];
            raw[0] = 0x10;
            raw[1] = 0x00;
            raw[2] = (byte)(totalLen >> 24);
            raw[3] = (byte)(totalLen >> 16);
            raw[4] = (byte)(totalLen >> 8);
            raw[5] = (byte)totalLen;
            for (int i = 6; i < raw.Length; i++)
                raw[i] = (byte)(0xC0 + i);
            return raw;
        }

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
            adapterMock.StubDeferredReceive();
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

        /// <summary>记录等待时序的接收句柄：注册与等待分别回调，用于断言 N_Cr 计时起点。</summary>
        private sealed class RecordingReceiveHandle : ICanReceiveHandle
        {
            private readonly Func<byte[]> _onWait;
            private readonly Action<int> _recordTimeout;

            public RecordingReceiveHandle(Func<byte[]> onWait, Action<int> recordTimeout)
            {
                _onWait = onWait;
                _recordTimeout = recordTimeout;
            }

            public Task<byte[]> AsyncWait(int timeoutMs, CancellationToken ct = default)
            {
                _recordTimeout(timeoutMs);
                return Task.FromResult(_onWait());
            }

            public void Dispose()
            {
            }
        }
    }
}
