using FluentAssertions;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Services;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// SessionControlHandler 测试（0x78 优化·策略1）。
    /// 验证 0x50 正响应时序参数（P2ServerMax / P2*ServerMax，ISO 14229-1 §9.3.1.2）
    /// 的提取契约与正响应展示文案。
    /// </summary>
    public class SessionControlHandlerTests
    {
        [Fact]
        public void TryExtractTimingParameters_ValidResponse_ParsesBothTimings()
        {
            // 50 03 00 32 01 F4：P2ServerMax=0x0032=50ms，P2*ServerMax=0x01F4=500×10ms=5000ms
            bool ok = SessionControlHandler.TryExtractTimingParameters(
                new byte[] { 0x50, 0x03, 0x00, 0x32, 0x01, 0xF4 },
                out int p2Ms, out int p2StarMs);

            ok.Should().BeTrue();
            p2Ms.Should().Be(50, "字节 2-3 单位为 ms");
            p2StarMs.Should().Be(5000, "字节 4-5 单位为 10ms（0x01F4=500 → 5000ms）");
        }

        [Theory]
        [InlineData(new byte[] { 0x50, 0x03 }, "截断：缺少时序参数字节")]
        [InlineData(new byte[] { 0x50, 0x03, 0x00, 0x32 }, "仅含 P2，缺少 P2*")]
        [InlineData(new byte[] { 0x62, 0x03, 0x00, 0x32, 0x01, 0xF4 }, "SID 非 0x50")]
        public void TryExtractTimingParameters_TruncatedOrWrongSid_ReturnsFalse(byte[] data, string reason)
        {
            bool ok = SessionControlHandler.TryExtractTimingParameters(data, out int p2Ms, out int p2StarMs);

            ok.Should().BeFalse(reason);
            p2Ms.Should().Be(0);
            p2StarMs.Should().Be(0);
        }

        [Fact]
        public void TryExtractTimingParameters_Null_ReturnsFalse()
        {
            bool ok = SessionControlHandler.TryExtractTimingParameters(null!, out int p2Ms, out int p2StarMs);

            ok.Should().BeFalse();
            p2Ms.Should().Be(0);
            p2StarMs.Should().Be(0);
        }

        [Fact]
        public void ParseResponse_PositiveResponseWithTiming_ShowsDecodedTimings()
        {
            // 展示修正：字节 2-3 为 P2ServerMax（原实现误标为 P2*），现按解码值展示两者
            var handler = new SessionControlHandler();
            var ctx = new UdsServiceContext { Sid = 0x10, SubFunctionId = 0x03 };

            var result = handler.ParseResponse(
                new byte[] { 0x50, 0x03, 0x00, 0x32, 0x01, 0xF4 }, ctx);

            result.Success.Should().BeTrue();
            result.Message.Should().Contain("P2 = 50ms, P2* = 5000ms");
        }

        [Fact]
        public void ParseResponse_PositiveResponseWithoutTiming_ShowsNoTiming()
        {
            // 截断响应（如部分 ECU 仅回 50 03）：不展示时序，不得崩溃
            var handler = new SessionControlHandler();
            var ctx = new UdsServiceContext { Sid = 0x10, SubFunctionId = 0x03 };

            var result = handler.ParseResponse(new byte[] { 0x50, 0x03 }, ctx);

            result.Success.Should().BeTrue();
            result.Message.Should().NotContain("P2");
            result.Message.Should().Contain("0x03");
        }
    }
}
