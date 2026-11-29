using System.Text;

namespace UdsComplianceReport;

internal static class Program
{
    private const int ExitPass = 0;
    private const int ExitClauseFailed = 1;
    private const int ExitUsage = 2;
    private const int ExitError = 3;

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        if (args.Length != 3)
        {
            Console.Error.WriteLine(
                "用法: UdsComplianceReport <test-results.trx> <iso14229-clause-map.json> <output.xlsx>");
            return ExitUsage;
        }

        string trxPath = args[0];
        string clauseMapPath = args[1];
        string outputPath = args[2];

        try
        {
            ClauseMap map = ClauseMapLoader.Load(clauseMapPath);
            IReadOnlyList<TestCaseResult> tests = TrxReader.Read(trxPath);
            ComplianceReport report = ComplianceReportBuilder.Build(map, tests, trxPath);
            string written = ComplianceReportWriter.Write(report, outputPath);

            Console.WriteLine($"标准: {report.Map.Standard}");
            Console.WriteLine(
                $"条款: {report.Clauses.Count}，PASS {report.PassedClauses}，" +
                $"FAIL {report.FailedClauses}，NOT RUN {report.NotRunClauses}");
            Console.WriteLine($"测试结果: {report.AllTests.Count}，未映射: {report.UnmappedTests.Count}");
            Console.WriteLine($"报告: {written}");

            return report.FailedClauses > 0 ? ExitClauseFailed : ExitPass;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"生成合规报告失败: {ex.Message}");
            return ExitError;
        }
    }
}
