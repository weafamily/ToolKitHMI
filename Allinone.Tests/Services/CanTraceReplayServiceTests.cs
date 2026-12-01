using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Trace;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// P0：Trace 回放服务的加载、发送顺序、倍速/循环/暂停/停止。
    /// </summary>
    public class CanTraceReplayServiceTests
    {
        [Fact]
        public async Task Start_SendsAllFramesInFileOrder()
        {
            string path = await CreateAscAsync();
            var sent = new List<CanMessage>();

            try
            {
                var service = new CanTraceReplayService((message, _) =>
                {
                    lock (sent)
                        sent.Add(message);
                    return Task.FromResult(true);
                });

                int loaded = service.Load(path);
                var stopped = WaitForStopAsync(service);

                service.Start(new CanTraceReplayOptions(SpeedFactor: 1000));

                await stopped;
                service.IsPlaying.Should().BeFalse();
                service.PlayedFrames.Should().Be(loaded);
                service.FailedFrames.Should().Be(0);

                lock (sent)
                {
                    sent.Should().HaveCount(3);
                    sent[0].Id.Should().Be(0x100);
                    sent[1].Id.Should().Be(0x101);
                    sent[2].Id.Should().Be(0x102);
                    sent[0].Data.ToArray().Should().Equal(new byte[] { 0x01 });
                }

                await service.StopAsync();
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public async Task PlaybackStopped_ThrowingSubscriber_DoesNotBlockOthers()
        {
            string path = await CreateAscAsync();

            try
            {
                var service = new CanTraceReplayService((_, _) => Task.FromResult(true));
                service.Load(path);

                var stopped = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
                service.PlaybackStopped += (_, _) => throw new InvalidOperationException("ui subscriber boom");
                service.PlaybackStopped += (_, _) => stopped.TrySetResult(null);

                service.Start(new CanTraceReplayOptions(SpeedFactor: 1000));

                await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await service.StopAsync();
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public async Task Start_AppliesChannelOverride()
        {
            string path = await CreateAscAsync();
            CanMessage? captured = null;

            try
            {
                var service = new CanTraceReplayService((message, _) =>
                {
                    captured = message;
                    return Task.FromResult(true);
                });

                service.Load(path);
                var stopped = WaitForStopAsync(service);

                service.Start(new CanTraceReplayOptions(SpeedFactor: 1000, ChannelOverride: 3));
                await stopped;

                captured.Should().NotBeNull();
                captured!.Channel.Should().Be(3);
                await service.StopAsync();
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public async Task FailedSend_IsCountedWithoutStoppingPlayback()
        {
            string path = await CreateAscAsync();
            var attempts = 0;

            try
            {
                var service = new CanTraceReplayService((_, _) =>
                {
                    Interlocked.Increment(ref attempts);
                    return Task.FromResult(false);
                });

                int loaded = service.Load(path);
                var stopped = WaitForStopAsync(service);

                service.Start(new CanTraceReplayOptions(SpeedFactor: 1000));
                await stopped;

                attempts.Should().Be(loaded);
                service.PlayedFrames.Should().Be(loaded);
                service.FailedFrames.Should().Be(loaded);
                await service.StopAsync();
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public async Task StopAsync_WhilePaused_CompletesPromptly()
        {
            string path = await CreateSlowAscAsync();

            try
            {
                var service = new CanTraceReplayService((_, _) => Task.FromResult(true));
                service.Load(path);
                service.Start(new CanTraceReplayOptions(SpeedFactor: 0.001));

                service.Pause();
                service.IsPaused.Should().BeTrue();

                var stopTask = service.StopAsync();
                var completed = await Task.WhenAny(stopTask, Task.Delay(TimeSpan.FromSeconds(5)));

                completed.Should().BeSameAs(stopTask);
                service.IsPlaying.Should().BeFalse();
                service.IsPaused.Should().BeFalse();
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public void Start_WithoutLoadedFrames_Throws()
        {
            var service = new CanTraceReplayService((_, _) => Task.FromResult(true));

            var act = () => service.Start(new CanTraceReplayOptions());

            act.Should().Throw<InvalidOperationException>();
        }

        [Fact]
        public void Start_WithInvalidSpeed_Throws()
        {
            var service = new CanTraceReplayService((_, _) => Task.FromResult(true));

            var act = () => service.Start(new CanTraceReplayOptions(SpeedFactor: 0));

            act.Should().Throw<ArgumentOutOfRangeException>();
        }

        [Fact]
        public async Task Start_FiltersByRecordedChannel()
        {
            string path = await CreateMixedChannelAscAsync();
            var sent = new List<CanMessage>();

            try
            {
                var service = new CanTraceReplayService((message, _) =>
                {
                    lock (sent)
                        sent.Add(message);
                    return Task.FromResult(true);
                });

                service.Load(path).Should().Be(3);
                service.LoadedFrames.Should().Be(3);
                service.TotalFrames.Should().Be(3);

                var stopped = WaitForStopAsync(service);
                service.Start(new CanTraceReplayOptions(SpeedFactor: 1000, ChannelFilter: 0));
                await stopped;

                service.TotalFrames.Should().Be(2);
                service.PlayedFrames.Should().Be(2);
                service.CurrentLoopPlayedFrames.Should().Be(2);

                lock (sent)
                    sent.Select(m => m.Id).Should().Equal(0x100u, 0x200u);

                await service.StopAsync();
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public async Task Start_FiltersByCanIdSet()
        {
            string path = await CreateMixedChannelAscAsync();
            var sent = new List<CanMessage>();

            try
            {
                var service = new CanTraceReplayService((message, _) =>
                {
                    lock (sent)
                        sent.Add(message);
                    return Task.FromResult(true);
                });

                service.Load(path);
                var stopped = WaitForStopAsync(service);
                service.Start(new CanTraceReplayOptions(
                    SpeedFactor: 1000,
                    IdFilter: new HashSet<uint> { 0x100, 0x300 }));

                await stopped;

                service.TotalFrames.Should().Be(2);
                lock (sent)
                    sent.Select(m => m.Id).Should().Equal(0x100u, 0x300u);

                await service.StopAsync();
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public async Task Start_CombinesChannelAndIdFilters()
        {
            string path = await CreateMixedChannelAscAsync();
            var sent = new List<CanMessage>();

            try
            {
                var service = new CanTraceReplayService((message, _) =>
                {
                    lock (sent)
                        sent.Add(message);
                    return Task.FromResult(true);
                });

                service.Load(path);
                var stopped = WaitForStopAsync(service);
                service.Start(new CanTraceReplayOptions(
                    SpeedFactor: 1000,
                    ChannelFilter: 1,
                    IdFilter: new HashSet<uint> { 0x100, 0x300 }));

                await stopped;

                service.TotalFrames.Should().Be(1);
                lock (sent)
                    sent.Select(m => m.Id).Should().Equal(0x300u);

                await service.StopAsync();
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public async Task Start_WithEmptyIdFilter_DoesNotFilter()
        {
            string path = await CreateMixedChannelAscAsync();
            var sent = new List<CanMessage>();

            try
            {
                var service = new CanTraceReplayService((message, _) =>
                {
                    lock (sent)
                        sent.Add(message);
                    return Task.FromResult(true);
                });

                service.Load(path);
                var stopped = WaitForStopAsync(service);
                service.Start(new CanTraceReplayOptions(
                    SpeedFactor: 1000,
                    IdFilter: new HashSet<uint>()));

                await stopped;

                service.TotalFrames.Should().Be(3);
                lock (sent)
                    sent.Should().HaveCount(3);

                await service.StopAsync();
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public async Task Start_WithFilterMatchingNothing_ThrowsAndKeepsLoadedFrames()
        {
            string path = await CreateMixedChannelAscAsync();
            var service = new CanTraceReplayService((_, _) => Task.FromResult(true));

            try
            {
                service.Load(path).Should().Be(3);

                var act = () => service.Start(new CanTraceReplayOptions(
                    SpeedFactor: 1000,
                    IdFilter: new HashSet<uint> { 0x7FF }));

                act.Should().Throw<InvalidOperationException>()
                    .WithMessage("*过滤后没有可回放的帧*");

                service.IsPlaying.Should().BeFalse();
                service.TotalFrames.Should().Be(3);
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public async Task CurrentLoopPlayedFrames_EqualsTotalAfterNaturalCompletion()
        {
            string path = await CreateAscAsync();

            try
            {
                var service = new CanTraceReplayService((_, _) => Task.FromResult(true));
                int loaded = service.Load(path);
                var stopped = WaitForStopAsync(service);

                service.Start(new CanTraceReplayOptions(SpeedFactor: 1000));
                await stopped;

                service.CurrentLoopPlayedFrames.Should().Be(loaded);
                await service.StopAsync();
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public async Task Start_WithPreviewOutput_EmitsFramesWithoutSendingToBus()
        {
            string path = await CreateAscAsync();
            var emitted = new List<CanTraceFrame>();
            int sendCalls = 0;

            try
            {
                var service = new CanTraceReplayService((_, _) =>
                {
                    Interlocked.Increment(ref sendCalls);
                    return Task.FromResult(true);
                });

                int loaded = service.Load(path);
                var stopped = WaitForStopAsync(service);
                var output = new PreviewReplayOutput(frame =>
                {
                    lock (emitted)
                        emitted.Add(frame);
                });

                service.Start(new CanTraceReplayOptions(SpeedFactor: 1000), output);
                await stopped;

                sendCalls.Should().Be(0, "离线预览不得向总线发送任何帧");
                service.PlayedFrames.Should().Be(loaded);
                service.FailedFrames.Should().Be(0);

                lock (emitted)
                    emitted.Select(f => f.Id).Should().Equal(0x100u, 0x101u, 0x102u);

                await service.StopAsync();
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public async Task Start_WithPreviewOutput_AppliesFilters()
        {
            string path = await CreateMixedChannelAscAsync();
            var emitted = new List<CanTraceFrame>();

            try
            {
                var service = new CanTraceReplayService((_, _) => Task.FromResult(true));
                service.Load(path);

                var stopped = WaitForStopAsync(service);
                var output = new PreviewReplayOutput(frame =>
                {
                    lock (emitted)
                        emitted.Add(frame);
                });

                service.Start(new CanTraceReplayOptions(SpeedFactor: 1000, ChannelFilter: 0), output);
                await stopped;

                service.TotalFrames.Should().Be(2);
                lock (emitted)
                    emitted.Select(f => f.Id).Should().Equal(0x100u, 0x200u);

                await service.StopAsync();
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public void Start_WithNullOutput_Throws()
        {
            var service = new CanTraceReplayService((_, _) => Task.FromResult(true));

            var act = () => service.Start(new CanTraceReplayOptions(), null!);

            act.Should().Throw<ArgumentNullException>();
        }

        private static Task WaitForStopAsync(ICanTraceReplayService service)
        {
            var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
            service.PlaybackStopped += (_, _) => tcs.TrySetResult(null);
            return tcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }

        private static async Task<string> CreateAscAsync()
        {
            string path = Path.Combine(Path.GetTempPath(), $"can_replay_{Guid.NewGuid():N}.asc");
            long nowUs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000L;

            using var recorder = new CanTraceRecorder();
            recorder.Start(path, CanTraceFormat.Asc);
            recorder.Enqueue(CreateMessage(0x100, new byte[] { 0x01 }, nowUs));
            recorder.Enqueue(CreateMessage(0x101, new byte[] { 0x02 }, nowUs + 10_000));
            recorder.Enqueue(CreateMessage(0x102, new byte[] { 0x03 }, nowUs + 20_000));
            await recorder.StopAsync();

            return path;
        }

        private static async Task<string> CreateMixedChannelAscAsync()
        {
            string path = Path.Combine(Path.GetTempPath(), $"can_replay_mixed_{Guid.NewGuid():N}.asc");
            long nowUs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000L;

            using var recorder = new CanTraceRecorder();
            recorder.Start(path, CanTraceFormat.Asc);
            recorder.Enqueue(CreateMessage(0x100, new byte[] { 0x01 }, nowUs, channel: 0));
            recorder.Enqueue(CreateMessage(0x200, new byte[] { 0x02 }, nowUs + 10_000, channel: 0));
            recorder.Enqueue(CreateMessage(0x300, new byte[] { 0x03 }, nowUs + 20_000, channel: 1));
            await recorder.StopAsync();

            return path;
        }

        private static async Task<string> CreateSlowAscAsync()        {
            string path = Path.Combine(Path.GetTempPath(), $"can_replay_slow_{Guid.NewGuid():N}.asc");
            long nowUs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000L;

            using var recorder = new CanTraceRecorder();
            recorder.Start(path, CanTraceFormat.Asc);
            recorder.Enqueue(CreateMessage(0x200, new byte[] { 0x01 }, nowUs));
            recorder.Enqueue(CreateMessage(0x201, new byte[] { 0x02 }, nowUs + 60_000_000));
            await recorder.StopAsync();

            return path;
        }

        private static CanMessage CreateMessage(
            uint id, byte[] data, long systemTimestampUs, int channel = 0)
            => new CanMessage(
                timestampUs: 0,
                channel: channel,
                id: id,
                data: data,
                direction: CanDirectionType.Rx,
                systemTimestampUs: systemTimestampUs);

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
