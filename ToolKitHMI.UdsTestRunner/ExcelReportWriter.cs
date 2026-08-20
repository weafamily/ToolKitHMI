using ClosedXML.Excel;

namespace ToolKitHMI.UdsTestRunner
{
    /// <summary>
    /// 将测试运行结果写入 Excel 报告（ClosedXML）：
    /// 汇总 / 用例明细 / 覆盖点（AC覆盖或条款覆盖）/ 失败详情 四个工作表。
    /// </summary>
    public static class ExcelReportWriter
    {
        private static readonly XLColor HeaderFill = XLColor.FromArgb(0xFF, 0xD9, 0xE1, 0xF2);
        private static readonly XLColor PassFill = XLColor.FromArgb(0xFF, 0xC6, 0xEF, 0xCE);
        private static readonly XLColor FailFill = XLColor.FromArgb(0xFF, 0xFF, 0xC7, 0xCE);
        private static readonly XLColor GapFill = XLColor.FromArgb(0xFF, 0xE7, 0xE6, 0xE6);
        private static readonly XLColor PassFont = XLColor.FromArgb(0xFF, 0x00, 0x61, 0x00);
        private static readonly XLColor FailFont = XLColor.FromArgb(0xFF, 0x9C, 0x00, 0x06);
        private static readonly XLColor GapFont = XLColor.FromArgb(0xFF, 0x6B, 0x6B, 0x6B);

        public static void Write(
            string reportPath,
            TestRunReport run,
            CoverageReport coverage,
            string title,
            string sheetName,
            string linkLabel,
            string filter,
            string trxPath)
        {
            var counters = run.Counters;
            using var workbook = new XLWorkbook();

            WriteSummarySheet(workbook, counters, coverage, title, sheetName, filter, trxPath);
            WriteDetailSheet(workbook, run, coverage, linkLabel);
            WriteCoverageSheet(workbook, coverage, sheetName);
            WriteFailureSheet(workbook, run);

            workbook.SaveAs(reportPath);
        }

