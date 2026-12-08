using System;
using FluentAssertions;
using Allinone.Services.Can.Common;
using Xunit;

namespace Allinone.Tests.Services;

/// <summary>
/// CanMessageFormatter 纯函数测试。
/// 覆盖所有公开方法,包括正常路径、边界条件、异常输入。
/// </summary>
public class CanMessageFormatterTests
{
    #region FormatRawData

    [Theory]
    [InlineData(new byte[] { 0x12, 0x34, 0x56 }, "12 34 56")]
    [InlineData(new byte[] { 0xFF }, "FF")]
    [InlineData(new byte[] { 0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07 }, "00 01 02 03 04 05 06 07")]
    public void FormatRawData_NormalInput_ReturnsHexFormat(byte[] data, string expected)
    {
        CanMessageFormatter.FormatRawData(data).Should().Be(expected);
    }

    [Fact]
    public void FormatRawData_NullInput_ReturnsEmpty()
    {
        CanMessageFormatter.FormatRawData(null!).Should().Be(string.Empty);
    }

    [Fact]
    public void FormatRawData_EmptyInput_ReturnsEmpty()
    {
        CanMessageFormatter.FormatRawData(Array.Empty<byte>()).Should().Be(string.Empty);
    }

    [Fact]
    public void FormatRawData_Exactly16Bytes_NoNewline()
    {
        // 16 字节恰好一行,不应有换行
        var data = new byte[] { 0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07,
                                0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F };
        var result = CanMessageFormatter.FormatRawData(data);
        result.Should().NotContain(Environment.NewLine);
        result.Should().StartWith("00 01 02 03");
        result.Should().EndWith("0E 0F");
    }

    [Fact]
    public void FormatRawData_17Bytes_HasNewline()
    {
        // 17 字节应分为 16+1 两行
        var data = new byte[17];
        for (int i = 0; i < 17; i++) data[i] = (byte)i;

        var result = CanMessageFormatter.FormatRawData(data);
        result.Should().Contain(Environment.NewLine);
        var lines = result.Split(Environment.NewLine);
        lines.Should().HaveCount(2);
        lines[0].Should().Be("00 01 02 03 04 05 06 07 08 09 0A 0B 0C 0D 0E 0F");
        lines[1].Should().Be("10");
    }

    [Fact]
    public void FormatRawData_64Bytes_Has4Lines()
    {
        // CAN FD 最大 64 字节,应分为 16+16+16+16 四行
        var data = new byte[64];
        for (int i = 0; i < 64; i++) data[i] = (byte)(i & 0xFF);

        var result = CanMessageFormatter.FormatRawData(data);
        var lines = result.Split(Environment.NewLine);
        lines.Should().HaveCount(4);
    }

    #endregion

    #region FormatTimestamp

    [Fact]
    public void FormatTimestamp_ReturnsCorrectFormat()
    {
        var dt = new DateTime(2026, 7, 30, 14, 25, 36, 789);
        CanMessageFormatter.FormatTimestamp(dt).Should().Be("14:25:36.789");
    }

    [Fact]
    public void FormatTimestamp_MinValue_DoesNotThrow()
    {
        var act = () => CanMessageFormatter.FormatTimestamp(DateTime.MinValue);
        act.Should().NotThrow();
    }

    #endregion

    #region FormatIdentifier

    [Theory]
    [InlineData(0x000, false, "0x000")]     // 标准帧最小
    [InlineData(0x7FF, false, "0x7FF")]     // 标准帧最大
    [InlineData(0x400, false, "0x400")]
    [InlineData(0x800, true, "0x00000800")] // 扩展帧起点
    [InlineData(0x1FFFFFFF, true, "0x1FFFFFFF")] // 扩展帧最大(29 位)
    [InlineData(0x18ABCDEF, true, "0x18ABCDEF")]
    [InlineData(0x100, true, "0x00000100")] // 低 ID 扩展帧：格式由显式标志决定,与数值无关
    [InlineData(0x800, false, "0x800")]     // 高 ID 标准帧：显式标志优先于数值推断
    public void FormatIdentifier_UsesExplicitFlag(uint id, bool isExtended, string expected)
    {
        CanMessageFormatter.FormatIdentifier(id, isExtended).Should().Be(expected);
    }

    #endregion

    #region FormatFrameFormatDisplay

