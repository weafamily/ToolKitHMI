using System;
using System.Threading.Tasks;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Hardware;
using Allinone.Services.Can.Manager;
using FluentAssertions;
using Moq;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 多通道连接语义：单通道返回该通道，0/多通道返回 -1，多通道必须显式选择。
    /// </summary>
    public class CanChannelSemanticsTests
    {
        [Fact]
        public void NoChannel_ReturnsMinusOne()
        {
            using var service = new VirtualCanService("sem-none", 2, log: null);

            service.GetConnectedChannel().Should().Be(-1);
        }

        [Fact]
        public async Task ExactlyOneChannel_ReturnsThatChannel()
        {
            using var service = new VirtualCanService("sem-single", 2, log: null);
            (await service.AsyncConnect(new CanChannelConfig(1, 500000))).Should().BeTrue();

            service.GetConnectedChannel().Should().Be(1);
        }

        [Fact]
        public async Task MultipleChannels_ReturnsMinusOneButListsAll()
        {
            using var service = new VirtualCanService("sem-multi", 2, log: null);
            (await service.AsyncConnect(new CanChannelConfig(0, 500000))).Should().BeTrue();
            (await service.AsyncConnect(new CanChannelConfig(1, 500000))).Should().BeTrue();

            service.GetConnectedChannel().Should().Be(-1,
                "多通道下返回任意通道会让 UDS/手动发送误落到未预期通道");
            service.GetConnectedChannels().Should().BeEquivalentTo(new[] { 0, 1 });
        }

        [Fact]
        public async Task DisconnectBackToSingle_ReturnsRemainingChannel()
        {
            using var service = new VirtualCanService("sem-back", 2, log: null);
            (await service.AsyncConnect(new CanChannelConfig(0, 500000))).Should().BeTrue();
            (await service.AsyncConnect(new CanChannelConfig(1, 500000))).Should().BeTrue();

            await service.AsyncDisconnect(1);

            service.GetConnectedChannel().Should().Be(0);
        }

        [Fact]
        public async Task Manager_ConnectedChannels_ReturnsAllAndSingleGetterIsAmbiguous()
        {
            var service = new VirtualCanService("sem-manager", 2, log: null);
            var factory = new Mock<ICanServiceFactory>(MockBehavior.Loose);
            factory.Setup(f => f.GetOrCreate(It.IsAny<CanHardwareType>())).Returns(service);

            using var manager = new CanServiceManager(factory.Object, null);
            (await manager.AsyncConnectChannel(new CanChannelConfig(0, 500000))).Should().BeTrue();
            (await manager.AsyncConnectChannel(new CanChannelConfig(1, 500000))).Should().BeTrue();

            manager.ConnectedChannels.Should().BeEquivalentTo(new[] { 0, 1 });
            manager.GetConnectedChannel().Should().Be(-1);
        }
    }
}
