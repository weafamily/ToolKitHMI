using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using ToolKitHMI.Globals;
using Xunit;

namespace ToolKitHMI.Tests.Globals
{
    /// <summary>
    /// PeriodicLoopRunner 单元测试（P0-2 修复）。
    /// 验证封装类的生命周期契约：正常执行 / 停止幂等 / 单次 tick 异常隔离 /
    /// Start 重入 / Dispose 清理。
    /// </summary>
    public class PeriodicLoopRunnerTests
    {
        [Fact]
        public async Task Start_ExecutesTickRepeatedly_UntilStopped()
        {
            long tickCount = 0;
            using var runner = new PeriodicLoopRunner(
                _ => { Interlocked.Increment(ref tickCount); return Task.CompletedTask; },
                TimeSpan.FromMilliseconds(5));

            runner.Start();
            runner.IsRunning.Should().BeTrue();

            await Task.Delay(60);
            Interlocked.Read(ref tickCount).Should().BeGreaterThanOrEqualTo(2);

            runner.Stop();
            runner.IsRunning.Should().BeFalse();

            var afterStop = Interlocked.Read(ref tickCount);
            await Task.Delay(40);
            // 停止后不再执行 tick
            Interlocked.Read(ref tickCount).Should().Be(afterStop);
        }

        [Fact]
        public async Task Stop_RepeatedCalls_AreIdempotent()
        {
            long tickCount = 0;
            using var runner = new PeriodicLoopRunner(
                _ => { Interlocked.Increment(ref tickCount); return Task.CompletedTask; },
                TimeSpan.FromMilliseconds(5));

            runner.Start();
            await Task.Delay(30);
            runner.Stop();
            runner.Stop();
            runner.Stop();
            runner.IsRunning.Should().BeFalse();
        }

        [Fact]
        public async Task TickActionThrows_LoopContinues_AndReportsViaCallback()
        {
            long ticks = 0;
            int faulted = 0;
            using var runner = new PeriodicLoopRunner(
                _ =>
                {
                    var n = Interlocked.Increment(ref ticks);
                    if (n <= 2)
                        throw new InvalidOperationException("tick 失败");
                    return Task.CompletedTask;
                },
                TimeSpan.FromMilliseconds(5),
                onTickFaulted: _ => Interlocked.Increment(ref faulted));

            runner.Start();
            await Task.Delay(60);

            faulted.Should().Be(2);                       // 两次失败均已上报
            Interlocked.Read(ref ticks).Should().BeGreaterThan(2); // 循环继续执行

            runner.Stop();
        }

        [Fact]
        public async Task Start_Twice_StopsPreviousLoop_NoException()
        {
            long tickCount = 0;
            using var runner = new PeriodicLoopRunner(
                _ => { Interlocked.Increment(ref tickCount); return Task.CompletedTask; },
                TimeSpan.FromMilliseconds(5));

            // Start 重入：内部先停旧循环再启新循环，不得抛异常
            runner.Start();
            runner.Start();

            await Task.Delay(50);
            runner.Stop();
            runner.IsRunning.Should().BeFalse();
        }

        [Fact]
        public async Task Dispose_WhileRunning_StopsCleanly_AndIsIdempotent()
        {
            var runner = new PeriodicLoopRunner(_ => Task.CompletedTask, TimeSpan.FromMilliseconds(5));

            runner.Start();
            runner.Dispose();
            runner.IsRunning.Should().BeFalse();

            // Dispose 幂等：重复调用安全
            runner.Dispose();
        }

        [Fact]
        public void Constructor_NullTickAction_ThrowsArgumentNullException()
        {
            var act = () => new PeriodicLoopRunner(null!, TimeSpan.FromMilliseconds(5));
            act.Should().Throw<ArgumentNullException>().WithParameterName("tickAction");
        }

        [Fact]
        public void Constructor_ZeroInterval_ThrowsArgumentOutOfRangeException()
        {
            var act = () => new PeriodicLoopRunner(_ => Task.CompletedTask, TimeSpan.Zero);
            act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("interval");
        }

        [Fact]
        public void Start_AfterDispose_ThrowsObjectDisposedException()
        {
            var runner = new PeriodicLoopRunner(_ => Task.CompletedTask, TimeSpan.FromMilliseconds(5));
            runner.Dispose();

            var act = () => runner.Start();
            act.Should().Throw<ObjectDisposedException>();
        }
    }
}