    [Theory]
    [InlineData(true, "CANFD")]
    [InlineData(false, "CAN")]
    public void FormatFrameFormatDisplay_MapsProtocol(bool isCanFd, string expected)
    {
        CanMessageFormatter.FormatFrameFormatDisplay(isCanFd).Should().Be(expected);
    }

    #endregion

    #region CanIdFormat

    [Theory]
    [InlineData(CanIdFormat.Extended, "EXT")]
    [InlineData(CanIdFormat.Standard, "STD")]
    public void CanIdFormat_DescriptionMatchesDisplay(CanIdFormat value, string expected)
    {
        Allinone.Converters.EnumDescriptionConverter.Instance
            .Convert(value, typeof(string), null!, System.Globalization.CultureInfo.InvariantCulture)
            .Should().Be(expected);
    }

    #endregion

    #region DlcToByteLength

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(8, 8)]
    public void DlcToByteLength_StandardRange_ReturnsDlc(int dlc, int expected)
    {
        CanMessageFormatter.DlcToByteLength(dlc).Should().Be(expected);
    }

    [Theory]
    [InlineData(9, 12)]
    [InlineData(10, 16)]
    [InlineData(11, 20)]
    [InlineData(12, 24)]
    [InlineData(13, 32)]
    [InlineData(14, 48)]
    [InlineData(15, 64)]
    public void DlcToByteLength_CanFdEncoding_ReturnsMappedLength(int dlc, int expected)
    {
        CanMessageFormatter.DlcToByteLength(dlc).Should().Be(expected);
    }

    [Theory]
    [InlineData(-1, -1)]    // 超出范围(防御性)
    [InlineData(16, 16)]    // 超出 CAN FD 范围
    [InlineData(100, 100)]
    public void DlcToByteLength_OutOfRange_ReturnsInput(int dlc, int expected)
    {
        CanMessageFormatter.DlcToByteLength(dlc).Should().Be(expected);
    }

    #endregion

    #region NormalizeDataLength

    [Fact]
    public void NormalizeDataLength_SameLength_ReturnsOriginal()
    {
        var data = new byte[] { 0x01, 0x02, 0x03 };
        var result = CanMessageFormatter.NormalizeDataLength(data, 3, out var truncatedBytes);
        result.Should().BeEquivalentTo(data);
        truncatedBytes.Should().Be(0);
    }

    [Fact]
    public void NormalizeDataLength_DataShorter_PadsWithZero()
    {
        var data = new byte[] { 0x01, 0x02 };
        var result = CanMessageFormatter.NormalizeDataLength(data, 4, out var truncatedBytes);
        result.Should().Equal(new byte[] { 0x01, 0x02, 0x00, 0x00 });
        truncatedBytes.Should().Be(0);
    }

    [Fact]
    public void NormalizeDataLength_DataLonger_Truncates()
    {
        var data = new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05 };
        var result = CanMessageFormatter.NormalizeDataLength(data, 3, out var truncatedBytes);
        result.Should().Equal(new byte[] { 0x01, 0x02, 0x03 });
        truncatedBytes.Should().Be(2);
    }

    [Fact]
    public void NormalizeDataLength_CanFdDlc9_Returns12Bytes()
    {
        var data = new byte[] { 0x01, 0x02 };
        var result = CanMessageFormatter.NormalizeDataLength(data, 9, out _);
        result.Should().HaveCount(12);
        result[0].Should().Be(0x01);
        result[1].Should().Be(0x02);
        result[2].Should().Be(0x00);
    }

    [Fact]
    public void NormalizeDataLength_NullData_ThrowsArgumentNullException()
    {
        var act = () => CanMessageFormatter.NormalizeDataLength(null!, 8, out _);
        act.Should().Throw<ArgumentNullException>();
    }

    #endregion

    #region ParseHexId

    [Theory]
    [InlineData("0x400", 0x400)]
    [InlineData("0X400", 0x400)]   // 大小写不敏感前缀
    [InlineData("400", 0x400)]     // 无前缀
    [InlineData("7FF", 0x7FF)]
    [InlineData("0x1FFFFFFF", 0x1FFFFFFF)]  // 29 位最大
    [InlineData("0xabcdef", 0xABCDEF)]      // 小写
    [InlineData("  0x400  ", 0x400)]        // 带空格
    public void ParseHexId_ValidInput_ReturnsValue(string input, uint expected)
    {
        CanMessageFormatter.ParseHexId(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("", 0u)]
    [InlineData(null, 0u)]
    [InlineData("invalid", 0u)]
    [InlineData("0xZZZZ", 0u)]
    public void ParseHexId_InvalidInput_ReturnsZero(string? input, uint expected)
    {
        CanMessageFormatter.ParseHexId(input).Should().Be(expected);
    }

    #endregion

    #region ParseHexData

    [Fact]
    public void ParseHexData_ValidInput_ReturnsByteArray()
    {
        var result = CanMessageFormatter.ParseHexData("12 34 FF");
        result.Should().Equal(new byte[] { 0x12, 0x34, 0xFF });
    }

    [Fact]
    public void ParseHexData_Lowercase_ReturnsByteArray()
    {
        var result = CanMessageFormatter.ParseHexData("ab cd ef");
        result.Should().Equal(new byte[] { 0xAB, 0xCD, 0xEF });
    }

    [Fact]
    public void ParseHexData_SingleByte_ReturnsOneElement()
    {
        var result = CanMessageFormatter.ParseHexData("FF");
        result.Should().Equal(new byte[] { 0xFF });
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("   ")]
    public void ParseHexData_EmptyInput_ReturnsEmptyArray(string? input)
    {
        CanMessageFormatter.ParseHexData(input).Should().BeEmpty();
    }

    [Fact]
    public void ParseHexData_WithInvalidByte_ReturnsEmptyArray()
    {
        // 含非法字符时整体返回空(防御性,与原 ParseHexData catch 行为一致)
        CanMessageFormatter.ParseHexData("12 ZZ 34").Should().BeEmpty();
    }

    [Fact]
    public void ParseHexData_MultipleSpaces_HandledCorrectly()
    {
        var result = CanMessageFormatter.ParseHexData("12  34  56");
        result.Should().Equal(new byte[] { 0x12, 0x34, 0x56 });
    }

    #endregion

    #region GenerateDefaultData

    [Theory]
    [InlineData(0, "")]
    [InlineData(1, "00")]
    [InlineData(2, "00 00")]
    [InlineData(8, "00 00 00 00 00 00 00 00")]
    public void GenerateDefaultData_StandardDlc_ReturnsCorrectString(int dlc, string expected)
    {
        CanMessageFormatter.GenerateDefaultData(dlc).Should().Be(expected);
    }

    [Theory]
    [InlineData(9, 12)]    // CAN FD DLC 9 → 12 字节
    [InlineData(15, 64)]   // CAN FD DLC 15 → 64 字节
    public void GenerateDefaultData_CanFdDlc_ReturnsCorrectByteCount(int dlc, int expectedByteCount)
    {
        var result = CanMessageFormatter.GenerateDefaultData(dlc);
        var parts = result.Split(' ');
        parts.Length.Should().Be(expectedByteCount);
    }

    [Theory]
    [InlineData(-1, "")]
    [InlineData(-100, "")]
    public void GenerateDefaultData_NegativeDlc_ReturnsEmpty(int dlc, string expected)
    {
        CanMessageFormatter.GenerateDefaultData(dlc).Should().Be(expected);
    }

    #endregion

    #region TryParseHexId（R-01：区分解析失败与合法值 0）

    [Theory]
    [InlineData("0", 0u)]
    [InlineData("0x000", 0u)]
    [InlineData("7FF", 0x7FFu)]
    [InlineData("0x7ff", 0x7FFu)]
    [InlineData("1FFFFFFF", 0x1FFFFFFFu)]
    [InlineData("0x1FFFFFFF", 0x1FFFFFFFu)]
    public void TryParseHexId_ValidInput_ReturnsTrueAndValue(string input, uint expectedId)
    {
        CanMessageFormatter.TryParseHexId(input, out var id).Should().BeTrue();
        id.Should().Be(expectedId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("0x")]
    [InlineData("XYZ")]
    [InlineData("0xGG")]
    [InlineData("100000000")] // 超出 uint 上限
    public void TryParseHexId_InvalidInput_ReturnsFalse(string? input)
    {
        CanMessageFormatter.TryParseHexId(input, out var id).Should().BeFalse();
        id.Should().Be(0u);
    }

    [Fact]
    public void ParseHexId_InvalidInput_KeepsZeroFallbackForExistingCallers()
    {
        CanMessageFormatter.ParseHexId("").Should().Be(0u);
        CanMessageFormatter.ParseHexId("XYZ").Should().Be(0u);
    }

    #endregion
}
