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

        /// <summary>
        /// 验证"已删除信号保留为占位行"：构造含 2 个已删除（虚假）WRITE_PORT 的上次导出表，
        /// 调用 BuildE2PortRowsWithPlaceholders，断言占位行原样保留并位于原位、已有组刷新、新增组追加末尾。
        /// 同时生成 Mock_PreviousExport_WithDeleted.xlsx 供 App 手动验证。
        /// </summary>
        [Fact]
        public async Task Export_DeletedSignalsRetainedAsPlaceholders()
        {
            if (!File.Exists(InputFilePath))
            {
                _output.WriteLine($"跳过：未找到输入文件 {InputFilePath}");
                return;
            }

            var logMock = new Mock<ILogService>();
            var excelService = new ClosedXmlExcelService(logMock.Object);
            var parser = new EPRMSignalParserService(logMock.Object, excelService);

            var records = await parser.ParseEprmSignalsAsync(InputFilePath);

            // 真实配对组
            var paired = records
                .Where(r => r.IsPaired)
                .GroupBy(r => r.GroupName, StringComparer.OrdinalIgnoreCase)
                .Select(g => (
                    GroupName: g.Key,
                    WritePort: g.FirstOrDefault(r => r.SignalType == SignalType.Output)?.InterfaceName ?? string.Empty,
                    ReadPort: g.FirstOrDefault(r => r.SignalType == SignalType.Input)?.InterfaceName ?? string.Empty,
                    DataType: g.FirstOrDefault(r => r.SignalType == SignalType.Output)?.DataType
                              ?? g.FirstOrDefault(r => r.SignalType == SignalType.Input)?.DataType ?? string.Empty))
                .Where(x => !string.IsNullOrEmpty(x.WritePort))
                .ToList();

            if (paired.Count < 4)
            {
                _output.WriteLine("跳过：配对组数量不足");
                return;
            }

            _output.WriteLine($"真实配对组总数: {paired.Count}");

            // 2 个"已删除"的虚假信号（不在当前输入中，应被保留为占位）
            var fakeDeleted = new[]
            {
                (WritePort: "VtOUT_FAKE_DeletedSignal1ToEE_struct",
                 ReadPort: "VtINP_FAKE_DeletedSignal1FromEE_struct",
                 DataType: "FAKE_STRUCT_1", Remark: "已删除占位1"),
                (WritePort: "VtOUT_FAKE_DeletedSignal2ToEE_struct",
                 ReadPort: "VtINP_FAKE_DeletedSignal2FromEE_struct",
                 DataType: "FAKE_STRUCT_2", Remark: "已删除占位2")
            };

            // 取前 3 个真实组并反转，与 2 个虚假占位交错，构造上次导出表顺序
            var realSubset = paired.Take(3).Reverse().ToList();
            var prevRows = new List<Excel2NvmSignalViewModel.PreviousE2Row>
            {
                new() { SwcE2WritePort = realSubset[0].WritePort, SwcE2ReadPort = realSubset[0].ReadPort, SwcE2PortDataType = realSubset[0].DataType },
                new() { SwcE2WritePort = fakeDeleted[0].WritePort, SwcE2ReadPort = fakeDeleted[0].ReadPort, SwcE2PortDataType = fakeDeleted[0].DataType, Remark = fakeDeleted[0].Remark },
                new() { SwcE2WritePort = realSubset[1].WritePort, SwcE2ReadPort = realSubset[1].ReadPort, SwcE2PortDataType = realSubset[1].DataType },
                new() { SwcE2WritePort = fakeDeleted[1].WritePort, SwcE2ReadPort = fakeDeleted[1].ReadPort, SwcE2PortDataType = fakeDeleted[1].DataType, Remark = fakeDeleted[1].Remark },
                new() { SwcE2WritePort = realSubset[2].WritePort, SwcE2ReadPort = realSubset[2].ReadPort, SwcE2PortDataType = realSubset[2].DataType }
            };

            // 生成 mock 文件供 App 手动验证
            string repoRoot = Path.GetDirectoryName(InputFilePath)!;
            string mockPath = Path.Combine(repoRoot, "Mock_PreviousExport_WithDeleted.xlsx");
            WriteMockExportFromPrev(mockPath, prevRows);
            _output.WriteLine($"Mock 文件(含已删除占位)已生成: {mockPath}");

            // 调用合并逻辑
            var rows = Excel2NvmSignalViewModel.BuildE2PortRowsWithPlaceholders(
                records, prevRows, out int placeholderCount, out int newCount);

            _output.WriteLine($"总行数: {rows.Count}, 占位: {placeholderCount}, 新增: {newCount}");
            var realSet = realSubset.Select(x => x.WritePort).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var fakeSet = fakeDeleted.Select(f => f.WritePort).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                string tag = fakeSet.Contains(r.SwcE2WritePort) ? "占位"
                    : realSet.Contains(r.SwcE2WritePort) ? "已有" : "新增";
                _output.WriteLine($"[{i + 1,2}] {tag}  WRITE={r.SwcE2WritePort}  DT={r.SwcE2PortDataType}  Remark={r.Remark}");
            }

            // 断言一：占位数为 2，新增数 = 真实组 - 已在 prev 中的 3 个
            placeholderCount.Should().Be(2);
            newCount.Should().Be(paired.Count - 3);

            // 断言二：前 5 行顺序 = [real0, fake0, real1, fake1, real2]
            rows[0].SwcE2WritePort.Should().Be(realSubset[0].WritePort);
            rows[1].SwcE2WritePort.Should().Be(fakeDeleted[0].WritePort);
            rows[2].SwcE2WritePort.Should().Be(realSubset[1].WritePort);
            rows[3].SwcE2WritePort.Should().Be(fakeDeleted[1].WritePort);
            rows[4].SwcE2WritePort.Should().Be(realSubset[2].WritePort);

            // 断言三：占位行原样保留虚假数据（READ_PORT/DATA_TYPE/Remark）
            var ph1 = rows.First(r => string.Equals(r.SwcE2WritePort, fakeDeleted[0].WritePort, StringComparison.OrdinalIgnoreCase));
            ph1.SwcE2ReadPort.Should().Be(fakeDeleted[0].ReadPort);
            ph1.SwcE2PortDataType.Should().Be(fakeDeleted[0].DataType);
            ph1.Remark.Should().Be(fakeDeleted[0].Remark);

            var ph2 = rows.First(r => string.Equals(r.SwcE2WritePort, fakeDeleted[1].WritePort, StringComparison.OrdinalIgnoreCase));
            ph2.SwcE2ReadPort.Should().Be(fakeDeleted[1].ReadPort);
            ph2.SwcE2PortDataType.Should().Be(fakeDeleted[1].DataType);
            ph2.Remark.Should().Be(fakeDeleted[1].Remark);

            // 断言四：尾部全部为新增组（既不在 realSubset 也不是 fake），数量正确
            var tail = rows.Skip(5).ToList();
            tail.Should().HaveCount(paired.Count - 3);
            tail.All(r => !realSet.Contains(r.SwcE2WritePort) && !fakeSet.Contains(r.SwcE2WritePort))
                .Should().BeTrue("尾部应全部为新增组");

            // 断言五：新增组之间按 GroupName 字母序（WRITE_PORT -> GroupName 映射后校验）
            var writePortToGroup = paired.ToDictionary(x => x.WritePort, x => x.GroupName, StringComparer.OrdinalIgnoreCase);
            var tailGroupNames = tail
                .Select(r => writePortToGroup.TryGetValue(r.SwcE2WritePort, out var gname) ? gname : "")
                .ToList();
            tailGroupNames.Should().BeInAscendingOrder(StringComparer.OrdinalIgnoreCase, "新增组应按 GroupName 字母序");

            _output.WriteLine("验证通过：已删除信号作为占位行保留在原位，已有组刷新，新增组追加到最后。");
        }

        private static void WriteMockExportFromPrev(string path, IReadOnlyList<Excel2NvmSignalViewModel.PreviousE2Row> prevRows)
        {
            using var wb = new XLWorkbook();
            var ws = wb.AddWorksheet("EPRM");
            string[] headers =
            {
                "No", "SWC_E2_PORT_DATA_TYPE", "SWC_E2_VALUE_MEMBER",
                "SWC_E2_VALUE_MEMBER_DATA_TYPE", "BLOCK", "NV_DATA_TYPE_CALSS",
                "SWC_E2_WRITE_PORT", "SWC_E2_READ_PORT", "NV_DATA_PORT",
                "SWC_E2_INIT_VALUE", "Remark"
            };
            for (int c = 0; c < headers.Length; c++)
                ws.Cell(1, c + 1).Value = headers[c];

            for (int i = 0; i < prevRows.Count; i++)
            {
                var p = prevRows[i];
                int row = i + 2;
                ws.Cell(row, 1).Value = i + 1;
                ws.Cell(row, 2).Value = p.SwcE2PortDataType;
                ws.Cell(row, 7).Value = p.SwcE2WritePort;
                ws.Cell(row, 8).Value = p.SwcE2ReadPort;
                ws.Cell(row, 11).Value = p.Remark;
            }
            wb.SaveAs(path);
        }
    }
}
