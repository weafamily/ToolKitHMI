using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services.Uds.Core;
using ToolKitHMI.Services.Uds.Presentation;
using Xunit;

namespace ToolKitHMI.Tests.Services
{
    /// <summary>
    /// UdsLogDetailComposer 策略链测试 — 详情面板 9 类条目的条件与组合顺序。
    /// 纯模型、无 UI 依赖，直接驱动组合器，验证与重构前 RefreshLogDetailItems 行为逐条等价。
    ///
    /// 数据约定（与 AC-55/56 及生产 UdsProtocolStack 一致）：
    ///   RequestData    = 含 ISO-TP PCI 的原始帧 hex（如 "03 22 F1 90"）
    ///   ResponsePayload= 已去帧的 UDS 响应 hex，SID 打头、无 PCI（如 "62 F1 90 48 65 6C 6C 6F"）
    /// </summary>
    public class UdsLogDetailComposerTests
    {
        private static UdsLogDetailComposer CreateComposer()
            => UdsLogDetailComposer.CreateDefault(new UdsErrorPresenterRegistry());

        // ═══════════════════════════════════════════════════════════
        //  固定两件套
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void Build_AnyEntry_ReturnsServiceStatusInOrder()
        {
            var composer = CreateComposer();

            var items = composer.Build(new UdsLogEntry());

            items.Select(i => i.Label).Should().Equal("服务", "状态");
        }

        // ═══════════════════════════════════════════════════════════
        //  错误条目
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void Build_NegativeEntry_ReturnsErrorItem()
        {
            var composer = CreateComposer();
            var entry = new UdsLogEntry { Status = UdsResponseStatus.Negative, NrcCode = 0x35 };

            var items = composer.Build(entry);

            var error = items.Should().Contain(i => i.Label == "错误").Which;
            error.Value.Should().Be("NRC=0x35（密钥无效 (invalidKey)）");
        }

        [Fact]
        public void Build_PositiveEntry_NoErrorItem()
        {
            var composer = CreateComposer();
            var entry = new UdsLogEntry { Status = UdsResponseStatus.Positive, IsPositive = true };

            composer.Build(entry).Should().NotContain(i => i.Label == "错误");
        }

        // ═══════════════════════════════════════════════════════════
        //  StatusMask 条目
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void Build_0x19WithMask08_ReturnsStatusMaskBit3()
        {
            var composer = CreateComposer();
            var entry = new UdsLogEntry { RequestData = "03 19 02 08" };

            var mask = composer.Build(entry).Should().Contain(i => i.Label == "StatusMask").Which;

            mask.Value.Should().Contain("0x08");
            mask.Value.Should().Contain("Bit3");
            mask.Value.Should().Contain("ConfirmedDTC");
        }

        [Fact]
        public void Build_0x19SubFn0A_NoStatusMask()
        {
            var composer = CreateComposer();
            var entry = new UdsLogEntry { RequestData = "02 19 0A" };

            composer.Build(entry).Should().NotContain(i => i.Label == "StatusMask");
        }

        [Fact]
        public void Build_Non0x19_NoStatusMask()
        {
            var composer = CreateComposer();
            var entry = new UdsLogEntry { RequestData = "03 22 F1 90" };

            composer.Build(entry).Should().NotContain(i => i.Label == "StatusMask");
        }

        [Fact]
        public void Build_0x19WithZeroMask_ReturnsNoMatchMessage()
        {
            var composer = CreateComposer();
            var entry = new UdsLogEntry { RequestData = "03 19 02 00" };

            var mask = composer.Build(entry).Should().Contain(i => i.Label == "StatusMask").Which;

            mask.Value.Should().Contain("无匹配状态统计所有DTC");
        }

        // ═══════════════════════════════════════════════════════════
        //  ISO-TP Frames 条目
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void Build_EmptyFrameLogs_NoIsoTpFrames()
        {
            var composer = CreateComposer();
            var entry = new UdsLogEntry { FrameLogs = Array.Empty<IsoTpFrameLog>() };

            composer.Build(entry).Should().NotContain(i => i.Label == "ISO-TP Frames");
        }

