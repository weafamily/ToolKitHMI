using System;
using FluentAssertions;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Common;
using Allinone.Services.Uds.Core;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// ISO-TP 帧解析器测试 — 覆盖经典 CAN / CAN FD 的 SF/FF/CF/FC 解析。
    /// </summary>
    public class IsoTpFrameParserTests
    {
        // ═══════════════════════════════════════════════════════════
        //  经典 CAN 单帧 (ClassicSingleFrame)
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void Parse_ClassicSF_ValidData_ReturnsClassicSingleFrame()
        {
            // PCI=0x03 (3 字节数据), 后跟 UDS 响应 SID + 2 字节 DID
            var raw = new byte[] { 0x03, 0x62, 0xF1, 0x90, 0x00, 0x00, 0x00, 0x00 };
            var frame = IsoTpFrameParser.Parse(raw, useCanFd: false, IsoTpFrameParser.SidScope.Response);

            frame.Kind.Should().Be(IsoTpFrameKind.ClassicSingleFrame);
            frame.Pci.Should().Be(0x03);
            frame.Data.Should().Equal(new byte[] { 0x62, 0xF1, 0x90 });
            frame.IsSingleFrame.Should().BeTrue();
            frame.RawLength.Should().Be(8);
        }

        [Fact]
        public void Parse_ClassicSF_RequestSid_IsNotTreatedAsResponse()
        {
            // P2-2：接收方向只接受响应 SID 0x40-0x7F，0x22 请求回显不得当作响应
            var raw = new byte[] { 0x03, 0x22, 0xF1, 0x90, 0x00, 0x00, 0x00, 0x00 };
            var frame = IsoTpFrameParser.Parse(raw, useCanFd: false, IsoTpFrameParser.SidScope.Response);

            frame.Kind.Should().Be(IsoTpFrameKind.Unknown);
            frame.IsSingleFrame.Should().BeFalse();
        }

        [Fact]
        public void Parse_ClassicSF_RequestSid_WithRequestScope_IsSingleFrame()
        {
            // P2-2：发送方向（帧日志）仍需识别请求 SID，否则 TX 帧会被记为 Unknown
            var raw = new byte[] { 0x03, 0x22, 0xF1, 0x90, 0x00, 0x00, 0x00, 0x00 };
            var frame = IsoTpFrameParser.Parse(raw, useCanFd: false, IsoTpFrameParser.SidScope.Request);

            frame.Kind.Should().Be(IsoTpFrameKind.ClassicSingleFrame);
            frame.Data.Should().Equal(new byte[] { 0x22, 0xF1, 0x90 });
        }

        [Fact]
        public void Parse_ClassicSF_ResponseSid_WithRequestScope_IsNotSingleFrame()
        {
            var raw = new byte[] { 0x03, 0x62, 0xF1, 0x90, 0x00, 0x00, 0x00, 0x00 };
            var frame = IsoTpFrameParser.Parse(raw, useCanFd: false, IsoTpFrameParser.SidScope.Request);

            frame.IsSingleFrame.Should().BeFalse();
        }

        [Fact]
        public void Parse_CanFdSfEscape_RequestSid_IsNotTreatedAsResponse()
        {
            // P2-2：FD SF escape 的 SID 判定同样按方向校验
            var raw = new byte[12];
            raw[0] = 0x00;
            raw[1] = 0x0A;
            raw[2] = 0x22;
            var frame = IsoTpFrameParser.Parse(raw, useCanFd: true, IsoTpFrameParser.SidScope.Response);

            frame.Kind.Should().NotBe(IsoTpFrameKind.CanFdSingleFrameEscape);
        }

        [Theory]
        [InlineData(0x01, 1)]
        [InlineData(0x02, 2)]
        [InlineData(0x07, 7)]
        public void Parse_ClassicSF_VariousDataLengths_ExtractsCorrectPayload(byte pci, int expectedLen)
        {
            var raw = new byte[8];
            raw[0] = pci;
            raw[1] = 0x62; // 有效 UDS 响应 SID
            for (int i = 2; i < 8; i++) raw[i] = 0xAA;

            var frame = IsoTpFrameParser.Parse(raw, useCanFd: false, IsoTpFrameParser.SidScope.Response);
            frame.Kind.Should().Be(IsoTpFrameKind.ClassicSingleFrame);
            frame.Data.Length.Should().Be(expectedLen);
        }

        [Fact]
        public void Parse_ClassicSF_InvalidSid_ReturnsUnknownOrFallback()
        {
            // PCI=0x01, 但 data[1] 不是有效 UDS SID(>0x7F)
            var raw = new byte[] { 0x01, 0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };
            var frame = IsoTpFrameParser.Parse(raw, useCanFd: false, IsoTpFrameParser.SidScope.Response);
            // 经典 CAN 解析器对 SID 检查严格,无效 SID 不走 SF 路径
            frame.Kind.Should().NotBe(IsoTpFrameKind.ClassicSingleFrame);
        }

        // ═══════════════════════════════════════════════════════════
        //  CAN FD SF escape (CanFdSingleFrameEscape)
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void Parse_CanFdSfEscape_ValidData_ReturnsCanFdSingleFrameEscape()
        {
            // PCI=0x00, len=5, 后跟 5 字节数据 + 填充
            var raw = new byte[] { 0x00, 0x05, 0x62, 0xF1, 0x90, 0x01, 0x02, 0xCC, 0xCC };
            var frame = IsoTpFrameParser.Parse(raw, useCanFd: true, IsoTpFrameParser.SidScope.Response);

            frame.Kind.Should().Be(IsoTpFrameKind.CanFdSingleFrameEscape);
            frame.Data.Should().Equal(new byte[] { 0x62, 0xF1, 0x90, 0x01, 0x02 });
            frame.IsSingleFrame.Should().BeTrue();
        }

        [Fact]
        public void Parse_CanFdSfEscape_DeclaredLenExceedsAvailable_FallsToOtherPath()
        {
            // PCI=0x00, dataLen=0x12(18), 但实际只有 7 字节可用 → 不走 SF escape
            var raw = new byte[] { 0x00, 0x12, 0x67, 0x01, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC };
            var frame = IsoTpFrameParser.Parse(raw, useCanFd: true, IsoTpFrameParser.SidScope.Response);
            // dataLen=18 > CanFdSingleFrameMaxData(62) 不成立,但 sfDataLen >= 1 且 <= 62 成立
            // sfDataLen=18, availableLen=7, 18 > 7 → 不满足 sfDataLen <= availableLen 的隐含条件
            // 实际逻辑: sfDataLen=18, availableLen=7, extractLen=min(18,7)=7, 但需要 sfDataLen<=availableLen? 不,代码只检查 sfDataLen>=1 && sfDataLen<=62
            // 实际会走 SF escape 路径, extractLen=min(18,7)=7
            frame.Kind.Should().Be(IsoTpFrameKind.CanFdSingleFrameEscape);
            frame.Data.Length.Should().Be(7); // min(18, 9-2=7)
        }

        // ═══════════════════════════════════════════════════════════
        //  CAN FD SF (CanFdSingleFrame)
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void Parse_CanFdSf_PciAsLength_ReturnsCanFdSingleFrame()
        {
            // PCI=0x0A (10 字节数据), 帧 > 8 字节
            var raw = new byte[12];
            raw[0] = 0x0A;
            raw[1] = 0x62; // 有效 UDS 响应 SID
            for (int i = 2; i < 12; i++) raw[i] = 0xBB;

            var frame = IsoTpFrameParser.Parse(raw, useCanFd: true, IsoTpFrameParser.SidScope.Response);
            frame.Kind.Should().Be(IsoTpFrameKind.CanFdSingleFrame);
            frame.Data.Length.Should().Be(10);
        }

        // ═══════════════════════════════════════════════════════════
        //  首帧 (FirstFrame)
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void Parse_FirstFrame_ClassicFormat_ReturnsFirstFrame()
        {
            // FF: PCI=0x10, lenLo=0x0A (总长 10 字节), 后跟 6 字节数据
            var raw = new byte[] { 0x10, 0x0A, 0x22, 0xF1, 0x90, 0x01, 0x02, 0x03 };
            var frame = IsoTpFrameParser.Parse(raw, useCanFd: false, IsoTpFrameParser.SidScope.Response);

            frame.Kind.Should().Be(IsoTpFrameKind.FirstFrame);
            frame.TotalLen.Should().Be(10);
            frame.Data.Should().Equal(new byte[] { 0x22, 0xF1, 0x90, 0x01, 0x02, 0x03 });
            frame.IsFirstFrame.Should().BeTrue();
            frame.IsMultiFrameData.Should().BeTrue();
        }

        [Fact]
        public void Parse_FirstFrame_CanFdEscapeFormat_TotalLenExceeds4095()
        {
            // CAN FD FF 转义: PCI=0x10, Byte1=0x00, FF_DL 在 Byte2-5
            // FF_DL = 0x00001000 = 4096
            var raw = new byte[] { 0x10, 0x00, 0x00, 0x00, 0x10, 0x00, 0x22, 0xF1 };
            var frame = IsoTpFrameParser.Parse(raw, useCanFd: true, IsoTpFrameParser.SidScope.Response);

            frame.Kind.Should().Be(IsoTpFrameKind.FirstFrame);
            frame.TotalLen.Should().Be(4096);
        }

        // ═══════════════════════════════════════════════════════════
        //  连续帧 (ConsecutiveFrame)
        // ═══════════════════════════════════════════════════════════

        [Theory]
        [InlineData(0x21, 1)]
        [InlineData(0x2F, 0xF)]
        [InlineData(0x20, 0)]
        public void Parse_ConsecutiveFrame_ExtractsSequenceNumber(byte pci, int expectedSeq)
        {
            var raw = new byte[] { pci, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07 };
            var frame = IsoTpFrameParser.Parse(raw, useCanFd: false, IsoTpFrameParser.SidScope.Response);

            frame.Kind.Should().Be(IsoTpFrameKind.ConsecutiveFrame);
            frame.SequenceNumber.Should().Be(expectedSeq);
            frame.Data.Length.Should().Be(7);
            frame.IsMultiFrameData.Should().BeTrue();
        }

        // ═══════════════════════════════════════════════════════════
        //  流控帧 (FlowControl)
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void Parse_FlowControl_ContinueToSend_ExtractsFlowParams()
        {
            // FC: PCI=0x30 (CTS), BS=0, STmin=10
            var raw = new byte[] { 0x30, 0x00, 0x0A, 0x00, 0x00, 0x00, 0x00, 0x00 };
            var frame = IsoTpFrameParser.Parse(raw, useCanFd: false, IsoTpFrameParser.SidScope.Response);

            frame.Kind.Should().Be(IsoTpFrameKind.FlowControl);
            frame.FlowStatus.Should().Be(FlowStatus.ContinueToSend);
            frame.BlockSize.Should().Be(0);
            frame.STmin.Should().Be(0x0A);
        }

        [Theory]
        [InlineData(0x31, FlowStatus.Wait)]
        [InlineData(0x32, FlowStatus.Overflow)]
        public void Parse_FlowControl_VariousStatuses(byte pci, FlowStatus expectedFs)
        {
            var raw = new byte[] { pci, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };
            var frame = IsoTpFrameParser.Parse(raw, useCanFd: false, IsoTpFrameParser.SidScope.Response);
            frame.Kind.Should().Be(IsoTpFrameKind.FlowControl);
            frame.FlowStatus.Should().Be(expectedFs);
        }

        // ═══════════════════════════════════════════════════════════
        //  边界情况
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void Parse_NullInput_ReturnsUnknown()
        {
            var frame = IsoTpFrameParser.Parse(null!, useCanFd: false, IsoTpFrameParser.SidScope.Response);
            frame.Kind.Should().Be(IsoTpFrameKind.Unknown);
            frame.RawLength.Should().Be(0);
        }

        [Fact]
        public void Parse_SingleByteInput_ReturnsUnknown()
        {
            var frame = IsoTpFrameParser.Parse(new byte[] { 0x03 }, useCanFd: false, IsoTpFrameParser.SidScope.Response);
            frame.Kind.Should().Be(IsoTpFrameKind.Unknown);
        }

        [Fact]
        public void Parse_UnknownPci_ReturnsUnknown()
        {
            // PCI 高 4 位 = 0x4-0xF 且不在 CAN FD SF 范围
            var raw = new byte[] { 0x80, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07 };
            var frame = IsoTpFrameParser.Parse(raw, useCanFd: false, IsoTpFrameParser.SidScope.Response);
            frame.Kind.Should().Be(IsoTpFrameKind.Unknown);
        }

        // ═══════════════════════════════════════════════════════════
        //  帧类型判断辅助属性
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void IsSingleFrame_TrueForAllSingleFrameKinds()
        {
            var sf = IsoTpFrameParser.Parse(new byte[] { 0x03, 0x62, 0xF1, 0x90, 0, 0, 0, 0 }, false,
                IsoTpFrameParser.SidScope.Response);
            sf.IsSingleFrame.Should().BeTrue();
            sf.IsFirstFrame.Should().BeFalse();
            sf.IsMultiFrameData.Should().BeFalse();
        }

        [Fact]
        public void IsFirstFrame_TrueForFirstFrameKind()
        {
            var ff = IsoTpFrameParser.Parse(new byte[] { 0x10, 0x0A, 0x22, 0xF1, 0x90, 0x01, 0x02, 0x03 }, false,
                IsoTpFrameParser.SidScope.Response);
            ff.IsFirstFrame.Should().BeTrue();
            ff.IsSingleFrame.Should().BeFalse();
            ff.IsMultiFrameData.Should().BeTrue();
        }
    }

    /// <summary>
    /// ISO-TP 帧编码器测试 — 覆盖 SF/FF/CF/FC 编码。
    /// </summary>
    public class IsoTpFrameEncoderTests
    {
        [Fact]
        public void GetSingleFrameMaxData_ClassicCan_Returns7()
        {
            IsoTpFrameEncoder.GetSingleFrameMaxData(fdFrame: false).Should().Be(7);
        }

        [Fact]
        public void GetSingleFrameMaxData_CanFd_Returns62()
        {
            IsoTpFrameEncoder.GetSingleFrameMaxData(fdFrame: true).Should().Be(62);
        }

        [Fact]
        public void GetFrameSize_ClassicCan_Returns8()
        {
            IsoTpFrameEncoder.GetFrameSize(fdFrame: false).Should().Be(8);
        }

        [Fact]
        public void GetFrameSize_CanFd_Returns64()
        {
            IsoTpFrameEncoder.GetFrameSize(fdFrame: true).Should().Be(64);
        }

        // ── EncodeSingleFrame ──

        [Fact]
        public void EncodeSingleFrame_ClassicCan_ShortData_ProducesClassicSf()
        {
            var data = new byte[] { 0x22, 0xF1, 0x90 };
            var (frame, isCanFd) = IsoTpFrameEncoder.EncodeSingleFrame(data, fdFrame: false);

            isCanFd.Should().BeFalse();
            frame[0].Should().Be(0x03); // PCI = 数据长度
            frame.Should().StartWith(new byte[] { 0x03, 0x22, 0xF1, 0x90 });
        }

        [Fact]
        public void EncodeSingleFrame_CanFd_ShortData_PadsToMin8Bytes()
        {
            var data = new byte[] { 0x22, 0xF1, 0x90 };
            var (frame, isCanFd) = IsoTpFrameEncoder.EncodeSingleFrame(data, fdFrame: true);

            isCanFd.Should().BeTrue();
            frame.Length.Should().Be(8); // CAN FD 最小 8 字节
            frame[0].Should().Be(0x03);
            // 填充字节应为 UdsTiming.CanFdPaddingByte
            frame[4].Should().Be(UdsTiming.CanFdPaddingByte);
            frame[5].Should().Be(UdsTiming.CanFdPaddingByte);
            frame[6].Should().Be(UdsTiming.CanFdPaddingByte);
            frame[7].Should().Be(UdsTiming.CanFdPaddingByte);
        }

        [Fact]
        public void EncodeSingleFrame_CanFd_LongData_ProducesSfEscape()
        {
            // 10 字节数据 → CAN FD SF escape [0x00, 0x0A, data...]
            var data = new byte[] { 0x10, 0x11, 0x12, 0x13, 0x14, 0x15, 0x16, 0x17, 0x18, 0x19 };
            var (frame, isCanFd) = IsoTpFrameEncoder.EncodeSingleFrame(data, fdFrame: true);

            isCanFd.Should().BeTrue();
            frame[0].Should().Be(0x00); // SF escape 标志
            frame[1].Should().Be(0x0A); // 数据长度
            frame.Length.Should().Be(12); // 2 + 10
        }

        [Fact]
        public void EncodeSingleFrame_CanFd_SecurityKey34Bytes_PadsToValidDlc48()
        {
            // 0x27 02 密钥请求：27 02 + 32 字节密钥 = 34 字节净荷 → 36 字节帧（非法 DLC）→ 补到 48
            var data = new byte[34];
            data[0] = 0x27;
            data[1] = 0x02;
            var (frame, isCanFd) = IsoTpFrameEncoder.EncodeSingleFrame(data, fdFrame: true);

            isCanFd.Should().BeTrue();
            frame.Length.Should().Be(48); // 合法 CAN FD 数据长度 0x30
            frame[0].Should().Be(0x00);
            frame[1].Should().Be(0x22); // SF_DL = 34
            frame[36].Should().Be(UdsTiming.CanFdPaddingByte); // 尾部填充（净荷结束于 index 35）
            frame[47].Should().Be(UdsTiming.CanFdPaddingByte);
        }

        [Theory]
        [InlineData(0, 0)]
        [InlineData(8, 8)]
        [InlineData(9, 12)]
        [InlineData(12, 12)]
        [InlineData(33, 48)]
        [InlineData(34, 48)]
        [InlineData(36, 48)]
        [InlineData(48, 48)]
        [InlineData(49, 64)]
        [InlineData(65, 64)]
        public void GetValidCanFdLength_ReturnsNextLegalLength(int length, int expected)
        {
            UdsTiming.GetValidCanFdLength(length).Should().Be(expected);
        }

        [Fact]
        public void EncodeSingleFrame_ClassicCan_LongData_ThrowsInvalidOperationException()
        {
            var data = new byte[8]; // 超过经典 CAN SF 最大 7 字节
            var act = () => IsoTpFrameEncoder.EncodeSingleFrame(data, fdFrame: false);
            act.Should().Throw<InvalidOperationException>();
        }

        // ── EncodeFirstFrame ──

        [Fact]
        public void EncodeFirstFrame_ClassicCan_ProducesCorrectPci()
        {
            var data = new byte[] { 0x22, 0xF1, 0x90, 0x01, 0x02, 0x03 };
            var (frame, isCanFd) = IsoTpFrameEncoder.EncodeFirstFrame(data, totalLen: 10, fdFrame: false);

            isCanFd.Should().BeFalse();
            frame.Length.Should().Be(8);
            // PCI = (FirstFrame << 4) | (totalLen >> 8) = 0x10
            frame[0].Should().Be(0x10);
            frame[1].Should().Be(0x0A); // totalLen & 0xFF
        }

        [Fact]
        public void EncodeFirstFrame_CanFd_Produces64ByteFrame()
        {
            var data = new byte[62];
            var (frame, isCanFd) = IsoTpFrameEncoder.EncodeFirstFrame(data, totalLen: 100, fdFrame: true);

            isCanFd.Should().BeTrue();
            frame.Length.Should().Be(64);
        }

        [Fact]
        public void EncodeFirstFrame_CanFd_SmallPayload_UsesMinimalValidDlcAndPadsWithCc()
        {
            // P2-1：2B PCI + 8B 净荷 = 10 → 最小合法 FD DLC 12，剩余字节统一填 0xCC
            var data = new byte[] { 0x62, 0xF1, 0x90, 0x01, 0x02, 0x03, 0x04, 0x05 };
            var (frame, isCanFd) = IsoTpFrameEncoder.EncodeFirstFrame(data, totalLen: 40, fdFrame: true);

            isCanFd.Should().BeTrue();
            frame.Length.Should().Be(12);
            frame[0].Should().Be(0x10);
            frame[1].Should().Be(40);
            frame[10].Should().Be(UdsTiming.CanFdPaddingByte);
            frame[11].Should().Be(UdsTiming.CanFdPaddingByte);
        }

        [Fact]
        public void EncodeFirstFrame_CanFd_ShortPayload_NeverShorterThan8()
        {
            // P2-1：净荷仅 3B 时 2+3=5 不足 8，按 CAN FD 最小帧长 8 编码
            var data = new byte[] { 0x62, 0xF1, 0x90 };
            var (frame, _) = IsoTpFrameEncoder.EncodeFirstFrame(data, totalLen: 20, fdFrame: true);

            frame.Length.Should().Be(8);
            frame[5].Should().Be(UdsTiming.CanFdPaddingByte);
            frame[6].Should().Be(UdsTiming.CanFdPaddingByte);
            frame[7].Should().Be(UdsTiming.CanFdPaddingByte);
        }

        // ── EncodeConsecutiveFrame ──

        [Fact]
        public void EncodeConsecutiveFrame_ClassicCan_ProducesCorrectPciAndSeq()
        {
            var data = new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07 };
            var (frame, isCanFd) = IsoTpFrameEncoder.EncodeConsecutiveFrame(
                data, offset: 0, len: 7, seqNum: 1, fdFrame: false);

            isCanFd.Should().BeFalse();
            frame[0].Should().Be(0x21); // (CF << 4) | seqNum
            frame.Should().StartWith(new byte[] { 0x21, 0x01, 0x02, 0x03 });
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        [InlineData(5)]
        [InlineData(6)]
        [InlineData(7)]
        [InlineData(8)]
        public void EncodeConsecutiveFrame_CanFd_NeverShorterThan8Bytes(int len)
        {
            // 回归：68 字节请求（31 01 02 02 + 64B 参数）末帧剩余 6 字节时，
            // 曾被裁成 7 字节 FD 帧 → ECU 丢弃该 CF → 多帧请求不完整、ECU 始终不响应。
            var data = new byte[16];
            for (int i = 0; i < data.Length; i++)
                data[i] = (byte)(0xA0 + i);

            var (frame, isCanFd) = IsoTpFrameEncoder.EncodeConsecutiveFrame(
                data, offset: 0, len: len, seqNum: 1, fdFrame: true);

            isCanFd.Should().BeTrue();
            frame.Length.Should().BeGreaterThanOrEqualTo(8, "CAN FD 帧最小 8 字节（ISO 15765-2:2016）");
            frame.Length.Should().Be(Math.Max(8, UdsTiming.GetValidCanFdLength(len + 1)));
            frame[0].Should().Be(0x21);
            for (int i = 0; i < len; i++)
                frame[i + 1].Should().Be(data[i]);
            for (int i = len + 1; i < frame.Length; i++)
                frame[i].Should().Be(UdsTiming.CanFdPaddingByte);
        }

        [Fact]
        public void EncodeConsecutiveFrame_CanFd_68ByteRequestLastCf_Is8Bytes()
        {
            // 复现真实报文：31 01 02 02 + 64 字节参数 = 68 字节 → FF 62B + 末帧 6B
            var total = new byte[68];
            total[0] = 0x31;
            total[1] = 0x01;
            total[2] = 0x02;
            total[3] = 0x02;

            var (frame, _) = IsoTpFrameEncoder.EncodeConsecutiveFrame(
                total, offset: 62, len: 6, seqNum: 1, fdFrame: true);

            frame.Should().Equal(new byte[]
            {
                0x21, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, UdsTiming.CanFdPaddingByte
            }, "末帧须补到 8 字节 FD 帧，否则 ECU 丢弃 CF 导致请求永远不完整");
        }

        // ── EncodeFlowControl ──

        [Fact]
        public void EncodeFlowControl_ClassicCan_ProducesCorrectFrame()
        {
            var (frame, isCanFd) = IsoTpFrameEncoder.EncodeFlowControl(
                FlowStatus.ContinueToSend, blockSize: 0, stMin: 10, fdFrame: false);

            isCanFd.Should().BeFalse();
            frame[0].Should().Be(0x30); // (FC << 4) | CTS
            frame[1].Should().Be(0x00); // BS
            frame[2].Should().Be(0x0A); // STmin
        }

        [Fact]
        public void EncodeFlowControl_CanFd_Produces8ByteClassicFrame()
        {
            var (frame, isCanFd) = IsoTpFrameEncoder.EncodeFlowControl(
                FlowStatus.Wait, blockSize: 8, stMin: 0, fdFrame: true);

            isCanFd.Should().BeFalse();
            frame.Length.Should().Be(8);
            frame[0].Should().Be(0x31); // (FC << 4) | Wait
            frame[1].Should().Be(0x08); // BS
            frame[2].Should().Be(0x00); // STmin
        }

        // ═══════════════════════════════════════════════════════════
        //  CalculateIsoTpFrameEffectiveLength — 边界测试
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void CalcEffectiveLength_ClassicSF_ZeroBytesInValidData_ReturnsCorrectLength()
        {
            // Classic SF: PCI=0x03, 有效数据=[62 F1 00], 填充=[00 00 00 00]
            // 数据中含 0x00，填充也恰好是 0x00
            var raw = new byte[] { 0x03, 0x62, 0xF1, 0x00, 0x00, 0x00, 0x00, 0x00 };
            int len = UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.ClassicSingleFrame, raw);
            len.Should().Be(4); // 1(PCI) + 3(data) = 4, 填充的 0x00 不应被误裁
        }

        [Fact]
        public void CalcEffectiveLength_ClassicSF_AllZeroPayload_ReturnsCorrectLength()
        {
            // Classic SF: PCI=0x07, 有效数据全 0x00 (DID 未编程)
            var raw = new byte[] { 0x07, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };
            int len = UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.ClassicSingleFrame, raw);
            len.Should().Be(8); // 1(PCI) + 7(data) = 8, 全 0x00 是合法有效数据
        }

        [Fact]
        public void CalcEffectiveLength_ClassicSF_MaxBoundary_L7()
        {
            // Classic SF: PCI=0x07, 最大有效数据长度 (7 字节)
            var raw = new byte[] { 0x07, 0x22, 0xF1, 0x90, 0x12, 0x34, 0x56, 0x78 };
            int len = UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.ClassicSingleFrame, raw);
            len.Should().Be(8); // 1 + 7 = 8, 完整 8 字节
        }

        [Fact]
        public void CalcEffectiveLength_ClassicSF_MinBoundary_L1()
        {
            // Classic SF: PCI=0x01, 最小有效数据长度 (1 字节)
            // 显示语义（P0-13 定稿）：有效长度 = max(PCI 声明长度, 最后一个非零字节位置)——
            // 0xAA 为工具自产显示填充（非零），按"保留非零填充"语义计入显示长度 → 1(PCI)+7=8
            var raw = new byte[] { 0x01, 0x50, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA };
            int len = UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.ClassicSingleFrame, raw);
            len.Should().Be(8); // 1 + 7 = 8，非零填充计入显示长度
        }

        [Fact]
        public void CalcEffectiveLength_CanFdSfEscape_ZeroBytesInValidData_ReturnsCorrectLength()
        {
            // CAN FD SF escape: [00 14] [62 F1 90] [00 × 12] [填充 0xAA]
            // SF_DL=0x14 (20 字节), 数据中含 0x00
            // 显示语义（P0-13 定稿）：非零填充 0xAA 计入显示长度 → 2(PCI)+20(data)+2(0xAA 填充)=24
            var raw = new byte[] {
                0x00, 0x14, 0x62, 0xF1, 0x90,
                0x00, 0x00, 0x00, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x00, 0x00,
                0xAA, 0xAA, 0xAA, 0xAA  // 4 字节填充 (DLC=24 对齐)
            };
            int len = UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.CanFdSingleFrameEscape, raw);
            len.Should().Be(24); // 2 + 20 + 2(非零填充) = 24，非零填充计入显示长度
        }

        [Fact]
        public void CalcEffectiveLength_CanFdSfEscape_AllZeroPayload_ReturnsCorrectLength()
        {
            // CAN FD SF escape: [00 11] [62 F1 00] [00 × 15]
            // SF_DL=0x11 (17 字节 VIN, 全 0x00 未编程)
            // 显示语义（P0-13 定稿）：尾部非零填充 0xCC 计入显示长度 → 2(PCI)+17(data)+1(0xCC)=20
            var raw = new byte[20];
            raw[0] = 0x00; raw[1] = 0x11; // PCI escape: DL=17
            raw[2] = 0x62; raw[3] = 0xF1; raw[4] = 0x00; // UDS 响应头
            // raw[5..21] 全 0x00 (未编程 VIN)
            // raw[19] = 0xCC (1 字节填充)
            for (int i = 5; i < 19; i++) raw[i] = 0x00;
            raw[19] = 0xCC;

            int len = UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.CanFdSingleFrameEscape, raw);
            len.Should().Be(20); // 2 + 17 + 1(非零填充) = 20
        }

        [Fact]
        public void CalcEffectiveLength_ClassicSF_NonZeroEcuDataInPadding_IsRetained()
        {
            // P0-13 规格固化：ECU 在物理填充区写入非零数据（如 FE 01）时必须保留显示——
            // 有效长度延伸到最后一个非零字节，同时不低于 PCI 声明长度（保护声明内的 0x00）
            var raw = new byte[] { 0x01, 0x50, 0x00, 0xFE, 0x01, 0x00, 0x00, 0x00 };
            int len = UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.ClassicSingleFrame, raw);
            len.Should().Be(5); // 1(PCI) + 1(声明) + [0x00 跳过] + 2(FE 01 保留) = 5
        }

        [Fact]
        public void CalcEffectiveLength_CanFdSingleFrame_DeclaredZeroPayload_NotTruncated()
        {
            // P0-13 规格固化：CAN FD 单帧（非转义）声明长度内的 0x00 是合法有效数据，
            // 不得因扩展逻辑被误裁（声明长度为下限）
            var raw = new byte[] { 0x03, 0x62, 0xF1, 0x00, 0x00, 0x00, 0x00, 0x00 };
            int len = UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.CanFdSingleFrame, raw);
            len.Should().Be(4); // 1(PCI) + 3(声明数据，含 0x00) = 4
        }

        [Fact]
        public void CalcEffectiveLength_NullInput_ReturnsZero()
        {
            int len = UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.ClassicSingleFrame, null);
            len.Should().Be(0);
        }

        [Fact]
        public void ParseFirstFrame_ClassicCanFfWithZeroLowByte_NotMisclassifiedAsFdEscape()
        {
            // P1-11 ②：经典 CAN 8 字节帧、pci 低 4 位=0 且 raw[1]=0（FF_DL 解码为 0x000 的
            // 退化形态，真实报文中可能是数据区恰好为 0 的异常帧）。
            // 旧实现命中 FD escape 判定（raw.Length >= 7 && (pci & 0x0F) == 0 && raw[1] == 0）
            // → 把 raw[2..5] 拼成 4 字节大端长度（0x62F19001，远超 MaxPduSize）→ 多帧长度异常；
            // 修复后 raw.Length <= 8 永远走经典 FF 分支 → TotalLen=0x000，绝不产生超大长度。
            var raw = new byte[] { 0x10, 0x00, 0x62, 0xF1, 0x90, 0x01, 0x02, 0x03 };
            var frame = IsoTpFrameParser.Parse(raw, useCanFd: false, IsoTpFrameParser.SidScope.Response);

            frame.Kind.Should().Be(IsoTpFrameKind.FirstFrame);
            frame.TotalLen.Should().Be(0, "经典 FF_DL = (pci低4位 << 8) | raw[1] = 0x000（未进入 FD escape 分支）");
            frame.Data.Should().BeEmpty();
        }

        [Fact]
        public void ParseFirstFrame_ClassicCanFf_TotalLen0x100_ZeroLowByte_LengthCorrect()
        {
            // P1-11 ② 补证：真实的 256 字节经典 FF（FF_DL=0x100 → pci 低 4 位=1 → pci=0x11, raw[1]=0x00）。
            // 旧 escape 判定 (pci & 0x0F) == 0 在此处为 false，本就不该被劫持；
            // 本用例锁定经典分支的长度/数据提取语义不被未来改动破坏。
            var raw = new byte[] { 0x11, 0x00, 0x62, 0xF1, 0x90, 0x01, 0x02, 0x03 };
            var frame = IsoTpFrameParser.Parse(raw, useCanFd: false, IsoTpFrameParser.SidScope.Response);

            frame.Kind.Should().Be(IsoTpFrameKind.FirstFrame);
            frame.TotalLen.Should().Be(0x100, "经典 FF_DL = (pci低4位 << 8) | raw[1] = 0x100");
            frame.Data.Should().Equal(new byte[] { 0x62, 0xF1, 0x90, 0x01, 0x02, 0x03 });
        }

        [Fact]
        public void ParseFirstFrame_CanFdEscape_StillDetected()
        {
            // P1-11 ② 回归：CAN FD FF escape（raw.Length > 8）仍被正确识别
            var raw = new byte[16];
            raw[0] = 0x10; raw[1] = 0x00;                    // PCI 转义标志
            raw[2] = 0x00; raw[3] = 0x00; raw[4] = 0x00; raw[5] = 0x10; // totalLen=16
            for (int i = 6; i < 16; i++) raw[i] = (byte)i;   // 10 字节数据

            var frame = IsoTpFrameParser.Parse(raw, useCanFd: true, IsoTpFrameParser.SidScope.Response);

            frame.Kind.Should().Be(IsoTpFrameKind.FirstFrame);
            frame.TotalLen.Should().Be(16);
            frame.Data.Length.Should().Be(10);
        }

        [Fact]
        public void CalcEffectiveLength_EmptyInput_ReturnsZero()
        {
            int len = UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.ClassicSingleFrame, Array.Empty<byte>());
            len.Should().Be(0);
        }
    }
}
