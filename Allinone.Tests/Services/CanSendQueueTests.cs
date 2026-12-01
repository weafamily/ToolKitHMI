using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Manager;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// CanSendQueue 单元测试（P0-3 修复）。
    /// 验证"条目完成契约"：任何被接收的条目必定被完成（正常/淘汰/排空），调用方不会永久挂起。
    /// 全部为确定性测试：不启动消费循环即可验证满队列淘汰与排空语义。
    /// </summary>
    public class CanSendQueueTests
    {
        private static CanMessage MakeMessage(int id) =>
            new(timestampUs: 0, channel: 0, id: (uint)id, data: new byte[] { 0x01 },
                direction: CanDirectionType.Tx, frameFormat: CanFrameFormat.CAN);

        [Fact]
        public async Task Enqueue_WhenFull_DropsOldest_AndCompletesItsTaskAsQueueEvicted()
        {
            using var queue = new CanSendQueue();

            var completions = new Task<CanSendResult>[CanSendQueue.MaxCapacity + 1];
            for (int i = 0; i <= CanSendQueue.MaxCapacity; i++)
                queue.TryEnqueue(MakeMessage(i), out completions[i]).Should().BeTrue();

            // 第 1001 次入队触发显式淘汰：最旧条目（第一条）被完成且原因为 QueueEvicted——不悬挂
            (await completions[0].WaitAsync(TimeSpan.FromSeconds(5)))
                .Status.Should().Be(CanSendStatus.QueueEvicted);

            // 容量不超限；新条目仍在队列等待消费
            queue.Count.Should().Be(CanSendQueue.MaxCapacity);
            completions[CanSendQueue.MaxCapacity].IsCompleted.Should().BeFalse();
        }

        [Fact]
        public async Task TryEnqueue_WithAckOptions_EntryCarriesOptions()
        {
            using var queue = new CanSendQueue();
            var options = CanSendOptions.RequireAck(250);

            queue.TryEnqueue(MakeMessage(1), options, out _).Should().BeTrue();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await using var enumerator = queue.ReadAllAsync(cts.Token).GetAsyncEnumerator();
            (await enumerator.MoveNextAsync()).Should().BeTrue();
            enumerator.Current.Options.Should().Be(options, "发送选项必须随条目进入消费循环");
        }

        [Fact]
        public void DrainAndCompleteCanceled_CompletesPendingAsCanceled()
        {
            using var queue = new CanSendQueue();
            queue.TryEnqueue(MakeMessage(1), out var first);
            queue.TryEnqueue(MakeMessage(2), out var second);

            queue.DrainAndCompleteCanceled();

            first.IsCompleted.Should().BeTrue();
            first.IsCanceled.Should().BeTrue();
            second.IsCompleted.Should().BeTrue();
            second.IsCanceled.Should().BeTrue();
            queue.Count.Should().Be(0);
        }

        [Fact]
        public async Task TryEnqueue_AfterDispose_CompletesImmediately_WithQueueClosed()
        {
            var queue = new CanSendQueue();
            queue.Dispose();

            var ok = queue.TryEnqueue(MakeMessage(1), out var completion);

            ok.Should().BeFalse();
            (await completion.WaitAsync(TimeSpan.FromSeconds(5)))
                .Status.Should().Be(CanSendStatus.QueueClosed);
        }

        [Fact]
        public void Dispose_IsIdempotent()
        {
            var queue = new CanSendQueue();
            queue.Dispose();
            // 重复 Dispose 不抛异常
            queue.Dispose();
        }

        [Fact]
        public void EnqueueManyWithoutConsumer_DoesNotAccumulateWakeupTokens()
        {
            using var queue = new CanSendQueue();
            for (int i = 0; i < 200; i++)
                queue.TryEnqueue(MakeMessage(0x100), out _).Should().BeTrue();

            var signal = (SemaphoreSlim)typeof(CanSendQueue)
                .GetField("_signal", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(queue)!;

            // 唤醒令牌必须与"消费端是否在等待"相关，而不能随入队数量线性累积：
            // 否则队列空闲后消费端要空转消耗海量陈旧令牌（历史缺陷：200 条入队 → 200 个令牌）。
            signal.CurrentCount.Should().BeLessThanOrEqualTo(1);
        }

        [Fact]
        public async Task HighPriority_WhenMainQueueFull_IsStillEnqueued_AndConsumedFirst()
        {
            using var queue = new CanSendQueue();

            for (int i = 0; i < CanSendQueue.MaxCapacity; i++)
                queue.TryEnqueue(MakeMessage(i), out _);

            var ok = queue.TryEnqueue(
                MakeMessage(0x7A0), CanSendOptions.HighPriority, out var highCompletion);

            ok.Should().BeTrue("高优先级走独立保留通道，不受主通道满影响");
            queue.Count.Should().Be(CanSendQueue.MaxCapacity + 1);
            highCompletion.IsCompleted.Should().BeFalse();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await using var enumerator = queue.ReadAllAsync(cts.Token).GetAsyncEnumerator();
            (await enumerator.MoveNextAsync()).Should().BeTrue();
            enumerator.Current.Message.Id.Should().Be(0x7A0u, "高优先级必须先于主通道积压被消费");
            enumerator.Current.Options.Priority.Should().Be(CanSendPriority.High);
        }

        [Fact]
        public async Task NormalFlood_DoesNotEvictHighPriorityEntry()
        {
            using var queue = new CanSendQueue();

            queue.TryEnqueue(MakeMessage(0x7A1), CanSendOptions.HighPriority, out var high)
                .Should().BeTrue();

            for (int i = 0; i <= CanSendQueue.MaxCapacity; i++)
                queue.TryEnqueue(MakeMessage(i), out _);

            high.IsCompleted.Should().BeFalse("主通道淘汰不得影响高优先级保留通道");
            queue.Count.Should().Be(CanSendQueue.MaxCapacity + 1);
        }

        [Fact]
        public async Task HighPriority_WhenReservedLaneFull_IsRejectedWithoutEvicting()
        {
            using var queue = new CanSendQueue();

            for (int i = 0; i < CanSendQueue.HighPriorityCapacity; i++)
                queue.TryEnqueue(MakeMessage(i), CanSendOptions.HighPriority, out _).Should().BeTrue();

            var ok = queue.TryEnqueue(MakeMessage(0x7A2), CanSendOptions.HighPriority, out var rejected);

            ok.Should().BeFalse();
            (await rejected.WaitAsync(TimeSpan.FromSeconds(5)))
                .Status.Should().Be(CanSendStatus.QueueFull);
            queue.Count.Should().Be(CanSendQueue.HighPriorityCapacity);
        }

        [Fact]
        public async Task Enqueue_RejectNewPolicy_WhenFull_RejectsNewEntry_WithoutDroppingOldest()
        {
            using var queue = new CanSendQueue(null, SendQueueEvictionPolicy.RejectNew);

            for (int i = 0; i < CanSendQueue.MaxCapacity; i++)
                queue.TryEnqueue(MakeMessage(i), out _);

            // 满队列 + RejectNew：新条目立即完成 QueueFull，已有条目不被淘汰
            var ok = queue.TryEnqueue(MakeMessage(999), out var rejected);

            ok.Should().BeFalse();
            (await rejected.WaitAsync(TimeSpan.FromSeconds(5)))
                .Status.Should().Be(CanSendStatus.QueueFull);
            queue.Count.Should().Be(CanSendQueue.MaxCapacity);
        }
    }
}
