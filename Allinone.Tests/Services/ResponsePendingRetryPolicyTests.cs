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
    /// 验证 0x78 等待窗口值对象：窗口时长来源与参数校验
    /// （ECU 连发 0x78 每次重启窗口、仅窗口超时失败的端到端行为由 UdsProtocolStackTests 覆盖）。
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
    }
}
