using System;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Globals;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Hardware;
using Allinone.Tests.TestInfrastructure;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 周期调度契约：绝对到期时刻、无漂移、多条并存、落后补发、让路跳拍、失败自停。
    /// </summary>
    public class CyclicTxSchedulerTests
    {
        private static CanMessage Frame(uint id = 0x123, int channel = 0, bool isExtended = false, bool isCanFd = false)
            => new(
                timestampUs: 0,
                channel: channel,
                id: id,
                data: new byte[] { 0x01 },
                direction: CanDirectionType.Tx,
                frameFormat: isCanFd ? CanFrameFormat.CANFD : CanFrameFormat.CAN,
                isCanFd: isCanFd,
                isExtended: isExtended);

        private static CyclicTxScheduler Create(
            ManualCanTimeSource clock,
            ManualCyclicDelay delay,
            Func<CanMessage, CancellationToken, Task<TransmitResult>> transmit,
            TimeSpan? period = null,
            Func<bool>? shouldYield = null)
            => new(
                Frame(),
                period ?? TimeSpan.FromMilliseconds(10),
                transmit,
                clock,
                delay,
                shouldYield);

        [Fact]
        public async Task FixedPeriod_SendsOnEveryAbsoluteDeadline_WithoutDrift()
        {
            var clock = new ManualCanTimeSource();
            var delay = new ManualCyclicDelay(clock);
            using var cts = new CancellationTokenSource();
            int sends = 0;

            var scheduler = Create(clock, delay, (_, _) =>
            {
                sends++;
                if (sends >= 100)
                    cts.Cancel();
                return Task.FromResult(TransmitResult.Ok());
            });

            await scheduler.RunAsync(cts.Token);

            scheduler.SentCount.Should().Be(100);
            delay.DueTimes.Should().HaveCount(100);
            delay.DueTimes[0].Should().Be(10_000);
            for (int i = 1; i < delay.DueTimes.Count; i++)
                (delay.DueTimes[i] - delay.DueTimes[i - 1]).Should().Be(10_000);
        }

        [Fact]
        public async Task LateByTwoPeriods_SendsOnceAndRealignsPhase()
        {
            var clock = new ManualCanTimeSource();
            var delay = new ManualCyclicDelay(clock) { OvershootUs = 25_000 };
            using var cts = new CancellationTokenSource();
            int sends = 0;

            var scheduler = Create(clock, delay, (_, _) =>
            {
                sends++;
                if (sends >= 5)
                    cts.Cancel();
                return Task.FromResult(TransmitResult.Ok());
            });

            await scheduler.RunAsync(cts.Token);

            scheduler.SentCount.Should().Be(5);
            // 落后 25ms：每拍丢弃 2 个周期，发送时刻按 3 个周期步进。
            scheduler.OverrunCount.Should().Be(10);
            delay.DueTimes.Should().Equal(10_000, 40_000, 70_000, 100_000, 130_000);
        }

        [Fact]
        public async Task YieldSignal_SkipsBeat_ButKeepsPhase()
        {
            var clock = new ManualCanTimeSource();
            var delay = new ManualCyclicDelay(clock);
            using var cts = new CancellationTokenSource();
            int beats = 0;
            int sends = 0;

            var scheduler = Create(
                clock,
                delay,
                (_, _) =>
                {
                    sends++;
                    if (sends >= 5)
                        cts.Cancel();
                    return Task.FromResult(TransmitResult.Ok());
                },
                shouldYield: () => ++beats <= 3);

            await scheduler.RunAsync(cts.Token);

            scheduler.SkippedCount.Should().Be(3);
            scheduler.SentCount.Should().Be(5);
            // 跳拍不改变相位：8 拍的时刻仍是 10/20/.../80ms。
            delay.DueTimes.Should().HaveCount(8);
            delay.DueTimes[7].Should().Be(80_000);
        }

        [Fact]
        public async Task ConsecutiveFailures_StopAfterLimit()
        {
            var clock = new ManualCanTimeSource();
            var delay = new ManualCyclicDelay(clock);

            var scheduler = Create(clock, delay, (_, _) =>
                Task.FromResult(TransmitResult.Fail("bus down", CanSendStatus.BusOff)));

            await scheduler.RunAsync(CancellationToken.None);

            scheduler.SentCount.Should().Be(0);
            scheduler.ConsecutiveFailures.Should().Be(CyclicTxScheduler.MaxConsecutiveFailures);
            delay.DueTimes.Should().HaveCount(CyclicTxScheduler.MaxConsecutiveFailures);
        }

        [Fact]
        public async Task SuccessAfterFailures_ResetsFailureCounter()
        {
            var clock = new ManualCanTimeSource();
            var delay = new ManualCyclicDelay(clock);
            using var cts = new CancellationTokenSource();
            int attempts = 0;

            var scheduler = Create(clock, delay, (_, _) =>
            {
                attempts++;
                if (attempts == 3)
                    cts.Cancel();
                // 前两次失败，第三次成功；若计数未复位，断言会暴露。
                return Task.FromResult(attempts < 3
                    ? TransmitResult.Fail("transient", CanSendStatus.Timeout)
                    : TransmitResult.Ok());
            });

            await scheduler.RunAsync(cts.Token);

            scheduler.SentCount.Should().Be(1);
            scheduler.ConsecutiveFailures.Should().Be(0);
        }

        [Fact]
        public async Task AlreadyCanceledToken_SendsNothing()
        {
            var clock = new ManualCanTimeSource();
            var delay = new ManualCyclicDelay(clock);
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            var scheduler = Create(clock, delay, (_, _) => Task.FromResult(TransmitResult.Ok()));

            await scheduler.RunAsync(cts.Token);

            scheduler.SentCount.Should().Be(0);
            delay.DueTimes.Should().BeEmpty();
        }

        [Fact]
        public async Task LatenessStats_ExposeJitterBelowOnePeriod()
        {
            // P1-6：迟到不足一个周期时不算 Overrun，但必须计入迟到统计，否则用户看不到真实抖动。
            var clock = new ManualCanTimeSource();
            var delay = new ManualCyclicDelay(clock) { OvershootUs = 3_000 };
            using var cts = new CancellationTokenSource();
            int sends = 0;

            var scheduler = Create(clock, delay, (_, _) =>
            {
                sends++;
                if (sends >= 5)
                    cts.Cancel();
                return Task.FromResult(TransmitResult.Ok());
            });

            await scheduler.RunAsync(cts.Token);

            scheduler.LateBeatCount.Should().Be(5);
            scheduler.MaxLatenessUs.Should().Be(3_000);
            scheduler.AverageLatenessUs.Should().BeApproximately(3_000, 0.001);
            scheduler.OverrunCount.Should().Be(0, "迟到未达一个周期，不应计为丢拍");
        }

        [Fact]
        public async Task LatenessStats_AreZero_WhenBeatsWakeOnTime()
        {
            var clock = new ManualCanTimeSource();
            var delay = new ManualCyclicDelay(clock);
            using var cts = new CancellationTokenSource();
            int sends = 0;

            var scheduler = Create(clock, delay, (_, _) =>
            {
                sends++;
                if (sends >= 5)
                    cts.Cancel();
                return Task.FromResult(TransmitResult.Ok());
            });

            await scheduler.RunAsync(cts.Token);

            scheduler.LateBeatCount.Should().Be(0);
            scheduler.MaxLatenessUs.Should().Be(0);
            scheduler.AverageLatenessUs.Should().Be(0);
        }

        [Fact]
        public void PeriodBelowOneMillisecond_Throws()
        {
            var clock = new ManualCanTimeSource();
            var delay = new ManualCyclicDelay(clock);

            var act = () => Create(clock, delay, (_, _) => Task.FromResult(TransmitResult.Ok()),
                period: TimeSpan.FromTicks(5_000));

            act.Should().Throw<ArgumentOutOfRangeException>();
        }

        [Fact]
        public void CyclicTxKey_DistinguishesChannelIdAndFormat()
        {
            CyclicTxKey.From(Frame(0x100)).Should().Be(new CyclicTxKey(0, 0x100, false, false));
            CyclicTxKey.From(Frame(0x100)).Should().NotBe(CyclicTxKey.From(Frame(0x100, 1)));
            CyclicTxKey.From(Frame(0x100)).Should().NotBe(CyclicTxKey.From(Frame(0x100, 0, isExtended: true)));
            CyclicTxKey.From(Frame(0x100)).Should().NotBe(CyclicTxKey.From(Frame(0x100, 0, isCanFd: true)));
        }

        [Fact]
        public void HighResolutionTimer_NestedLeases_AreIdempotent()
        {
            using (HighResolutionTimer.Enter())
            using (HighResolutionTimer.Enter())
            {
                // 仅验证引用计数实现不抛异常、可安全嵌套。
            }

            var act = () => HighResolutionTimer.Enter().Dispose();
            act.Should().NotThrow();
        }
    }
}
