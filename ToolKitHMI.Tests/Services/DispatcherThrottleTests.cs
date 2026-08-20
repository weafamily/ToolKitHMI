using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using ToolKitHMI.Globals;
using Xunit;

namespace ToolKitHMI.Tests.Services
{
    /// <summary>
    /// DispatcherThrottle 单元测试：固定窗口合并语义、Dispose 后不再执行、跨线程触发。
    /// action 经 UiDispatcher 投递到 WpfDispatcher 集合的 UI 线程消息泵执行。
    /// </summary>
    [Collection("WpfDispatcher")]
    public class DispatcherThrottleTests
    {
        [Fact]
        public async Task MultipleTriggers_WithinWindow_ActionRunsOnce()
        {
            int executions = 0;
            using var throttle = new DispatcherThrottle(TimeSpan.FromMilliseconds(60), () => Interlocked.Increment(ref executions));

            // 窗口内连续触发 5 次 → 至多执行 1 次
            for (int i = 0; i < 5; i++)
            {
                throttle.Trigger();
                await Task.Delay(5);
            }

            await WaitUntilAsync(() => Volatile.Read(ref executions) >= 1, TimeSpan.FromSeconds(3), "窗口结束后应执行一次 action");
            await Task.Delay(120); // 越过窗口余量，确认没有多余执行

            Volatile.Read(ref executions).Should().Be(1, "窗口内多次触发应合并为一次执行");
        }

        [Fact]
        public async Task TriggersInSeparateWindows_EachExecutesOnce()
        {
            int executions = 0;
            using var throttle = new DispatcherThrottle(TimeSpan.FromMilliseconds(50), () => Interlocked.Increment(ref executions));

            throttle.Trigger();
            await WaitUntilAsync(() => Volatile.Read(ref executions) == 1, TimeSpan.FromSeconds(3), "第一窗口执行");
            await Task.Delay(80); // 窗口已过期

            throttle.Trigger();
            await WaitUntilAsync(() => Volatile.Read(ref executions) == 2, TimeSpan.FromSeconds(3), "第二窗口执行");

            Volatile.Read(ref executions).Should().Be(2);
        }

        [Fact]
        public async Task Trigger_AfterDispose_ActionNeverRuns()
        {
            int executions = 0;
            var throttle = new DispatcherThrottle(TimeSpan.FromMilliseconds(50), () => Interlocked.Increment(ref executions));

            throttle.Trigger();
            throttle.Dispose();

            await Task.Delay(200);
            Volatile.Read(ref executions).Should().Be(0, "Dispose 后不得执行 action");

            throttle.Trigger(); // 已释放后触发应安全忽略
            await Task.Delay(100);
            Volatile.Read(ref executions).Should().Be(0);
        }

        [Fact]
        public async Task Trigger_FromThreadPoolThread_Works()
        {
            int executions = 0;
            using var throttle = new DispatcherThrottle(TimeSpan.FromMilliseconds(50), () => Interlocked.Increment(ref executions));

            for (int i = 0; i < 3; i++)
            {
                _ = Task.Run(() => throttle.Trigger());
            }

            await WaitUntilAsync(() => Volatile.Read(ref executions) >= 1, TimeSpan.FromSeconds(3), "跨线程触发应生效");
            await Task.Delay(120);

            Volatile.Read(ref executions).Should().Be(1);
        }

        private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout, string failMessage)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (!condition())
            {
                if (DateTime.UtcNow >= deadline)
                    throw new TimeoutException(failMessage);
                await Task.Delay(10);
            }
        }
    }
}
