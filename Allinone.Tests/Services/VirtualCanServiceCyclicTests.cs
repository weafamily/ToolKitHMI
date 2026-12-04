using System;
using System.Linq;
using System.Threading.Tasks;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Hardware;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 驱动层周期发送的集成契约（无需真实硬件）：同一通道多条并存、按报文替换、按通道批量停止。
    /// </summary>
    public class VirtualCanServiceCyclicTests
    {
        private static string NewSession() => "test-" + Guid.NewGuid().ToString("N");

        private static CanMessage Frame(uint id)
            => new(
                timestampUs: 0,
                channel: 0,
                id: id,
                data: new byte[] { 0x01 },
                direction: CanDirectionType.Tx,
                frameFormat: CanFrameFormat.CAN);

        [Fact]
        public async Task TwoMessagesOnSameChannel_Coexist_AndChannelStopStopsBoth()
        {
            using var service = new VirtualCanService(NewSession());
            (await service.AsyncConnect(new CanChannelConfig(0, 500_000))).Should().BeTrue();

            await service.AsyncStartCyclic(Frame(0x100), TimeSpan.FromMilliseconds(20));
            await service.AsyncStartCyclic(Frame(0x200), TimeSpan.FromMilliseconds(20));

            service.GetActiveCyclicKeys().Should().BeEquivalentTo(new[]
            {
                new CyclicTxKey(0, 0x100, false, false),
                new CyclicTxKey(0, 0x200, false, false),
            });
            service.IsCyclicActive(0).Should().BeTrue();

            // 只停一条，另一条继续活动。
            await service.AsyncStopCyclic(new CyclicTxKey(0, 0x100, false, false));
            service.GetActiveCyclicKeys().Should().ContainSingle().Which.Id.Should().Be(0x200);

            await service.AsyncStopCyclic(0);
            service.GetActiveCyclicKeys().Should().BeEmpty();
            service.IsCyclicActive(0).Should().BeFalse();
        }

        [Fact]
        public async Task StartingSameMessageTwice_ReplacesInsteadOfDuplicating()
        {
            using var service = new VirtualCanService(NewSession());
            (await service.AsyncConnect(new CanChannelConfig(0, 500_000))).Should().BeTrue();

            await service.AsyncStartCyclic(Frame(0x100), TimeSpan.FromMilliseconds(20));
            await service.AsyncStartCyclic(Frame(0x100), TimeSpan.FromMilliseconds(50));

            service.GetActiveCyclicKeys().Should().ContainSingle()
                .Which.Should().Be(new CyclicTxKey(0, 0x100, false, false));

            await service.AsyncStopCyclic(0);
            service.GetActiveCyclicKeys().Should().BeEmpty();
        }

        [Fact]
        public async Task StopAllCyclic_ClearsEveryChannelAndMessage()
        {
            using var service = new VirtualCanService(NewSession());
            (await service.AsyncConnect(new CanChannelConfig(0, 500_000))).Should().BeTrue();
            (await service.AsyncConnect(new CanChannelConfig(1, 500_000))).Should().BeTrue();

            await service.AsyncStartCyclic(Frame(0x100), TimeSpan.FromMilliseconds(20));
            await service.AsyncStartCyclic(new CanMessage(
                timestampUs: 0, channel: 1, id: 0x200, data: new byte[] { 0x02 },
                direction: CanDirectionType.Tx), TimeSpan.FromMilliseconds(20));

            service.GetActiveCyclicKeys().Should().HaveCount(2);

            service.StopAllCyclic();

            service.GetActiveCyclicKeys().Should().BeEmpty();
        }
    }
}
