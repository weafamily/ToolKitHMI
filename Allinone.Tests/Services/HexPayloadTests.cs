using System.Linq;
using Allinone.Models.Uds;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// HexPayload / HexParseError 严格解析单元测试（M-1 回归）。
    /// 核心契约：非法 token 不得被静默替换为 0x00 后仍判定为"可用载荷"，
    /// 必须由 <see cref="HexPayload.IsValid"/> 暴露、由 <see cref="HexPayload.InvalidTokens"/> 定位。
    /// </summary>
    public class HexPayloadTests
    {
        [Fact]
        public void Parse_SpaceSeparatedTokens_ShouldReturnBytes()
        {
            // Arrange
            const string text = "22 F1 90";

            // Act
            var payload = HexPayload.Parse(text);

            // Assert
            payload.IsValid.Should().BeTrue();
            payload.InvalidTokens.Should().BeEmpty();
            payload.Bytes.Should().Equal(new byte[] { 0x22, 0xF1, 0x90 });
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("\r\n\t ")]
        public void Parse_NullOrWhitespace_ShouldReturnValidEmptyPayload(string? text)
        {
            // Act
            var payload = HexPayload.Parse(text);

            // Assert
            payload.IsValid.Should().BeTrue();
            payload.Bytes.Should().BeEmpty();
            payload.InvalidTokens.Should().BeEmpty();
        }

        [Theory]
        [InlineData("01\n02\r\n03")]
        [InlineData("01\t02 03")]
        public void Parse_MixedSeparators_ShouldSplitIntoBytes(string text)
        {
            // Act
            var payload = HexPayload.Parse(text);

            // Assert
            payload.IsValid.Should().BeTrue();
            payload.Bytes.Should().Equal(new byte[] { 0x01, 0x02, 0x03 });
        }

        [Theory]
        [InlineData("1F", 0x1F)]
        [InlineData("f1", 0xF1)]
        [InlineData("FF", 0xFF)]
        [InlineData("00", 0x00)]
        public void Parse_ValidToken_ShouldAcceptBothLetterCases(string text, byte expected)
        {
            // Act
            var payload = HexPayload.Parse(text);

            // Assert
            payload.IsValid.Should().BeTrue();
            payload.Bytes.Should().Equal(new[] { expected });
        }

        [Theory]
        [InlineData("0x1F")]
        [InlineData("ZZ")]
        [InlineData("100")]
        [InlineData("-1F")]
        public void Parse_InvalidToken_ShouldMarkPayloadInvalid(string token)
        {
            // Act
            var payload = HexPayload.Parse(token);

            // Assert
            payload.IsValid.Should().BeFalse();
            payload.InvalidTokens.Should().ContainSingle();
            payload.InvalidTokens[0].Token.Should().Be(token);
            payload.InvalidTokens[0].Position.Should().Be(0);
        }

        [Fact]
        public void Parse_PartiallyInvalidTokens_ShouldKeepPositionalPlaceholderButReportInvalid()
        {
            // Arrange：模拟外部配置（如 DID 预设 DefaultValue）混入非法内容
            const string text = "01 ZZ 03";

            // Act
            var payload = HexPayload.Parse(text);

            // Assert：整体判定非法（调用方不得发送），非法位置可定位
            payload.IsValid.Should().BeFalse();
            payload.Bytes.Should().Equal(new byte[] { 0x01, 0x00, 0x03 });
            payload.InvalidTokens.Should().ContainSingle();
            payload.InvalidTokens[0].Position.Should().Be(1);
            payload.InvalidTokens[0].Token.Should().Be("ZZ");
        }

        [Fact]
        public void Parse_MultipleInvalidTokens_ShouldReportAllInOrder()
        {
            // Arrange
            const string text = "0x10 AA 0x2E";

            // Act
            var payload = HexPayload.Parse(text);

            // Assert
            payload.IsValid.Should().BeFalse();
            payload.InvalidTokens.Select(e => e.Position).Should().Equal(0, 2);
            payload.InvalidTokens.Select(e => e.Token).Should().Equal("0x10", "0x2E");
        }

        [Fact]
        public void Parse_InvalidToken_ShouldNeverBeSilentlySwallowedAsValidPayload()
        {
            // Arrange：M-1 缺陷复现——旧实现把非法 token 置 0x00 后仍返回可用字节数组
            const string text = "ZZ";

            // Act
            var payload = HexPayload.Parse(text);

            // Assert：必须显式非法（不得出现"看起来可用"的 0x00 载荷）
            payload.IsValid.Should().BeFalse(
                "非法 token 必须以 IsValid=false 暴露，禁止静默降级为 0x00 载荷发送");
            payload.InvalidTokens.Should().NotBeEmpty();
        }

        [Fact]
        public void ParseError_ToString_ShouldUseOneBasedBytePosition()
        {
            // Arrange
            var error = new HexParseError(1, "ZZ");

            // Act
            var text = error.ToString();

            // Assert
            text.Should().Be("第2字节:'ZZ'");
        }

        [Fact]
        public void Empty_ShouldBeValidAndByteFree()
        {
            // Act
            var payload = HexPayload.Empty;

            // Assert
            payload.IsValid.Should().BeTrue();
            payload.Bytes.Should().BeEmpty();
            payload.InvalidTokens.Should().BeEmpty();
        }

        [Theory]
        [InlineData("0x1F", "1F")]
        [InlineData("0X1F", "1F")]
        [InlineData("0x1F 0x2E", "1F 2E")]
        [InlineData("0x01\n0x02", "01 02")]
        [InlineData("1F 2E", "1F 2E")]
        public void Normalize_PrefixedTokens_ShouldStripPrefixAndKeepBytes(string text, string expected)
        {
            // Act
            var normalized = HexPayload.Normalize(text);

            // Assert：显示形式统一（无前缀），且字节语义不变
            normalized.Should().Be(expected);
            HexPayload.Parse(normalized).Bytes.Should().Equal(HexPayload.Parse(expected).Bytes);
        }

        [Theory]
        [InlineData("f", "0F")]
        [InlineData("1 2", "01 02")]
        [InlineData("aa bb", "AA BB")]
        public void Normalize_SingleNibbleOrLowercase_ShouldPadAndUppercase(string text, string expected)
        {
            // Act
            var normalized = HexPayload.Normalize(text);

            // Assert：补齐两位 + 大写（字节值不变）
            normalized.Should().Be(expected);
            HexPayload.Parse(normalized).Bytes.Should().Equal(HexPayload.Parse(text).Bytes);
        }

        [Fact]
        public void Normalize_ConfigStylePrefixedValue_ShouldBecomeParseableSingleByte()
        {
            // Arrange：外部/内嵌 JSON 预设的合法预期写法
            const string configured = "0x1F";

            // Act
            var normalized = HexPayload.Normalize(configured);
            var payload = HexPayload.Parse(normalized);

            // Assert：归一化后为单字节 0x1F（而非被输入行为过滤成 "01 F" 两字节）
            normalized.Should().Be("1F");
            payload.IsValid.Should().BeTrue();
            payload.Bytes.Should().Equal(new byte[] { 0x1F });
        }

        [Theory]
        [InlineData(null, "")]
        [InlineData("", "")]
        [InlineData("   ", "")]
        public void Normalize_NullOrWhitespace_ShouldReturnEmpty(string? text, string expected)
        {
            // Act
            var normalized = HexPayload.Normalize(text);

            // Assert
            normalized.Should().Be(expected);
        }

        [Theory]
        [InlineData("ZZ", "ZZ")]
        [InlineData("10 0xZZ", "10 0xZZ")]
        [InlineData("0x", "0x")]
        public void Normalize_UnparsableToken_ShouldBePreserved(string text, string expected)
        {
            // Act
            var normalized = HexPayload.Normalize(text);

            // Assert：不掩盖配置错误——畸形 token 原样保留，归一化后仍被判为非法
            normalized.Should().Be(expected);
            HexPayload.Parse(normalized).IsValid.Should().BeFalse();
        }
    }
}