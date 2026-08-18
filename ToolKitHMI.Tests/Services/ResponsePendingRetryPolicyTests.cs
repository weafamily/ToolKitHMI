using System;
using FluentAssertions;
using ToolKitHMI.Services.Uds;
using ToolKitHMI.Services.Uds.Core;
using Xunit;

namespace ToolKitHMI.Tests.Services
{
    /// <summary>
    /// ResponsePendingRetryPolicy 测试（P1-12 ③）。
    /// 验证 ISO 14229-1 0x78 语义封装：每次 0x78 重置 P2*、
    /// 次数 + 总时间预算双护栏边界（预算恒由 次数 × P2* 推导）。
    /// </summary>
    public class ResponsePendingRetryPolicyTests
    {
        [Fact]
        public void Default_HasExpectedBudget()
        {
            var policy = ResponsePendingRetryPolicy.Default;

            policy.MaxRetries.Should().Be(ResponsePendingRetryPolicy.DefaultMaxRetries);
            policy.PerRetryTimeoutMs.Should().Be(UdsTiming.ExtendedP2Ms);
            // 总预算由 次数 × 单次 P2* 推导（不单独设默认常量/配置属性）
            policy.TotalBudgetMs.Should().Be(
                ResponsePendingRetryPolicy.DefaultMaxRetries * UdsTiming.ExtendedP2Ms);
        }

        [Fact]
        public void Constructor_InvalidArguments_Throws()
        {
            var act1 = () => new ResponsePendingRetryPolicy(0, 5000, 25000);
            act1.Should().Throw<ArgumentOutOfRangeException>();

            var act2 = () => new ResponsePendingRetryPolicy(5, 0, 25000);
            act2.Should().Throw<ArgumentOutOfRangeException>();

            var act3 = () => new ResponsePendingRetryPolicy(5, 5000, 0);
            act3.Should().Throw<ArgumentOutOfRangeException>();
        }

        [Fact]
        public void IsExceeded_RetryCountWithinLimit_ReturnsFalse()
        {
            var policy = new ResponsePendingRetryPolicy(maxRetries: 5, perRetryTimeoutMs: 5000, totalBudgetMs: 25000);

            policy.IsExceeded(1, elapsedMs: 1000).Should().BeFalse();
            policy.IsExceeded(5, elapsedMs: 20000).Should().BeFalse("恰好达到次数上限（第 5 次仍在预算内）");
        }

        [Fact]
        public void IsExceeded_RetryCountOverLimit_ReturnsTrue()
        {
            var policy = new ResponsePendingRetryPolicy(maxRetries: 5, perRetryTimeoutMs: 5000, totalBudgetMs: 25000);

            policy.IsExceeded(6, elapsedMs: 20000).Should().BeTrue("第 6 次超过次数上限");
        }

        [Fact]
        public void IsExceeded_ElapsedOverTotalBudget_ReturnsTrue()
        {
            var policy = new ResponsePendingRetryPolicy(maxRetries: 5, perRetryTimeoutMs: 5000, totalBudgetMs: 25000);

            policy.IsExceeded(2, elapsedMs: 25001).Should().BeTrue("累计耗时超总预算，即使次数未超限");
            policy.IsExceeded(2, elapsedMs: 25000).Should().BeFalse("恰好等于预算边界（未超）");
        }

        [Fact]
        public void NextTimeoutMs_AlwaysReturnsPerRetryTimeout()
        {
            // ISO 14229-1：每次 0x78 重置 P2* 计时器（恒定等待时长，不随重试次数递增）
            var policy = new ResponsePendingRetryPolicy(maxRetries: 3, perRetryTimeoutMs: 7000, totalBudgetMs: 30000);

            policy.NextTimeoutMs().Should().Be(7000);
        }

        [Fact]
        public void ExceededMessage_ContainsSidAndBudgetContext()
        {
            var policy = new ResponsePendingRetryPolicy(maxRetries: 5, perRetryTimeoutMs: 5000, totalBudgetMs: 25000);

            var message = policy.ExceededMessage(0x22, 6);

            message.Should().Contain("0x22");
            message.Should().Contain("5");
            message.Should().Contain("25000");
        }
    }
}
