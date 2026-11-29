using Allinone.Services.Can.Common;
using Allinone.Services.Can.J1939;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// J1939 单帧 PGN 标注：普通报文生成 PGN/SA/DA，TP 帧与非 J1939 帧不标注。
    /// </summary>
    public class J1939FrameAnnotatorTests
    {
        [Fact]
        public void Pdu2SingleFrame_IsAnnotatedWithPgnAndAddresses()
        {
            CanMessage message = Frame(BuildId(6, 0xFE, 0xF1, 0x00));

            J1939FrameAnnotator.BuildAnnotation(message)
                .Should().Be("J1939 PGN=0xFEF1 SA=0x00 DA=0xFF");
        }

        [Fact]
        public void Pdu1AddressedFrame_ShowsDestinationAddress()
        {
            CanMessage message = Frame(BuildId(3, 0xEA, 0x22, 0x11));

            J1939FrameAnnotator.BuildAnnotation(message)
                .Should().Be("J1939 PGN=0xEA00 SA=0x11 DA=0x22");
        }

        [Theory]
        [InlineData(0xEC)]
        [InlineData(0xEB)]
        public void TransportProtocolFrames_AreNotAnnotated(byte pf)
        {
            CanMessage message = Frame(BuildId(6, pf, 0xFF, 0x00));

            J1939FrameAnnotator.BuildAnnotation(message).Should().BeNull();
        }

        [Fact]
        public void StandardFrame_IsNotAnnotated()
        {
            var message = new CanMessage(0, 0, 0x123, new byte[] { 0x01 }, CanDirectionType.Rx);

            J1939FrameAnnotator.BuildAnnotation(message).Should().BeNull();
        }

        [Fact]
        public void AppendAnnotation_KeepsExistingDecodedSignals()
        {
            CanMessage message = Frame(BuildId(6, 0xFE, 0xF1, 0x00));

            J1939FrameAnnotator.AppendAnnotation("EngineSpeed=1000 rpm", message)
                .Should().Be("EngineSpeed=1000 rpm | J1939 PGN=0xFEF1 SA=0x00 DA=0xFF");
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void AppendAnnotation_ReturnsAnnotationWhenDecodedSignalsEmpty(string? decodedSignals)
        {
            CanMessage message = Frame(BuildId(6, 0xFE, 0xF1, 0x00));

            J1939FrameAnnotator.AppendAnnotation(decodedSignals, message)
                .Should().Be("J1939 PGN=0xFEF1 SA=0x00 DA=0xFF");
        }

        [Fact]
        public void AppendAnnotation_LeavesNonJ1939TextUnchanged()
        {
            var message = new CanMessage(0, 0, 0x123, new byte[] { 0x01 }, CanDirectionType.Rx);

            J1939FrameAnnotator.AppendAnnotation("Speed=10", message).Should().Be("Speed=10");
            J1939FrameAnnotator.AppendAnnotation(null, message).Should().BeEmpty();
        }

        private static CanMessage Frame(uint id)
            => new CanMessage(
                timestampUs: 0,
                channel: 0,
                id: id,
                data: new byte[8],
                direction: CanDirectionType.Rx,
                isExtended: true);

        private static uint BuildId(byte priority, byte pf, byte ps, byte sa)
            => ((uint)priority << 26) | ((uint)pf << 16) | ((uint)ps << 8) | sa;
    }
}
