using Allinone.Services.Can.Common;
using Allinone.Services.Can.Hardware;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 阶段 2B 方案 A：TOSUN 内部系统变量桥接的降级契约。
    /// 未连接/未探测到变量时不得声明诊断能力，查询返回 Unknown/null，且不影响既有能力。
    /// </summary>
    public class TosunDiagnosticsBridgeTests
    {
        [Fact]
        public void Unconnected_DoesNotDeclareDiagnosticsCapabilities()
        {
            if (NativeCanTestGate.SkipNativeServices) return;

            using var service = new TosunCanService();

            service.Capabilities.Supports(CanCapabilities.BusState).Should().BeFalse(
                "未连接、未探测到 StatisticsCAN 系统变量时不得声明 BusState");
            service.Capabilities.Supports(CanCapabilities.ErrorCounters).Should().BeFalse(
                "未探测到错误计数变量时不得声明 ErrorCounters");
        }

        [Fact]
        public void Unconnected_StillDeclaresBaselineCapabilities()
        {
            if (NativeCanTestGate.SkipNativeServices) return;

            using var service = new TosunCanService();

            service.Capabilities.Supports(CanCapabilities.ClassicCan).Should().BeTrue();
            service.Capabilities.Supports(CanCapabilities.BusUsage).Should().BeTrue();
            service.Capabilities.Supports(CanCapabilities.ErrorFrameCount).Should().BeTrue();
        }

        [Fact]
        public void Unconnected_QueriesReturnUnknownAndNull()
        {
            if (NativeCanTestGate.SkipNativeServices) return;

            using var service = new TosunCanService();

            service.GetBusStateAsync(0).GetAwaiter().GetResult().Should().Be(CanBusState.Unknown);
            service.GetErrorCountersAsync(0).GetAwaiter().GetResult().Should().BeNull();
        }

        [Fact]
        public void ErrorCounters_AllowUnknownReceiveCounter()
        {
            var counters = new CanErrorCounters(Tec: 12);

            counters.Tec.Should().Be(12);
            counters.Rec.Should().BeNull("只有 TEC 时 REC 必须保持未知，不能伪造成 0");
            counters.Overrun.Should().Be(0);
        }
    }
}
