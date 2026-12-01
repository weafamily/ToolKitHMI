using System;
using System.Linq;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.J1939;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// J1939 传输协议（BAM / RTS-CTS）多帧重组：完整性、序号、超时、中止与并发会话。
    /// </summary>
    public class J1939TransportReassemblerTests
    {
        [Fact]
        public void Bam_ReassemblesTwentyBytesFromThreePackets()
        {
            var reassembler = new J1939TransportReassembler();
            byte[] payload = Enumerable.Range(1, 20).Select(i => (byte)i).ToArray();

            reassembler.TryProcess(Cm(0, 0x00, 0xFF, 0x20, 20, 3, 0xFEF1), out _).Should().BeTrue();
            reassembler.TryProcess(Dt(0, 0x00, 0xFF, 1, payload[..7]), out var first).Should().BeTrue();
            reassembler.TryProcess(Dt(0, 0x00, 0xFF, 2, payload[7..14]), out var second).Should().BeTrue();
            reassembler.TryProcess(Dt(0, 0x00, 0xFF, 3, payload[14..20]), out var completed).Should().BeTrue();

            first.Should().BeNull();
            second.Should().BeNull();
            completed.Should().NotBeNull();
            completed!.Pgn.Should().Be(0xFEF1);
            completed.SourceAddress.Should().Be(0x00);
            completed.DestinationAddress.Should().Be(0xFF);
            completed.IsBroadcast.Should().BeTrue();
            completed.Channel.Should().Be(0);
            completed.Data.Should().Equal(payload);
            completed.Length.Should().Be(20);

            reassembler.CompletedCount.Should().Be(1);
            reassembler.AbortedCount.Should().Be(0);
            reassembler.ActiveSessionCount.Should().Be(0);
        }

        [Fact]
        public void RtsCts_AssembledByObservedDataPackets()
        {
            var reassembler = new J1939TransportReassembler();
            byte[] payload = Enumerable.Repeat((byte)0xA5, 12).ToArray();

            reassembler.TryProcess(Cm(0, 0x11, 0x22, 0x10, 12, 2, 0xD000), out _);
            reassembler.TryProcess(Dt(0, 0x11, 0x22, 1, payload[..7]), out _);
            reassembler.TryProcess(Dt(0, 0x11, 0x22, 2, payload[7..12]), out var completed).Should().BeTrue();

            completed.Should().NotBeNull();
            completed!.Pgn.Should().Be(0xD000);
            completed.SourceAddress.Should().Be(0x11);
            completed.DestinationAddress.Should().Be(0x22);
            completed.IsBroadcast.Should().BeFalse();
            completed.Data.Should().Equal(payload);
        }

        [Fact]
        public void SequenceGap_AbortsWholeMessage()
        {
            var reassembler = new J1939TransportReassembler();

            reassembler.TryProcess(Cm(0, 0x01, 0xFF, 0x20, 21, 3, 0xFEF1), out _);
            reassembler.TryProcess(Dt(0, 0x01, 0xFF, 1, new byte[7]), out _);
            reassembler.TryProcess(Dt(0, 0x01, 0xFF, 3, new byte[7]), out var completed);

            completed.Should().BeNull();
            reassembler.CompletedCount.Should().Be(0);
            reassembler.AbortedCount.Should().Be(1);
            reassembler.ActiveSessionCount.Should().Be(0);
        }

        [Fact]
        public void DuplicatePacket_IsIgnoredWithoutAborting()
        {
            var reassembler = new J1939TransportReassembler();
            byte[] payload = Enumerable.Range(1, 14).Select(i => (byte)i).ToArray();

            reassembler.TryProcess(Cm(0, 0x02, 0xFF, 0x20, 14, 2, 0xFEF1), out _);
            reassembler.TryProcess(Dt(0, 0x02, 0xFF, 1, payload[..7]), out _);
            reassembler.TryProcess(Dt(0, 0x02, 0xFF, 1, payload[..7]), out _);
            reassembler.TryProcess(Dt(0, 0x02, 0xFF, 2, payload[7..14]), out var completed);

            completed.Should().NotBeNull();
            completed!.Data.Should().Equal(payload);
            reassembler.AbortedCount.Should().Be(0);
        }

        [Fact]
        public void Timeout_DropsInactiveSession()
        {
            var reassembler = new J1939TransportReassembler();
            const long start = 1_000_000;

            reassembler.TryProcess(Cm(0, 0x03, 0xFF, 0x20, 21, 3, 0xFEF1, start), out _);
            reassembler.TryProcess(Dt(0, 0x03, 0xFF, 1, new byte[7], start + 1_000), out _);

            // 超过 2.5 秒后到达：会话先被清理，后续 DT 不再被识别
            bool consumed = reassembler.TryProcess(
                Dt(0, 0x03, 0xFF, 2, new byte[7], start + 3_000_000), out var completed);

            consumed.Should().BeFalse();
            completed.Should().BeNull();
            reassembler.CompletedCount.Should().Be(0);
            reassembler.AbortedCount.Should().Be(1);
            reassembler.ActiveSessionCount.Should().Be(0);
        }

        [Fact]
        public void ExplicitAbort_RemovesSession()
        {
            var reassembler = new J1939TransportReassembler();

            reassembler.TryProcess(Cm(0, 0x04, 0xFF, 0x20, 21, 3, 0xFEF1), out _);
            reassembler.ActiveSessionCount.Should().Be(1);

            reassembler.TryProcess(Cm(0, 0x04, 0xFF, 0xFF, 21, 3, 0xFEF1), out _);

            reassembler.ActiveSessionCount.Should().Be(0);
            reassembler.AbortedCount.Should().Be(1);
        }

        [Fact]
        public void LastPacketMayCarryFewerThanSevenBytes()
        {
            var reassembler = new J1939TransportReassembler();
            byte[] payload = Enumerable.Range(10, 10).Select(i => (byte)i).ToArray();

            reassembler.TryProcess(Cm(0, 0x05, 0xFF, 0x20, 10, 2, 0xFEF1), out _);
            reassembler.TryProcess(Dt(0, 0x05, 0xFF, 1, payload[..7]), out _);
            reassembler.TryProcess(Dt(0, 0x05, 0xFF, 2, payload[7..10]), out var completed);

            completed.Should().NotBeNull();
            completed!.Data.Should().Equal(payload);
        }

        [Fact]
        public void ConcurrentSessionsOnDifferentChannels_AreIndependent()
        {
            var reassembler = new J1939TransportReassembler();
            byte[] payloadA = Enumerable.Repeat((byte)0x11, 7).ToArray();
            byte[] payloadB = Enumerable.Repeat((byte)0x22, 7).ToArray();

            reassembler.TryProcess(Cm(0, 0x10, 0xFF, 0x20, 7, 1, 0xFEF1), out _);
            reassembler.TryProcess(Cm(1, 0x10, 0xFF, 0x20, 7, 1, 0xFEF2), out _);

            reassembler.TryProcess(Dt(0, 0x10, 0xFF, 1, payloadA), out var messageA).Should().BeTrue();
            reassembler.TryProcess(Dt(1, 0x10, 0xFF, 1, payloadB), out var messageB).Should().BeTrue();

            messageA!.Pgn.Should().Be(0xFEF1);
            messageA.Channel.Should().Be(0);
            messageA.Data.Should().Equal(payloadA);

            messageB!.Pgn.Should().Be(0xFEF2);
            messageB.Channel.Should().Be(1);
            messageB.Data.Should().Equal(payloadB);

            reassembler.CompletedCount.Should().Be(2);
        }

        [Fact]
        public void NonTransportFrames_AreNotConsumed()
        {
            var reassembler = new J1939TransportReassembler();

            var standard = new CanMessage(0, 0, 0x123, new byte[] { 0x01 }, CanDirectionType.Rx);
            var pdu2 = new CanMessage(0, 0, BuildId(6, 0xFE, 0xF1, 0x00),
                new byte[] { 0x01 }, CanDirectionType.Rx, isExtended: true);
            var shortCm = new CanMessage(0, 0, BuildId(6, 0xEC, 0xFF, 0x00),
                new byte[7], CanDirectionType.Rx, isExtended: true);

            reassembler.TryProcess(standard, out _).Should().BeFalse();
            reassembler.TryProcess(pdu2, out _).Should().BeFalse();
            reassembler.TryProcess(shortCm, out _).Should().BeFalse();
        }

        [Fact]
        public void OversizedDeclaration_IsIgnored()
        {
            var reassembler = new J1939TransportReassembler();

            reassembler.TryProcess(Cm(0, 0x06, 0xFF, 0x20, 2000, 255, 0xFEF1), out _).Should().BeTrue();

            reassembler.ActiveSessionCount.Should().Be(0);
            reassembler.CompletedCount.Should().Be(0);
        }

        [Fact]
        public void Reset_ClearsSessionsAndCounters()
        {
            var reassembler = new J1939TransportReassembler();

            reassembler.TryProcess(Cm(0, 0x07, 0xFF, 0x20, 21, 3, 0xFEF1), out _);
            reassembler.ActiveSessionCount.Should().Be(1);

            reassembler.Reset();

            reassembler.ActiveSessionCount.Should().Be(0);
            reassembler.CompletedCount.Should().Be(0);
            reassembler.AbortedCount.Should().Be(0);
        }

        [Fact]
        public void Bam_MaximumLength1785Bytes_ReassemblesAcross255Packets()
        {
            var reassembler = new J1939TransportReassembler();
            byte[] payload = Enumerable.Range(0, J1939TransportReassembler.MaxMessageLength)
                .Select(i => (byte)(i * 13 + 7))
                .ToArray();

            reassembler.TryProcess(Cm(0, 0x30, 0xFF, 0x20, payload.Length, 255, 0xFEF1), out _);

            J1939Message? completed = null;
            for (int sequence = 1; sequence <= 255; sequence++)
            {
                byte[] packet = payload.AsSpan((sequence - 1) * 7, 7).ToArray();
                reassembler.TryProcess(
                    Dt(0, 0x30, 0xFF, (byte)sequence, packet, sequence * 1_000L), out completed);
            }

            completed.Should().NotBeNull();
            completed!.Data.Should().Equal(payload);
            completed.Length.Should().Be(J1939TransportReassembler.MaxMessageLength);
            reassembler.CompletedCount.Should().Be(1);
            reassembler.ActiveSessionCount.Should().Be(0);
        }

        [Fact]
        public void FirstPacketOutOfSequence_AbortsMessage()
        {
            var reassembler = new J1939TransportReassembler();

            reassembler.TryProcess(Cm(0, 0x31, 0xFF, 0x20, 21, 3, 0xFEF1), out _);
            reassembler.TryProcess(Dt(0, 0x31, 0xFF, 2, new byte[7]), out var completed);

            completed.Should().BeNull();
            reassembler.AbortedCount.Should().Be(1);
            reassembler.ActiveSessionCount.Should().Be(0);
        }

        [Fact]
        public void LatePacketBelowExpected_IsIgnoredAndSessionContinues()
        {
            var reassembler = new J1939TransportReassembler();
            byte[] payload = Enumerable.Range(1, 21).Select(i => (byte)i).ToArray();

            reassembler.TryProcess(Cm(0, 0x32, 0xFF, 0x20, 21, 3, 0xFEF1), out _);
            reassembler.TryProcess(Dt(0, 0x32, 0xFF, 1, payload[..7]), out _);
            reassembler.TryProcess(Dt(0, 0x32, 0xFF, 2, payload[7..14]), out _);

            // 迟到/重复的 seq=1 应被忽略，不推进也不中止
            reassembler.TryProcess(Dt(0, 0x32, 0xFF, 1, payload[..7]), out _);
            reassembler.TryProcess(Dt(0, 0x32, 0xFF, 3, payload[14..21]), out var completed);

            completed.Should().NotBeNull();
            completed!.Data.Should().Equal(payload);
            reassembler.AbortedCount.Should().Be(0);
        }

        [Fact]
        public void AbortFromReceiverDirection_RemovesSenderSession()
        {
            var reassembler = new J1939TransportReassembler();

            // 发送方 0x10 → 接收方 0x20 建立 RTS 会话
            reassembler.TryProcess(Cm(0, 0x10, 0x20, 0x10, 21, 3, 0xD000), out _);
            reassembler.ActiveSessionCount.Should().Be(1);

            // 接收方反向发送 Abort（SA=0x20, DA=0x10）
            reassembler.TryProcess(Cm(0, 0x20, 0x10, 0xFF, 21, 3, 0xD000), out _);

            reassembler.ActiveSessionCount.Should().Be(0);
            reassembler.AbortedCount.Should().Be(1);
        }

        [Fact]
        public void CtsFromReceiverDirection_RefreshesSessionBeforeTimeout()
        {
            var reassembler = new J1939TransportReassembler();
            const long start = 1_000_000;
            byte[] payload = Enumerable.Range(1, 14).Select(i => (byte)i).ToArray();

            reassembler.TryProcess(Cm(0, 0x11, 0x22, 0x10, 14, 2, 0xD000, start), out _);
            reassembler.TryProcess(Dt(0, 0x11, 0x22, 1, payload[..7], start + 1_000), out _);

            // 接收方反向 CTS：距首包 2 秒（未超时），刷新会话活跃时间
            reassembler.TryProcess(Cm(0, 0x22, 0x11, 0x11, 14, 1, 0xD000, start + 2_000_000), out _);

            // 距首包已 3 秒，但距 CTS 仅 1 秒，会话应仍然有效
            reassembler.TryProcess(Dt(0, 0x11, 0x22, 2, payload[7..14], start + 3_000_000), out var completed);

            completed.Should().NotBeNull();
            completed!.Data.Should().Equal(payload);
            reassembler.AbortedCount.Should().Be(0);
        }

        [Fact]
        public void BamWithAddressedDestination_IsIgnored()
        {
            var reassembler = new J1939TransportReassembler();

            // BAM 控制字但目标为 0x22（非广播），应消费但不建会话
            reassembler.TryProcess(Cm(0, 0x40, 0x22, 0x20, 14, 2, 0xFEF1), out _).Should().BeTrue();

            reassembler.ActiveSessionCount.Should().Be(0);
            reassembler.CompletedCount.Should().Be(0);
        }

        [Fact]
        public void DeclaredPacketCountTooSmall_IsIgnored()
        {
            var reassembler = new J1939TransportReassembler();

            // 20 字节至少需要 3 包，声明 2 包属于非法
            reassembler.TryProcess(Cm(0, 0x41, 0xFF, 0x20, 20, 2, 0xFEF1), out _).Should().BeTrue();

            reassembler.ActiveSessionCount.Should().Be(0);
        }

        [Fact]
        public void NewBamSession_ReplacesPreviousAndCountsAbort()
        {
            var reassembler = new J1939TransportReassembler();
            byte[] payload = Enumerable.Range(1, 7).Select(i => (byte)i).ToArray();

            reassembler.TryProcess(Cm(0, 0x42, 0xFF, 0x20, 14, 2, 0xFEF1), out _);
            reassembler.TryProcess(Cm(0, 0x42, 0xFF, 0x20, 7, 1, 0xFEF2), out _);

            reassembler.AbortedCount.Should().Be(1);

            reassembler.TryProcess(Dt(0, 0x42, 0xFF, 1, payload), out var completed);

            completed.Should().NotBeNull();
            completed!.Pgn.Should().Be(0xFEF2);
            completed.Data.Should().Equal(payload);
        }

        [Fact]
        public void DataTransferWithoutConnectionManagement_IsNotConsumed()
        {
            var reassembler = new J1939TransportReassembler();

            reassembler.TryProcess(Dt(0, 0x50, 0xFF, 1, new byte[7]), out var completed).Should().BeFalse();

            completed.Should().BeNull();
            reassembler.ActiveSessionCount.Should().Be(0);
        }

        [Fact]
        public void SessionsFromDifferentSources_AreIndependent()
        {
            var reassembler = new J1939TransportReassembler();
            byte[] payloadA = Enumerable.Repeat((byte)0xA1, 7).ToArray();
            byte[] payloadB = Enumerable.Repeat((byte)0xB2, 7).ToArray();

            reassembler.TryProcess(Cm(0, 0x60, 0xFF, 0x20, 7, 1, 0xFEF1), out _);
            reassembler.TryProcess(Cm(0, 0x61, 0xFF, 0x20, 7, 1, 0xFEF2), out _);

            reassembler.TryProcess(Dt(0, 0x60, 0xFF, 1, payloadA), out var messageA);
            reassembler.TryProcess(Dt(0, 0x61, 0xFF, 1, payloadB), out var messageB);

            messageA!.SourceAddress.Should().Be(0x60);
            messageA.Data.Should().Equal(payloadA);
            messageB!.SourceAddress.Should().Be(0x61);
            messageB.Data.Should().Equal(payloadB);
            reassembler.CompletedCount.Should().Be(2);
        }

        [Fact]
        public void CompletedMessage_UsesLastPacketPriorityDirectionAndTimestamp()
        {
            var reassembler = new J1939TransportReassembler();
            byte[] payload = Enumerable.Range(1, 14).Select(i => (byte)i).ToArray();

            reassembler.TryProcess(Cm(0, 0x70, 0xFF, 0x20, 14, 2, 0xFEF1, 1_000, CanDirectionType.Tx), out _);
            reassembler.TryProcess(Dt(0, 0x70, 0xFF, 1, payload[..7], 1_100,
                CanDirectionType.Tx, priority: 5), out _);
            reassembler.TryProcess(Dt(0, 0x70, 0xFF, 2, payload[7..14], 1_200,
                CanDirectionType.Tx, priority: 7), out var completed);

            completed.Should().NotBeNull();
            completed!.Priority.Should().Be(7);
            completed.Direction.Should().Be(CanDirectionType.Tx);
            completed.TimestampUs.Should().Be(1_200);
        }

        [Fact]
        public void ConcurrentSessions_AreCappedAtLimit()
        {
            var reassembler = new J1939TransportReassembler();
            int created = J1939TransportReassembler.MaxConcurrentSessions + 44;

            // 用不同通道/源地址构造互不相同的会话键（通道 0~1，SA 0~254；0xFF 为空地址会被拒绝）
            for (int i = 0; i < created; i++)
            {
                int channel = i / 255;
                byte sa = (byte)(i % 255);
                reassembler.TryProcess(Cm(channel, sa, 0xFF, 0x20, 21, 3, 0xFEF1), out _);
            }

            reassembler.ActiveSessionCount.Should().Be(J1939TransportReassembler.MaxConcurrentSessions);
            reassembler.AbortedCount.Should()
                .Be(created - J1939TransportReassembler.MaxConcurrentSessions, "超出上限的会话按最久未活动淘汰并计入中止");
        }

        [Fact]
        public void Maintain_PurgesIdleSessionsWithoutTpTraffic()
        {
            var reassembler = new J1939TransportReassembler();
            reassembler.TryProcess(Cm(0, 0x30, 0xFF, 0x20, 21, 3, 0xFEF1), out _);
            reassembler.ActiveSessionCount.Should().Be(1);

            // 未超过 2.5 秒：会话保留
            reassembler.Maintain(CanTime.NowUnixMicroseconds());
            reassembler.ActiveSessionCount.Should().Be(1);
            reassembler.AbortedCount.Should().Be(0);

            // 无任何 TP 流量，仅靠墙钟空闲超时清理
            reassembler.Maintain(CanTime.NowUnixMicroseconds() + 3_000_000);
            reassembler.ActiveSessionCount.Should().Be(0);
            reassembler.AbortedCount.Should().Be(1);
        }

        // ── PR12b：J1939-21 严格校验 ─────────────────────────────────────────

        [Fact]
        public void RtsWithBroadcastDestination_IsIgnored()
        {
            var reassembler = new J1939TransportReassembler();

            // RTS 必须点对点；DA=0xFF 的多帧应使用 BAM
            reassembler.TryProcess(Cm(0, 0x80, 0xFF, 0x10, 14, 2, 0xFEF1), out _).Should().BeTrue();

            reassembler.ActiveSessionCount.Should().Be(0);
            reassembler.CompletedCount.Should().Be(0);
        }

        [Fact]
        public void EmbeddedTransportPgn_IsRejected()
        {
            var reassembler = new J1939TransportReassembler();

            reassembler.TryProcess(Cm(0, 0x81, 0xFF, 0x20, 7, 1, 0xEC00), out _).Should().BeTrue();
            reassembler.TryProcess(Cm(0, 0x82, 0xFF, 0x20, 7, 1, 0xEB00), out _).Should().BeTrue();

            reassembler.ActiveSessionCount.Should().Be(0);
        }

        [Fact]
        public void NullSourceAddress_IsIgnored()
        {
            var reassembler = new J1939TransportReassembler();

            reassembler.TryProcess(Cm(0, 0xFF, 0xFF, 0x20, 7, 1, 0xFEF1), out _).Should().BeTrue();

            reassembler.ActiveSessionCount.Should().Be(0);
        }

        [Fact]
        public void DeclaredPacketCountAboveRequired_IsIgnored()
        {
            var reassembler = new J1939TransportReassembler();

            // 14 字节恰好 2 包；声明 3 包属于不自洽
            reassembler.TryProcess(Cm(0, 0x83, 0xFF, 0x20, 14, 3, 0xFEF1), out _).Should().BeTrue();

            reassembler.ActiveSessionCount.Should().Be(0);
        }

        [Fact]
        public void TruncatedDataTransfer_AbortsActiveSession()
        {
            var reassembler = new J1939TransportReassembler();

            reassembler.TryProcess(Cm(0, 0x84, 0xFF, 0x20, 14, 2, 0xFEF1), out _);
            reassembler.ActiveSessionCount.Should().Be(1);

            // TP.DT 固定 8 字节，7 字节视为损坏帧
            var truncated = new CanMessage(0, 0,
                BuildId(6, 0xEB, 0xFF, 0x84), new byte[7], CanDirectionType.Rx, isExtended: true);

            reassembler.TryProcess(truncated, out var completed).Should().BeTrue();

            completed.Should().BeNull();
            reassembler.ActiveSessionCount.Should().Be(0);
            reassembler.AbortedCount.Should().Be(1);
        }

        [Fact]
        public void TruncatedDataTransferWithoutSession_IsConsumedWithoutSideEffects()
        {
            var reassembler = new J1939TransportReassembler();
            var truncated = new CanMessage(0, 0,
                BuildId(6, 0xEB, 0xFF, 0x85), new byte[7], CanDirectionType.Rx, isExtended: true);

            reassembler.TryProcess(truncated, out _).Should().BeTrue();

            reassembler.ActiveSessionCount.Should().Be(0);
            reassembler.AbortedCount.Should().Be(0);
        }

        [Fact]
        public void CtsWithMismatchedPgn_DoesNotRefreshSession()
        {
            var reassembler = new J1939TransportReassembler();
            const long start = 1_000_000;
            byte[] payload = Enumerable.Range(1, 14).Select(i => (byte)i).ToArray();

            reassembler.TryProcess(Cm(0, 0x86, 0x22, 0x10, 14, 2, 0xD000, start), out _);
            reassembler.TryProcess(Dt(0, 0x86, 0x22, 1, payload[..7], start + 1_000), out _);

            // 反向 CTS 携带的 PGN 与 RTS 会话不一致：不刷新，会话按原时间继续计时
            reassembler.TryProcess(Cm(0, 0x22, 0x86, 0x11, 1, 1, 0xEFFF, start + 2_000_000), out _);

            bool consumed = reassembler.TryProcess(
                Dt(0, 0x86, 0x22, 2, payload[7..14], start + 3_000_000), out var completed);

            consumed.Should().BeFalse("会话已超时清理");
            completed.Should().BeNull();
            reassembler.AbortedCount.Should().Be(1);
            reassembler.ActiveSessionCount.Should().Be(0);
        }

        [Fact]
        public void CtsOnBroadcastSession_DoesNotRefreshBam()
        {
            var reassembler = new J1939TransportReassembler();
            const long start = 1_000_000;

            reassembler.TryProcess(Cm(0, 0x87, 0xFF, 0x20, 14, 2, 0xFEF1, start), out _);
            reassembler.TryProcess(Dt(0, 0x87, 0xFF, 1, new byte[7], start + 1_000), out _);

            // BAM 没有流控；该 CTS 不得延长会话寿命
            reassembler.TryProcess(Cm(0, 0x87, 0xFF, 0x11, 1, 1, 0xFEF1, start + 2_000_000), out _);

            bool consumed = reassembler.TryProcess(
                Dt(0, 0x87, 0xFF, 2, new byte[7], start + 3_000_000), out var completed);

            consumed.Should().BeFalse();
            completed.Should().BeNull();
            reassembler.AbortedCount.Should().Be(1);
        }

        private static CanMessage Cm(
            int channel,
            byte sa,
            byte da,
            byte control,
            int totalSize,
            byte totalPackets,
            uint pgn,
            long timestampUs = 0,
            CanDirectionType direction = CanDirectionType.Rx,
            byte priority = 6)
        {
            var data = new byte[8];
            data[0] = control;
            data[1] = (byte)(totalSize & 0xFF);
            data[2] = (byte)((totalSize >> 8) & 0xFF);
            data[3] = totalPackets;
            data[4] = 0xFF;
            data[5] = (byte)(pgn & 0xFF);
            data[6] = (byte)((pgn >> 8) & 0xFF);
            data[7] = (byte)((pgn >> 16) & 0xFF);

            return new CanMessage(
                timestampUs,
                channel,
                BuildId(priority, 0xEC, da, sa),
                data,
                direction,
                isExtended: true);
        }

        private static CanMessage Dt(
            int channel,
            byte sa,
            byte da,
            byte sequence,
            byte[] payload,
            long timestampUs = 0,
            CanDirectionType direction = CanDirectionType.Rx,
            byte priority = 6)
        {
            // J1939-21：TP.DT 数据帧固定 8 字节，末包不足 7 字节以 0xFF 填充
            var data = new byte[8];
            Array.Fill(data, (byte)0xFF);
            Array.Copy(payload, 0, data, 1, Math.Min(payload.Length, 7));
            data[0] = sequence;

            return new CanMessage(
                timestampUs,
                channel,
                BuildId(priority, 0xEB, da, sa),
                data,
                direction,
                isExtended: true);
        }

        private static uint BuildId(byte priority, byte pf, byte ps, byte sa)
            => ((uint)priority << 26) | ((uint)pf << 16) | ((uint)ps << 8) | sa;
    }
}
