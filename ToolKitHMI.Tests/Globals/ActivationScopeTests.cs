using FluentAssertions;
using ToolKitHMI.Globals;
using Xunit;

namespace ToolKitHMI.Tests.Globals
{
    /// <summary>
    /// ActivationScope 单元测试（P0-12 修复）。
    /// 验证激活会话状态机：进入/离开/代际失效/再进入。
    /// </summary>
    public class ActivationScopeTests
    {
        [Fact]
        public void Enter_ReturnsCurrentHandle()
        {
            var scope = new ActivationScope();

            var handle = scope.Enter();

            handle.IsCurrent.Should().BeTrue();
            scope.IsActive.Should().BeTrue();
        }

        [Fact]
        public void Leave_InvalidatesInFlightHandle()
        {
            var scope = new ActivationScope();
            var handle = scope.Enter();

            scope.Leave();

            handle.IsCurrent.Should().BeFalse("离开激活会话后，在途句柄必须失效");
            scope.IsActive.Should().BeFalse();
        }

        [Fact]
        public void Leave_IsIdempotent()
        {
            var scope = new ActivationScope();
            scope.Enter();
            scope.Leave();
            scope.Leave();
            scope.IsActive.Should().BeFalse();
        }

        [Fact]
        public void ReEnter_OldHandleStale_NewHandleCurrent()
        {
            var scope = new ActivationScope();
            var first = scope.Enter();
            scope.Leave();

            var second = scope.Enter();

            first.IsCurrent.Should().BeFalse("旧激活会话的代际句柄必须失效");
            second.IsCurrent.Should().BeTrue();
        }

        [Fact]
        public void Handle_FromOldSession_AfterReEnterAndLeave_IsStale()
        {
            var scope = new ActivationScope();
            var first = scope.Enter();
            var second = scope.Enter();   // 快速"进入-再进入"交错
            scope.Leave();

            first.IsCurrent.Should().BeFalse();
            second.IsCurrent.Should().BeFalse();
        }
    }
}
