using System;
using System.Threading.Tasks;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Hardware;
using Allinone.Services.Can.Trace;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 通道上限契约：模型层、配置层、回放映射与虚拟驱动统一为 64（0~63）。
    /// </summary>
    public class CanChannelLimitTests
    {
        private static CanMessage Message(int channel)
            => new(0, channel, 0x100, new byte[] { 0x01 }, CanDirectionType.Rx);

        [Theory]
        [InlineData(0)]
        [InlineData(31)]
        [InlineData(32)]
        [InlineData(63)]
        public void CanMessage_AcceptsChannelsUpTo63(int channel)
        {
            Message(channel).Channel.Should().Be(channel);
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(64)]
        [InlineData(100)]
        public void CanMessage_RejectsOutOfRange(int channel)
        {
            var act = () => Message(channel);

            act.Should().Throw<ArgumentOutOfRangeException>().Which.ParamName.Should().Be("channel");
        }

        [Theory]
        [InlineData(31)]
        [InlineData(32)]
        [InlineData(63)]
        public void CanChannelConfig_AcceptsChannelsUpTo63(int channel)
        {
            new CanChannelConfig(channel, 500_000).ChannelNumber.Should().Be(channel);
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(64)]
        public void CanChannelConfig_RejectsOutOfRange(int channel)
        {
            var act = () => new CanChannelConfig(channel, 500_000);

            act.Should().Throw<ArgumentOutOfRangeException>().Which.ParamName.Should().Be("channelNumber");
        }

        [Fact]
        public void CanLimits_MatchDriverChannelCount()
        {
            CanLimits.MaxChannelCount.Should().Be(64);
            CanLimits.MaxChannelNumber.Should().Be(63);
        }

        [Fact]
        public void TraceReplay_PreservesChannel63()
        {
            var frame = new CanTraceFrame(
                UnixTimeUs: 0,
                Channel: 63,
                Id: 0x100,
                IsExtended: false,
                IsCanFd: false,
                BitRateSwitch: false,
                IsRemoteFrame: false,
                Direction: CanDirectionType.Rx,
                Data: new byte[] { 0x01 });

            CanTraceFrameMapper.CreateMessage(frame, channelOverride: null)
                .Channel.Should().Be(63);
        }

        [Fact]
        public async Task VirtualService_ConnectsChannel63()
        {
            using var service = new VirtualCanService(
                "ch64-" + Guid.NewGuid().ToString("N"), CanLimits.MaxChannelCount, log: null);

            (await service.ConnectAsync(new CanChannelConfig(63, 500_000))).Should().BeTrue();

            service.GetConnectedChannels().Should().Contain(63);
            service.GetConnectedChannel().Should().Be(63);
        }

        [Fact]
        public void VirtualService_RejectsMoreThan64Channels()
        {
            var act = () => new VirtualCanService("ch65", 65, log: null);

            act.Should().Throw<ArgumentOutOfRangeException>().Which.ParamName.Should().Be("channelCount");
        }
    }
}
