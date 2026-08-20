namespace ToolKitHMI.UdsTestRunner
{
    /// <summary>控制台摘要输出。</summary>
    public static class ConsoleReporter
    {
        public static void Print(TestRunReport run, CoverageReport coverage, string reportPath, string sheetName)
        {
            var counters = run.Counters;
            var passedRate = counters.Executed > 0
                ? (double)counters.Passed / counters.Executed * 100
                : 0;

            Console.WriteLine();
            Console.WriteLine($"========== 自动化测试摘要（{sheetName}） ==========");
            Console.WriteLine($"用例总数   : {counters.Total}");
            Console.WriteLine($"已执行     : {counters.Executed}");
            Console.WriteLine($"通过       : {counters.Passed}");
            Console.WriteLine($"失败       : {counters.Failed}");
            Console.WriteLine($"错误       : {counters.Error}");
            Console.WriteLine($"未执行     : {counters.NotExecuted}");
            Console.WriteLine($"通过率     : {passedRate:F1}%");
            Console.WriteLine($"{sheetName}  : {coverage.TotalPointCount} 个（覆盖通过 {coverage.CoveredPassedCount}，"
                + $"覆盖失败 {coverage.CoveredFailedCount}，未覆盖 {coverage.NotCoveredCount}）");

            var notCovered = coverage.Entries
                .Where(e => e.Status == CoverageStatus.NotCovered)
                .Select(e => e.PointId)
                .ToList();
            if (notCovered.Count > 0)
            {
                Console.WriteLine($"未覆盖     : {string.Join(", ", notCovered)}");
            }

            var failedTests = run.Results.Where(r => r.IsFailed).ToList();
            if (failedTests.Count > 0)
            {
                Console.WriteLine("失败用例   :");
                foreach (var failed in failedTests)
                {
                    Console.WriteLine($"  - {failed.Name}");
                    if (!string.IsNullOrEmpty(failed.ErrorMessage))
                    {
                        Console.WriteLine($"      {failed.ErrorMessage}");
                    }
                }
            }

            Console.WriteLine($"Excel 报告 : {reportPath}");
            Console.WriteLine("===============================================");
        }
    }
}
