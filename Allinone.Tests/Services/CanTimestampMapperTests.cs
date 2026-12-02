using System.Threading.Tasks;
using Allinone.Services.Can.Common;
using Allinone.Tests.TestInfrastructure;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 时间戳映射契约：单一锚点、跨通道可比、32 位回绕可解包、重连可复位。
    /// </summary>
    public class CanTimestampMapperTests
    {
        private const long AnchorMonotonicUs = 1_000;
        private const long AnchorWallUs = 1_700_000_000_000_000;

        private static (CanTimestampMapper Mapper, ManualCanTimeSource Clock) Create()
        {
            var clock = new ManualCanTimeSource
            {
                MonotonicUs = AnchorMonotonicUs,
                WallClockUs = AnchorWallUs,
            };
            return (new CanTimestampMapper(clock), clock);
        }

        [Fact]
        public void FirstFrame_AnchorsToClock()
        {
            var (mapper, _) = Create();

            mapper.ToProcessUsFromTicks(0, 10).Should().Be(AnchorMonotonicUs);
            mapper.ToWallClockUs(AnchorMonotonicUs).Should().Be(AnchorWallUs);
        }

        [Fact]
        public void Anchor_IsNotRetakenPerFrame()
        {
            var (mapper, clock) = Create();

            mapper.ToProcessUsFromTicks(0, 10).Should().Be(1_000);
            mapper.ToProcessUsFromTicks(100, 10).Should().Be(2_000);

            // 处理延迟 5ms：若每帧重新取时钟，第二帧会跳成 ~7ms。
            clock.Advance(5_000);

            mapper.ToProcessUsFromTicks(105, 10).Should().Be(2_050);
        }

        [Fact]
        public void TwoChannels_ShareOneAnchor_AndStayComparable()
        {
            var (mapper, clock) = Create();

            // 通道 A 与通道 B 的帧来自同一硬件时基，交错到达。
            long channelA = mapper.ToProcessUsFromTicks(1_000, 10);
            clock.Advance(3_000); // B 的派发比 A 晚 3ms（不应影响时间戳）
            long channelB = mapper.ToProcessUsFromTicks(1_005, 10);

            (channelB - channelA).Should().Be(50);
        }

        [Fact]
        public void MixedTimerScales_LongUptime_DoNotCorruptTimestamps()
        {
            // P1-3 回归：Kvaser 每通道刻度可能不同（10µs / 1000µs）。
            // 同一物理时刻 raw 值相差 100 倍：设备运行约 6 小时后两通道 raw 差超过 int 范围，
            // 共用解包状态会把差值截断成负数，时间戳整体跳变（数十小时误差）。
            var (mapper, _) = Create();

            const long rawA = 3_000_000_000; // 10µs 刻度：物理时间 3e10µs（约 8.3 小时）
            const long rawB = 30_000_000;    // 1000µs 刻度：同一物理时刻

            long a1 = mapper.ToProcessUsFromTicks(rawA, 10);
            long b1 = mapper.ToProcessUsFromTicks(rawB, 1000);
            b1.Should().Be(a1, "不同刻度通道的同一物理时刻必须映射到同一进程时间");

            // 各自前进 1ms（A: +100 计数，B: +1 计数）
            mapper.ToProcessUsFromTicks(rawA + 100, 10).Should().Be(a1 + 1_000);
            mapper.ToProcessUsFromTicks(rawB + 1, 1000).Should().Be(a1 + 1_000);
        }

        [Fact]
        public void WrapAround32Bit_IsUnwrapped()
        {
            var (mapper, _) = Create();

            long first = mapper.ToProcessUsFromTicks(0xFFFF_FF00L, 10); // 4294967040
            long second = mapper.ToProcessUsFromTicks(0x10, 10);       // 回绕后 16

            first.Should().Be(1_000);
            second.Should().Be(1_000 + 272 * 10); // 0x110 = 272 个计数
        }

        [Fact]
        public void SlightlyOutOfOrderFrames_KeepSignedDelta()
        {
            var (mapper, _) = Create();

            mapper.ToProcessUsFromTicks(200, 10).Should().Be(1_000);
            // 比首帧早 10 个计数（-100µs）：保留有符号差值，允许轻微回退。
            mapper.ToProcessUsFromTicks(190, 10).Should().Be(900);
        }

        [Fact]
        public void AbsoluteMicroseconds_MapDirectly()
        {
            var (mapper, _) = Create();

            long first = mapper.ToProcessUsFromMicroseconds(1_000_000);
            long second = mapper.ToProcessUsFromMicroseconds(1_000_150);

            first.Should().Be(AnchorMonotonicUs);
            (second - first).Should().Be(150);
        }

        [Fact]
        public void Reset_ReanchorsToCurrentClock()
        {
            var (mapper, clock) = Create();

            mapper.ToProcessUsFromTicks(0, 10).Should().Be(1_000);
            clock.Advance(5_000);
            mapper.Reset();

            mapper.ToProcessUsFromTicks(0, 10).Should().Be(6_000);
        }

        [Fact]
        public void WallClock_FollowsProcessDomain()
        {
            var (mapper, clock) = Create();

            long first = mapper.ToProcessUsFromTicks(0, 10);
            long firstWall = mapper.ToWallClockUs(first);

            // 本地时钟前进只影响“当前时刻”，不应改变已锚定帧的墙钟换算。
            clock.Advance(1_234);
            long second = mapper.ToProcessUsFromTicks(100, 10);

            mapper.ToWallClockUs(second).Should().Be(firstWall + 1_000);
        }

        [Fact]
        public async Task ConcurrentCalls_AreThreadSafe()
        {
            var (mapper, _) = Create();

            var tasks = new Task[8];
            for (int t = 0; t < tasks.Length; t++)
            {
                int seed = t;
                tasks[t] = Task.Run(() =>
                {
                    for (int i = 0; i < 500; i++)
                    {
                        long raw = (seed * 1_000 + i) & 0xFFFF_FFFFL;
                        long process = mapper.ToProcessUsFromTicks(raw, 10);
                        mapper.ToWallClockUs(process);
                    }
                });
            }

            await Task.WhenAll(tasks);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-5)]
        public void NonPositiveScale_FallsBackToOne(int scale)
        {
            var (mapper, _) = Create();

            mapper.ToProcessUsFromTicks(0, 10).Should().Be(1_000);
            mapper.ToProcessUsFromTicks(10, scale).Should().Be(1_010);
        }
    }
}
