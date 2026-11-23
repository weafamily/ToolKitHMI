using System;
using Allinone.Services.Uds.Common;
using Allinone.Services.Uds.Core;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// ResponsePendingBudget 单元测试（ISO 14229-2 语义）。
    /// 默认护栏为 0（不限制）：客户端只以 P2* 窗口无响应终止等待；
    /// 显式配置护栏时次数按次累计、总时长按<b>实际经过时间</b>累计（非名义窗口×次数），
    /// 首个窗口无条件放行；并验证策略 Begin() 每次返回独立预算。
    /// </summary>
    public class ResponsePendingBudgetTests
    {
        /// <summary>可控单调时钟：模拟 ECU 每 2s 回一次 0x78 的真实等待节奏</summary>
        private sealed class FakeClock
        {
            public long Ms;
            public long Now() => Ms;
        }

        [Fact]
        public void TryConsume_WithinGuardrails_ReturnsWindowAndCountsUp()
        {
            var budget = new ResponsePendingBudget(windowTimeoutMs: 100, maxRetryCount: 5, totalBudgetMs: 1000);

            budget.TryConsume(out int firstWindow, out string? firstReason).Should().BeTrue();
            budget.TryConsume(out int secondWindow, out string? secondReason).Should().BeTrue();

            firstWindow.Should().Be(100);
            firstReason.Should().BeNull();
            secondWindow.Should().Be(100);
            secondReason.Should().BeNull();
            budget.ConsumedCount.Should().Be(2);
        }

        [Fact]
        public void TryConsume_ExceedsCountLimit_ReturnsFalseWithReason()
        {
            // 总时长不限制（0）→ 越界必由次数护栏触发
            var budget = new ResponsePendingBudget(windowTimeoutMs: 1, maxRetryCount: 3, totalBudgetMs: 0);

            for (int i = 0; i < 3; i++)
                budget.TryConsume(out _, out _).Should().BeTrue($"第 {i + 1} 次仍在次数护栏内");

            budget.TryConsume(out int windowMs, out string? reason).Should().BeFalse();

            windowMs.Should().Be(0, "越界时不给出等待窗口");
            reason.Should().Contain("次数已达上限").And.Contain("3");
            budget.ConsumedCount.Should().Be(3, "越界消费不得计入次数");
        }

        [Fact]
        public void TryConsume_ExceedsTotalBudget_UsesActualElapsedTime()
        {
            // 总时长按实际经过时间计：首窗口无条件放行；实际等待达 1500ms 后越界
            var clock = new FakeClock();
            var budget = new ResponsePendingBudget(
                windowTimeoutMs: 1000, maxRetryCount: 0, totalBudgetMs: 1500, elapsedMsProvider: clock.Now);

            budget.TryConsume(out int firstWindow, out _).Should().BeTrue();
            firstWindow.Should().Be(1000);

            clock.Ms = 1500;
            budget.TryConsume(out int windowMs, out string? reason).Should().BeFalse();

            windowMs.Should().Be(0);
            reason.Should().Contain("总时长已达上限").And.Contain("1500").And.Contain("实际 1500ms");
            budget.ConsumedCount.Should().Be(1);
        }

        [Fact]
        public void TryConsume_WindowLargerThanTotalBudget_StillGrantsFirstWindow()
        {
            // ECU 广播的 P2*ServerMax 可大于总预算：首个窗口必须放行（ISO 14229-2 客户端须等待 ECU 声明窗口），
            // 仅后续反复等待被拦
            var clock = new FakeClock();
            var budget = new ResponsePendingBudget(
                windowTimeoutMs: 200_000, maxRetryCount: 0, totalBudgetMs: 120_000, elapsedMsProvider: clock.Now);

            budget.TryConsume(out int firstWindow, out string? firstReason).Should().BeTrue(
                "首个 0x78 不得退化为 0 等待失败");
            firstWindow.Should().Be(200_000);
            firstReason.Should().BeNull();

            clock.Ms = 120_000;
            budget.TryConsume(out int secondWindow, out string? secondReason).Should().BeFalse(
                "第二个窗口起受总时长护栏约束");
            secondWindow.Should().Be(0);
            secondReason.Should().Contain("总时长已达上限");
        }

        [Fact]
        public void TryConsume_ActualElapsed_47PendingsOver90Seconds_IsAccommodated()
        {
            // 现场场景：ECU 每 ~2.006s 回一次 0x78，共 47 次（真实约 94s）后才给出最终 7F 31 22。
            // 实际耗时记账下 47 次全部放行（名义 5s/次 记账会在第 24 次、真实约 48s 时误判越界）
            var clock = new FakeClock();
            var budget = new ResponsePendingBudget(
                windowTimeoutMs: 5000, maxRetryCount: 0, totalBudgetMs: 120_000, elapsedMsProvider: clock.Now);

            for (int i = 0; i < 47; i++)
            {
                clock.Ms += 2006;
                budget.TryConsume(out _, out var reason).Should().BeTrue($"第 {i + 1} 次（实际 {clock.Ms}ms）不得被提前截断");
                reason.Should().BeNull();
            }

            budget.ConsumedCount.Should().Be(47);
        }

        [Fact]
        public void TryConsume_ZeroGuardrails_MeansUnlimited()
        {
            // 默认：既不限次数也不限时长（ISO 14229-2 未规定上限）
            var budget = new ResponsePendingBudget(windowTimeoutMs: 100, maxRetryCount: 0, totalBudgetMs: 0);

            for (int i = 0; i < 500; i++)
                budget.TryConsume(out _, out _).Should().BeTrue($"第 {i + 1} 次仍应继续等待");

            budget.ConsumedCount.Should().Be(500);
        }

        [Fact]
        public void TryConsume_AfterExhausted_KeepsRejecting()
        {
            var budget = new ResponsePendingBudget(windowTimeoutMs: 100, maxRetryCount: 1, totalBudgetMs: 0);

            budget.TryConsume(out _, out _).Should().BeTrue();
            budget.TryConsume(out _, out string? firstReason).Should().BeFalse();

            budget.TryConsume(out _, out string? secondReason).Should().BeFalse();

            secondReason.Should().Be(firstReason, "越界后保持同一拒绝原因，不再消费额度");
            budget.ConsumedCount.Should().Be(1);
        }

        [Theory]
        [InlineData(0, 1, 1)]
        [InlineData(-1, 1, 1)]
        [InlineData(1, -1, 1)]
        [InlineData(1, 1, -1)]
        public void Ctor_InvalidArgument_Throws(int windowMs, int maxRetryCount, int totalBudgetMs)
        {
            var act = () => new ResponsePendingBudget(windowMs, maxRetryCount, totalBudgetMs);
            act.Should().Throw<ArgumentOutOfRangeException>();
        }

        [Fact]
        public void Begin_DefaultPolicy_DoesNotLimitRepeatedPending()
        {
            // 默认策略护栏均为 0（ISO 语义）→ 任意多次 0x78 都继续等待
            var budget = ResponsePendingRetryPolicy.Default.Begin();

            for (int i = 0; i < 200; i++)
                budget.TryConsume(out _, out _).Should().BeTrue();

            budget.ConsumedCount.Should().Be(200);
        }

        [Fact]
        public void Begin_EachCallReturnsIndependentBudget()
        {
            var policy = ResponsePendingRetryPolicy.Create(5000, maxRetryCount: 2, totalBudgetMs: 0);

            var first = policy.Begin();
            while (first.TryConsume(out _, out _)) { }
            first.TryConsume(out _, out _).Should().BeFalse();

            // 新请求重新开始计数——消费状态不跨请求共享，也不回写策略
            var second = policy.Begin();
            second.TryConsume(out int windowMs, out _).Should().BeTrue();
            windowMs.Should().Be(5000);
            second.ConsumedCount.Should().Be(1);
        }
    }
}