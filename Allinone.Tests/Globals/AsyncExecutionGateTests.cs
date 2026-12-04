using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Allinone.Globals;
using Xunit;

namespace Allinone.Tests.Globals
{
    /// <summary>
    /// AsyncExecutionGate 单元测试（P0-4 修复）。
    /// 验证封装的不变量：互斥串行 / RAII 释放 / Release 关闭后幂等 / Dispose 排空在途持有者 /
    /// 关闭后拒绝新请求 / 幂等 Dispose / 取消不获取。
    /// </summary>
    public class AsyncExecutionGateTests
    {
        [Fact]
        public async Task Acquire_Serializes_ConcurrentSections()
        {
            using var gate = new AsyncExecutionGate();
            var concurrent = 0;
            var maxConcurrent = 0;
            var stateLock = new object();
            var tasks = new Task[8];

            for (int i = 0; i < tasks.Length; i++)
            {
                tasks[i] = Task.Run(async () =>
                {
                    using var handle = await gate.AsyncAcquire();
                    lock (stateLock)
                    {
                        concurrent++;
                        if (concurrent > maxConcurrent) maxConcurrent = concurrent;
                    }
                    await Task.Delay(20);
                    lock (stateLock) concurrent--;
                });
            }

            await Task.WhenAll(tasks);
            maxConcurrent.Should().Be(1);
        }

        [Fact]
        public async Task Close_WithSlowHolder_RejectsWaitersWithoutReportingDrain()
        {
            var gate = new AsyncExecutionGate();
            using var holder = await gate.AsyncAcquire();
            var waiters = Enumerable.Range(0, 3).Select(_ => gate.AsyncAcquire()).ToArray();
            var close = gate.DisposeAsync().AsTask();
            foreach (var waiting in waiters)
                await Assert.ThrowsAsync<ObjectDisposedException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(1)));
            await Task.Run(gate.Dispose).WaitAsync(TimeSpan.FromSeconds(5));
            close.IsCompleted.Should().BeFalse("同步等待超时只允许调用方返回");
            holder.Dispose();
            await close.WaitAsync(TimeSpan.FromSeconds(1));
        }

        [Fact]
        public async Task DuplicateHandleRelease_DoesNotAdmitSecondHolder()
        {
            using var gate = new AsyncExecutionGate();
            var old = await gate.AsyncAcquire();
            old.Dispose();
            using var current = await gate.AsyncAcquire();
            old.Dispose();
            var waiting = gate.AsyncAcquire();
            waiting.IsCompleted.Should().BeFalse();
            current.Dispose();
            using var next = await waiting.WaitAsync(TimeSpan.FromSeconds(1));
        }

        [Fact]
        public async Task Dispose_DrainsInFlightHolder_BeforeCompleting()
        {
            var gate = new AsyncExecutionGate();
            using var holder = await gate.AsyncAcquire();

            var disposeTask = Task.Run(() => gate.Dispose());
            await Task.Delay(100);

            // 在途持有者未释放前，Dispose 应处于排空等待中
            disposeTask.IsCompleted.Should().BeFalse();

            holder.Dispose(); // 在途持有者释放
            await disposeTask.WaitAsync(TimeSpan.FromSeconds(5));
        }

        [Fact]
        public async Task Acquire_AfterDispose_ThrowsObjectDisposedException()
        {
            var gate = new AsyncExecutionGate();
            gate.Dispose();

            var act = async () => await gate.AsyncAcquire();
            await act.Should().ThrowAsync<ObjectDisposedException>();
        }

        [Fact]
        public void Dispose_IsIdempotent()
        {
            var gate = new AsyncExecutionGate();
            gate.Dispose();
            gate.Dispose();
        }

        [Fact]
        public async Task Acquire_WhenCancelled_ThrowsOperationCanceled_AndDoesNotHold()
        {
            using var gate = new AsyncExecutionGate();
            var holder = await gate.AsyncAcquire();
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            var act = async () => await gate.AsyncAcquire(cts.Token);
            await act.Should().ThrowAsync<OperationCanceledException>();

            // 取消后执行权仍可被后续获取（未被错误占用）——先释放持有者再获取
            holder.Dispose();
            using var next = await gate.AsyncAcquire();
        }
    }
}
