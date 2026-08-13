using FluentAssertions;
using ToolKitHMI.Services.Uds;
using Xunit;

namespace ToolKitHMI.Tests.Services
{
    /// <summary>
    /// UdsCmdPreset.TryParse 命令序列解析单元测试。
    /// 覆盖正常解析、前缀/大小写、字段不足、非法 HEX、奇数长度字节等边界场景。
    /// </summary>
    public class UdsCmdPresetTests
    {
        [Fact]
        public void TryParse_ValidSequence_ShouldParseNameAndCommands()
        {
            // Arrange
            var raw = "$Cmd:1003,31011234,3101FF00,3101FFFF,boot热身";

            // Act
            var preset = UdsCmdPreset.TryParse(raw);

            // Assert
            preset.Should().NotBeNull();
            preset!.Name.Should().Be("boot热身");
            preset.DisplayName.Should().Be("boot热身");
            preset.Commands.Should().HaveCount(4);
            preset.Commands[0].Should().Equal(new byte[] { 0x10, 0x03 });
            preset.Commands[1].Should().Equal(new byte[] { 0x31, 0x01, 0x12, 0x34 });
            preset.Commands[2].Should().Equal(new byte[] { 0x31, 0x01, 0xFF, 0x00 });
            preset.Commands[3].Should().Equal(new byte[] { 0x31, 0x01, 0xFF, 0xFF });
        }

        [Fact]
        public void TryParse_PrefixIsCaseInsensitive_ShouldParse()
        {
            // Arrange
            var raw = "$cmd:1003,start";

            // Act
            var preset = UdsCmdPreset.TryParse(raw);

            // Assert
            preset.Should().NotBeNull();
            preset!.Name.Should().Be("start");
            preset.Commands.Should().HaveCount(1);
        }

        [Fact]
        public void TryParse_NoPrefix_ShouldReturnNull()
        {
            UdsCmdPreset.TryParse("1003,3101,boot").Should().BeNull();
        }

        [Fact]
        public void TryParse_EmptyOrWhitespace_ShouldReturnNull()
        {
            UdsCmdPreset.TryParse(null).Should().BeNull();
            UdsCmdPreset.TryParse("").Should().BeNull();
            UdsCmdPreset.TryParse("   ").Should().BeNull();
        }

        [Fact]
        public void TryParse_OnlyOneField_ShouldReturnNull()
        {
            // 缺少名称字段（至少需要 1 条命令 + 1 个名称）
            UdsCmdPreset.TryParse("$Cmd:1003").Should().BeNull();
        }

        [Fact]
        public void TryParse_AllCommandsInvalid_ShouldReturnNull()
        {
            // 唯一命令字段 "zzzz" 无法解析为 HEX，命令数为 0 → null
            UdsCmdPreset.TryParse("$Cmd:zzzz,name").Should().BeNull();
        }

        [Fact]
        public void TryParse_OddLengthCommand_SkippedButValidCommandRetained()
        {
            // "100" 为奇数长度，被跳过；"3101" 正常解析
            var preset = UdsCmdPreset.TryParse("$Cmd:100,3101,name");

            preset.Should().NotBeNull();
            preset!.Name.Should().Be("name");
            preset.Commands.Should().HaveCount(1);
            preset.Commands[0].Should().Equal(new byte[] { 0x31, 0x01 });
        }
    }
}
