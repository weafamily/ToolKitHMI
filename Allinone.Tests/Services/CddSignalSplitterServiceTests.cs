using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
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
    /// CddSignalSplitterService 测试：验证 #CDD_XXX# 模块提取、按模块归类、未分类信号保留，
    /// 以及取消令牌在解析入口立即生效。
    /// </summary>
    public class CddSignalSplitterServiceTests : IDisposable
    {
        private readonly Mock<ILogService> _logMock = new(MockBehavior.Loose);
        private readonly List<string> _tempFiles = new();

        [Fact]
        public async Task SplitByCddModuleAsync_RemarkContainsCddTag_ExtractsModuleAndType()
        {
            var path = CreateSignalListWorkbook();
            var svc = new CddSignalSplitterService(_logMock.Object);

            var result = await svc.AsyncSplitByCddModule(path);

            // 正向：两个 CDD 模块均被识别，按首次出现顺序稳定排列
            result.ModuleNames.Should().ContainInOrder("CDD_E2", "CDD_BMS");
            result.InputCount.Should().Be(1);
            result.OutputCount.Should().Be(1);

            var input = result.Signals.Find(s => s.SignalType == SignalType.Input);
            input.Should().NotBeNull();
            input!.CddModule.Should().Be("CDD_E2");
            input.SignalName.Should().Be("VtINP_EPRM_RLDoorLockStsFromEE_struct");
            input.DataType.Should().Be("UINT8");
            input.SourceSheet.Should().Be("B70KS");
            input.Remark.Should().Be("#CDD_E2# 需存储");

            var output = result.Signals.Find(s => s.SignalType == SignalType.Output);
            output.Should().NotBeNull();
            output!.CddModule.Should().Be("CDD_BMS");
            output.SignalName.Should().Be("VtOUT_DLK_RLDoorLockStsToEE_struct");
        }

        [Fact]
        public async Task SplitByCddModuleAsync_RemarkWithoutCddTag_KeptAsUnclassified()
        {
            var path = CreateSignalListWorkbook();
            var svc = new CddSignalSplitterService(_logMock.Object);

            var result = await svc.AsyncSplitByCddModule(path);

            // 反向：Remark 无 #CDD_XXX# 标记的信号保留为未分类（不丢失，便于审计）
            result.UnclassifiedCount.Should().Be(1);
            var unclassified = result.Signals.Find(s => string.IsNullOrEmpty(s.CddModule));
            unclassified.Should().NotBeNull();
            unclassified!.SignalName.Should().Be("VtINP_XXX_NoTag_struct");
        }

        [Fact]
        public async Task SplitByCddModuleAsync_PreCancelledToken_ThrowsOperationCanceled()
        {
            var path = CreateSignalListWorkbook();
            var svc = new CddSignalSplitterService(_logMock.Object);
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            var act = async () => await svc.AsyncSplitByCddModule(path, cts.Token);

            await act.Should().ThrowAsync<OperationCanceledException>();
        }

        /// <summary>构造临时 SignalList 工作簿（列头 + 两行数据）。</summary>
        private string CreateSignalListWorkbook()
        {
            var path = Path.Combine(Path.GetTempPath(), $"cdd_split_{Guid.NewGuid():N}.xlsx");
            _tempFiles.Add(path);

            using var wb = new XLWorkbook();
            var ws = wb.AddWorksheet("B70KS");

            // 列头（与真实 SignalList 的列布局一致）
            ws.Cell(1, 1).Value = "No.";
            ws.Cell(1, 2).Value = "INPUT 输入信号";
            ws.Cell(1, 3).Value = "数据类型";
            ws.Cell(1, 4).Value = "Input Remark";
            ws.Cell(1, 5).Value = "OUTPUT 输出信号";
            ws.Cell(1, 6).Value = "Output Remark";

            // 行 2：输入侧 CDD_E2 + 输出侧 CDD_BMS
            ws.Cell(2, 2).Value = "VtINP_EPRM_RLDoorLockStsFromEE_struct";
            ws.Cell(2, 3).Value = "UINT8";
            ws.Cell(2, 4).Value = "#CDD_E2# 需存储";
            ws.Cell(2, 5).Value = "VtOUT_DLK_RLDoorLockStsToEE_struct";
            ws.Cell(2, 6).Value = "#CDD_BMS#";

            // 行 3：无 CDD 标记
            ws.Cell(3, 2).Value = "VtINP_XXX_NoTag_struct";
            ws.Cell(3, 4).Value = "普通备注";

            wb.SaveAs(path);
            return path;
        }

        public void Dispose()
        {
            foreach (var f in _tempFiles)
            {
                try
                {
                    if (File.Exists(f)) File.Delete(f);
                }
                catch (IOException)
                {
                    // 临时文件清理失败不影响测试结果
                }
            }

            GC.SuppressFinalize(this);
        }
    }
}
