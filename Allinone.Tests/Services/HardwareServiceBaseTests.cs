using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Hardware;
using Allinone.Services.Can.Strategy;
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
        /// <summary>可测子类：暴露 RunNative 门卫与 DisposeCore 时机断言。</summary>
        private sealed class FakeHardwareService : HardwareServiceBase
        {
            public int DisposeCoreCalls;
            public int NativeCalls;
            public int RunNativeRejectedInDisposeCore; // 1=在 DisposeCore 中 RunNative 被拒绝（期望）
            public readonly ManualResetEventSlim NativeEntered = new(false);
            public readonly ManualResetEventSlim ReleaseNative = new(false);

            public FakeHardwareService() : base(null) { }

            public override CanHardwareType HardwareType => CanHardwareType.KVASER;

            public override IReadOnlyList<CanBaudrateInfo> GetBaudrateInfos(bool isCanFd)
                => Array.Empty<CanBaudrateInfo>();

            protected override Task<bool> ConnectHardwareAsync(CanChannelConfig config, CancellationToken ct)
                => Task.FromResult(true);
            protected override Task DisconnectHardwareAsync(int channel, CancellationToken ct)
                => Task.CompletedTask;
            protected override Task<bool> IsChannelConnected(int channel)
                => Task.FromResult(true);
            protected override Task StartReceiveHardwareAsync(int channel, CancellationToken ct)
                => Task.CompletedTask;
            protected override Task StopReceiveHardwareAsync(int channel, CancellationToken ct)
                => Task.CompletedTask;
            protected override Task<TransmitResult> OnTransmitAsync(
                int channel, CanMessage message, CancellationToken ct)
                => Task.FromResult(TransmitResult.Ok());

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
            }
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
            public FaultableHardwareService() : base(null) { }

            public override CanHardwareType HardwareType => CanHardwareType.KVASER;

            public override IReadOnlyList<CanBaudrateInfo> GetBaudrateInfos(bool isCanFd)
                => Array.Empty<CanBaudrateInfo>();

            protected override Task<bool> ConnectHardwareAsync(CanChannelConfig config, CancellationToken ct)
                => Task.FromResult(true);
            protected override Task DisconnectHardwareAsync(int channel, CancellationToken ct)
                => Task.CompletedTask;
            protected override Task<bool> IsChannelConnected(int channel)
                => Task.FromResult(true);
            protected override Task StartReceiveHardwareAsync(int channel, CancellationToken ct)
                => Task.CompletedTask;
            protected override Task StopReceiveHardwareAsync(int channel, CancellationToken ct)
                => Task.CompletedTask;
            protected override Task<TransmitResult> OnTransmitAsync(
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
        public async Task MarkChannelFaulted_ConnectedChannel_NotifiesFaultedAndClearsConnection()
        {
            // Arrange
            var svc = new FaultableHardwareService();
            var observer = new Mock<ICanMessageObserver>(MockBehavior.Loose);
            observer.SetupGet(o => o.ObserverId).Returns("fault-test");
            svc.AttachObserver(observer.Object);
            (await svc.ConnectAsync(new CanChannelConfig(0, 500000))).Should().BeTrue();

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
            await svc.ConnectAsync(new CanChannelConfig(0, 500000));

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