        private static void WriteSummarySheet(
            XLWorkbook workbook,
            RunCounters counters,
            CoverageReport coverage,
            string title,
            string sheetName,
            string filter,
            string trxPath)
        {
            var ws = workbook.Worksheets.Add("汇总");
            var passedRate = counters.Executed > 0
                ? (double)counters.Passed / counters.Executed * 100
                : 0;

            var failedCount = counters.Failed + counters.Error;
            var rows = new (string Key, string Value)[]
            {
                ("报告标题", $"{title} 自动化测试报告"),
                ("生成时间", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")),
                ("测试过滤器", filter),
                ("TRX 来源", trxPath),
                ("用例总数", counters.Total.ToString()),
                ("已执行", counters.Executed.ToString()),
                ("通过", counters.Passed.ToString()),
                ("失败", counters.Failed.ToString()),
                ("错误", counters.Error.ToString()),
                ("未执行", counters.NotExecuted.ToString()),
                ("通过率", $"{passedRate:F2}%"),
                ($"{sheetName}总数", coverage.TotalPointCount.ToString()),
                ($"{sheetName}覆盖通过", coverage.CoveredPassedCount.ToString()),
                ($"{sheetName}覆盖失败", coverage.CoveredFailedCount.ToString()),
                ($"{sheetName}未覆盖（缺口）", coverage.NotCoveredCount.ToString()),
                ($"{sheetName}未覆盖编号", string.Join(", ", coverage.Entries
                    .Where(e => e.Status == CoverageStatus.NotCovered)
                    .Select(e => e.PointId))),
                ("失败用例数", failedCount.ToString())
            };

            for (var i = 0; i < rows.Length; i++)
            {
                ws.Cell(i + 1, 1).Value = rows[i].Key;
                ws.Cell(i + 1, 2).Value = rows[i].Value;
                ws.Cell(i + 1, 1).Style.Font.Bold = true;
            }

            ws.Cell(1, 1).Style.Font.FontSize = 14;
            ws.Column(1).Width = 22;
            ws.Column(2).Width = 110;
        }

        private static void WriteDetailSheet(XLWorkbook workbook, TestRunReport run, CoverageReport coverage, string linkLabel)
        {
            var ws = workbook.Worksheets.Add("用例明细");
            var headers = new[] { "序号", "用例名", "所属类", "结果", "耗时(ms)", linkLabel, "错误信息" };
            WriteHeader(ws, headers);

            var row = 2;
            foreach (var result in run.Results)
            {
                var links = coverage.TestPointLinks.TryGetValue(result.Name, out var value)
                    ? value
                    : Array.Empty<string>();

                ws.Cell(row, 1).Value = row - 1;
                ws.Cell(row, 2).Value = result.Name;
                ws.Cell(row, 3).Value = result.ClassName;
                ws.Cell(row, 4).Value = ToChinese(result.Outcome);
                ws.Cell(row, 5).Value = Math.Round(result.DurationMs, 1);
                ws.Cell(row, 6).Value = string.Join(", ", links);
                ws.Cell(row, 7).Value = result.ErrorMessage ?? string.Empty;

                StyleOutcomeCell(ws.Cell(row, 4), result.Outcome);
                row++;
            }

            ws.Column(2).Width = 95;
            ws.Column(3).Width = 45;
            ws.Column(4).Width = 10;
            ws.Column(5).Width = 12;
            ws.Column(6).Width = 22;
            ws.Column(7).Width = 60;
            ws.SheetView.FreezeRows(1);
            ws.RangeUsed()?.SetAutoFilter();
        }

        private static void WriteCoverageSheet(XLWorkbook workbook, CoverageReport coverage, string sheetName)
        {
            var ws = workbook.Worksheets.Add(sheetName);
            var headers = new[] { "编号", "标题", "关联用例", "通过数", "失败数", "覆盖结果" };
            WriteHeader(ws, headers);

            var row = 2;
            foreach (var entry in coverage.Entries)
            {
                ws.Cell(row, 1).Value = entry.PointId;
                ws.Cell(row, 2).Value = entry.Title;
                ws.Cell(row, 3).Value = string.Join("\n", entry.TestNames);
                ws.Cell(row, 4).Value = entry.PassedCount;
                ws.Cell(row, 5).Value = entry.FailedCount;
                ws.Cell(row, 6).Value = ToChinese(entry.Status);

                var statusCell = ws.Cell(row, 6);
                switch (entry.Status)
                {
                    case CoverageStatus.CoveredPassed:
                        statusCell.Style.Fill.BackgroundColor = PassFill;
                        statusCell.Style.Font.FontColor = PassFont;
                        break;
                    case CoverageStatus.CoveredFailed:
                        statusCell.Style.Fill.BackgroundColor = FailFill;
                        statusCell.Style.Font.FontColor = FailFont;
                        break;
                    default:
                        statusCell.Style.Fill.BackgroundColor = GapFill;
                        statusCell.Style.Font.FontColor = GapFont;
                        break;
                }

                ws.Cell(row, 3).Style.Alignment.WrapText = true;
                row++;
            }

            ws.Column(1).Width = 24;
            ws.Column(2).Width = 62;
            ws.Column(3).Width = 95;
            ws.Column(4).Width = 9;
            ws.Column(5).Width = 9;
            ws.Column(6).Width = 11;
            ws.SheetView.FreezeRows(1);
        }

        private static void WriteFailureSheet(XLWorkbook workbook, TestRunReport run)
        {
            var ws = workbook.Worksheets.Add("失败详情");
            var headers = new[] { "用例名", "所属类", "错误信息", "堆栈" };
            WriteHeader(ws, headers);

            var failures = run.Results.Where(r => r.IsFailed).ToList();
            var row = 2;
            if (failures.Count == 0)
            {
                ws.Cell(row, 1).Value = "无失败用例";
                ws.Range(row, 1, row, 4).Merge();
                ws.Cell(row, 1).Style.Fill.BackgroundColor = PassFill;
                ws.Cell(row, 1).Style.Font.FontColor = PassFont;
            }
            else
            {
                foreach (var failed in failures)
                {
                    ws.Cell(row, 1).Value = failed.Name;
                    ws.Cell(row, 2).Value = failed.ClassName;
                    ws.Cell(row, 3).Value = failed.ErrorMessage ?? string.Empty;
                    ws.Cell(row, 4).Value = failed.StackTrace ?? string.Empty;
                    ws.Cell(row, 3).Style.Alignment.WrapText = true;
                    ws.Cell(row, 4).Style.Alignment.WrapText = true;
                    row++;
                }
            }

            ws.Column(1).Width = 70;
            ws.Column(2).Width = 45;
            ws.Column(3).Width = 60;
            ws.Column(4).Width = 80;
            ws.SheetView.FreezeRows(1);
        }

        private static void WriteHeader(IXLWorksheet ws, string[] headers)
        {
            for (var i = 0; i < headers.Length; i++)
            {
                var cell = ws.Cell(1, i + 1);
                cell.Value = headers[i];
                cell.Style.Font.Bold = true;
                cell.Style.Fill.BackgroundColor = HeaderFill;
            }
        }

        private static void StyleOutcomeCell(IXLCell cell, TestOutcome outcome)
        {
            switch (outcome)
            {
                case TestOutcome.Passed:
                    cell.Style.Fill.BackgroundColor = PassFill;
                    cell.Style.Font.FontColor = PassFont;
                    break;
                case TestOutcome.Failed:
                case TestOutcome.Error:
                case TestOutcome.Timeout:
                case TestOutcome.Aborted:
                    cell.Style.Fill.BackgroundColor = FailFill;
                    cell.Style.Font.FontColor = FailFont;
                    break;
            }
        }

        private static string ToChinese(TestOutcome outcome)
        {
            return outcome switch
            {
                TestOutcome.Passed => "通过",
                TestOutcome.Failed => "失败",
                TestOutcome.Error => "错误",
                TestOutcome.NotExecuted => "未执行",
                TestOutcome.Timeout => "超时",
                TestOutcome.Aborted => "中止",
                TestOutcome.Inconclusive => "不确定",
                _ => "未知"
            };
        }

        private static string ToChinese(CoverageStatus status)
        {
            return status switch
            {
                CoverageStatus.CoveredPassed => "覆盖通过",
                CoverageStatus.CoveredFailed => "覆盖失败",
                _ => "未覆盖"
            };
        }
    }
}