        [Fact]
        public void Build_NonEmptyFrameLogs_ReturnsIsoTpFramesWithKindDisplay()
        {
            var composer = CreateComposer();
            var entry = new UdsLogEntry
            {
                FrameLogs = new List<IsoTpFrameLog>
                {
                    new IsoTpFrameLog
                    {
                        Direction = IsoTpFrameDirection.Send,
                        CanId = 0x7E4,
                        Kind = IsoTpFrameKind.ClassicSingleFrame,
                        Pci = 0x03,
                        RawData = new byte[] { 0x03, 0x22, 0xF1, 0x90, 0xAA, 0xAA, 0xAA, 0xAA }
                    }
                }
            };

            var frames = composer.Build(entry).Should().Contain(i => i.Label == "ISO-TP Frames").Which;

            frames.Value.Should().Contain("SF");
            frames.Value.Should().Contain("0x7E4");
            frames.Value.Should().Contain("[08]");
        }

        // ═══════════════════════════════════════════════════════════
        //  Payload 条目
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void Build_PositiveResponseWithPayload_ReturnsLengthAndHex()
        {
            var composer = CreateComposer();
            var entry = new UdsLogEntry
            {
                RequestData = "03 22 F1 90",
                ResponsePayload = "62 F1 90 48 65 6C 6C 6F"
            };

            var payload = composer.Build(entry).Should().Contain(i => i.Label == "Payload").Which;

            payload.Value.Should().StartWith("Length:5 Byte");
            payload.Value.Should().Contain("48 65 6C 6C 6F");
        }

        [Fact]
        public void Build_NegativeResponse_ReturnsLengthZeroOnly()
        {
            var composer = CreateComposer();
            var entry = new UdsLogEntry
            {
                RequestData = "03 22 F1 90",
                ResponsePayload = "7F 22 31"
            };

            var payload = composer.Build(entry).Should().Contain(i => i.Label == "Payload").Which;

            payload.Value.Should().Be($"Length:0 Byte{Environment.NewLine}");
        }

        [Fact]
        public void Build_EmptyResponsePayload_NoPayload()
        {
            var composer = CreateComposer();
            var entry = new UdsLogEntry { RequestData = "03 22 F1 90", ResponsePayload = string.Empty };

            composer.Build(entry).Should().NotContain(i => i.Label == "Payload");
        }

        // ═══════════════════════════════════════════════════════════
        //  ASCII 条目
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void Build_PositiveResponseWithPrintablePayload_ReturnsAscii()
        {
            var composer = CreateComposer();
            var entry = new UdsLogEntry
            {
                RequestData = "03 22 F1 90",
                ResponsePayload = "62 F1 90 48 65 6C 6C 6F"
            };

            var ascii = composer.Build(entry).Should().Contain(i => i.Label == "ASCII").Which;

            ascii.Value.Should().Be("Hello");
        }

        [Fact]
        public void Build_NegativeResponse_NoAscii()
        {
            var composer = CreateComposer();
            var entry = new UdsLogEntry
            {
                RequestData = "03 22 F1 90",
                ResponsePayload = "7F 22 31"
            };

            composer.Build(entry).Should().NotContain(i => i.Label == "ASCII");
        }

        [Fact]
        public void Build_ResponseWithoutPayload_NoAscii()
        {
            var composer = CreateComposer();
            var entry = new UdsLogEntry
            {
                RequestData = "03 22 F1 90",
                ResponsePayload = "62 F1 90"
            };

            composer.Build(entry).Should().NotContain(i => i.Label == "ASCII");
        }

