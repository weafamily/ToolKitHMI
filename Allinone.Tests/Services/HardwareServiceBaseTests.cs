using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Hardware;
using Allinone.Services.Can.Manager;
using Allinone.Services.Can.Strategy;
using Allinone.Services.Logging.Abstractions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// HardwareServiceBase 生命周期集成测试（P0-5 修复）。
    /// 通过可测子类验证模板方法 Dispose 的不变量：
    /// 1. 有在途原生调用时 Dispose 必须等待其退出后才执行 DisposeCore；
    /// 2. DisposeCore 执行时新的原生调用已被拒绝（RunNative 抛 ObjectDisposedException）；
    /// 3. Dispose 幂等（DisposeCore 只执行一次）。
    /// </summary>
    public class HardwareServiceBaseTests
    {
        [Fact]
        public void BusError_ThrowingSubscriber_DoesNotEscapeOrBlockOthers()
        {
            using var service = new FakeHardwareService();
            bool secondCalled = false;

            service.BusError += (_, _) => throw new InvalidOperationException("ui subscriber boom");
            service.BusError += (_, _) => secondCalled = true;

            var error = new CanBusError(0, 0, CanBusErrorKind.ErrorFrame, 0x1);
            var act = () => service.EmitBusError(error);

            act.Should().NotThrow();
            secondCalled.Should().BeTrue();
        }

        /// <summary>可测子类：暴露 RunNative 门卫与 DisposeCore 时机断言。</summary>
        private class FakeHardwareService : HardwareServiceBase
        {
            public int DisposeCoreCalls;
            public int NativeCalls;
            public int TransmitCalls;
            public int RunNativeRejectedInDisposeCore; // 1=在 DisposeCore 中 RunNative 被拒绝（期望）
            public readonly ManualResetEventSlim NativeEntered = new(false);
            public readonly ManualResetEventSlim ReleaseNative = new(false);
            public readonly TaskCompletionSource CoreReleased = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public Task<bool> OpenResult = Task.FromResult(true);
            public bool CanRebuildOnScan() => ScanWithLifecycleGate(() => true, () => false);

            /// <summary>P1-6：记录驱动收到过滤规则变更回调。</summary>
            public readonly List<(int Channel, IReadOnlyList<CanFilter> Filters)> FilterChanges = new();

            public FakeHardwareService() : base(null) { }

            public FakeHardwareService(ILogService? log) : base(log) { }

            public override CanHardwareType HardwareType => CanHardwareType.KVASER;

            public override IReadOnlyList<CanBaudrateInfo> GetBaudrateInfos(bool isCanFd)
                => Array.Empty<CanBaudrateInfo>();

            protected override Task<bool> AsyncConnectHardware(CanChannelConfig config, CancellationToken ct)
                => OpenResult;
            protected override Task AsyncDisconnectHardware(int channel, CancellationToken ct)
                => Task.CompletedTask;
            protected override Task<bool> IsChannelConnected(int channel)
                => Task.FromResult(true);
            protected override Task AsyncStartReceiveHardware(int channel, CancellationToken ct)
                => Task.CompletedTask;
            protected override Task AsyncStopReceiveHardware(int channel, CancellationToken ct)
                => Task.CompletedTask;
            protected override Task<TransmitResult> AsyncOnTransmit(
                int channel, CanMessage message, CancellationToken ct)
            {
                Interlocked.Increment(ref TransmitCalls);
                return Task.FromResult(TransmitResult.Ok());
            }

            /// <summary>模拟短原生调用。</summary>
            public void DoNativeCall()
            {
                RunNative(() => Interlocked.Increment(ref NativeCalls));
            }

            /// <summary>S1 测试用：执行自定义原生调用体（观测互斥性）。</summary>
            public void DoNativeCall(Action body)
            {
                RunNative(body);
            }

            /// <summary>P1-2 测试用：按通道执行原生调用体（观测跨通道并发）。</summary>
            public void DoNativeCall(int channel, Action body)
            {
                RunNative(channel, body);
            }

            /// <summary>模拟阻塞原生调用（等待 ReleaseNative 信号后才返回）。</summary>
            public void DoBlockingNativeCall()
            {
                RunNative(() =>
                {
                    NativeEntered.Set();
                    ReleaseNative.Wait(TimeSpan.FromSeconds(10));
                    Interlocked.Increment(ref NativeCalls);
                });
            }

            /// <summary>测试用：模拟驱动层收到一帧。</summary>
            public void Emit(CanMessage message) => FireMessageReceived(message);

            /// <summary>测试用：模拟驱动层发布总线错误。</summary>
            public void EmitBusError(CanBusError error) => FireBusError(error);

            protected override void OnReceiveFiltersChanged(int channel, IReadOnlyList<CanFilter> filters)
            {
                lock (FilterChanges) FilterChanges.Add((channel, filters));
            }

            protected override void DisposeCore()
            {
                Interlocked.Increment(ref DisposeCoreCalls);
                // 不变量断言：DisposeCore 执行时原生租约已关闭，RunNative 必须被拒绝
                try
                {
                    RunNative(() => { });
                    Interlocked.Exchange(ref RunNativeRejectedInDisposeCore, 0);
                }
                catch (ObjectDisposedException)
                {
                    Interlocked.Exchange(ref RunNativeRejectedInDisposeCore, 1);
                }
                CoreReleased.TrySetResult();
            }
        }

        /// <summary>声明 ListenOnly 能力的测试替身。</summary>
        private sealed class ListenOnlyFakeHardwareService : FakeHardwareService
        {
            public override CanCapabilities Capabilities =>
                CanCapabilities.ClassicCan | CanCapabilities.ListenOnly;
        }

        /// <summary>P1-2：允许跨通道并行的测试替身。</summary>
        private sealed class ParallelNativeFakeService : FakeHardwareService
        {
            protected override bool SupportsConcurrentChannelNativeCalls => true;
        }

        /// <summary>按通道关闭的驱动替身，仅挂起 Ch0 的物理关闭。</summary>
        private sealed class IndependentCloseService : FakeHardwareService
        {
            public override bool SupportsIndependentChannelClose => true;
            internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal int Ch0CloseCount;

            protected override Task AsyncDisconnectHardware(int channel, CancellationToken ct)
            {
                if (channel != 0) return Task.CompletedTask;
                Interlocked.Increment(ref Ch0CloseCount);
                Entered.TrySetResult();
                return Release.Task;
            }
        }

        /// <summary>排空阶段抛异常的驱动替身，用于验证 Dispose 不外抛。</summary>
        private sealed class FailingDrainService : FakeHardwareService
        {
            protected override Task AsyncDrainHardwareOperations()
                => throw new InvalidOperationException("drain boom");
        }

        /// <summary>接收过滤测试用观察者：记录收到的帧，并提供首帧异步等待。</summary>
        private sealed class CapturingObserver : ICanMessageObserver
        {
            private readonly System.Collections.Concurrent.ConcurrentQueue<CanMessage> _messages = new();
            private readonly TaskCompletionSource<CanMessage> _first =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public string ObserverId => "test-capture";
            public int Count => _messages.Count;
            public Task<CanMessage> FirstAsync => _first.Task;

            public void OnMessageReceived(object sender, CanMessage message)
            {
                _messages.Enqueue(message);
                _first.TrySetResult(message);
            }

            public void OnChannelStatusChanged(object sender, ChannelStatusInfo status) { }
        }

        private static CanMessage Frame(
            uint id, bool extended, int channel = 0, CanDirectionType direction = CanDirectionType.Rx) =>
            new CanMessage(
                timestampUs: 0,
                channel: channel,
                id: id,
                data: new byte[] { 0x01 },
                direction: direction,
                frameFormat: CanFrameFormat.CAN,
                isCanFd: false,
                bitRateSwitch: false,
                allowTimeoutRetry: true,
                isExtended: extended);

        [Fact]
        public async Task BlockedChannelClose_OtherChannelCanCommunicateAndClose_ShutdownJoinsOwner()
        {
            using var service = new IndependentCloseService();
            var factory = new Mock<ICanServiceFactory>();
            factory.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(service);
            using var manager = new CanServiceManager(factory.Object);
            var observer = new CapturingObserver();
            manager.AttachObserver(observer);
            var limit = TimeSpan.FromSeconds(3);
            (await manager.AsyncConnectChannel(new(0, 500000))).Should().BeTrue();
            (await manager.AsyncConnectChannel(new(1, 500000))).Should().BeTrue();
            var pending = manager.AsyncDisconnectChannel(0);
            try
            {
                await service.Entered.Task.WaitAsync(limit);
                service.CanRebuildOnScan().Should().BeFalse();
                (await manager.AsyncConnectChannel(new(0, 500000)).WaitAsync(limit)).Should().BeFalse();
                (await manager.AsyncSendFrame(Frame(1, false, 0, CanDirectionType.Tx))).Status
                    .Should().Be(CanSendStatus.NotConnected);
                await Assert.ThrowsAsync<CanServiceException>(() => manager.AsyncSwitchHardware(CanHardwareType.TOSUN)
                    .WaitAsync(limit));
                factory.Verify(f => f.GetOrCreate(CanHardwareType.TOSUN), Times.Never);
                (await manager.AsyncSendFrame(Frame(2, false, 1, CanDirectionType.Tx)).WaitAsync(limit))
                    .IsSuccess.Should().BeTrue();
                service.Emit(Frame(3, false, 1));
                (await observer.FirstAsync.WaitAsync(limit)).Channel.Should().Be(1);
                (await manager.AsyncCloseChannel(1, limit)).Stage.Should().Be(CanCloseStage.Closed);
                pending.IsCompleted.Should().BeFalse();
                var shutdown = manager.DisposeAsync().AsTask();
                shutdown.IsCompleted.Should().BeFalse();
                service.Release.SetResult();
                await Task.WhenAll(shutdown, pending).WaitAsync(limit);
                service.Ch0CloseCount.Should().Be(1);
            }
            finally { service.Release.TrySetResult(); }
        }

        [Fact]
        public async Task IndependentClose_InProgressBlocksRescan_AndReleasesAfterCompletion()
        {
            using var service = new IndependentCloseService();
            (await service.AsyncConnect(new(0, 500000))).Should().BeTrue();
            var close = service.AsyncDisconnect(0);
            try
            {
                await service.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                service.CanRebuildOnScan().Should().BeFalse("关闭进行中不得重建运行库");
            }
            finally { service.Release.SetResult(); }
            await close.WaitAsync(TimeSpan.FromSeconds(3));
            service.CanRebuildOnScan().Should().BeTrue("关闭结束后重扫可重建");
        }

        [Fact]
        public async Task Connect_WithStandardFilter_DropsExtendedFrames()
        {
            using var svc = new FakeHardwareService();
            var observer = new CapturingObserver();
            svc.AttachObserver(observer);

            await svc.AsyncConnect(new CanChannelConfig(
                0, 500000, receiveFilters: new[] { CanFilter.Standard() }));

            svc.Emit(Frame(0x123, extended: false));
            svc.Emit(Frame(0x18FF50E5, extended: true));

            var first = await observer.FirstAsync.WaitAsync(TimeSpan.FromSeconds(2));
            first.Id.Should().Be(0x123u);

            await Task.Delay(100);
            observer.Count.Should().Be(1, "扩展帧应被接收过滤丢弃");
        }

        [Fact]
        public void BusError_LogsFirstOccurrenceOnlyUntilSamplingInterval()
        {
            var logMock = new Mock<ILogService>();
            using var svc = new FakeHardwareService(logMock.Object);

            svc.EmitBusError(new CanBusError(0, 100, CanBusErrorKind.ErrorFrame, 0x1));
            svc.EmitBusError(new CanBusError(0, 200, CanBusErrorKind.ErrorFrame, 0x2));

            logMock.Verify(
                l => l.Warn(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()),
                Times.Once,
                "首次错误必须记 Warn，采样间隔内后续错误不重复刷屏");
        }

        [Fact]
        public async Task ReceiveFilter_DoesNotDropTxEcho()
        {
            using var svc = new FakeHardwareService();
            var observer = new CapturingObserver();
            svc.AttachObserver(observer);

            await svc.AsyncConnect(new CanChannelConfig(
                0, 500000, receiveFilters: new[] { CanFilter.Extended() }));

            svc.Emit(Frame(0x123, extended: false, direction: CanDirectionType.Tx));

            var tx = await observer.FirstAsync.WaitAsync(TimeSpan.FromSeconds(2));
            tx.Direction.Should().Be(CanDirectionType.Tx, "TX 回显属于发送侧回执，不受接收过滤影响");
            tx.Id.Should().Be(0x123u);
        }

        [Fact]
        public async Task SetReceiveFilters_RuntimeChange_TakesEffectWithoutReconnect()
        {
            using var svc = new FakeHardwareService();
            var observer = new CapturingObserver();
            svc.AttachObserver(observer);

            await svc.AsyncConnect(new CanChannelConfig(0, 500000));
            svc.GetReceiveFilters(0).Should().BeEmpty();

            svc.SetReceiveFilters(0, new[] { CanFilter.Extended() });
            svc.GetReceiveFilters(0).Should().HaveCount(1);

            svc.Emit(Frame(0x123, extended: false));
            svc.Emit(Frame(0x18FF50E5, extended: true));

            var first = await observer.FirstAsync.WaitAsync(TimeSpan.FromSeconds(2));
            first.IsExtended.Should().BeTrue();

            await Task.Delay(100);
            observer.Count.Should().Be(1, "标准帧应被运行期过滤规则丢弃");
        }

        [Fact]
        public async Task EmptyFilter_AcceptsAllFrames()
        {
            using var svc = new FakeHardwareService();
            var observer = new CapturingObserver();
            svc.AttachObserver(observer);

            await svc.AsyncConnect(new CanChannelConfig(0, 500000));

            svc.Emit(Frame(0x123, extended: false));
            svc.Emit(Frame(0x18FF50E5, extended: true));

            await Task.Delay(150);
            observer.Count.Should().Be(2);
        }

        /// <summary>
        /// P1-6：过滤规则变更必须通知驱动钩子——连接时下发配置规则，运行期 SetReceiveFilters 再次通知，
        /// 驱动据此把规则下沉到硬件验收过滤器。
        /// </summary>
        [Fact]
        public async Task ReceiveFiltersChanged_NotifiesDriverHook_OnConnectAndRuntimeChange()
        {
            using var svc = new FakeHardwareService();

            await svc.AsyncConnect(new CanChannelConfig(
                0, 500000, receiveFilters: new[] { CanFilter.Standard() }));

            svc.FilterChanges.Should().ContainSingle("连接时应把配置的过滤规则通知驱动");
            svc.FilterChanges[0].Channel.Should().Be(0);
            svc.FilterChanges[0].Filters.Should().ContainSingle()
                .Which.Mode.Should().Be(CanFilterMode.Standard);

            svc.SetReceiveFilters(0, new[] { CanFilter.IdMask(0x7E8, 0x7FF, isExtended: false) });

            svc.FilterChanges.Should().HaveCount(2, "运行期变更规则也必须通知驱动");
            svc.FilterChanges[1].Filters[0].Id.Should().Be(0x7E8u);
        }

        [Fact]
        public async Task ListenOnly_UnsupportedDriver_ThrowsOnConnect()
        {
            using var svc = new FakeHardwareService();

            var act = async () => await svc.AsyncConnect(
                new CanChannelConfig(0, 500000, mode: CanChannelMode.ListenOnly));

            await act.Should().ThrowAsync<CanServiceException>()
                .WithMessage("*ListenOnly*");
        }

        [Fact]
        public async Task ListenOnly_SupportedDriver_RejectsTransmit()
        {
            using var svc = new ListenOnlyFakeHardwareService();

            (await svc.AsyncConnect(
                new CanChannelConfig(0, 500000, mode: CanChannelMode.ListenOnly)))
                .Should().BeTrue();

            (await svc.AsyncTransmit(Frame(0x123, extended: false))).Should().BeFalse();

            var detail = await svc.AsyncTransmitDetailed(Frame(0x123, extended: false));
            detail.Status.Should().Be(CanSendStatus.NotSupported);
        }

        [Fact]
        public async Task TransmitDetailed_WhenChannelNotConnected_ExceptionCarriesNotConnected()
        {
            using var svc = new FakeHardwareService();

            var act = async () => await svc.AsyncTransmitDetailed(Frame(0x123, extended: false));

            var ex = (await act.Should().ThrowAsync<CanServiceException>()).Which;
            ex.Domain.Should().Be(CanErrorDomain.Manager);
            ex.SendStatus.Should().Be(CanSendStatus.NotConnected);
        }

        [Fact]
        public async Task TransmitDetailed_RemoteFrameUnsupported_ExceptionCarriesNotSupported()
        {
            using var svc = new FakeHardwareService();
            (await svc.AsyncConnect(new CanChannelConfig(0, 500000))).Should().BeTrue();
            var remote = new CanMessage(
                0, 0, 0x123, Array.Empty<byte>(), CanDirectionType.Tx,
                CanFrameFormat.CAN, isRemoteFrame: true);

            var act = async () => await svc.AsyncTransmitDetailed(remote);

            var ex = (await act.Should().ThrowAsync<CanServiceException>()).Which;
            ex.SendStatus.Should().Be(CanSendStatus.NotSupported);
        }

        [Fact]
        public async Task CyclicTx_SendsUntilStopped()
        {
            using var svc = new FakeHardwareService();
            (await svc.AsyncConnect(new CanChannelConfig(0, 500000))).Should().BeTrue();
            svc.IsCyclicActive(0).Should().BeFalse();

            await svc.AsyncStartCyclic(Frame(0x123, extended: false), TimeSpan.FromMilliseconds(10));
            svc.IsCyclicActive(0).Should().BeTrue();

            await Task.Delay(120);
            var sent = Volatile.Read(ref svc.TransmitCalls);
            sent.Should().BeGreaterThanOrEqualTo(3, "10ms 周期在 120ms 内应至少发送 3 帧");

            await svc.AsyncStopCyclic(0);
            svc.IsCyclicActive(0).Should().BeFalse();

            var afterStop = Volatile.Read(ref svc.TransmitCalls);
            await Task.Delay(60);
            Volatile.Read(ref svc.TransmitCalls).Should().Be(afterStop,
                "停止后不得再产生发送");
        }

        [Fact]
        public async Task CyclicTx_SkipsTick_WhileHighPriorityPending()
        {
            using var svc = new FakeHardwareService();
            (await svc.AsyncConnect(new CanChannelConfig(0, 500000))).Should().BeTrue();
            await svc.AsyncStartCyclic(Frame(0x123, extended: false), TimeSpan.FromMilliseconds(10));

            // 置位后先等一拍，让在途发送收敛，再取基线
            svc.SetHighPriorityPendingCount(1);
            await Task.Delay(30);
            var baseline = Volatile.Read(ref svc.TransmitCalls);

            await Task.Delay(100);
            Volatile.Read(ref svc.TransmitCalls).Should().Be(baseline,
                "高优先级发送排队/在途时，周期任务应跳过当拍而不补发");

            svc.SetHighPriorityPendingCount(0);
            await Task.Delay(100);
            Volatile.Read(ref svc.TransmitCalls).Should().BeGreaterThan(baseline,
                "占用归零后周期发送应按原周期恢复");

            await svc.AsyncStopCyclic(0);
        }

        [Fact]
        public async Task CyclicTx_StartOnDisconnectedChannel_Throws()
        {
            using var svc = new FakeHardwareService();

            var act = async () => await svc.AsyncStartCyclic(
                Frame(0x123, extended: false), TimeSpan.FromMilliseconds(10));

            await act.Should().ThrowAsync<CanServiceException>();
        }

        [Fact]
        public void BusError_IsForwardedToSubscribers()
        {
            using var svc = new FakeHardwareService();
            CanBusError? received = null;
            svc.BusError += (_, error) => received = error;

            var expected = new CanBusError(0, 123456, CanBusErrorKind.ErrorFrame, 0x20, "test");
            svc.EmitBusError(expected);

            received.Should().Be(expected);
        }

        /// <summary>
        /// P2-1：总线错误计数按子类型拆分——一帧可同时命中多种子类型，各自累计，
        /// 总数与分类计数并存，指标快照可区分 ACK/CRC/位错误等。
        /// </summary>
        [Fact]
        public void BusError_MetricsSplitByErrorFrameKind()
        {
            using var svc = new FakeHardwareService();

            svc.EmitBusError(new CanBusError(0, 1, CanBusErrorKind.ErrorFrame, 0x1,
                ErrorFrameKind: CanErrorFrameKind.Stuff | CanErrorFrameKind.Crc));
            svc.EmitBusError(new CanBusError(0, 2, CanBusErrorKind.ErrorFrame, 0x2,
                ErrorFrameKind: CanErrorFrameKind.Ack));

            var metrics = svc.GetMetricsSnapshot().Channels[0];
            metrics.BusErrors.Should().Be(2);
            metrics.BusErrorsByKind.Should().NotBeNull();
            metrics.BusErrorsByKind![CanErrorFrameKind.Stuff].Should().Be(1);
            metrics.BusErrorsByKind[CanErrorFrameKind.Crc].Should().Be(1);
            metrics.BusErrorsByKind[CanErrorFrameKind.Ack].Should().Be(1);
            metrics.BusErrorsByKind.Should().NotContainKey(CanErrorFrameKind.Bit);
        }

        [Fact]
        public async Task ListenOnly_FlagReflectsChannelMode()
        {
            using var svc = new ListenOnlyFakeHardwareService();

            (await svc.AsyncConnect(
                new CanChannelConfig(0, 500000, mode: CanChannelMode.ListenOnly)))
                .Should().BeTrue();
            svc.IsListenOnly(0).Should().BeTrue();

            await svc.AsyncDisconnect(0);
            svc.IsListenOnly(0).Should().BeFalse("断开后不应残留只听标记");

            (await svc.AsyncConnect(new CanChannelConfig(0, 500000))).Should().BeTrue();
            svc.IsListenOnly(0).Should().BeFalse();
        }

        [Fact]
        public async Task Dispose_NativeCallOutlivesTimeout_DefersCleanupUntilExit()
        {
            using var svc = new FakeHardwareService();
            var call = Task.Run(svc.DoBlockingNativeCall);
            svc.NativeEntered.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
            try
            {
                await Task.Run(svc.Dispose).WaitAsync(TimeSpan.FromSeconds(6));
                svc.DisposeCoreCalls.Should().Be(0, "同步等待超时不是卸库许可");
                Action enter = svc.DoNativeCall;
                enter.Should().Throw<ObjectDisposedException>();
            }
            finally { svc.ReleaseNative.Set(); }
            await call.WaitAsync(TimeSpan.FromSeconds(5));
            await svc.CoreReleased.Task.WaitAsync(TimeSpan.FromSeconds(5));
            svc.DisposeCoreCalls.Should().Be(1);
        }

        [Fact]
        public async Task ConnectAsync_AlreadyOpenWithDifferentMode_RejectsWithoutChangingMode()
        {
            using var svc = new ListenOnlyFakeHardwareService();
            var config = new CanChannelConfig(0, 500000);
            (await svc.AsyncConnect(config)).Should().BeTrue();
            (await svc.AsyncConnect((CanChannelConfig)config.Clone())).Should().BeTrue();
            Func<Task> conflict = () => svc.AsyncConnect(config.WithMode(CanChannelMode.ListenOnly));
            await conflict.Should().ThrowAsync<CanServiceException>();
            svc.IsListenOnly(0).Should().BeFalse();
            await svc.AsyncDisconnect(0);
            (await svc.AsyncConnect(config.WithMode(CanChannelMode.ListenOnly))).Should().BeTrue();
            svc.IsListenOnly(0).Should().BeTrue();
        }

        [Fact]
        public async Task Scan_WhileOpenHasNotPublishedChannel_OnlyEnumerates()
        {
            using var svc = new FakeHardwareService();
            var opened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            svc.OpenResult = opened.Task;
            var connect = svc.AsyncConnect(new CanChannelConfig(0, 500000));
            try
            {
                svc.GetConnectedChannel().Should().Be(-1);
                svc.CanRebuildOnScan().Should().BeFalse();
            }
            finally { opened.TrySetResult(true); }
            (await connect).Should().BeTrue();
            await svc.AsyncDisconnect(0);
            svc.CanRebuildOnScan().Should().BeTrue();
        }

        [Fact]
        public void Dispose_WhenDrainThrows_DoesNotThrow()
        {
            var service = new FailingDrainService();
            var act = () => service.Dispose();
            act.Should().NotThrow();
        }

        [Fact]
        public async Task Dispose_WaitsForInFlightNativeCall_BeforeDisposeCore()
        {
            var svc = new FakeHardwareService();

            // 在途阻塞原生调用
            var nativeTask = Task.Run(() => svc.DoBlockingNativeCall());
            svc.NativeEntered.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();

            // Dispose：应等待在途调用退出后才进入 DisposeCore
            var disposeTask = Task.Run(() => svc.Dispose());
            await Task.Delay(200);
            disposeTask.IsCompleted.Should().BeFalse("在途原生调用未退出前 Dispose 不得完成");
            svc.DisposeCoreCalls.Should().Be(0);

            // 放行在途调用 → Dispose 完成
            svc.ReleaseNative.Set();
            await nativeTask.WaitAsync(TimeSpan.FromSeconds(5));
            await disposeTask.WaitAsync(TimeSpan.FromSeconds(5));

            svc.DisposeCoreCalls.Should().Be(1);
            // 关键不变量：DisposeCore 执行时新的原生调用已被拒绝（卸载库前无新调用启动）
            svc.RunNativeRejectedInDisposeCore.Should().Be(1);
        }

        [Fact]
        public void RunNative_AfterDispose_ThrowsObjectDisposedException()
        {
            var svc = new FakeHardwareService();
            svc.Dispose();

            var act = () => svc.DoNativeCall();
            act.Should().Throw<ObjectDisposedException>();
        }

        [Fact]
        public void Dispose_IsIdempotent_DisposeCoreRunsOnce()
        {
            var svc = new FakeHardwareService();
            svc.DoNativeCall();
            svc.NativeCalls.Should().Be(1);

            svc.Dispose();
            svc.Dispose();
            svc.DisposeCoreCalls.Should().Be(1);
        }

        #region S1：原生调用串行化（TSMaster AV 崩溃修复）

        [Fact]
        public async Task RunNative_ConcurrentCalls_AreMutuallyExclusive()
        {
            // Arrange：并发进入原生层的线程数观测（互斥时峰值恒为 1）
            var svc = new FakeHardwareService();
            int inFlight = 0, maxInFlight = 0;
            const int parallelism = 8;

            // Act：8 个线程并发执行原生调用，体内观测同时在原生层内的线程数
            var tasks = Enumerable.Range(0, parallelism).Select(_ => Task.Run(() =>
            {
                for (int i = 0; i < 20; i++)
                {
                    svc.DoNativeCall(() =>
                    {
                        int now = Interlocked.Increment(ref inFlight);
                        int observed;
                        do { observed = maxInFlight; }
                        while (now > observed &&
                               Interlocked.CompareExchange(ref maxInFlight, now, observed) != observed);
                        Thread.SpinWait(200); // 拉长窗口放大竞态
                        Interlocked.Decrement(ref inFlight);
                    });
                }
            })).ToArray();
            await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(15));

            // Assert：任何时刻原生层内至多 1 个线程
            maxInFlight.Should().Be(1, "原生 API 非线程安全，RunNative 必须串行化（S1）");
            svc.Dispose();
        }

        [Fact]
        public async Task RunNative_DifferentChannels_WhenSupported_RunConcurrently()
        {
            var svc = new ParallelNativeFakeService();
            var bothEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int entered = 0;

            Action body = () =>
            {
                if (Interlocked.Increment(ref entered) == 2)
                    bothEntered.TrySetResult(true);
                release.Task.Wait(TimeSpan.FromSeconds(5));
            };

            var ch0 = Task.Run(() => svc.DoNativeCall(0, body));
            var ch1 = Task.Run(() => svc.DoNativeCall(1, body));

            await bothEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

            release.SetResult(true);
            await Task.WhenAll(ch0, ch1).WaitAsync(TimeSpan.FromSeconds(5));
            svc.Dispose();
        }

        [Fact]
        public async Task RunNative_SameChannel_IsStillSerialized()
        {
            var svc = new ParallelNativeFakeService();
            var firstEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            var first = Task.Run(() => svc.DoNativeCall(1, () =>
            {
                firstEntered.TrySetResult(true);
                releaseFirst.Task.Wait(TimeSpan.FromSeconds(5));
            }));

            await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var second = Task.Run(() => svc.DoNativeCall(1, () => secondEntered.TrySetResult(true)));

            await Task.Delay(100);
            secondEntered.Task.IsCompleted.Should().BeFalse("同一通道的原生调用必须保序");

            releaseFirst.SetResult(true);
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
            secondEntered.Task.IsCompleted.Should().BeTrue();
            svc.Dispose();
        }

        [Fact]
        public async Task RunNative_DifferentChannels_WithoutSupport_RemainSerialized()
        {
            var svc = new FakeHardwareService();
            var firstEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            var first = Task.Run(() => svc.DoNativeCall(0, () =>
            {
                firstEntered.TrySetResult(true);
                releaseFirst.Task.Wait(TimeSpan.FromSeconds(5));
            }));

            await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var second = Task.Run(() => svc.DoNativeCall(1, () => secondEntered.TrySetResult(true)));

            await Task.Delay(100);
            secondEntered.Task.IsCompleted.Should().BeFalse("未声明并发能力的驱动必须保持全局串行");

            releaseFirst.SetResult(true);
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
            svc.Dispose();
        }

        [Fact]
        public async Task Dispose_WithThreadWaitingOnNativeLock_CompletesWithoutDeadlock()
        {
            // Arrange：线程 A 持有串行锁（阻塞原生调用）；线程 B 持有租约、阻塞在锁等待上
            var svc = new FakeHardwareService();
            var taskA = Task.Run(() => svc.DoBlockingNativeCall());
            svc.NativeEntered.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();

            var bStarted = new ManualResetEventSlim(false);
            var taskB = Task.Run(() => { bStarted.Set(); svc.DoNativeCall(); });
            bStarted.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
            await Task.Delay(100);
            taskB.IsCompleted.Should().BeFalse("锁被 A 持有期间 B 必须等待（串行化生效）");

            // Act：此刻 Dispose——B 持有租约阻塞在锁上，guard 必须等 B 放行后归零
            var disposeTask = Task.Run(() => svc.Dispose());
            await Task.Delay(200);
            disposeTask.IsCompleted.Should().BeFalse("B 的在途租约未退出前 Dispose 不得完成");

            svc.ReleaseNative.Set(); // A 退出 → 释放锁 → B 进入并退出 → 租约归零 → Dispose 完成
            await Task.WhenAll(taskA, taskB, disposeTask).WaitAsync(TimeSpan.FromSeconds(10));

            // Assert
            svc.NativeCalls.Should().Be(2);
            svc.DisposeCoreCalls.Should().Be(1);
        }

        [Fact]
        public async Task RunNative_RegionWithTwoPhases_BlocksOtherThreadsBetweenPhases()
        {
            // 模拟 Kvaser 的"库级重建"（unload → re-initialize 两段原生调用）：
            // 两段必须处于同一个原生临界区，否则其它线程会在"库已卸载"窗口内进入原生层
            // （对已卸载 DLL 的 P/Invoke → 崩溃/错误码）。
            var svc = new FakeHardwareService();
            var phase1Entered = new ManualResetEventSlim(false);
            var releasePhase2 = new ManualResetEventSlim(false);
            int intruders = 0;

            var rebuild = Task.Run(() => svc.DoNativeCall(() =>
            {
                phase1Entered.Set();                          // 第一段：canUnloadLibrary
                releasePhase2.Wait(TimeSpan.FromSeconds(10));
                Interlocked.Increment(ref svc.NativeCalls);   // 第二段：canInitializeLibrary（同一临界区）
            }));
            phase1Entered.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();

            var otherTask = Task.Run(() => svc.DoNativeCall(() => Interlocked.Increment(ref intruders)));
            await Task.Delay(150);

            // Assert：两段之间不得被其它线程插入
            otherTask.IsCompleted.Should().BeFalse("区域持有期间其它线程必须等待");
            intruders.Should().Be(0, "第二段执行前不得有其它线程进入原生层（unload 窗口必须封闭）");

            releasePhase2.Set();
            await Task.WhenAll(rebuild, otherTask).WaitAsync(TimeSpan.FromSeconds(10));

            intruders.Should().Be(1);
            svc.Dispose();
        }

        #endregion

        #region MarkChannelFaulted（热插拔断开回归测试）

        /// <summary>可测子类：暴露 protected MarkChannelFaulted 供回归测试。</summary>
        private sealed class FaultableHardwareService : HardwareServiceBase
        {
            public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public void Publish(CanMessage message) => FireMessageReceived(message);
            public long Drops => MessageSubject.DroppedCount;
            public FaultableHardwareService() : base(null) { }

            public override CanHardwareType HardwareType => CanHardwareType.KVASER;

            public override IReadOnlyList<CanBaudrateInfo> GetBaudrateInfos(bool isCanFd)
                => Array.Empty<CanBaudrateInfo>();

            protected override Task<bool> AsyncConnectHardware(CanChannelConfig config, CancellationToken ct)
                => Task.FromResult(true);
            protected override Task AsyncDisconnectHardware(int channel, CancellationToken ct)
            {
                Closed.TrySetResult();
                return Task.CompletedTask;
            }
            protected override Task<bool> IsChannelConnected(int channel)
                => Task.FromResult(true);
            protected override Task AsyncStartReceiveHardware(int channel, CancellationToken ct)
                => Task.CompletedTask;
            protected override Task AsyncStopReceiveHardware(int channel, CancellationToken ct)
                => Task.CompletedTask;
            protected override Task<TransmitResult> AsyncOnTransmit(
                int channel, CanMessage message, CancellationToken ct)
                => Task.FromResult(TransmitResult.Ok());

            /// <summary>暴露 MarkChannelFaulted（生产代码中由 Kvaser 接收循环调用）。</summary>
            public void RaiseChannelFaulted(int channel, string reason) =>
                MarkChannelFaulted(channel, reason);
        }

        /// <summary>带超时轮询等待异步通知到达（CanMessageSubject 为队列异步派发）。</summary>
        private static async Task WaitForStatusAsync(
            Mock<ICanMessageObserver> observer, ChannelConnectionState state, int timeoutMs = 500)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (observer.Invocations.Any(i =>
                        i.Method.Name == nameof(ICanMessageObserver.OnChannelStatusChanged) &&
                        i.Arguments[1] is ChannelStatusInfo s && s.State == state))
                    return;
                await Task.Delay(20);
            }
            throw new TimeoutException($"等待通道状态 {state} 通知超时");
        }

        [Fact]
        public async Task FaultUnderRxBackpressure_ClosesBeforeObserverCanReceiveStatus()
        {
            using var svc = new FaultableHardwareService();
            using var release = new ManualResetEventSlim();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var faulted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var observer = new Mock<ICanMessageObserver>();
            observer.SetupGet(o => o.ObserverId).Returns("blocked");
            observer.Setup(o => o.OnMessageReceived(It.IsAny<object>(), It.IsAny<CanMessage>()))
                .Callback(() => { started.TrySetResult(); release.Wait(TimeSpan.FromSeconds(10)); });
            observer.Setup(o => o.OnChannelStatusChanged(It.IsAny<object>(),
                    It.Is<ChannelStatusInfo>(s => s.State == ChannelConnectionState.Faulted)))
                .Callback(() => faulted.TrySetResult());
            svc.AttachObserver(observer.Object);
            await svc.AsyncConnect(new CanChannelConfig(0, 500000));
            var msg = new CanMessage(0, 0, 1, Array.Empty<byte>(), CanDirectionType.Rx);
            try
            {
                svc.Publish(msg);
                await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                for (int i = 0; i < 4200; i++) svc.Publish(msg);
                svc.Drops.Should().BeGreaterThan(0);
                svc.RaiseChannelFaulted(0, "拔出");
                await svc.Closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                faulted.Task.IsCompleted.Should().BeFalse();
            }
            finally { release.Set(); }
            await faulted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }

        [Fact]
        public async Task MarkChannelFaulted_ConnectedChannel_NotifiesFaultedAndClearsConnection()
        {
            // Arrange
            var svc = new FaultableHardwareService();
            var observer = new Mock<ICanMessageObserver>(MockBehavior.Loose);
            observer.SetupGet(o => o.ObserverId).Returns("fault-test");
            svc.AttachObserver(observer.Object);
            (await svc.AsyncConnect(new CanChannelConfig(0, 500000))).Should().BeTrue();

            // Act：模拟设备拔出 → 驱动接收循环标记通道失效
            svc.RaiseChannelFaulted(0, "设备级错误（通道失效）");

            // Assert：Faulted 状态经 MessageSubject 异步派发到观察者；连接表已移除
            await WaitForStatusAsync(observer, ChannelConnectionState.Faulted);
            svc.GetConnectedChannel().Should().Be(-1, "失效通道必须从连接表移除（允许重连）");
        }

        [Fact]
        public async Task MarkChannelFaulted_CalledTwice_NotifiesFaultedOnlyOnce()
        {
            // Arrange
            var svc = new FaultableHardwareService();
            var observer = new Mock<ICanMessageObserver>(MockBehavior.Loose);
            observer.SetupGet(o => o.ObserverId).Returns("fault-idempotent");
            svc.AttachObserver(observer.Object);
            await svc.AsyncConnect(new CanChannelConfig(0, 500000));

            // Act：驱动层设备级错误路径 + 连续错误上限路径可能先后调用（幂等要求）
            svc.RaiseChannelFaulted(0, "第一次");
            svc.RaiseChannelFaulted(0, "第二次");
            await WaitForStatusAsync(observer, ChannelConnectionState.Faulted);
            await Task.Delay(100); // 留出派发队列排空时间

            // Assert：仅一次 Faulted 通知（重复触发不得让上层重复执行断开清理）
            var faultedCount = observer.Invocations.Count(i =>
                i.Method.Name == nameof(ICanMessageObserver.OnChannelStatusChanged) &&
                i.Arguments[1] is ChannelStatusInfo s && s.State == ChannelConnectionState.Faulted);
            faultedCount.Should().Be(1);
        }

        [Fact]
        public async Task MarkChannelFaulted_ChannelNotConnected_DoesNotNotify()
        {
            // Arrange：未连接通道（无先前 Connect）不应产生 Faulted 噪声
            var svc = new FaultableHardwareService();
            var observer = new Mock<ICanMessageObserver>(MockBehavior.Loose);
            observer.SetupGet(o => o.ObserverId).Returns("fault-unknown-ch");
            svc.AttachObserver(observer.Object);

            // Act
            svc.RaiseChannelFaulted(3, "未知通道");

            // Assert：无任何通道状态通知
            await Task.Delay(100);
            observer.Invocations.Should().NotContain(i =>
                i.Method.Name == nameof(ICanMessageObserver.OnChannelStatusChanged));
        }

        #endregion
    }
}
