using System;
using System.IO;
using System.Text;
using FluentAssertions;
using ToolKitHMI.Services.Excel;
using ToolKitHMI.Services.Excel.Common;
using Xunit;

namespace ToolKitHMI.Tests.Services
{
    /// <summary>
    /// ExcelFileGuard 单元测试（P0-7 修复）。
    /// 验证 10MB 上限守卫：正常文件通过 / 超限抛业务异常（含上下文）/ 参数校验 / 自定义上限。
    /// </summary>
    public class ExcelFileGuardTests : IDisposable
    {
        private readonly string _tempDir;

        public ExcelFileGuardTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "ToolKitHMI_ExcelGuard_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }

        private string CreateTempFile(int bytes)
        {
            var path = Path.Combine(_tempDir, $"file_{bytes}.bin");
            File.WriteAllBytes(path, new byte[bytes]);
            return path;
        }

        [Fact]
        public void ThrowIfTooLarge_SmallFile_Passes()
        {
            var path = CreateTempFile(1024);

            var act = () => ExcelFileGuard.ThrowIfTooLarge(path, context: "测试");
            act.Should().NotThrow();
        }

        [Fact]
        public void ThrowIfTooLarge_ExceedsLimit_ThrowsInvalidOperation_WithContextAndSizes()
        {
            // 3MB 文件 + 1MB 上限：消息应包含上下文与两个可区分的尺寸
            var path = CreateTempFile(3 * 1024 * 1024);

            var act = () => ExcelFileGuard.ThrowIfTooLarge(path, maxBytes: 1024 * 1024, context: "EPRM 信号解析");

            act.Should().Throw<InvalidOperationException>()
                .WithMessage("*EPRM 信号解析*")
                .WithMessage("*3.0 MB*")
                .WithMessage("*1.0 MB*");
        }

        [Fact]
        public void ThrowIfTooLarge_ExceedsDefault10MbLimit_Throws()
        {
            // 生成 10MB + 1 字节的文件，验证默认上限生效
            var path = CreateTempFile((int)ExcelFileGuard.MaxExcelFileBytes + 1);

            var act = () => ExcelFileGuard.ThrowIfTooLarge(path);
            act.Should().Throw<InvalidOperationException>();
        }

        [Fact]
        public void ThrowIfTooLarge_ExactlyAtLimit_Passes()
        {
            var path = CreateTempFile((int)ExcelFileGuard.MaxExcelFileBytes);

            var act = () => ExcelFileGuard.ThrowIfTooLarge(path);
            act.Should().NotThrow();
        }

        [Fact]
        public void ThrowIfTooLarge_FileNotExists_ThrowsFileNotFound()
        {
            var act = () => ExcelFileGuard.ThrowIfTooLarge(Path.Combine(_tempDir, "missing.xlsx"));
            act.Should().Throw<FileNotFoundException>();
        }

        [Fact]
        public void ThrowIfTooLarge_EmptyPath_ThrowsArgument()
        {
            var act = () => ExcelFileGuard.ThrowIfTooLarge("");
            act.Should().Throw<ArgumentException>().WithParameterName("filePath");
        }
    }
}
