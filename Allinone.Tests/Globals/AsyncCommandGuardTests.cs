using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Allinone.Globals;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Globals
{
    /// <summary>
    /// AsyncCommandGuard 测试（H-2 回归）。
    /// 核心不变量：命令体的异常绝不外抛（Prism 命令 lambda 实为 async void，
    /// 一旦逃逸就会打到 UI 线程同步上下文）；取消与非取消异常分流到不同处理器。
    /// </summary>
    public class AsyncCommandGuardTests
    {
        [Fact]
        public async Task RunAsync_FaultedBody_InvokesFailureHandler_WithoutEscaping()
        {
            // Arrange
            var failures = new List<Exception>();
            var body = () => Task.FromException(new InvalidOperationException("命令体故障"));

            // Act
            var act = async () => await AsyncCommandGuard.RunAsync(body, ex => failures.Add(ex));

            // Assert
            await act.Should().NotThrowAsync("命令体异常不得逃逸到 UI 线程（AGENTS §14.3）");
            failures.Should().ContainSingle().Which.Message.Should().Be("命令体故障");
        }

        [Fact]
        public async Task RunAsync_CanceledBody_InvokesCanceledHandler_NotFailureHandler()
        {
            // Arrange
            var failures = new List<Exception>();
            var canceled = new List<Exception>();
            var body = () => Task.FromException(new OperationCanceledException());

            // Act
            await AsyncCommandGuard.RunAsync(body, ex => failures.Add(ex), ex => canceled.Add(ex));

            // Assert
            canceled.Should().ContainSingle("取消是用户/生命周期行为，应走取消路径");
            failures.Should().BeEmpty("取消不是故障，不得进入兜底错误处理");
        }

        [Fact]
        public async Task RunAsync_CanceledBody_WithoutCanceledHandler_IsSilent()
        {
            // Arrange
            var failures = new List<Exception>();
            var body = () => Task.FromException(new OperationCanceledException());

            // Act
            var act = async () => await AsyncCommandGuard.RunAsync(body, ex => failures.Add(ex));

            // Assert
            await act.Should().NotThrowAsync();
            failures.Should().BeEmpty();
        }

        [Fact]
        public async Task RunAsync_SuccessfulBody_InvokesNoHandler()
        {
            // Arrange
            var invoked = false;

            // Act
            await AsyncCommandGuard.RunAsync(() => Task.CompletedTask, _ => invoked = true);

            // Assert
            invoked.Should().BeFalse();
        }

        [Fact]
        public async Task RunAsync_FailureHandlerThrows_DoesNotEscape()
        {
            // Arrange
            var body = () => Task.FromException(new InvalidOperationException("命令体故障"));
            Action<Exception> throwingHandler = _ => throw new InvalidOperationException("兜底处理器故障");

            // Act
            var act = async () => await AsyncCommandGuard.RunAsync(body, throwingHandler);

            // Assert
            await act.Should().NotThrowAsync("兜底处理器自身异常同样不得成为新的逃逸源");
        }

        [Fact]
        public async Task RunAsync_NullCommandBody_ThrowsArgumentNullException()
        {
            // Act
            var act = async () => await AsyncCommandGuard.RunAsync(null!, _ => { });

            // Assert
            await act.Should().ThrowAsync<ArgumentNullException>();
        }

        [Fact]
        public async Task RunAsync_NullFailureHandler_ThrowsArgumentNullException()
        {
            // Act
            var act = async () => await AsyncCommandGuard.RunAsync(() => Task.CompletedTask, null!);

            // Assert
            await act.Should().ThrowAsync<ArgumentNullException>();
        }
    }
}