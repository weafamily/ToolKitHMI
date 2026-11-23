using System;
using FluentAssertions;
using Allinone.Services.Uds.Common;
using Allinone.Services.Uds.Core;
using Xunit;

namespace Allinone.Tests.Services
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

        [Fact]
        public void FormatIsoTpFrames_Response_CanFdEscape34Bytes_PadsToValidDlc48()
        {
            // 兜底路径：34B 净荷 → 36B SF escape 帧（非法 DLC）→ 补齐到 48B
            var payload = new byte[34];
            payload[0] = 0x62;
            payload[1] = 0xF1;
            payload[2] = 0x90;

            var result = UdsMessageFormatter.FormatIsoTpFrames(
                payload, UdsTiming.CanFdPaddingByte, true, true);
            var bytes = result.Split(new[] { ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

            bytes.Length.Should().Be(48);
            bytes[0].Should().Be("00");
            bytes[1].Should().Be("22"); // SF_DL = 34
            bytes[36].Should().Be(UdsTiming.CanFdPaddingByte.ToString("X2"));
            bytes[47].Should().Be(UdsTiming.CanFdPaddingByte.ToString("X2"));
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

        // ── BuildFrameStreamHex 帧日志实测字节流提取测试（统一数据入口）──

        [Fact]
        public void BuildFrameStreamHex_SendSingleFrame_PreservesPhysicalPadding()
        {
            // CAN FD 短帧含编码器 0xAA 物理填充——实测路径必须原样保留（不截断、不合成）
            var logs = new List<IsoTpFrameLog>
            {
                new()
                {
                    Direction = IsoTpFrameDirection.Send, CanId = 0x7E4,
                    Kind = IsoTpFrameKind.ClassicSingleFrame,
                    RawData = new byte[] { 0x02, 0x10, 0x03, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA }
                }
            };

            UdsMessageFormatter.BuildFrameStreamHex(logs, IsoTpFrameDirection.Send)
                .Should().Be("02 10 03 AA AA AA AA AA");
        }

        [Fact]
        public void BuildFrameStreamHex_MultiFrame_ConcatenatesInOrderSkipsFlowControl()
        {
            // 多帧请求：FF + CF 按序串联；对向 FC 帧（Receive）与发送路径中的 FC 均跳过
            var logs = new List<IsoTpFrameLog>
            {
                new() { Direction = IsoTpFrameDirection.Send, Kind = IsoTpFrameKind.FirstFrame,
                        RawData = new byte[] { 0x10, 0x0E, 0x2E, 0xF1, 0x90, 0x01, 0x02, 0x03 } },
                new() { Direction = IsoTpFrameDirection.Receive, Kind = IsoTpFrameKind.FlowControl,
                        RawData = new byte[] { 0x30, 0x00, 0x00, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC } },
                new() { Direction = IsoTpFrameDirection.Send, Kind = IsoTpFrameKind.ConsecutiveFrame,
                        RawData = new byte[] { 0x21, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A } }
            };

            UdsMessageFormatter.BuildFrameStreamHex(logs, IsoTpFrameDirection.Send)
                .Should().Be("10 0E 2E F1 90 01 02 03 21 04 05 06 07 08 09 0A");
        }

        [Fact]
        public void BuildFrameStreamHex_ReceiveDirection_IncludesEcuRealPadding()
        {
            // 响应列：提取 Receive 方向帧（ECU 实际发送字节，含其真实填充），跳过 Send 帧
            var logs = new List<IsoTpFrameLog>
            {
                new() { Direction = IsoTpFrameDirection.Send, Kind = IsoTpFrameKind.ClassicSingleFrame,
                        RawData = new byte[] { 0x03, 0x22, 0xF1, 0x90, 0xAA, 0xAA, 0xAA, 0xAA } },
                new() { Direction = IsoTpFrameDirection.Receive, Kind = IsoTpFrameKind.ClassicSingleFrame,
                        RawData = new byte[] { 0x04, 0x62, 0xF1, 0x90, 0x31, 0x00, 0x00, 0x00 } }
            };

            UdsMessageFormatter.BuildFrameStreamHex(logs, IsoTpFrameDirection.Receive)
                .Should().Be("04 62 F1 90 31 00 00 00");
        }

        [Fact]
        public void BuildFrameStreamHex_RetriedIdenticalSends_ExtractsFirstAttemptOnly()
        {
            // 超时重发去重：传输层累计 3 次相同发送帧（1 次首发 + 2 次重发），
            // 请求列仅提取首次传输尝试的字节流——重发次数由错误信息注明，
            // 全部重发帧保留在 FrameLogs（帧级证据）
            var logs = new List<IsoTpFrameLog>
            {
                new() { Direction = IsoTpFrameDirection.Send, Kind = IsoTpFrameKind.ClassicSingleFrame,
                        RawData = new byte[] { 0x02, 0x10, 0x03 } },
                new() { Direction = IsoTpFrameDirection.Send, Kind = IsoTpFrameKind.ClassicSingleFrame,
                        RawData = new byte[] { 0x02, 0x10, 0x03 } },
                new() { Direction = IsoTpFrameDirection.Send, Kind = IsoTpFrameKind.ClassicSingleFrame,
                        RawData = new byte[] { 0x02, 0x10, 0x03 } }
            };

            UdsMessageFormatter.BuildFrameStreamHex(logs, IsoTpFrameDirection.Send)
                .Should().Be("02 10 03");
        }

        [Fact]
        public void BuildFrameStreamHex_RetriedMultiFrame_ExtractsFirstAttemptOnly()
        {
            // 多帧请求重发：每轮尝试为 FF+CF 完整帧序，第二轮 FF 出现即截止，
            // 仅提取首轮 FF+CF
            var logs = new List<IsoTpFrameLog>
            {
                new() { Direction = IsoTpFrameDirection.Send, Kind = IsoTpFrameKind.FirstFrame,
                        RawData = new byte[] { 0x10, 0x0E, 0x2E, 0xF1, 0x90, 0x01, 0x02, 0x03 } },
                new() { Direction = IsoTpFrameDirection.Send, Kind = IsoTpFrameKind.ConsecutiveFrame,
                        RawData = new byte[] { 0x21, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A } },
                new() { Direction = IsoTpFrameDirection.Send, Kind = IsoTpFrameKind.FirstFrame,
                        RawData = new byte[] { 0x10, 0x0E, 0x2E, 0xF1, 0x90, 0x01, 0x02, 0x03 } },
                new() { Direction = IsoTpFrameDirection.Send, Kind = IsoTpFrameKind.ConsecutiveFrame,
                        RawData = new byte[] { 0x21, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A } }
            };

            UdsMessageFormatter.BuildFrameStreamHex(logs, IsoTpFrameDirection.Send)
                .Should().Be("10 0E 2E F1 90 01 02 03 21 04 05 06 07 08 09 0A");
        }

        [Fact]
        public void BuildFrameStreamHex_NullOrEmpty_ReturnsEmpty()
        {
            UdsMessageFormatter.BuildFrameStreamHex(null, IsoTpFrameDirection.Send)
                .Should().BeEmpty();
            UdsMessageFormatter.BuildFrameStreamHex(new List<IsoTpFrameLog>(), IsoTpFrameDirection.Receive)
                .Should().BeEmpty();
        }

        [Fact]
        public void BuildFrameStreamHex_NoFramesInDirection_ReturnsEmptyForFallback()
        {
            // 指定方向无任何帧（如超时场景的响应方向）→ 空串，调用方走推测兜底
            var logs = new List<IsoTpFrameLog>
            {
                new() { Direction = IsoTpFrameDirection.Send, Kind = IsoTpFrameKind.ClassicSingleFrame,
                        RawData = new byte[] { 0x02, 0x10, 0x03 } }
            };

            UdsMessageFormatter.BuildFrameStreamHex(logs, IsoTpFrameDirection.Receive)
                .Should().BeEmpty();
        }

        // ── 0x78 显示缺陷修复（2026-09-04）：接收方向多响应序列只取最后一段 ──

        [Fact]
        public void BuildFrameStreamHex_ReceiveNrc78ThenFinal_ShowsFinalResponseOnly()
        {
            // 0x78 场景：SF(7F 22 78) + SF(最终响应)——响应列只显示最终有效响应，
            // 0x78 中间响应不出现在列中（帧级证据保留在 FrameLogs）
            var logs = new List<IsoTpFrameLog>
            {
                new() { Direction = IsoTpFrameDirection.Send, Kind = IsoTpFrameKind.ClassicSingleFrame,
                        RawData = new byte[] { 0x03, 0x22, 0xF1, 0x90 } },
                new() { Direction = IsoTpFrameDirection.Receive, Kind = IsoTpFrameKind.ClassicSingleFrame,
                        RawData = new byte[] { 0x03, 0x7F, 0x22, 0x78 } },
                new() { Direction = IsoTpFrameDirection.Receive, Kind = IsoTpFrameKind.ClassicSingleFrame,
                        RawData = new byte[] { 0x04, 0x62, 0xF1, 0x90, 0x01 } }
            };

            UdsMessageFormatter.BuildFrameStreamHex(logs, IsoTpFrameDirection.Receive)
                .Should().Be("04 62 F1 90 01");
        }

        [Fact]
        public void BuildFrameStreamHex_ReceiveNegativeThenPositive_ShowsFinalResponseOnly()
        {
            // 首负后正场景（用户截屏实测）：SF(7F 31 75) + SF(71 01 ...)——只显示最终肯定响应
            var logs = new List<IsoTpFrameLog>
            {
                new() { Direction = IsoTpFrameDirection.Send, Kind = IsoTpFrameKind.ClassicSingleFrame,
                        RawData = new byte[] { 0x05, 0x31, 0x01, 0x0F, 0xE1, 0x02, 0xAA, 0xAA } },
                new() { Direction = IsoTpFrameDirection.Receive, Kind = IsoTpFrameKind.ClassicSingleFrame,
                        RawData = new byte[] { 0x03, 0x7F, 0x31, 0x75, 0x01, 0x00, 0x00, 0x00 } },
                new() { Direction = IsoTpFrameDirection.Receive, Kind = IsoTpFrameKind.ClassicSingleFrame,
                        RawData = new byte[] { 0x05, 0x71, 0x01, 0x0F, 0xE1, 0x01, 0x00, 0x00 } }
            };

            UdsMessageFormatter.BuildFrameStreamHex(logs, IsoTpFrameDirection.Receive)
                .Should().Be("05 71 01 0F E1 01 00 00");
        }

        [Fact]
        public void BuildFrameStreamHex_ReceiveMultiPendingThenMultiFrameFinal_ShowsLastSequence()
        {
            // 多次 0x78 + 多帧最终响应：只保留最后一段（FF+CF），前面的 0x78 SF 被重置；
            // 对向 FC 帧照常跳过
            var logs = new List<IsoTpFrameLog>
            {
                new() { Direction = IsoTpFrameDirection.Receive, Kind = IsoTpFrameKind.ClassicSingleFrame,
                        RawData = new byte[] { 0x03, 0x7F, 0x22, 0x78 } },
                new() { Direction = IsoTpFrameDirection.Receive, Kind = IsoTpFrameKind.ClassicSingleFrame,
                        RawData = new byte[] { 0x03, 0x7F, 0x22, 0x78 } },
                new() { Direction = IsoTpFrameDirection.Receive, Kind = IsoTpFrameKind.FirstFrame,
                        RawData = new byte[] { 0x10, 0x0E, 0x62, 0xF1, 0x90, 0x01, 0x02, 0x03 } },
                new() { Direction = IsoTpFrameDirection.Send, Kind = IsoTpFrameKind.FlowControl,
                        RawData = new byte[] { 0x30, 0x00, 0x00, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC } },
                new() { Direction = IsoTpFrameDirection.Receive, Kind = IsoTpFrameKind.ConsecutiveFrame,
                        RawData = new byte[] { 0x21, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A } }
            };

            UdsMessageFormatter.BuildFrameStreamHex(logs, IsoTpFrameDirection.Receive)
                .Should().Be("10 0E 62 F1 90 01 02 03 21 04 05 06 07 08 09 0A");
        }

        [Fact]
        public void BuildFrameStreamHex_MixedDirections_MultiResponse_KeepsSendFirstAttemptAndReceiveLastSequence()
        {
            // 混合场景回归：发送方向"首次尝试"截断不受接收方向"最后一段"重置逻辑影响
            var logs = new List<IsoTpFrameLog>
            {
                new() { Direction = IsoTpFrameDirection.Send, Kind = IsoTpFrameKind.ClassicSingleFrame,
                        RawData = new byte[] { 0x03, 0x22, 0xF1, 0x90 } },
                new() { Direction = IsoTpFrameDirection.Receive, Kind = IsoTpFrameKind.ClassicSingleFrame,
                        RawData = new byte[] { 0x03, 0x7F, 0x22, 0x78 } },
                new() { Direction = IsoTpFrameDirection.Send, Kind = IsoTpFrameKind.ClassicSingleFrame,
                        RawData = new byte[] { 0x03, 0x22, 0xF1, 0x90 } },
                new() { Direction = IsoTpFrameDirection.Receive, Kind = IsoTpFrameKind.ClassicSingleFrame,
                        RawData = new byte[] { 0x04, 0x62, 0xF1, 0x90, 0x01 } }
            };

            UdsMessageFormatter.BuildFrameStreamHex(logs, IsoTpFrameDirection.Send)
                .Should().Be("03 22 F1 90");
            UdsMessageFormatter.BuildFrameStreamHex(logs, IsoTpFrameDirection.Receive)
                .Should().Be("04 62 F1 90 01");
        }

        // ── 请求列 / 响应列 选取口径：多帧流控帧的归属 ──

        private static List<IsoTpFrameLog> BuildMultiFrameRequestLogs()
        {
            return new List<IsoTpFrameLog>
            {
                new() { Direction = IsoTpFrameDirection.Send, Kind = IsoTpFrameKind.FirstFrame,
                        RawData = new byte[] { 0x10, 0x44, 0x31, 0x01, 0x02, 0x02, 0x00, 0x00 } },
                new() { Direction = IsoTpFrameDirection.Receive, Kind = IsoTpFrameKind.FlowControl,
                        RawData = new byte[] { 0x30, 0x00, 0x00, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC } },
                new() { Direction = IsoTpFrameDirection.Send, Kind = IsoTpFrameKind.ConsecutiveFrame,
                        RawData = new byte[] { 0x21, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0xCC } },
                new() { Direction = IsoTpFrameDirection.Receive, Kind = IsoTpFrameKind.CanFdSingleFrame,
                        RawData = new byte[] { 0x03, 0x7F, 0x31, 0x31, 0xCC, 0xCC, 0xCC, 0xCC } }
            };
        }

        /// <summary>多帧请求：ECU 的流控帧属于请求交换，须在请求列按 FF→30→CF 顺序展示。</summary>
        [Fact]
        public void SelectRequestFrames_MultiFrameRequest_IncludesEcuFlowControlBetweenFfAndCf()
        {
            var request = UdsMessageFormatter.SelectRequestFrames(BuildMultiFrameRequestLogs());

            request.Should().HaveCount(3);
            request[0].Kind.Should().Be(IsoTpFrameKind.FirstFrame);
            request[1].Kind.Should().Be(IsoTpFrameKind.FlowControl);
            request[1].Direction.Should().Be(IsoTpFrameDirection.Receive);
            request[2].Kind.Should().Be(IsoTpFrameKind.ConsecutiveFrame);
        }

        /// <summary>
        /// 回归：ECU 对多帧请求的 FC 已在请求列展示，响应列不得再选一次，
        /// 否则同一条帧会在界面出现两次（表现为“收到两次 30 流控帧”）。
        /// </summary>
        [Fact]
        public void SelectExchangeFrames_MultiFrameRequest_ExcludesEcuFlowControl()
        {
            var logs = BuildMultiFrameRequestLogs();

            var exchange = UdsMessageFormatter.SelectExchangeFrames(logs);

            exchange.Should().ContainSingle("响应列只剩真正的响应帧");
            exchange[0].Kind.Should().Be(IsoTpFrameKind.CanFdSingleFrame);

            int fcAcrossColumns = 0;
            foreach (IsoTpFrameLog frame in UdsMessageFormatter.SelectRequestFrames(logs))
            {
                if (frame.Kind == IsoTpFrameKind.FlowControl) fcAcrossColumns++;
            }
            foreach (IsoTpFrameLog frame in exchange)
            {
                if (frame.Kind == IsoTpFrameKind.FlowControl) fcAcrossColumns++;
            }
            fcAcrossColumns.Should().Be(1, "同一 ECU 流控帧不得在请求列与响应列各显示一次");
        }

        /// <summary>接收多帧响应时，测试端发出的 TX 流控帧属于响应交换，仍须保留在响应列。</summary>
        [Fact]
        public void SelectExchangeFrames_MultiFrameResponse_KeepsTesterFlowControl()
        {
            var logs = new List<IsoTpFrameLog>
            {
                new() { Direction = IsoTpFrameDirection.Receive, Kind = IsoTpFrameKind.FirstFrame,
                        RawData = new byte[] { 0x10, 0x0E, 0x62, 0xF1, 0x90, 0x01, 0x02, 0x03 } },
                new() { Direction = IsoTpFrameDirection.Send, Kind = IsoTpFrameKind.FlowControl,
                        RawData = new byte[] { 0x30, 0x00, 0x00, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC } },
                new() { Direction = IsoTpFrameDirection.Receive, Kind = IsoTpFrameKind.ConsecutiveFrame,
                        RawData = new byte[] { 0x21, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A } }
            };

            var exchange = UdsMessageFormatter.SelectExchangeFrames(logs);

            exchange.Should().HaveCount(3, "测试端 TX 流控帧属于响应交换");
            exchange[1].Kind.Should().Be(IsoTpFrameKind.FlowControl);
            exchange[1].Direction.Should().Be(IsoTpFrameDirection.Send);
        }
    }
}
