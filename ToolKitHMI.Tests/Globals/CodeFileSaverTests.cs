using System;
using System.IO;
using System.Text;
using FluentAssertions;
using ToolKitHMI.Globals;
using Xunit;

namespace ToolKitHMI.Tests.Globals
{
    /// <summary>
    /// CodeFileSaver 单元测试（P0-9 修复）。
    /// 验证：正常保存（内容正确、UTF-8 无 BOM）/ 常见 IO 失败转为含友好信息的 Fail 结果（不抛异常）/ 参数校验。
    /// </summary>
    public class CodeFileSaverTests : IDisposable
    {
        private readonly string _tempDir;

        public CodeFileSaverTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "ToolKitHMI_CodeSaver_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }

        [Fact]
        public void SaveTextUtf8_ValidPath_SavesContent_WithoutBom()
        {
            var path = Path.Combine(_tempDir, "out.c");
            const string content = "// 中文注释\nint main(void) { return 0; }\n";

            var result = CodeFileSaver.SaveTextUtf8(path, content);

            result.Success.Should().BeTrue();
            result.ErrorMessage.Should().BeNull();
            File.ReadAllText(path, Encoding.UTF8).Should().Be(content);

            // UTF-8 无 BOM 验证：文件头三个字节不得是 EF BB BF
            var bytes = File.ReadAllBytes(path);
            bytes.Length.Should().BeGreaterThanOrEqualTo(3);
            bytes[0].Should().NotBe(0xEF);
            bytes[1].Should().NotBe(0xBB);
            bytes[2].Should().NotBe(0xBF);
        }

        [Fact]
        public void SaveTextUtf8_DirectoryNotExists_ReturnsFailWithMessage()
        {
            var path = Path.Combine(_tempDir, "no_such_dir", "out.c");

            var result = CodeFileSaver.SaveTextUtf8(path, "content");

            result.Success.Should().BeFalse();
            result.ErrorMessage.Should().Contain("目录不存在");
        }

        [Fact]
        public void SaveTextUtf8_InvalidPathChars_ReturnsFailWithMessage()
        {
            // 非法路径字符（Windows）：文件名中的非法字符 → ArgumentException/NotSupportedException
            var result = CodeFileSaver.SaveTextUtf8(Path.Combine(_tempDir, "bad|name.c"), "content");

            result.Success.Should().BeFalse();
            result.ErrorMessage.Should().NotBeNullOrEmpty();
        }

        [Fact]
        public void SaveTextUtf8_EmptyPath_ReturnsFail()
        {
            var result = CodeFileSaver.SaveTextUtf8("", "content");
            result.Success.Should().BeFalse();
            result.ErrorMessage.Should().Contain("路径不能为空");
        }

        [Fact]
        public void SaveTextUtf8_OverwriteExistingFile_Succeeds()
        {
            var path = Path.Combine(_tempDir, "overwrite.c");
            File.WriteAllText(path, "old");

            var result = CodeFileSaver.SaveTextUtf8(path, "new");

            result.Success.Should().BeTrue();
            File.ReadAllText(path).Should().Be("new");
        }

        [Fact]
        public void SaveTextUtf8_NullContent_ThrowsArgumentNull()
        {
            var act = () => CodeFileSaver.SaveTextUtf8(Path.Combine(_tempDir, "x.c"), null!);
            act.Should().Throw<ArgumentNullException>().WithParameterName("content");
        }
    }
}
