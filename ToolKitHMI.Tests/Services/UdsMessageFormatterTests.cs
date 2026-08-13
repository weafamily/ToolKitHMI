using System;
using FluentAssertions;
using ToolKitHMI.Services.Uds.Common;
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
    }
}
