using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ClosedXML.Excel;
using FluentAssertions;
using Moq;
using ToolKitHMI.Models.ExcelParser;
using ToolKitHMI.Services;
using ToolKitHMI.Services.Excel;
using ToolKitHMI.Tests.TestInfrastructure;
using ToolKitHMI.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace ToolKitHMI.Tests.Services
{
    /// <summary>
    /// 验证 Excel2NvmSignalViewModel 的"按上次导出表顺序重排、新增同组信号追加到最后"逻辑。
    /// 流程：解析真实输入表 → 取配对组子集并反转顺序生成 mock 上次导出表 → 读回 →
    /// 调用私有 ReorderRecords → 断言已有组按 mock 顺序在前、新增组在后且按 GroupName 字母序。
    /// 同时将 mock 文件写到仓库根目录，便于在 App 中手动加载验证。
    /// </summary>
    public class Excel2NvmSignalReorderTests
    {
        private readonly ITestOutputHelper _output;

        private static readonly string InputFilePath = LocateFile("B70KS_Model_SignalList_R.xlsx");

        public Excel2NvmSignalReorderTests(ITestOutputHelper output)
        {
            _output = output;
        }

        private static string LocateFile(string fileName)
        {
            var dir = AppContext.BaseDirectory;
            for (int i = 0; i < 8; i++)
            {
                var p = Path.Combine(dir, fileName);
                if (File.Exists(p)) return p;
                dir = Path.GetFullPath(Path.Combine(dir, ".."));
            }
            return fileName;
        }

        [Fact]
        public async Task Reorder_NewSignalsAppendedAtEnd_InMockOrder()
        {
            // Arrange — 输入表缺失时跳过（避免无输入文件的环境失败）
            if (!File.Exists(InputFilePath))
            {
                _output.WriteLine($"跳过：未找到输入文件 {InputFilePath}");
                return;
            }

            var logMock = new Mock<ILogService>();
            var excelService = new ClosedXmlExcelService(logMock.Object);
            var parser = new EPRMSignalParserService(logMock.Object, excelService);

            // 1. 解析真实输入表
            var records = await parser.ParseEprmSignalsAsync(InputFilePath);
            records.Should().NotBeEmpty("输入表应能解析出信号");

            // 配对组：提取 WRITE_PORT(Output 接口名)/READ_PORT(DataType) —— 模拟"上次导出"应包含的全部行
            var pairedGroups = records
                .Where(r => r.IsPaired)
                .GroupBy(r => r.GroupName, StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    GroupName = g.Key,
                    WritePort = g.FirstOrDefault(r => r.SignalType == SignalType.Output)?.InterfaceName ?? string.Empty,
                    ReadPort = g.FirstOrDefault(r => r.SignalType == SignalType.Input)?.InterfaceName ?? string.Empty,
                    DataType = g.FirstOrDefault(r => r.SignalType == SignalType.Output)?.DataType
                               ?? g.FirstOrDefault(r => r.SignalType == SignalType.Input)?.DataType ?? string.Empty
                })
                .Where(x => !string.IsNullOrEmpty(x.WritePort))
                .ToList();

            // 配对组不足时无法演示"新增追加"，跳过
            if (pairedGroups.Count < 2)
            {
                _output.WriteLine("跳过：配对组数量不足，无法验证新增追加逻辑");
                return;
            }

            _output.WriteLine($"真实配对组总数: {pairedGroups.Count}");

            // 2. 构造 mock 上次导出表：取约一半作为"已有"子集，并反转顺序（明显非字母序），其余作为"新增"
            int subsetCount = Math.Min(pairedGroups.Count - 1, Math.Max(1, pairedGroups.Count / 2));
            var subset = pairedGroups
                .Take(subsetCount)
                .Reverse()
                .Select(x => (x.GroupName, x.WritePort, x.ReadPort, x.DataType))
                .ToList();
            var subsetWritePorts = subset
                .Select(x => x.WritePort)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            int newCount = pairedGroups.Count - subsetCount;

            _output.WriteLine($"Mock 包含(已有)组数: {subset.Count}，新增组数: {newCount}");
            _output.WriteLine("Mock 顺序(已有):");
            foreach (var x in subset)
                _output.WriteLine($"  {x.WritePort}");

            // 3. 写 mock xlsx 到仓库根目录，供手动加载验证
            string repoRoot = Path.GetDirectoryName(InputFilePath)!;
            string mockPath = Path.Combine(repoRoot, "Mock_PreviousExport.xlsx");
            WriteMockExport(mockPath, subset);
            _output.WriteLine($"Mock 文件已生成: {mockPath}");

            // 4. 读取 mock（复用生产代码 SafeReadPreviousWritePortsAsync 的读取路径）
            DataTable dt = await excelService.ReadExcelToDataTableAsync(mockPath, "EPRM");
            var prevWritePorts = new List<string>(dt.Rows.Count);
            foreach (DataRow row in dt.Rows)
                prevWritePorts.Add(row["SWC_E2_WRITE_PORT"]?.ToString()?.Trim() ?? string.Empty);

            // 5. 调用私有 ReorderRecords（生产代码原逻辑）
            var reordered = PrivateMethodInvoker.InvokeStatic<List<SignalRecord>>(
                typeof(Excel2NvmSignalViewModel), "ReorderRecords", records, prevWritePorts)!;

            reordered.Should().NotBeNull();

            // 6. 提取重排后配对组的 WRITE_PORT 顺序
            var reorderedWritePorts = reordered
                .Where(r => r.IsPaired && r.SignalType == SignalType.Output)
                .Select(r => r.InterfaceName)
                .ToList();

            _output.WriteLine("----- 重排后顺序 -----");
            for (int i = 0; i < reorderedWritePorts.Count; i++)
            {
                var wp = reorderedWritePorts[i];
                string tag = subsetWritePorts.Contains(wp) ? "已有" : "★新增";
                _output.WriteLine($"  [{i + 1,2}] {tag}  {wp}");
            }

            // 7. 断言一：前 subsetCount 行 = mock 中已有组，且严格保持 mock 顺序
            var firstN = reorderedWritePorts.Take(subset.Count).ToList();
            firstN.Should().Equal(
                subset.Select(x => x.WritePort),
                (a, b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase),
                "前 N 行应为 mock 中的已有组，并保持 mock 顺序");

            // 8. 断言二：尾部应全部为新增组（不在 mock 中）
            var tail = reorderedWritePorts.Skip(subset.Count).ToList();
            tail.Should().NotBeEmpty("应存在新增组被追加到尾部");
            tail.All(wp => !subsetWritePorts.Contains(wp))
                .Should().BeTrue("尾部应全部为新增组");

            // 9. 断言三：新增组之间按 GroupName 字母序排列
            var tailGroupNames = reordered
                .Where(r => r.IsPaired && r.SignalType == SignalType.Output
                            && !subsetWritePorts.Contains(r.InterfaceName))
                .Select(r => r.GroupName)
                .ToList();
            tailGroupNames.Should().BeInAscendingOrder(StringComparer.OrdinalIgnoreCase,
                "新增组之间应按 GroupName 字母序排列");

            _output.WriteLine("验证通过：已有组按 mock 顺序在前，新增同组信号全部追加到最后（按 GroupName 字母序）。");
        }

        /// <summary>
        /// 用 ClosedXML 生成 mock 上次导出表（EPRM sheet，11 列表头与真实导出一致）。
        /// 仅填充 No / SWC_E2_PORT_DATA_TYPE / SWC_E2_WRITE_PORT / SWC_E2_READ_PORT，其余留空。
        /// </summary>
        private static void WriteMockExport(
            string path,
            IReadOnlyList<(string GroupName, string WritePort, string ReadPort, string DataType)> subset)
        {
            using var wb = new XLWorkbook();
            var ws = wb.AddWorksheet("EPRM");

            string[] headers =
            {
                "No", "SWC_E2_PORT_DATA_TYPE", "SWC_E2_VALUE_MEMBER",
                "SWC_E2_VALUE_MEMBER_DATA_TYPE", "BLOCK", "NV_DATA_TYPE_CALSS",
                "SWC_E2_WRITE_PORT", "SWC_E2_READ_PORT", "NV_DATA_PORT",
                "SWC_E2_INIT_VALUE", "接口初始值备注"
            };
            for (int c = 0; c < headers.Length; c++)
                ws.Cell(1, c + 1).Value = headers[c];

            for (int i = 0; i < subset.Count; i++)
            {
                var item = subset[i];
                int row = i + 2;
                ws.Cell(row, 1).Value = i + 1;
                ws.Cell(row, 2).Value = item.DataType;
                ws.Cell(row, 7).Value = item.WritePort;
                ws.Cell(row, 8).Value = item.ReadPort;
            }

            wb.SaveAs(path);
        }
    }
}
