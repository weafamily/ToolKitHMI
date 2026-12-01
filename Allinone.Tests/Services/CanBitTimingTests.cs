using System;
using Allinone.Services.Can.Common;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 位时序模型与求解器契约：显式 TSEG、采样点求解、SJW 约束与量化数选择。
    /// </summary>
    public class CanBitTimingTests
    {
        [Fact]
        public void FromSegments_CarriesExplicitValues_AndDerivesSamplePoint()
        {
            var timing = CanBitTiming.FromSegments(tseg1: 15, tseg2: 4, sjw: 4);

            timing.UsesExplicitSegments.Should().BeTrue();
            timing.Tseg1.Should().Be(15);
            timing.Tseg2.Should().Be(4);
            timing.Sjw.Should().Be(4);
            timing.SamplePointPercent.Should().BeApproximately(80.0, 1e-9);
            timing.Tdc.Should().BeFalse();
        }

        [Theory]
        [InlineData(0, 4, 1)]
        [InlineData(256, 4, 1)]
        [InlineData(15, 0, 1)]
        [InlineData(15, 256, 1)]
        [InlineData(15, 4, 0)]
        [InlineData(15, 4, 5)]   // SJW 不得超过 min(TSEG1, TSEG2)
        public void FromSegments_InvalidValues_Throw(int tseg1, int tseg2, int sjw)
        {
            var act = () => CanBitTiming.FromSegments(tseg1, tseg2, sjw);

            act.Should().Throw<ArgumentOutOfRangeException>();
        }

        [Theory]
        [InlineData(0)]
        [InlineData(100)]
        [InlineData(-1)]
        [InlineData(double.NaN)]
        public void FromSamplePoint_OutOfRange_Throws(double samplePoint)
        {
            var act = () => CanBitTiming.FromSamplePoint(samplePoint);

            act.Should().Throw<ArgumentOutOfRangeException>();
        }

        [Theory]
        [InlineData(125_000, 80.0)]
        [InlineData(250_000, 75.0)]
        [InlineData(500_000, 80.0)]
        [InlineData(1_000_000, 80.0)]
        [InlineData(2_000_000, 80.0)]
        [InlineData(5_000_000, 80.0)]
        public void Solver_AchievesRequestedSamplePointWithinTolerance(int bitrate, double samplePoint)
        {
            var timing = CanBitTiming.FromSamplePoint(samplePoint);

            var (tseg1, tseg2, sjw) = BitTimingSolver.Resolve(timing, bitrate, isFd: bitrate > 1_000_000);

            tseg1.Should().BeGreaterThanOrEqualTo(1);
            tseg2.Should().BeGreaterThanOrEqualTo(1);
            sjw.Should().BeInRange(1, Math.Min(tseg1, tseg2));
            BitTimingSolver.SamplePointPercent(tseg1, tseg2)
                .Should().BeApproximately(samplePoint, 2.0);
        }

        [Fact]
        public void Solver_500K80_UsesTwentyQuanta_Exact()
        {
            var (tseg1, tseg2, sjw) = BitTimingSolver.Resolve(
                CanBitTiming.FromSamplePoint(80), 500_000, isFd: false);

            (tseg1, tseg2, sjw).Should().Be((15, 4, 4));
        }

        [Fact]
        public void Solver_5M_UsesSixteenQuanta()
        {
            var (tseg1, tseg2, _) = BitTimingSolver.Resolve(
                CanBitTiming.FromSamplePoint(80), 5_000_000, isFd: true);

            (tseg1, tseg2).Should().Be((12, 3));
            BitTimingSolver.SamplePointPercent(tseg1, tseg2).Should().BeApproximately(81.25, 1e-9);
        }

        [Theory]
        [InlineData(4_000_000, 20)]
        [InlineData(4_000_001, 16)]
        [InlineData(8_000_000, 16)]
        public void ChooseQuantumCount_ChangesAtHighSpeed(int bitrate, int expected)
            => BitTimingSolver.ChooseQuantumCount(bitrate, isFd: true).Should().Be(expected);

        [Fact]
        public void Solver_ExplicitSegments_AreReturnedAsIs()
        {
            var timing = CanBitTiming.FromSegments(13, 2, 2);

            BitTimingSolver.Resolve(timing, 1_000_000, isFd: false).Should().Be((13, 2, 2));
        }

        [Fact]
        public void Solver_ExplicitSjw_IsClampedToSegmentMinimum()
        {
            var timing = CanBitTiming.FromSamplePoint(80, sjw: 10);

            var (tseg1, tseg2, sjw) = BitTimingSolver.Resolve(timing, 500_000, isFd: false);

            sjw.Should().Be(Math.Min(tseg1, tseg2));
        }

        [Fact]
        public void Solver_NullTiming_Throws()
        {
            var act = () => BitTimingSolver.Resolve(null!, 500_000, isFd: false);

            act.Should().Throw<ArgumentNullException>();
        }

        [Fact]
        public void Tdc_IsModeledOnFdTiming()
        {
            CanBitTiming.FromSamplePoint(75, tdc: true).Tdc.Should().BeTrue();
            CanBitTiming.FromSegments(10, 5, 2, tdc: true).Tdc.Should().BeTrue();
        }
    }
}
