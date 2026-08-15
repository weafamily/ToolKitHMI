using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Common;
using ToolKitHMI.Services.Can.Hardware;
using ToolKitHMI.Services.Can.Strategy;
using Xunit;

namespace ToolKitHMI.Tests.Services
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
    }
}
