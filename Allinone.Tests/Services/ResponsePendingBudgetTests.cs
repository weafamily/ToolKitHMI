using System;
using FluentAssertions;
using Allinone.Services.Uds.Common;
using Allinone.Services.Uds.Core;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// ResponsePendingBudget 单元测试（P0-1 修复）。
    /// 验证 0x78 单请求等待预算的次数/总时长双护栏：额度内消费返回窗口值、
    /// 越界返回明确原因、越界后保持拒绝；并验证策略 Begin() 每次返回独立预算
    /// （消费状态不跨请求共享，策略本身保持不可变可共享）。
    /// </summary>
    public class ResponsePendingBudgetTests
    {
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
            // 窗口极小（1ms）→ 总时长预算远未耗尽，越界必由次数护栏触发
            var budget = new ResponsePendingBudget(windowTimeoutMs: 1, maxRetryCount: 3, totalBudgetMs: 100000);

            for (int i = 0; i < 3; i++)
                budget.TryConsume(out _, out _).Should().BeTrue($"第 {i + 1} 次仍在次数护栏内");

            budget.TryConsume(out int windowMs, out string? reason).Should().BeFalse();

            windowMs.Should().Be(0, "越界时不给出等待窗口");
            reason.Should().Contain("次数已达上限").And.Contain("3");
            budget.ConsumedCount.Should().Be(3, "越界消费不得计入次数");
        }

        [Fact]
        public void TryConsume_ExceedsTotalBudget_ReturnsFalseWithReason()
        {
            // 单次窗口即占满预算（1000 + 1000 > 1500）→ 第 2 次越界由总时长护栏触发
            var budget = new ResponsePendingBudget(windowTimeoutMs: 1000, maxRetryCount: 100, totalBudgetMs: 1500);

            budget.TryConsume(out int firstWindow, out _).Should().BeTrue();
            firstWindow.Should().Be(1000);

            budget.TryConsume(out int windowMs, out string? reason).Should().BeFalse();

            windowMs.Should().Be(0);
            reason.Should().Contain("总时长已达上限").And.Contain("1500");
            budget.ConsumedCount.Should().Be(1);
        }

        [Fact]
        public void TryConsume_WindowLargerThanTotalBudget_StillGrantsFirstWindow()
        {
            // ECU 广播的 P2*ServerMax 可大于总预算（如擦写场景声明 200s > 120s）：
            // 首个窗口必须放行（ISO 14229-2 客户端须等待 ECU 声明窗口），仅后续反复等待被拦
            var budget = new ResponsePendingBudget(
                windowTimeoutMs: 200_000, maxRetryCount: 100, totalBudgetMs: 120_000);

            budget.TryConsume(out int firstWindow, out string? firstReason).Should().BeTrue(
                "首个 0x78 不得退化为 0 等待失败");
            firstWindow.Should().Be(200_000);
            firstReason.Should().BeNull();

            budget.TryConsume(out int secondWindow, out string? secondReason).Should().BeFalse(
                "第二个窗口起受总时长护栏约束");
            secondWindow.Should().Be(0);
            secondReason.Should().Contain("总时长已达上限");
        }

        [Fact]
        public void TryConsume_AfterExhausted_KeepsRejecting()
        {
            var budget = new ResponsePendingBudget(windowTimeoutMs: 100, maxRetryCount: 1, totalBudgetMs: 100);

            budget.TryConsume(out _, out _).Should().BeTrue();
            budget.TryConsume(out _, out string? firstReason).Should().BeFalse();

            budget.TryConsume(out _, out string? secondReason).Should().BeFalse();

            secondReason.Should().Be(firstReason, "越界后保持同一拒绝原因，不再消费额度");
            budget.ConsumedCount.Should().Be(1);
        }

        [Theory]
        [InlineData(0, 1, 1)]
        [InlineData(-1, 1, 1)]
        [InlineData(1, 0, 1)]
        [InlineData(1, 1, 0)]
        public void Ctor_NonPositiveArgument_Throws(int windowMs, int maxRetryCount, int totalBudgetMs)
        {
            var act = () => new ResponsePendingBudget(windowMs, maxRetryCount, totalBudgetMs);
            act.Should().Throw<ArgumentOutOfRangeException>();
        }

        [Fact]
        public void Begin_DefaultPolicy_EnforcesTimingGuardrails()
        {
            // 默认策略（P2*=5000ms）下总时长护栏先于次数护栏生效：
            // 允许次数 = PendingTotalBudgetMs / ExtendedP2Ms
            var budget = ResponsePendingRetryPolicy.Default.Begin();
            int expectedAllowed = UdsTiming.PendingTotalBudgetMs / UdsTiming.ExtendedP2Ms;

            int allowed = 0;
            while (budget.TryConsume(out _, out _))
                allowed++;

            allowed.Should().Be(expectedAllowed);
            allowed.Should().BeLessThan(UdsTiming.MaxPendingRetryCount,
                "默认窗口下总时长护栏先触发（次数护栏在小窗口时兜底）");
        }

        [Fact]
        public void Begin_EachCallReturnsIndependentBudget()
        {
            var policy = ResponsePendingRetryPolicy.Default;

            var first = policy.Begin();
            while (first.TryConsume(out _, out _)) { }
            first.TryConsume(out _, out _).Should().BeFalse();

            // 新请求重新开始计数——消费状态不跨请求共享，也不回写策略
            var second = policy.Begin();
            second.TryConsume(out int windowMs, out _).Should().BeTrue();
            windowMs.Should().Be(UdsTiming.ExtendedP2Ms);
            second.ConsumedCount.Should().Be(1);
        }
    }
}