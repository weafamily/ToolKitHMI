using System;
using Allinone.Services.Can.Common;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    public class CanFilterTests
    {
        private static CanMessage Frame(uint id, bool extended, int channel = 0) =>
            new CanMessage(
                timestampUs: 0,
                channel: channel,
                id: id,
                data: new byte[] { 0x01 },
                direction: CanDirectionType.Rx,
                frameFormat: CanFrameFormat.CAN,
                isCanFd: false,
                bitRateSwitch: false,
                allowTimeoutRetry: true,
                isExtended: extended);

        [Fact]
        public void All_MatchesStandardAndExtended()
        {
            var filter = CanFilter.All();

            filter.Matches(Frame(0x123, extended: false)).Should().BeTrue();
            filter.Matches(Frame(0x18FF50E5, extended: true)).Should().BeTrue();
        }

        [Fact]
        public void Standard_RejectsExtended()
        {
            var filter = CanFilter.Standard();

            filter.Matches(Frame(0x123, extended: false)).Should().BeTrue();
            filter.Matches(Frame(0x18FF50E5, extended: true)).Should().BeFalse();
        }

        [Fact]
        public void Extended_RejectsStandard()
        {
            var filter = CanFilter.Extended();

            filter.Matches(Frame(0x18FF50E5, extended: true)).Should().BeTrue();
            filter.Matches(Frame(0x123, extended: false)).Should().BeFalse();
        }

        [Fact]
        public void IdMask_MatchesOnlyMaskedBits()
        {
            // 0x18FF50xx 段：掩码 0x1FFFFF00
            var filter = CanFilter.IdMask(0x18FF5000, 0x1FFFFF00, isExtended: true);

            filter.Matches(Frame(0x18FF5001, extended: true)).Should().BeTrue();
            filter.Matches(Frame(0x18FF50E5, extended: true)).Should().BeTrue();
            filter.Matches(Frame(0x18FF5101, extended: true)).Should().BeFalse();
        }

        [Fact]
        public void IdMask_WithFrameTypeConstraint_RejectsMismatchedFrameType()
        {
            var filter = CanFilter.IdMask(0x123, 0x7FF, isExtended: false);

            filter.Matches(Frame(0x123, extended: false)).Should().BeTrue();
            filter.Matches(Frame(0x123, extended: true)).Should().BeFalse();
        }

        [Fact]
        public void IdMask_WithoutFrameTypeConstraint_MatchesBoth()
        {
            var filter = CanFilter.IdMask(0x123, 0x7FF);

            filter.Matches(Frame(0x123, extended: false)).Should().BeTrue();
            filter.Matches(Frame(0x123, extended: true)).Should().BeTrue();
        }

        [Fact]
        public void Range_MatchesInclusiveBounds()
        {
            var filter = CanFilter.Range(0x100, 0x1FF, isExtended: false);

            filter.Matches(Frame(0x100, extended: false)).Should().BeTrue("起点包含在范围内");
            filter.Matches(Frame(0x180, extended: false)).Should().BeTrue();
            filter.Matches(Frame(0x1FF, extended: false)).Should().BeTrue("终点包含在范围内");
            filter.Matches(Frame(0x0FF, extended: false)).Should().BeFalse();
            filter.Matches(Frame(0x200, extended: false)).Should().BeFalse();
        }

        [Fact]
        public void Range_WithFrameTypeConstraint_RejectsMismatchedFrameType()
        {
            var filter = CanFilter.Range(0x100, 0x1FF, isExtended: false);

            filter.Matches(Frame(0x180, extended: false)).Should().BeTrue();
            filter.Matches(Frame(0x180, extended: true)).Should().BeFalse();
        }

        [Fact]
        public void Range_InvalidBounds_Throws()
        {
            Action act = () => CanFilter.Range(0x200, 0x100);

            act.Should().Throw<ArgumentException>("范围起点不得大于终点");
        }

        [Fact]
        public void Range_StandardIdOutOfRange_Throws()
        {
            Action act = () => CanFilter.Range(0x100, 0x800, isExtended: false);

            act.Should().Throw<ArgumentException>();
        }

        [Fact]
        public void IdMask_InvalidId_Throws()        {
            Action act = () => CanFilter.IdMask(0x20000000, 0x1FFFFFFF);

            act.Should().Throw<ArgumentOutOfRangeException>();
        }

        [Fact]
        public void IdMask_StandardIdOutOfRange_Throws()
        {
            Action act = () => CanFilter.IdMask(0x800, 0x7FF, isExtended: false);

            act.Should().Throw<ArgumentException>();
        }
    }
}
