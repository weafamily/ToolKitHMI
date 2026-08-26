using System;
using FluentAssertions;
using ToolKitHMI.Services.Uds.Common;
using ToolKitHMI.Services.Uds.Core;
using Xunit;

namespace ToolKitHMI.Tests.Services
{
    /// <summary>
    /// UdsMessageFormatter.FormatIsoTpFrames 帧格式化引擎测试。
    /// 该引擎从 UdsProtocolStack 抽取，请求帧用 0xAA 填充、响应帧用 0xCC 填充。
    /// </summary>
    public class UdsMessageFormatterTests
    {
        [Fact]
        public void FormatIsoTpFrames_SingleFrame_3Bytes_PadsTo8WithAA()
        {
            var result = UdsMessageFormatter.FormatIsoTpFrames(
                new byte[] { 0x22, 0x00, 0x00 }, 0xAA, true, true);

            result.Should().Be("03 22 00 00 AA AA AA AA");
        }

        [Fact]
        public void FormatIsoTpFrames_SingleFrame_2Bytes_PadsTo8WithAA()
        {
            var result = UdsMessageFormatter.FormatIsoTpFrames(
                new byte[] { 0x10, 0x03 }, 0xAA, true, true);

            result.Should().Be("02 10 03 AA AA AA AA AA");
        }

        [Fact]
        public void FormatIsoTpFrames_SingleFrame_7Bytes_NoPadding()
        {
            var result = UdsMessageFormatter.FormatIsoTpFrames(
                new byte[] { 0x22, 0xF1, 0x90, 0x01, 0x02, 0x03, 0x04 }, 0xAA, true, true);

            result.Should().Be("07 22 F1 90 01 02 03 04");
        }

        [Fact]
        public void FormatIsoTpFrames_Empty_ReturnsEmpty()
        {
            UdsMessageFormatter.FormatIsoTpFrames(Array.Empty<byte>(), 0xAA, true, true)
                .Should().BeEmpty();
        }

        [Fact]
        public void FormatIsoTpFrames_Response_PadsTo8WithCC()
        {
            var result = UdsMessageFormatter.FormatIsoTpFrames(
                new byte[] { 0x50, 0x03, 0x00, 0x32, 0x01, 0xF4 }, 0xCC, true, true);

            result.Should().Be("06 50 03 00 32 01 F4 CC");
        }

        // ── CalculateIsoTpFrameEffectiveLength 单帧有效长度边界测试 ──

        [Fact]
        public void CalculateIsoTpFrameEffectiveLength_ClassicSingleFrame_NonZeroPadding_Preserved()
        {
            // 2702 响应 SF：PCI=0x02 声明 2 字节，填充区有非零 FE 01，应保留到最后一个非零字节
            var raw = new byte[] { 0x02, 0x67, 0x02, 0xFE, 0x01, 0x00, 0x00, 0x00 };

            UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.ClassicSingleFrame, raw)
                .Should().Be(5);
        }

