using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using FluentAssertions;
using ToolKitHMI.Tests.TestInfrastructure;
using Xunit;

namespace ToolKitHMI.Tests
{
    /// <summary>
    /// App.IsFatalException 全局异常分级测试（P0-6 修复）。
    /// 验证包装型异常（AggregateException / TypeInitializationException / TargetInvocationException）
    /// 被递归展开至最内层后再做致命判断，杜绝"包装内的致命异常被吞掉导致反复弹窗死循环"。
    /// </summary>
    public class AppGlobalExceptionTests
    {
        private static bool IsFatal(Exception ex) =>
            (bool)PrivateMethodInvoker.InvokeStatic<bool>(typeof(App), "IsFatalException", ex)!;

        // ──────────── P0-6 核心回归：包装链展开后命中致命类型 ────────────

        [Fact]
        public void AggregateException_WrapsTypeInitializationWithOom_IsFatal()
        {
            // 两级包装（Aggregate → TypeInitialization → OOM）：旧实现只展开一层，误判为非致命
            var ex = new AggregateException(
                new TypeInitializationException("MyType", new OutOfMemoryException()));
            IsFatal(ex).Should().BeTrue();
        }

        [Fact]
        public void TypeInitializationException_WrapsStackOverflow_IsFatal()
        {
            var ex = new TypeInitializationException("MyType", new StackOverflowException());
            IsFatal(ex).Should().BeTrue();
        }

        [Fact]
        public void TargetInvocationException_WrapsAccessViolation_IsFatal()
        {
            var ex = new TargetInvocationException(new AccessViolationException());
            IsFatal(ex).Should().BeTrue();
        }

        [Fact]
        public void NestedAggregateException_MultiLevel_UnwrapsToInnerMost()
        {
            // 三层嵌套：Aggregate → Aggregate → TypeInitialization → SEH
            var ex = new AggregateException(
                new AggregateException(
                    new TypeInitializationException("T", new SEHException())));
            IsFatal(ex).Should().BeTrue();
        }

        // ──────────── 新语义：纯包装（无内部异常可展）的 TypeInitializationException 判致命 ────────────

        [Fact]
        public void TypeInitializationException_WithoutInner_IsFatal()
        {
            var ex = new TypeInitializationException("MyType", null);
            IsFatal(ex).Should().BeTrue();
        }

        // ──────────── 非致命场景：展开后为普通异常 ────────────

        [Fact]
        public void TargetInvocationException_WrapsOrdinaryException_IsNotFatal()
        {
            var ex = new TargetInvocationException(new InvalidOperationException("普通业务异常"));
            IsFatal(ex).Should().BeFalse();
        }

        [Fact]
        public void AggregateException_WrapsOrdinaryException_IsNotFatal()
        {
            var ex = new AggregateException(new InvalidOperationException("普通业务异常"));
            IsFatal(ex).Should().BeFalse();
        }

        [Fact]
        public void AggregateException_Empty_IsNotFatal()
        {
            var ex = new AggregateException();
            IsFatal(ex).Should().BeFalse();
        }

        [Fact]
        public void OrdinaryExceptionChain_IsNotFatal()
        {
            // 普通异常套普通异常：不展开也非致命，且不得误判
            var ex = new InvalidOperationException("外层",
                new ArgumentException("内层"));
            IsFatal(ex).Should().BeFalse();
        }

        // ──────────── 原行为回归：直接抛致命/非致命异常 ────────────

        [Fact]
        public void StackOverflowException_Direct_IsFatal()
        {
            IsFatal(new StackOverflowException()).Should().BeTrue();
        }

        [Fact]
        public void OutOfMemoryException_Direct_IsFatal()
        {
            IsFatal(new OutOfMemoryException()).Should().BeTrue();
        }

        [Fact]
        public void InvalidOperationException_Direct_IsNotFatal()
        {
            IsFatal(new InvalidOperationException("普通异常")).Should().BeFalse();
        }
    }
}
