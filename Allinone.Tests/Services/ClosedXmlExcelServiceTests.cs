using System;
using System.IO;
using ClosedXML.Excel;
using FluentAssertions;
using Moq;
using Allinone.Services;
using Allinone.Services.Excel;
using Allinone.Services.Excel.Common;
using Xunit;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// ClosedXmlExcelService 文件上限集成测试（P0-7 修复）。
    /// 验证：正常小文件可读取；超过 10MB 的文件在打开流之前被 ExcelFileGuard 拦截。
    /// </summary>
    public class ClosedXmlExcelServiceTests : IDisposable
    {
        private readonly string _tempDir;

        public ClosedXmlExcelServiceTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "Allinone_ExcelSvc_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }

        private ClosedXmlExcelService CreateService() =>
            new(new Mock<ILogService>(MockBehavior.Loose).Object);

        [Fact]
        public void GetSheetNames_SmallValidExcel_ReturnsSheetNames()
        {
            var path = Path.Combine(_tempDir, "ok.xlsx");
            using (var wb = new XLWorkbook())
            {
                wb.AddWorksheet("EPRM");
                wb.AddWorksheet("CFG");
                wb.SaveAs(path);
            }

            var svc = CreateService();
            svc.GetSheetNames(path).Should().Contain("EPRM").And.Contain("CFG");
        }

        [Fact]
        public void GetSheetNames_FileExceeds10Mb_ThrowsGuardException_BeforeParsing()
        {
            // 超限文件（内容为填充字节，非合法 xlsx）——守卫必须在解析前拦截，
            // 抛出带上下文的 InvalidOperationException 而非底层格式异常/OOM
            var path = Path.Combine(_tempDir, "big.xlsx");
            File.WriteAllBytes(path, new byte[ExcelFileGuard.MaxExcelFileBytes + 1]);

            var svc = CreateService();
            var act = () => svc.GetSheetNames(path);

            act.Should().Throw<InvalidOperationException>()
                .WithMessage("*获取 Excel Sheet 名称列表*")
                .WithMessage("*10.0 MB*");
        }

        [Fact]
        public void ReadExcelToDataTable_FileExceeds10Mb_ThrowsGuardException()
        {
            var path = Path.Combine(_tempDir, "big2.xlsx");
            File.WriteAllBytes(path, new byte[ExcelFileGuard.MaxExcelFileBytes + 1]);

            var svc = CreateService();
            var act = () => svc.ReadExcelToDataTable(path, "EPRM");

            act.Should().Throw<InvalidOperationException>()
                .WithMessage("*读取 Excel 到 DataTable*");
        }
    }
}
