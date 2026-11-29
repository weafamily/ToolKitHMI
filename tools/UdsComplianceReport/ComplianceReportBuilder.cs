namespace UdsComplianceReport;

/// <summary>把 TRX 测试结果归并到 ISO 14229 条款。</summary>
public static class ComplianceReportBuilder
{
    /// <summary>构建合规报告。</summary>
    public static ComplianceReport Build(
        ClauseMap map,
        IReadOnlyList<TestCaseResult> testResults,
        string sourceTrxPath,
        DateTimeOffset? generatedAt = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(testResults);

        var matchedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var clauses = new List<ClauseReport>(map.Clauses.Count);

        foreach (ClauseDefinition clause in map.Clauses)
        {
            var matched = new List<TestCaseResult>();
            foreach (TestCaseResult result in testResults)
            {
                if (!clause.Tests.Any(pattern =>
                        result.TestName.Contains(pattern, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                matched.Add(result);
                matchedNames.Add(result.TestName);
            }

            int passed = matched.Count(t => t.IsPassed);
            int failed = matched.Count(t => t.IsFailed);
            int notRun = matched.Count - passed - failed;

            ClauseStatus status =
                failed > 0 ? ClauseStatus.Fail :
                passed > 0 ? ClauseStatus.Pass :
                ClauseStatus.NotRun;

            TestCaseResult? firstFailure = matched.FirstOrDefault(t => t.IsFailed);
            string? failureMessage = firstFailure is null
                ? null
                : $"{firstFailure.TestName}: {firstFailure.FailureMessage ?? firstFailure.Outcome}";

            clauses.Add(new ClauseReport(
                clause,
                status,
                matched,
                passed,
                failed,
                notRun,
                TimeSpan.FromTicks(matched.Sum(t => t.Duration.Ticks)),
                failureMessage));
        }

        var unmapped = testResults
            .Where(t => !matchedNames.Contains(t.TestName))
            .ToArray();

        return new ComplianceReport(
            map,
            clauses,
            testResults,
            unmapped,
            generatedAt ?? DateTimeOffset.Now,
            Path.GetFullPath(sourceTrxPath));
    }
}