        [Fact]
        public void CalculateIsoTpFrameEffectiveLength_ClassicSingleFrame_TrailingZeroPadding_ReturnsDeclaredLength()
        {
            var raw = new byte[] { 0x02, 0x27, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00 };

            UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.ClassicSingleFrame, raw)
                .Should().Be(3);
        }

        [Fact]
        public void CalculateIsoTpFrameEffectiveLength_ClassicSingleFrame_ZeroWithinDeclaredLength_IsPreserved()
        {
            // PCI=0x04 声明 4 字节，声明数据内含有效 0x00，不得被误删
            var raw = new byte[] { 0x04, 0x3E, 0x00, 0x12, 0x00, 0x00, 0x00, 0x00 };

            UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.ClassicSingleFrame, raw)
                .Should().Be(5);
        }

        [Fact]
        public void CalculateIsoTpFrameEffectiveLength_ClassicSingleFrame_FullFrame_NoPadding()
        {
            var raw = new byte[] { 0x07, 0x22, 0xF1, 0x90, 0x01, 0x02, 0x03, 0x04 };

            UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.ClassicSingleFrame, raw)
                .Should().Be(8);
        }

        [Fact]
        public void CalculateIsoTpFrameEffectiveLength_ClassicSingleFrame_AllNonZeroPadding_ReturnsFullLength()
        {
            // 编码器发送方向用 0xAA 填充，全非零时应返回完整帧长度
            var raw = new byte[] { 0x02, 0x27, 0x01, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA };

            UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.ClassicSingleFrame, raw)
                .Should().Be(8);
        }

        [Fact]
        public void CalculateIsoTpFrameEffectiveLength_ClassicSingleFrame_NonZeroAfterZero_ExtendsToLastNonZero()
        {
            var raw = new byte[] { 0x02, 0x67, 0x02, 0xFE, 0x00, 0x01, 0x00, 0x00 };

            UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.ClassicSingleFrame, raw)
                .Should().Be(6);
        }

        [Fact]
        public void CalculateIsoTpFrameEffectiveLength_CanFdSingleFrameEscape_Basic_ReturnsDeclaredLength()
        {
            var raw = new byte[] { 0x00, 0x03, 0x22, 0xF1, 0x90 };

            UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.CanFdSingleFrameEscape, raw)
                .Should().Be(5);
        }

        [Fact]
        public void CalculateIsoTpFrameEffectiveLength_CanFdSingleFrameEscape_NonZeroPadding_Preserved()
        {
            var raw = new byte[] { 0x00, 0x02, 0x67, 0x02, 0xFE, 0x01, 0x00, 0x00 };

            UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.CanFdSingleFrameEscape, raw)
                .Should().Be(6);
        }

        [Fact]
        public void CalculateIsoTpFrameEffectiveLength_CanFdSingleFrameEscape_LessThanTwoBytes_ReturnsRawLength()
        {
            UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.CanFdSingleFrameEscape, new byte[] { 0x00 })
                .Should().Be(1);
        }

        [Fact]
        public void CalculateIsoTpFrameEffectiveLength_CanFdSingleFrameEscape_DeclaredLenExceedsAvailable_Clamps()
        {
            // 声明长度 16 但实际仅 2 字节数据，应钳制到原始长度
            var raw = new byte[] { 0x00, 0x10, 0x22, 0xF1 };

            UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.CanFdSingleFrameEscape, raw)
                .Should().Be(4);
        }

        [Fact]
        public void CalculateIsoTpFrameEffectiveLength_CanFdSingleFrame_Basic_ReturnsDeclaredLength()
        {
            var raw = new byte[] { 0x03, 0x22, 0xF1, 0x90 };

            UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.CanFdSingleFrame, raw)
                .Should().Be(4);
        }

        [Fact]
        public void CalculateIsoTpFrameEffectiveLength_CanFdSingleFrame_NonZeroPadding_Preserved()
        {
            var raw = new byte[] { 0x02, 0x67, 0x02, 0xFE, 0x01, 0x00, 0x00, 0x00 };

            UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.CanFdSingleFrame, raw)
                .Should().Be(5);
        }

        [Fact]
        public void CalculateIsoTpFrameEffectiveLength_CanFdSingleFrame_InvalidSfDlZero_FallsBackToFullLength()
        {
            var raw = new byte[] { 0x00, 0x22, 0xF1 };

            UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.CanFdSingleFrame, raw)
                .Should().Be(3);
        }

        [Fact]
        public void CalculateIsoTpFrameEffectiveLength_CanFdSingleFrame_InvalidSfDlExceedsMax_FallsBackToFullLength()
        {
            // PCI=0x40=64 超过 CAN FD 单帧最大数据长度 62，应回退到全帧长度
            var raw = new byte[] { 0x40, 0x22, 0xF1 };

            UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.CanFdSingleFrame, raw)
                .Should().Be(3);
        }

        [Fact]
        public void CalculateIsoTpFrameEffectiveLength_FirstFrame_ReturnsRawLength()
        {
            var raw = new byte[] { 0x10, 0x12, 0x67, 0x01, 0x80, 0xC8, 0xFB, 0x33 };

            UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.FirstFrame, raw)
                .Should().Be(8);
        }

        [Fact]
        public void CalculateIsoTpFrameEffectiveLength_ConsecutiveFrame_ReturnsRawLength()
        {
            var raw = new byte[] { 0x21, 0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06 };

            UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.ConsecutiveFrame, raw)
                .Should().Be(8);
        }

        [Fact]
        public void CalculateIsoTpFrameEffectiveLength_NullOrEmpty_ReturnsZero()
        {
            UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.ClassicSingleFrame, null)
                .Should().Be(0);
            UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind.ClassicSingleFrame, Array.Empty<byte>())
                .Should().Be(0);
        }

        // ── BuildIsoTpMessageHex ISO-TP 有效字节流构造测试（请求列显示格式）──

        [Fact]
        public void BuildIsoTpMessageHex_ClassicSf_IncludesPciLengthWithoutPadding()
        {
            // 0x10 会话控制净荷 2B：SF PCI=02 + 净荷，无 0xAA 填充
            UdsMessageFormatter.BuildIsoTpMessageHex(new byte[] { 0x10, 0x03 }, useCanFd: false)
                .Should().Be("02 10 03");
        }

        [Fact]
        public void BuildIsoTpMessageHex_CanFdShortSf_UsesClassicPci()
        {
            // CAN FD 模式短净荷（≤7B）同样用 1 字节经典 PCI（与编码器规则一致）
            UdsMessageFormatter.BuildIsoTpMessageHex(new byte[] { 0x22, 0xF1, 0x90 }, useCanFd: true)
                .Should().Be("03 22 F1 90");
        }

        [Fact]
        public void BuildIsoTpMessageHex_CanFdEscapeSf_UsesTwoBytePci()
        {
            // 净荷 8-62B：SF escape PCI（00 LL）
            var payload = new byte[] { 0x2E, 0xF1, 0x90, 0x01, 0x02, 0x03, 0x04, 0x05 };

            UdsMessageFormatter.BuildIsoTpMessageHex(payload, useCanFd: true)
                .Should().Be("00 08 2E F1 90 01 02 03 04 05");
        }

        [Fact]
        public void BuildIsoTpMessageHex_ClassicMultiFrame_BuildsFfAndCfPciSequence()
        {
            // 净荷 9B（>7 经典上限）：FF PCI(10 09)+首帧净荷 6B + CF PCI(21)+余 3B
            var payload = new byte[] { 0x36, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08 };

            UdsMessageFormatter.BuildIsoTpMessageHex(payload, useCanFd: false)
                .Should().Be("10 09 36 01 02 03 04 05 21 06 07 08");
        }

        [Fact]
        public void BuildIsoTpMessageHex_NullOrEmpty_ReturnsEmpty()
        {
            UdsMessageFormatter.BuildIsoTpMessageHex(null, useCanFd: true)
                .Should().BeEmpty();
            UdsMessageFormatter.BuildIsoTpMessageHex(Array.Empty<byte>(), useCanFd: false)
                .Should().BeEmpty();
        }
    }
}
