using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using ToolKitHMI.Globals;
using Xunit;

namespace ToolKitHMI.Tests.Globals
{
    /// <summary>
    /// NativeCallGuard 单元测试（P0-5 修复）。
    /// 验证"卸载原生库前必须无在途原生调用"的租约不变量：
    /// 计数跟踪 / 关闭拒绝新 Enter / 关闭等待在途归零 / 幂等 / WaitIdle 超时。
    /// </summary>
    public class NativeCallGuardTests
    {
        [Fact]
        public void EnterExit_TransitionsIdleState()
        {
            using var guard = new NativeCallGuard();
            guard.IsIdle.Should().BeTrue();

            guard.Enter();
            guard.IsIdle.Should().BeFalse();

            guard.Exit();
            guard.IsIdle.Should().BeTrue();
        }

        [Fact]
        public async Task Dispose_WhileInFlight_WaitsForExit_BeforeCompleting()
        {
            var guard = new NativeCallGuard();
            guard.Enter();

            var disposeTask = Task.Run(() => guard.Dispose());
            await Task.Delay(100);
            disposeTask.IsCompleted.Should().BeFalse("在途调用未退出前 Dispose 必须等待");

            guard.Exit();
            await disposeTask.WaitAsync(TimeSpan.FromSeconds(5));
        }

        [Fact]
        public void Enter_AfterDispose_ThrowsObjectDisposedException()
        {
            var guard = new NativeCallGuard();
            guard.Dispose();

            var act = () => guard.Enter();
            act.Should().Throw<ObjectDisposedException>();
        }

        [Fact]
        public void Dispose_IsIdempotent()
        {
            var guard = new NativeCallGuard();
            guard.Dispose();
            guard.Dispose();
        }

        [Fact]
        public void WaitIdle_Timeout_ReturnsFalse_WhenInFlight()
        {
            using var guard = new NativeCallGuard();
            guard.Enter();

            guard.WaitIdle(TimeSpan.FromMilliseconds(50)).Should().BeFalse();

            guard.Exit();
        }

        [Fact]
        public void WaitIdle_ReturnsTrue_WhenIdle()
        {
            using var guard = new NativeCallGuard();
            guard.WaitIdle(TimeSpan.FromMilliseconds(50)).Should().BeTrue();
        }
    }
}
