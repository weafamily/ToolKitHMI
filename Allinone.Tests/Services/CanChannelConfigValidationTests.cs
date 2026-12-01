using System;
using Allinone.Services.Can.Common;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 通道配置校验：波特率/FD 依赖/位时序归属，以及新增字段的相等性与克隆。
    /// </summary>
    public class CanChannelConfigValidationTests
    {
        [Fact]
        public void DefaultClassicConfig_IsValid()
        {
            var config = new CanChannelConfig(3, 500_000);

            config.ChannelNumber.Should().Be(3);
            config.Baudrate.Should().Be(500_000);
            config.IsCanFdEnabled.Should().BeFalse();
            config.BitTiming.Should().BeNull();
            config.FdBitTiming.Should().BeNull();
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(1_000_001)]
        public void InvalidArbitrationBaudrate_Throws(int baudrate)
        {
            var act = () => new CanChannelConfig(0, baudrate);

            act.Should().Throw<ArgumentOutOfRangeException>().Which.ParamName.Should().Be("baudrate");
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(8_000_001)]
        public void FdEnabled_InvalidFdBaudrate_Throws(int fdBaudrate)
        {
            var act = () => new CanChannelConfig(0, 500_000, fdBaudrate, isCanFdEnabled: true);

            act.Should().Throw<ArgumentOutOfRangeException>().Which.ParamName.Should().Be("fdBaudrate");
        }

        [Fact]
        public void BrsEnabled_DataRateNotAboveArbitration_Throws()
        {
            var act = () => new CanChannelConfig(0, 500_000, 500_000,
                isCanFdEnabled: true, enableBitRateSwitch: true);

            act.Should().Throw<ArgumentOutOfRangeException>().Which.ParamName.Should().Be("fdBaudrate");
        }

        [Fact]
        public void FdWithoutBrs_SameDataRate_IsAllowed()
        {
            var config = new CanChannelConfig(0, 500_000, 500_000,
                isCanFdEnabled: true, enableBitRateSwitch: false);

            config.EnableBitRateSwitch.Should().BeFalse();
        }

        [Fact]
        public void FdBitTiming_WithoutFdEnabled_Throws()
        {
            var act = () => new CanChannelConfig(0, 500_000,
                bitTiming: CanBitTiming.FromSamplePoint(80),
                fdBitTiming: CanBitTiming.FromSamplePoint(75));

            act.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("fdBitTiming");
        }

        [Fact]
        public void TdcOnArbitrationTiming_Throws()
        {
            var act = () => new CanChannelConfig(0, 500_000,
                bitTiming: CanBitTiming.FromSamplePoint(80, tdc: true));

            act.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("bitTiming");
        }

        [Fact]
        public void ValidFdConfigWithTiming_IsPreserved()
        {
            var arb = CanBitTiming.FromSamplePoint(80);
            var fd = CanBitTiming.FromSamplePoint(75, sjw: 2, tdc: true);

            var config = new CanChannelConfig(0, 500_000, 2_000_000,
                isCanFdEnabled: true, enableBitRateSwitch: true,
                bitTiming: arb, fdBitTiming: fd);

            config.BitTiming.Should().Be(arb);
            config.FdBitTiming.Should().Be(fd);
            config.FdBitTiming!.Tdc.Should().BeTrue();
        }

        [Fact]
        public void Equality_IncludesBitTiming()
        {
            var without = new CanChannelConfig(0, 500_000);
            var withTiming = without.WithBitTiming(CanBitTiming.FromSamplePoint(80));
            var sameTiming = without.WithBitTiming(CanBitTiming.FromSamplePoint(80));
            var otherTiming = without.WithBitTiming(CanBitTiming.FromSamplePoint(75));

            withTiming.Should().Be(sameTiming);
            withTiming.GetHashCode().Should().Be(sameTiming.GetHashCode());
            withTiming.Should().NotBe(otherTiming);
            withTiming.Should().NotBe(without);
        }

        [Fact]
        public void Clone_PreservesBitTiming()
        {
            var arb = CanBitTiming.FromSamplePoint(80);
            var fd = CanBitTiming.FromSamplePoint(75, tdc: true);
            var config = new CanChannelConfig(0, 500_000, 2_000_000,
                isCanFdEnabled: true, enableBitRateSwitch: true,
                bitTiming: arb, fdBitTiming: fd);

            var clone = (CanChannelConfig)config.Clone();

            clone.Should().Be(config);
            clone.BitTiming.Should().Be(arb);
            clone.FdBitTiming.Should().Be(fd);
        }

        [Fact]
        public void ToString_ShowsBitTiming()
        {
            var config = new CanChannelConfig(0, 500_000)
                .WithBitTiming(CanBitTiming.FromSamplePoint(80));

            config.ToString().Should().Contain("BT[").And.Contain("80");
        }
    }
}
