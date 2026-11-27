using System;
using Allinone.Services.Can.Common;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 阶段 2A：CAN DLC 与数据长度换算契约。
    /// 经典 CAN 与 CAN FD 的 DLC 编码语义不同，集中在本类避免各驱动/VM 各自换算。
    /// </summary>
    public class CanDlcTests
    {
        [Theory]
        [InlineData(0, 0)]
        [InlineData(1, 1)]
        [InlineData(8, 8)]
        [InlineData(9, 12)]
        [InlineData(10, 16)]
        [InlineData(11, 20)]
        [InlineData(12, 24)]
        [InlineData(13, 32)]
        [InlineData(14, 48)]
        [InlineData(15, 64)]
        [InlineData(16, 16)]
        public void DlcToLength_MapsClassicAndFdEncodings(int dlc, int expected)
        {
            CanDlc.DlcToLength(dlc).Should().Be(expected);
        }

        [Theory]
        [InlineData(0, 0)]
        [InlineData(8, 8)]
        public void LengthToDlc_ClassicRange_ReturnsSameDlc(int length, int expected)
        {
            CanDlc.LengthToDlc(length, isCanFd: false).Should().Be(expected);
        }

        [Fact]
        public void LengthToDlc_ClassicOver8_Throws()
        {
            var act = () => CanDlc.LengthToDlc(9, isCanFd: false);
            act.Should().Throw<ArgumentOutOfRangeException>();
        }

        [Theory]
        [InlineData(9, 9)]
        [InlineData(12, 9)]
        [InlineData(13, 10)]
        [InlineData(16, 10)]
        [InlineData(17, 11)]
        [InlineData(24, 12)]
        [InlineData(32, 13)]
        [InlineData(33, 14)]
        [InlineData(48, 14)]
        [InlineData(49, 15)]
        [InlineData(64, 15)]
        public void LengthToDlc_FdRange_RoundsUpToCanonicalDlc(int length, int expected)
        {
            CanDlc.LengthToDlc(length, isCanFd: true).Should().Be(expected);
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(65)]
        public void LengthToDlc_FdOutOfRange_Throws(int length)
        {
            var act = () => CanDlc.LengthToDlc(length, isCanFd: true);
            act.Should().Throw<ArgumentOutOfRangeException>();
        }

        [Theory]
        [InlineData(0, true)]
        [InlineData(8, true)]
        [InlineData(9, false)]
        [InlineData(12, true)]
        [InlineData(16, true)]
        [InlineData(20, true)]
        [InlineData(24, true)]
        [InlineData(32, true)]
        [InlineData(48, true)]
        [InlineData(50, false)]
        [InlineData(64, true)]
        [InlineData(65, false)]
        [InlineData(-1, false)]
        public void IsValidFdLength_RecognizesOnlyCanonicalLengths(int length, bool expected)
        {
            CanDlc.IsValidFdLength(length).Should().Be(expected);
        }

        [Fact]
        public void DlcAndLength_RoundTripForCanonicalValues()
        {
            foreach (int dlc in new[] { 0, 8, 9, 10, 11, 12, 13, 14, 15 })
            {
                int length = CanDlc.DlcToLength(dlc);
                CanDlc.LengthToDlc(length, isCanFd: dlc > 8).Should().Be(dlc,
                    $"DLC {dlc} → {length} 字节 应可无损还原");
            }
        }
    }
}
