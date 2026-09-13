using System;
using FluentAssertions;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Abstractions;
using Xunit;
using Allinone.Services.Uds.Common;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// UdsResponse 测试 — 正/负响应判断、NRC 描述、Payload 提取。
    /// UdsResponse 是抽象类,通过 TestableUdsResponse 子类实例化。
    /// </summary>
    public class UdsResponseTests
    {
        /// <summary>测试用 UdsResponse 子类</summary>
        private class TestableUdsResponse : UdsResponse
        {
            public TestableUdsResponse(byte serviceId, byte[] rawData) : base(serviceId, rawData) { }
        }

        // ═══════════════════════════════════════════════════════════
        //  正响应
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void IsPositive_ResponseSidPlus40_ReturnsTrue()
        {
            // SID=0x22, 正响应=0x62 (0x22 + 0x40)
            var resp = new TestableUdsResponse(0x22, new byte[] { 0x62, 0xF1, 0x90 });
            resp.IsPositive.Should().BeTrue();
            resp.IsNegative.Should().BeFalse();
        }

        [Fact]
        public void IsPositive_WrongSid_ReturnsFalse()
        {
            var resp = new TestableUdsResponse(0x22, new byte[] { 0x63, 0xF1, 0x90 });
            resp.IsPositive.Should().BeFalse();
        }

        [Fact]
        public void GetPayload_PositiveResponse_StripsSidByte()
        {
            var resp = new TestableUdsResponse(0x22, new byte[] { 0x62, 0xF1, 0x90, 0x01 });
            var payload = resp.GetPayload();
            payload.Should().Equal(new byte[] { 0xF1, 0x90, 0x01 });
        }

        [Fact]
        public void GetPayload_SingleByteResponse_ReturnsEmpty()
        {
            var resp = new TestableUdsResponse(0x3E, new byte[] { 0x7E });
            resp.GetPayload().Should().BeEmpty();
        }

        [Fact]
        public void GetPayload_NegativeResponse_ReturnsEmpty()
        {
            var resp = new TestableUdsResponse(0x22, new byte[] { 0x7F, 0x22, 0x33 });
            resp.GetPayload().Should().BeEmpty();
        }

        // ═══════════════════════════════════════════════════════════
        //  负响应
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void IsNegative_Response7F_ReturnsTrue()
        {
            var resp = new TestableUdsResponse(0x22, new byte[] { 0x7F, 0x22, 0x33 });
            resp.IsNegative.Should().BeTrue();
            resp.IsPositive.Should().BeFalse();
        }

        [Fact]
        public void Nrc_NegativeResponse_ExtractsNrcCode()
        {
            var resp = new TestableUdsResponse(0x22, new byte[] { 0x7F, 0x22, 0x33 });
            resp.Nrc.Should().Be(0x33);
        }

        [Fact]
        public void Nrc_PositiveResponse_ReturnsNull()
        {
            var resp = new TestableUdsResponse(0x22, new byte[] { 0x62, 0xF1, 0x90 });
            resp.Nrc.Should().BeNull();
        }

        [Fact]
        public void Nrc_ShortNegativeResponse_ReturnsNull()
        {
            // 7F + SID 但无 NRC 字节
            var resp = new TestableUdsResponse(0x22, new byte[] { 0x7F, 0x22 });
            resp.Nrc.Should().BeNull();
        }

        // ═══════════════════════════════════════════════════════════
        //  空响应
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void IsPositive_EmptyResponse_ReturnsFalse()
        {
            var resp = new TestableUdsResponse(0x22, Array.Empty<byte>());
            resp.IsPositive.Should().BeFalse();
            resp.IsNegative.Should().BeFalse();
            resp.Nrc.Should().BeNull();
        }

        [Fact]
        public void GetPayload_EmptyResponse_ReturnsEmpty()
        {
            var resp = new TestableUdsResponse(0x22, Array.Empty<byte>());
            resp.GetPayload().Should().BeEmpty();
        }

        // ═══════════════════════════════════════════════════════════
        //  NRC 描述
        // ═══════════════════════════════════════════════════════════

        [Theory]
        [InlineData(0x10, "一般拒绝")]
        [InlineData(0x11, "服务不支持")]
        [InlineData(0x12, "子功能不支持")]
        [InlineData(0x13, "消息长度错误或格式无效")]
        [InlineData(0x22, "条件不满足")]
        [InlineData(0x24, "请求顺序错误")]
        [InlineData(0x31, "请求超出范围")]
        [InlineData(0x33, "安全访问被拒")]
        [InlineData(0x35, "密钥无效 (invalidKey)")]
        [InlineData(0x36, "尝试次数超限 (exceededNumberOfAttempts)")]
        [InlineData(0x37, "延时未结束 (requiredTimeDelayNotExpired)")]
        [InlineData(0x78, "响应待定 (requestCorrectlyReceivedResponsePending)")]
        [InlineData(0x7E, "当前会话下子功能不支持")]
        [InlineData(0x7F, "当前会话下服务不支持")]
        public void GetNrcDescription_KnownNrc_ReturnsCorrectDescription(byte nrc, string expected)
        {
            var resp = new TestableUdsResponse(0x22, new byte[] { 0x7F, 0x22, nrc });
            resp.GetNrcDescription(nrc).Should().Be(expected);
        }

        [Fact]
        public void GetNrcDescription_UnknownNrc_ReturnsUnknownMessage()
        {
            var resp = new TestableUdsResponse(0x22, new byte[] { 0x7F, 0x22, 0x99 });
            var desc = resp.GetNrcDescription(0x99);
            desc.Should().Contain("未知");
            desc.Should().Contain("0x99");
        }

        [Fact]
        public void GetNrcDescriptionStatic_MatchesInstanceMethod()
        {
            byte nrc = 0x33;
            var resp = new TestableUdsResponse(0x22, new byte[] { 0x7F, 0x22, nrc });
            resp.GetNrcDescription(nrc).Should().Be(UdsResponse.GetNrcDescriptionStatic(nrc));
        }

        // ═══════════════════════════════════════════════════════════
        //  UdsServiceResult
        // ═══════════════════════════════════════════════════════════

        public class UdsServiceResultTests
        {
            [Fact]
            public void SuccessResult_SetsSuccessTrueAndSid()
            {
                var result = UdsServiceResult.SuccessResult(0x22, "OK", "62 F1 90");
                result.Success.Should().BeTrue();
                result.Sid.Should().Be(0x22);
                result.Message.Should().Be("OK");
                result.IsSuccess.Should().BeTrue();
            }

            [Fact]
            public void SuccessResult_WithHexData_ParsesResponseData()
            {
                var result = UdsServiceResult.SuccessResult(0x22, "OK", "62 F1 90 01");
                result.ResponseData.Should().Equal(new byte[] { 0x62, 0xF1, 0x90, 0x01 });
            }

            [Fact]
            public void SuccessResult_WithDashSeparatedHex_ParsesCorrectly()
            {
                var result = UdsServiceResult.SuccessResult(0x22, "OK", "62-F1-90");
                result.ResponseData.Should().Equal(new byte[] { 0x62, 0xF1, 0x90 });
            }

            [Fact]
            public void SuccessResult_WithEmptyHex_ReturnsEmptyResponseData()
            {
                var result = UdsServiceResult.SuccessResult(0x22, "OK", "");
                result.ResponseData.Should().BeEmpty();
            }

            // ═══════════════════════════════════════════════════════
            //  P1-24：SuccessResult 防御性 hex 解析（不抛 FormatException）
            // ═══════════════════════════════════════════════════════

            [Fact]
            public void SuccessResult_WithInvalidHexFragment_ReturnsEmpty_WithoutThrowing()
            {
                // 原 byte.Parse 遇非法片段抛 FormatException（潜伏崩溃点）；
                // 修复后：含非法片段 → 空数组，绝不抛异常
                var act = () => UdsServiceResult.SuccessResult(0x22, "OK", "62 ZZ 01");
                act.Should().NotThrow();
                var result = UdsServiceResult.SuccessResult(0x22, "OK", "62 ZZ 01");
                result.ResponseData.Should().BeEmpty("含非法片段时返回空数组（防御性契约）");
            }

            [Fact]
            public void SuccessResult_WithInvalidHexChars_ReturnsEmpty_WithoutThrowing()
            {
                var act = () => UdsServiceResult.SuccessResult(0x22, "OK", "0x62 0xF1");
                act.Should().NotThrow("0x 前缀片段同样不得抛异常");
                var result = UdsServiceResult.SuccessResult(0x22, "OK", "0x62 0xF1");
                result.ResponseData.Should().BeEmpty();
            }

            [Fact]
            public void SuccessResult_WithWhitespaceHex_ReturnsEmpty()
            {
                var result = UdsServiceResult.SuccessResult(0x22, "OK", "   ");
                result.ResponseData.Should().BeEmpty();
            }

            [Fact]
            public void SuccessResult_WithNullHex_ReturnsEmpty()
            {
                var result = UdsServiceResult.SuccessResult(0x22, "OK", null!);
                result.ResponseData.Should().BeEmpty();
            }

            [Fact]
            public void NrcError_SetsSuccessFalseAndNrcCode()
            {
                var result = UdsServiceResult.NrcError(0x22, 0x33);
                result.Success.Should().BeFalse();
                result.Sid.Should().Be(0x22);
                result.NrcCode.Should().Be(0x33);
                result.ErrorMessage.Should().Be("安全访问被拒");
            }

            [Fact]
            public void CreateValidationError_SetsValidationError()
            {
                var result = UdsServiceResult.CreateValidationError("格式错误", 0x22);
                result.Success.Should().BeFalse();
                result.ValidationError.Should().Be("格式错误");
                result.Sid.Should().Be(0x22);
                result.ErrorMessage.Should().Be("格式错误");
            }

            [Fact]
            public void ErrorMessage_Priority_ValidationErrorOverTransportOverNrc()
            {
                // ValidationError 优先于 TransportError 和 NrcDescription
                var result = new UdsServiceResult
                {
                    Success = false,
                    Sid = 0x22,
                    NrcCode = 0x33,
                    ValidationError = "验证错误",
                    TransportError = "传输错误"
                };
                result.ErrorMessage.Should().Be("验证错误");
            }

            [Fact]
            public void ErrorMessage_TransportOverNrc_WhenNoValidationError()
            {
                var result = new UdsServiceResult
                {
                    Success = false,
                    Sid = 0x22,
                    NrcCode = 0x33,
                    TransportError = "传输错误"
                };
                result.ErrorMessage.Should().Be("传输错误");
            }

            [Fact]
            public void ErrorMessage_FallsBackToNrcDescription()
            {
                var result = UdsServiceResult.NrcError(0x22, 0x78);
                result.ErrorMessage.Should().Be("响应待定 (requestCorrectlyReceivedResponsePending)");
            }

            [Fact]
            public void NrcDescription_WithoutNrc_ReturnsEmpty()
            {
                var result = UdsServiceResult.SuccessResult(0x22, "OK", "");
                result.NrcDescription.Should().BeEmpty();
            }
        }
    }
}
