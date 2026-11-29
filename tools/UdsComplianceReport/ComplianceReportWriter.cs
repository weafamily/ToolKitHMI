using ClosedXML.Excel;

namespace UdsComplianceReport;

/// <summary>把合规报告写入 Excel（Summary / Clauses / Test Results 三张表）。</summary>
public static class ComplianceReportWriter
{
    private static readonly XLColor HeaderColor = XLColor.FromHtml("#1976D2");
    private static readonly XLColor PassColor = XLColor.FromHtml("#C8E6C9");
    private static readonly XLColor FailColor = XLColor.FromHtml("#FFCDD2");
    private static readonly XLColor NotRunColor = XLColor.FromHtml("#FFE0B2");

    /// <summary>写入 Excel 文件，返回输出绝对路径。</summary>
    public static string Write(ComplianceReport report, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("输出路径不能为空", nameof(outputPath));

        string fullPath = Path.GetFullPath(outputPath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        using var workbook = new XLWorkbook();
        WriteSummary(workbook, report);
        WriteClauses(workbook, report);
        WriteTestResults(workbook, report);
        workbook.SaveAs(fullPath);

        return fullPath;
    }

    private static void WriteSummary(XLWorkbook workbook, ComplianceReport report)
    {
        IXLWorksheet sheet = workbook.Worksheets.Add("Summary");
        sheet.Cell(1, 1).Value = "ISO 14229 合规测试报告";
        sheet.Range(1, 1, 1, 3).Merge();
        sheet.Cell(1, 1).Style.Font.Bold = true;
        sheet.Cell(1, 1).Style.Font.FontSize = 16;
        sheet.Cell(1, 1).Style.Font.FontColor = HeaderColor;

        var rows = new (string Key, object Value)[]
        {
            ("标准", report.Map.Standard),
            ("生成时间", report.GeneratedAt.ToString("yyyy-MM-dd HH:mm:ss zzz")),
            ("TRX 文件", report.SourceTrxPath),
            ("条款总数", report.Clauses.Count),
            ("PASS", report.PassedClauses),
            ("FAIL", report.FailedClauses),
            ("NOT RUN", report.NotRunClauses),
            ("通过率", $"{PassRate(report):0.0}%"),
            ("测试结果总数", report.AllTests.Count),
            ("未映射测试数", report.UnmappedTests.Count),
        };

        int row = 3;
        foreach ((string key, object value) in rows)
        {
            sheet.Cell(row, 1).Value = key;
            sheet.Cell(row, 1).Style.Font.Bold = true;
            sheet.Cell(row, 2).Value = value?.ToString() ?? string.Empty;
            row++;
        }

        sheet.Cell(6, 2).Style.Fill.BackgroundColor = PassColor;
        sheet.Cell(7, 2).Style.Fill.BackgroundColor = FailColor;
        sheet.Cell(8, 2).Style.Fill.BackgroundColor = NotRunColor;

        sheet.Column(1).Width = 20;
        sheet.Column(2).Width = 110;
        sheet.Column(2).Style.Alignment.WrapText = true;
    }

    private static void WriteClauses(XLWorkbook workbook, ComplianceReport report)
    {
        IXLWorksheet sheet = workbook.Worksheets.Add("Clauses");
        string[] headers =
        {
            "条款编号", "层级", "要求", "状态", "匹配用例数", "通过", "失败", "未执行",
            "耗时(s)", "失败信息", "测试匹配片段",
        };

        for (int i = 0; i < headers.Length; i++)
        {
            IXLCell cell = sheet.Cell(1, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Fill.BackgroundColor = HeaderColor;
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        }

        int row = 2;
        foreach (ClauseReport clause in report.Clauses)
        {
            sheet.Cell(row, 1).Value = clause.Clause.Id;
            sheet.Cell(row, 2).Value = clause.Clause.Layer;
            sheet.Cell(row, 3).Value = clause.Clause.Requirement;
            sheet.Cell(row, 4).Value = StatusText(clause.Status);
            sheet.Cell(row, 5).Value = clause.MatchedTests.Count;
            sheet.Cell(row, 6).Value = clause.PassedCount;
            sheet.Cell(row, 7).Value = clause.FailedCount;
            sheet.Cell(row, 8).Value = clause.NotRunCount;
            sheet.Cell(row, 9).Value = Math.Round(clause.Duration.TotalSeconds, 3);
            sheet.Cell(row, 10).Value = clause.FailureMessage ?? string.Empty;
            sheet.Cell(row, 11).Value = string.Join("; ", clause.Clause.Tests);

            sheet.Cell(row, 4).Style.Fill.BackgroundColor = StatusColor(clause.Status);
            sheet.Cell(row, 4).Style.Font.Bold = true;
            sheet.Cell(row, 10).Style.Alignment.WrapText = true;
            row++;
        }

        int lastRow = Math.Max(1, row - 1);
        sheet.Range(1, 1, lastRow, headers.Length).SetAutoFilter();
        sheet.SheetView.FreezeRows(1);
        sheet.Column(1).Width = 30;
        sheet.Column(2).Width = 12;
        sheet.Column(3).Width = 48;
        sheet.Column(4).Width = 11;
        sheet.Column(5).Width = 11;
        sheet.Column(6).Width = 8;
        sheet.Column(7).Width = 8;
        sheet.Column(8).Width = 9;
        sheet.Column(9).Width = 10;
        sheet.Column(10).Width = 70;
        sheet.Column(11).Width = 42;
        sheet.Column(3).Style.Alignment.WrapText = true;
        sheet.Column(11).Style.Alignment.WrapText = true;
    }

    private static void WriteTestResults(XLWorkbook workbook, ComplianceReport report)
    {
        IXLWorksheet sheet = workbook.Worksheets.Add("Test Results");
        string[] headers = { "测试名称", "结果", "耗时(s)", "失败信息" };

        for (int i = 0; i < headers.Length; i++)
        {
            IXLCell cell = sheet.Cell(1, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Fill.BackgroundColor = HeaderColor;
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        }

        int row = 2;
        foreach (TestCaseResult result in report.AllTests)
        {
            sheet.Cell(row, 1).Value = result.TestName;
            sheet.Cell(row, 2).Value = result.Outcome;
            sheet.Cell(row, 3).Value = Math.Round(result.Duration.TotalSeconds, 3);
            sheet.Cell(row, 4).Value = result.FailureMessage ?? string.Empty;

            if (result.IsPassed)
                sheet.Cell(row, 2).Style.Fill.BackgroundColor = PassColor;
            else if (result.IsFailed)
                sheet.Cell(row, 2).Style.Fill.BackgroundColor = FailColor;
            else
                sheet.Cell(row, 2).Style.Fill.BackgroundColor = NotRunColor;

            sheet.Cell(row, 4).Style.Alignment.WrapText = true;
            row++;
        }

        int lastRow = Math.Max(1, row - 1);
        sheet.Range(1, 1, lastRow, headers.Length).SetAutoFilter();
        sheet.SheetView.FreezeRows(1);
        sheet.Column(1).Width = 95;
        sheet.Column(2).Width = 14;
        sheet.Column(3).Width = 10;
        sheet.Column(4).Width = 80;
    }

    private static double PassRate(ComplianceReport report)
    {
        int executed = report.PassedClauses + report.FailedClauses;
        return executed == 0 ? 0 : report.PassedClauses * 100.0 / executed;
    }

    private static string StatusText(ClauseStatus status) => status switch
    {
        ClauseStatus.Pass => "PASS",
        ClauseStatus.Fail => "FAIL",
        _ => "NOT RUN",
    };

    private static XLColor StatusColor(ClauseStatus status) => status switch
    {
        ClauseStatus.Pass => PassColor,
        ClauseStatus.Fail => FailColor,
        _ => NotRunColor,
    };
}
