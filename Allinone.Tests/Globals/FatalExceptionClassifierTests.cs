using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Reflection;
using FluentAssertions;
using Allinone.Globals;
using Xunit;

namespace Allinone.Tests.Globals
{
    /// <summary>
    /// FatalExceptionClassifier 单元测试（P0 修复回归）。
    /// 验证致命异常分级：直接致命类型 / 包装型致命 / 非致命 / null / 空聚合。
    /// 分级契约：true = 调用方必须重新抛出（让进程崩溃）；false = 转结果对象或状态提示。
    /// </summary>
    public class FatalExceptionClassifierTests
    {
        public static IEnumerable<object[]> DirectFatalExceptions()
        {
            yield return new object[] { new OutOfMemoryException() };
            yield return new object[] { new StackOverflowException() };
            yield return new object[] { new SEHException() };
            yield return new object[] { new AccessViolationException() };
            // TypeInitializationException 需显式构造（无公共无参构造函数）
            yield return new object[] { new TypeInitializationException("TestType", null) };
        }

        [Theory]
        [MemberData(nameof(DirectFatalExceptions))]
        public void IsFatal_DirectFatalType_ReturnsTrue(Exception fatalEx)
        {
            FatalExceptionClassifier.IsFatal(fatalEx).Should().BeTrue(
                $"{fatalEx.GetType().Name} 是致命异常，必须让进程崩溃");
        }

        [Fact]
        public void IsFatal_OutOfMemoryWrappedInAggregate_ReturnsTrue()
        {
            // 包装型致命：AggregateException 内层为 OOM——若不展开会误判为非致命
            var ex = new AggregateException(new OutOfMemoryException());

            FatalExceptionClassifier.IsFatal(ex).Should().BeTrue(
                "AggregateException 包装的致命异常必须展开后判定");
        }

        [Fact]
        public void IsFatal_DeeplyWrappedFatal_ReturnsTrue()
        {
            // 三层包装：Aggregate → TargetInvocation → OOM
            var ex = new AggregateException(
                new TargetInvocationException(new OutOfMemoryException()));

            FatalExceptionClassifier.IsFatal(ex).Should().BeTrue(
                "多层包装的致命异常必须递归展开至最内层判定");
        }

        [Fact]
        public void IsFatal_TypeInitializationWrappedNonFatalInner_ReturnsTrue()
        {
            // 纯包装型 TypeInitializationException（无内层）→ 直接判致命
            var ex = new TypeInitializationException("TestType", null);

            FatalExceptionClassifier.IsFatal(ex).Should().BeTrue(
                "类型初始化失败意味着应用状态不可信");
        }

        [Theory]
        [InlineData(typeof(InvalidOperationException))]
        [InlineData(typeof(ArgumentNullException))]
        public void IsFatal_NonFatalException_ReturnsFalse(Type nonFatalType)
        {
            var ex = (Exception)Activator.CreateInstance(nonFatalType)!;

            FatalExceptionClassifier.IsFatal(ex).Should().BeFalse(
                $"{nonFatalType.Name} 是普通业务异常，应转换为结果对象而非崩溃");
        }

        [Fact]
        public void IsFatal_NonFatalAggregate_ReturnsFalse()
        {
            var ex = new AggregateException(new InvalidOperationException());

            FatalExceptionClassifier.IsFatal(ex).Should().BeFalse(
                "包装的普通异常展开后仍为非致命");
        }

        [Fact]
        public void IsFatal_EmptyAggregate_ReturnsFalse()
        {
            // 空 AggregateException 无内层可展 → 原样返回按非致命处理
            FatalExceptionClassifier.IsFatal(new AggregateException()).Should().BeFalse();
        }

        [Fact]
        public void IsFatal_Null_ReturnsFalse()
        {
            // 契约：null 视为非致命（不抛 NRE——异常处理器自身不能引入新异常）
            FatalExceptionClassifier.IsFatal(null).Should().BeFalse();
        }

        [Fact]
        public void IsFatal_WrappedNonFatalOnlyFirstInnerExamined_ReturnsFalse()
        {
            // 多内层聚合：仅第一个内层被展开（与 App 全局处理器原实现行为一致）
            var ex = new AggregateException(
                new InvalidOperationException(),
                new OutOfMemoryException());

            // 首个内层为非致命 → 判非致命（既有语义保持，不做行为变更）
            FatalExceptionClassifier.IsFatal(ex).Should().BeFalse();
        }

        // ──────────── 包装组合补充（并入自 AppGlobalExceptionTests，P0-6 回归） ────────────

        [Fact]
        public void IsFatal_AggregateWrapsTypeInitializationWrapsOom_ReturnsTrue()
        {
            // 两级包装（Aggregate → TypeInitialization → OOM）：逐层递归展开后命中致命
            var ex = new AggregateException(
                new TypeInitializationException("MyType", new OutOfMemoryException()));
            FatalExceptionClassifier.IsFatal(ex).Should().BeTrue(
                "两级包装的致命异常必须递归展开至最内层判定");
        }

        [Fact]
        public void IsFatal_TypeInitializationWrapsStackOverflow_ReturnsTrue()
        {
            var ex = new TypeInitializationException("MyType", new StackOverflowException());
            FatalExceptionClassifier.IsFatal(ex).Should().BeTrue(
                "TypeInitializationException 包装 StackOverflow 展开后判致命");
        }

        [Fact]
        public void IsFatal_TargetInvocationWrapsAccessViolation_ReturnsTrue()
        {
            var ex = new TargetInvocationException(new AccessViolationException());
            FatalExceptionClassifier.IsFatal(ex).Should().BeTrue(
                "TargetInvocationException 包装 AccessViolation 展开后判致命");
        }

        [Fact]
        public void IsFatal_NestedAggregateMultiLevel_UnwrapsToInnermost()
        {
            // 四层嵌套：Aggregate → Aggregate → TypeInitialization → SEH
            var ex = new AggregateException(
                new AggregateException(
                    new TypeInitializationException("T", new SEHException())));
            FatalExceptionClassifier.IsFatal(ex).Should().BeTrue(
                "多级嵌套聚合必须展开至最内层致命类型");
        }

        [Fact]
        public void IsFatal_TargetInvocationWrapsOrdinary_ReturnsFalse()
        {
            var ex = new TargetInvocationException(new InvalidOperationException("普通业务异常"));
            FatalExceptionClassifier.IsFatal(ex).Should().BeFalse(
                "TargetInvocationException 包装普通异常展开后仍非致命");
        }

        [Fact]
        public void IsFatal_OrdinaryExceptionChain_ReturnsFalse()
        {
            // 普通异常套普通异常：不展开也非致命，且不得误判
            var ex = new InvalidOperationException("外层", new ArgumentException("内层"));
            FatalExceptionClassifier.IsFatal(ex).Should().BeFalse();
        }
    }
}
