using System;
using Allinone.Globals;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 安全事件派发契约：单订阅者异常隔离、后续订阅者继续、致命异常上抛。
    /// </summary>
    public class SafeEventInvokerTests
    {
        [Fact]
        public void NullHandler_ReturnsZero()
        {
            EventHandler<int>? handler = null;

            SafeEventInvoker.Invoke(handler, this, 1).Should().Be(0);
        }

        [Fact]
        public void InvokesAllSubscribersInOrder()
        {
            EventHandler<int> handler = null!;
            var calls = new System.Collections.Generic.List<int>();

            handler += (_, value) => calls.Add(value);
            handler += (_, value) => calls.Add(value * 10);

            int failures = SafeEventInvoker.Invoke(handler, this, 2);

            failures.Should().Be(0);
            calls.Should().Equal(2, 20);
        }

        [Fact]
        public void ThrowingSubscriber_DoesNotBlockLaterSubscribers()
        {
            EventHandler<int> handler = null!;
            bool secondCalled = false;
            Exception? reported = null;

            handler += (_, _) => throw new InvalidOperationException("subscriber boom");
            handler += (_, _) => secondCalled = true;

            int failures = SafeEventInvoker.Invoke(handler, this, 1, ex => reported = ex);

            failures.Should().Be(1);
            secondCalled.Should().BeTrue();
            reported.Should().BeOfType<InvalidOperationException>();
        }

        [Fact]
        public void ErrorReporterItselfThrows_DoesNotEscape()
        {
            EventHandler<int> handler = null!;
            bool secondCalled = false;

            handler += (_, _) => throw new InvalidOperationException("subscriber boom");
            handler += (_, _) => secondCalled = true;

            var act = () => SafeEventInvoker.Invoke(handler, this, 1,
                _ => throw new InvalidOperationException("reporter boom"));

            act.Should().NotThrow();
            secondCalled.Should().BeTrue();
        }

        [Fact]
        public void FatalException_IsRethrown()
        {
            EventHandler<int> handler = (_, _) => throw new OutOfMemoryException();

            var act = () => SafeEventInvoker.Invoke(handler, this, 1);

            act.Should().Throw<OutOfMemoryException>();
        }

        [Fact]
        public void NonGenericHandler_ThrowingSubscriber_Isolated()
        {
            EventHandler handler = null!;
            bool secondCalled = false;

            handler += (_, _) => throw new InvalidOperationException("subscriber boom");
            handler += (_, _) => secondCalled = true;

            int failures = SafeEventInvoker.Invoke(handler, this, EventArgs.Empty);

            failures.Should().Be(1);
            secondCalled.Should().BeTrue();
        }
    }
}
