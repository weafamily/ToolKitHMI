using System;
using System.Threading;
using Allinone.Globals;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Globals
{
    /// <summary>
    /// PageRequestScope 测试（H-3 回归）。
    /// 核心不变量：作用域作废后取令牌不得抛异常，且必须为"已取消"状态——
    /// 原实现（销毁时把 CTS 字段置 null）会让 <c>Token.ThrowIfCancellationRequested()</c>
    /// 先抛 NullReferenceException，把"用户退出"误报为命令执行异常。
    /// </summary>
    public class PageRequestScopeTests
    {
        [Fact]
        public void Token_BeforeDispose_IsNotCanceled()
        {
            // Arrange
            using var scope = new PageRequestScope();

            // Act + Assert
            scope.Token.IsCancellationRequested.Should().BeFalse("页面存活期间请求令牌应可用");
        }

        [Fact]
        public void Dispose_ThenTokenAccess_IsCanceledAndDoesNotThrow()
        {
            // Arrange
            var scope = new PageRequestScope();

            // Act
            scope.Dispose();
            var act = () => scope.Token.ThrowIfCancellationRequested();

            // Assert
            scope.Token.IsCancellationRequested.Should().BeTrue(
                "作废后令牌必须表达\"已取消\"，既不能抛异常也不能是\"永不取消\"的默认令牌");
            act.Should().Throw<OperationCanceledException>("在途续体的取消点仍应按取消语义退出");
        }

        [Fact]
        public void Dispose_IsIdempotent()
        {
            // Arrange
            var scope = new PageRequestScope();

            // Act
            scope.Dispose();
            scope.Dispose();

            // Assert
            scope.Token.IsCancellationRequested.Should().BeTrue();
        }

        [Fact]
        public void Reset_CancelsInFlight_AndIssuesReusableToken()
        {
            // Arrange
            using var scope = new PageRequestScope();
            var inFlight = scope.Token;

            // Act
            scope.Reset();

            // Assert
            inFlight.IsCancellationRequested.Should().BeTrue("导航离开/CAN 断开必须取消在途请求");
            scope.Token.IsCancellationRequested.Should().BeFalse(
                "页面 KeepAlive 常驻，重建后的令牌必须可用于下次进入");
        }

        [Fact]
        public void Reset_AfterDispose_DoesNotReviveScope()
        {
            // Arrange
            var scope = new PageRequestScope();
            scope.Dispose();

            // Act
            scope.Reset();

            // Assert
            scope.Token.IsCancellationRequested.Should().BeTrue(
                "销毁后不得复活令牌，否则会新建无人释放的 CTS（AGENTS §4.1）");
        }
    }
}