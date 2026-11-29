using System;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.J1939;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// J1939 标识符解析：PGN、PDU1/PDU2、目标地址与 TP 类型识别。
    /// </summary>
    public class J1939IdentifierTests
    {
        [Fact]
        public void Pdu2_IncludesGroupExtensionInPgnAndIsBroadcast()
        {
            // 0x18FEF100：priority=6, PF=0xFE, PS=0xF1, SA=0x00
            var id = J1939Identifier.FromId(BuildId(6, 0xFE, 0xF1, 0x00));

            id.Priority.Should().Be(6);
            id.PduFormat.Should().Be(0xFE);
            id.SourceAddress.Should().Be(0x00);
            id.Pgn.Should().Be(0xFEF1);
            id.IsBroadcast.Should().BeTrue();
            id.DestinationAddress.Should().Be(0xFF);
        }

        [Fact]
        public void Pdu1_UsesPsAsDestinationAndExcludesItFromPgn()
        {
            // 0x0CEA2211：priority=3, PF=0xEA, DA=0x22, SA=0x11
            var id = J1939Identifier.FromId(BuildId(3, 0xEA, 0x22, 0x11));

            id.Priority.Should().Be(3);
            id.Pgn.Should().Be(0xEA00);
            id.IsBroadcast.Should().BeFalse();
            id.DestinationAddress.Should().Be(0x22);
            id.SourceAddress.Should().Be(0x11);
        }

        [Fact]
        public void Pdu1_WithGlobalDestination_IsBroadcast()
        {
            var id = J1939Identifier.FromId(BuildId(6, 0xEA, 0xFF, 0x00));

            id.IsBroadcast.Should().BeTrue();
            id.DestinationAddress.Should().Be(0xFF);
            id.Pgn.Should().Be(0xEA00);
        }

        [Theory]
        [InlineData(0xEC, 0xEC00u)]
        [InlineData(0xEB, 0xEB00u)]
        public void TransportProtocolFrames_AreRecognized(byte pf, uint expectedPgn)
        {
            var id = J1939Identifier.FromId(BuildId(7, pf, 0x33, 0x44));

            id.Pgn.Should().Be(expectedPgn);
            id.DestinationAddress.Should().Be(0x33);
            id.IsTransportProtocolConnectionManagement.Should().Be(pf == 0xEC);
            id.IsTransportProtocolData.Should().Be(pf == 0xEB);
        }

        [Fact]
        public void TryParse_RejectsStandardFrames()
        {
            var standard = new CanMessage(0, 0, 0x123, new byte[] { 0x01 }, CanDirectionType.Rx);

            J1939Identifier.TryParse(standard, out _).Should().BeFalse();
        }

        [Fact]
        public void TryParse_AcceptsExtendedFrames()
        {
            var extended = new CanMessage(0, 0, BuildId(6, 0xFE, 0xF1, 0x00),
                new byte[] { 0x01 }, CanDirectionType.Rx, isExtended: true);

            J1939Identifier.TryParse(extended, out var id).Should().BeTrue();
            id.Pgn.Should().Be(0xFEF1);
        }

        [Fact]
        public void FromId_RejectsMoreThan29Bits()
        {
            var act = () => J1939Identifier.FromId(0x20000000);

            act.Should().Throw<ArgumentOutOfRangeException>();
        }

        [Fact]
        public void DataPageBit_IsIncludedInPgn()
        {
            uint id = BuildId(6, 0xFE, 0x10, 0x00) | (1u << 24);

            var parsed = J1939Identifier.FromId(id);

            parsed.DataPage.Should().BeTrue();
            parsed.Pgn.Should().Be(0x1FE10);
        }

        [Fact]
        public void ExtendedDataPage_IsParsedButNotPartOfPgn()
        {
            uint id = BuildId(6, 0xFE, 0x10, 0x00) | (1u << 25);

            var parsed = J1939Identifier.FromId(id);

            parsed.ExtendedDataPage.Should().BeTrue();
            parsed.Pgn.Should().Be(0xFE10);
        }

        [Fact]
        public void TryParse_NullMessage_ReturnsFalse()
        {
            J1939Identifier.TryParse(null!, out _).Should().BeFalse();
        }

        [Fact]
        public void GetDisplayText_ContainsPgnAndAddresses()
        {
            var id = J1939Identifier.FromId(BuildId(6, 0xEA, 0x22, 0x11));

            id.GetDisplayText().Should().Contain("PGN 0xEA00")
                .And.Contain("SA 0x11")
                .And.Contain("DA 0x22");
        }

        private static uint BuildId(byte priority, byte pf, byte ps, byte sa)
            => ((uint)priority << 26) | ((uint)pf << 16) | ((uint)ps << 8) | sa;
    }
}
