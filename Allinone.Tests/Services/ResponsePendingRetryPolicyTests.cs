using System;
using FluentAssertions;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Core;
using Xunit;
using Allinone.Services.Uds.Common;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// ResponsePendingRetryPolicy 测试（ISO 14229-2 语义）。
    /// 验证 0x78 等待策略值对象：窗口时长来源与参数校验（策略保持不可变，
    /// 消费状态由 Begin() 生成的 ResponsePendingBudget 承担，见 ResponsePendingBudgetTests）；
    /// ECU 连发 0x78 每次重启窗口、护栏越界/窗口超时失败的端到端行为由 UdsProtocolStackTests 覆盖。
    /// </summary>
    public class ResponsePendingRetryPolicyTests
    {
        [Fact]
        public void Default_UsesIsoExtendedP2()
        {
            ResponsePendingRetryPolicy.Default.WindowTimeoutMs
                .Should().Be(UdsTiming.ExtendedP2Ms);
        }

        [Fact]
        public void Create_SetsWindowTimeout()
        {
            ResponsePendingRetryPolicy.Create(2000).WindowTimeoutMs.Should().Be(2000);
        }

        [Fact]
        public void Create_NonPositiveTimeout_Throws()
        {
            var act = () => ResponsePendingRetryPolicy.Create(0);
            act.Should().Throw<ArgumentOutOfRangeException>();
        }

        [Theory]
        [InlineData(1000, 0, 1000)]
        [InlineData(1000, 10, 0)]
        public void Create_CustomGuardrailsNonPositive_Throws(int windowMs, int maxRetryCount, int totalBudgetMs)
        {
            var act = () => ResponsePendingRetryPolicy.Create(windowMs, maxRetryCount, totalBudgetMs);
            act.Should().Throw<ArgumentOutOfRangeException>();
        }
    }
}
