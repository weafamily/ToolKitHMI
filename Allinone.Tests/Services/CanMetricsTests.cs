using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Channels;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Hardware;
using Allinone.Services.Can.Manager;
using FluentAssertions;
using Moq;
using Xunit;
using Xunit.Abstractions;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// P1-0：指标快照与基线。锁定计数语义，并提供可重复运行的虚拟总线吞吐基线。
    /// </summary>
    public class CanMetricsTests
    {
        private const int TimeoutMs = 5000;
        private readonly ITestOutputHelper _output;

        public CanMetricsTests(ITestOutputHelper output) => _output = output;

        private static string NewSession() => "metrics-" + Guid.NewGuid().ToString("N");

        private static CanChannelConfig Cfg(int channel) => new(channel, 500_000);

        private static CanMessage Msg(uint id, byte value = 0x11)
            => new(0, 0, id, new[] { value }, CanDirectionType.Tx);

        [Fact]
        public async Task VirtualBus_TransmitAndReceive_UpdatesChannelMetrics()
        {
            var session = NewSession();
            using var sender = new VirtualCanService(session);
            using var receiver = new VirtualCanService(session);
            var observer = new CountingObserver(3);

            receiver.AttachObserver(observer);
            (await receiver.ConnectAsync(Cfg(0))).Should().BeTrue();
            (await sender.ConnectAsync(Cfg(0))).Should().BeTrue();
            await receiver.StartReceiveAsync(0);
            await sender.StartReceiveAsync(0);

            for (var i = 0; i < 3; i++)
                (await sender.TransmitAsync(Msg(0x120 + (uint)i))).Should().BeTrue();

            await observer.Completion.WaitAsync(TimeSpan.FromSeconds(TimeoutMs));

            var receiverMetrics = receiver.GetMetricsSnapshot().Channels[0];
            receiverMetrics.RxFrames.Should().Be(3);
            receiverMetrics.RxDelivered.Should().Be(3);
            receiverMetrics.RxFilteredOut.Should().Be(0);

            var senderMetrics = sender.GetMetricsSnapshot().Channels[0];
            senderMetrics.TxAttempts.Should().Be(3);
            senderMetrics.TxSucceeded.Should().Be(3);
            senderMetrics.TxFailed.Should().Be(0);
            senderMetrics.TxEchoFrames.Should().Be(3, "发送方启用了接收，应收到自己的 TX 回显");
        }

        [Fact]
        public async Task ReceiveFilter_CountsFilteredOutFrames()
        {
            var session = NewSession();
            using var sender = new VirtualCanService(session);
            using var receiver = new VirtualCanService(session);

            (await receiver.ConnectAsync(Cfg(0))).Should().BeTrue();
            (await sender.ConnectAsync(Cfg(0))).Should().BeTrue();
            await receiver.StartReceiveAsync(0);
            receiver.SetReceiveFilters(0, new[] { CanFilter.IdMask(0x100, 0x7FF, false) });

            (await sender.TransmitAsync(Msg(0x100))).Should().BeTrue();
            (await sender.TransmitAsync(Msg(0x200))).Should().BeTrue();

            var metrics = receiver.GetMetricsSnapshot().Channels[0];
            metrics.RxFrames.Should().Be(2);
            metrics.RxDelivered.Should().Be(1);
            metrics.RxFilteredOut.Should().Be(1);
        }

        [Fact]
        public async Task Manager_SendQueueMetrics_CountEnqueuedAndCompleted()
        {
            var session = NewSession();
            using var service = new VirtualCanService(session);
            var factory = new Mock<ICanServiceFactory>(MockBehavior.Loose);
            factory.Setup(f => f.GetOrCreate(It.IsAny<CanHardwareType>())).Returns(service);

            await using var manager = new CanServiceManager(factory.Object, null);
            (await manager.ConnectChannelAsync(Cfg(0))).Should().BeTrue();

            for (var i = 0; i < 5; i++)
                (await manager.SendFrameAsync(Msg(0x130 + (uint)i))).IsSuccess.Should().BeTrue();

            var snapshot = manager.GetMetricsSnapshot();
            snapshot.Queue.Enqueued.Should().Be(5);
            snapshot.Queue.Succeeded.Should().Be(5);
            snapshot.Queue.Failed.Should().Be(0);
            snapshot.Queue.Depth.Should().Be(0);
            snapshot.Queue.AverageWaitMs.Should().BeGreaterThanOrEqualTo(0);
            snapshot.Channels[0].TxAttempts.Should().Be(5);
            snapshot.Channels[0].TxSucceeded.Should().Be(5);
        }

        [Fact]
        public async Task VirtualBus_Baseline_ReportsThroughput()
        {
            const int frames = 3000;
            var session = NewSession();
            using var sender = new VirtualCanService(session);
            using var receiver = new VirtualCanService(session);
            var observer = new CountingObserver(frames);

            receiver.AttachObserver(observer);
            (await receiver.ConnectAsync(Cfg(0))).Should().BeTrue();
            (await sender.ConnectAsync(Cfg(0))).Should().BeTrue();
            await receiver.StartReceiveAsync(0);

            var sw = Stopwatch.StartNew();
            for (var i = 0; i < frames; i++)
                (await sender.TransmitAsync(Msg((uint)(0x200 + (i & 0x7F))))).Should().BeTrue();

            await observer.Completion.WaitAsync(TimeSpan.FromSeconds(TimeoutMs));
            sw.Stop();

            var receiverMetrics = receiver.GetMetricsSnapshot().Channels[0];
            var senderMetrics = sender.GetMetricsSnapshot().Channels[0];
            var elapsedUs = Math.Max(1, sw.Elapsed.TotalMicroseconds);
            _output.WriteLine(
                $"[BASELINE] frames={frames}, elapsedUs={elapsedUs:F0}, " +
                $"fps={frames * 1_000_000.0 / elapsedUs:F0}, " +
                $"rxFrames={receiverMetrics.RxFrames}, rxDelivered={receiverMetrics.RxDelivered}, " +
                $"txAttempts={senderMetrics.TxAttempts}");

            receiverMetrics.RxFrames.Should().Be(frames);
            receiverMetrics.RxDelivered.Should().Be(frames);
            senderMetrics.TxAttempts.Should().Be(frames);
            senderMetrics.TxFailed.Should().Be(0);
        }

        private sealed class CountingObserver : ICanMessageObserver
        {
            private readonly int _target;
            private readonly TaskCompletionSource<bool> _done =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
            private int _count;

            public CountingObserver(int target) => _target = target;

            public string ObserverId { get; } = Guid.NewGuid().ToString("N");

            public Task Completion => _done.Task;

            public void OnMessageReceived(object sender, CanMessage message)
            {
                if (Interlocked.Increment(ref _count) >= _target)
                    _done.TrySetResult(true);
            }

            public void OnChannelStatusChanged(object sender, ChannelStatusInfo status) { }
        }
    }
}