        [Fact]
        public void Build_Non0x22Service_WithPrintablePayload_NoAscii()
        {
            // 用户要求：ASCII 仅针对 0x22 服务；0x2E（按标识符写入）即使有可打印净荷也不显示 ASCII
            var composer = CreateComposer();
            var entry = new UdsLogEntry
            {
                RequestData = "2E F1 90 48 65 6C 6C 6F",
                ResponsePayload = "6E F1 90 48 65 6C 6C 6F"
            };

            composer.Build(entry).Should().NotContain(i => i.Label == "ASCII");
        }

        // ═══════════════════════════════════════════════════════════
        //  DTC 条目
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void Build_0x19RequestWithPositiveResponse_ReturnsDtc()
        {
            var composer = CreateComposer();
            var entry = new UdsLogEntry
            {
                RequestData = "03 19 02 08",
                ResponsePayload = "59 02 FF AA BB CC 01"
            };

            var dtc = composer.Build(entry).Should().Contain(i => i.Label == "DTC").Which;

            dtc.Value.Should().NotBeNullOrEmpty();
        }

        [Fact]
        public void Build_0x19RequestWithNegativeResponse_NoDtc()
        {
            var composer = CreateComposer();
            var entry = new UdsLogEntry
            {
                RequestData = "03 19 02 08",
                ResponsePayload = "7F 19 33"
            };

            composer.Build(entry).Should().NotContain(i => i.Label == "DTC");
        }

        // ═══════════════════════════════════════════════════════════
        //  组合顺序
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void Build_0x22Entry_ReturnsLabelsInCanonicalOrder()
        {
            var composer = CreateComposer();
            var entry = new UdsLogEntry
            {
                Direction = "TX",
                Service = "0x22",
                Status = UdsResponseStatus.Validation,
                StatusDetail = "响应长度不匹配",
                RequestData = "03 22 F1 90",
                ResponsePayload = "62 F1 90 48 65 6C 6C 6F",
                FrameLogs = new List<IsoTpFrameLog>
                {
                    new IsoTpFrameLog
                    {
                        Direction = IsoTpFrameDirection.Send,
                        CanId = 0x7E4,
                        Kind = IsoTpFrameKind.ClassicSingleFrame,
                        Pci = 0x03,
                        RawData = new byte[] { 0x03, 0x22, 0xF1, 0x90, 0xAA, 0xAA, 0xAA, 0xAA }
                    }
                }
            };

            var labels = composer.Build(entry).Select(i => i.Label).ToList();

            // ASCII 仅针对 0x22 服务；StatusMask/DTC 仅针对 0x19——单条目不可能同时出现全部 8 项，
            // 此处断言 0x22 条目的规范顺序（含 ASCII）。
            labels.Should().Equal(
                "服务", "状态", "错误", "ISO-TP Frames", "Payload", "ASCII");
        }

        [Fact]
        public void Build_0x19Entry_ReturnsDtcAndStatusMaskRelevantOrder()
        {
            var composer = CreateComposer();
            var entry = new UdsLogEntry
            {
                Direction = "TX",
                Service = "0x19",
                Status = UdsResponseStatus.Validation,
                StatusDetail = "响应长度不匹配",
                RequestData = "03 19 02 08",
                ResponsePayload = "59 02 FF AA BB CC 01",
                FrameLogs = new List<IsoTpFrameLog>
                {
                    new IsoTpFrameLog
                    {
                        Direction = IsoTpFrameDirection.Send,
                        CanId = 0x7E4,
                        Kind = IsoTpFrameKind.ClassicSingleFrame,
                        Pci = 0x03,
                        RawData = new byte[] { 0x03, 0x19, 0x02, 0x08, 0xAA, 0xAA, 0xAA, 0xAA }
                    }
                }
            };

            var labels = composer.Build(entry).Select(i => i.Label).ToList();

            // 0x19 条目：含 StatusMask 与 DTC，因非 0x22 服务不出现 ASCII
            labels.Should().Equal(
                "服务", "状态", "错误", "StatusMask", "ISO-TP Frames", "Payload", "DTC");
        }
    }
}
