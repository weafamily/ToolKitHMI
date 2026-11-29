namespace UdsComplianceReport;

/// <summary>条款映射文件。</summary>
public sealed class ClauseMap
{
    /// <summary>适用标准。</summary>
    public string Standard { get; set; } = string.Empty;

    /// <summary>映射文件说明。</summary>
    public string? Description { get; set; }

    /// <summary>条款列表。</summary>
    public List<ClauseDefinition> Clauses { get; set; } = new();
}

/// <summary>单条合规条款及其测试匹配规则。</summary>
public sealed class ClauseDefinition
{
    /// <summary>条款编号（如 ISO14229-TIM-078-01）。</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>所属层级（Application / NRC / Timing / Session / Security / Transport）。</summary>
    public string Layer { get; set; } = string.Empty;

    /// <summary>条款要求描述。</summary>
    public string Requirement { get; set; } = string.Empty;

    /// <summary>对 TRX testName 做包含匹配的片段列表。</summary>
    public List<string> Tests { get; set; } = new();
}

/// <summary>TRX 中的单条测试结果。</summary>
public sealed record TestCaseResult(
    string TestName,
    string Outcome,
    TimeSpan Duration,
    string? FailureMessage)
{
    /// <summary>是否为通过。</summary>
    public bool IsPassed => string.Equals(Outcome, "Passed", StringComparison.OrdinalIgnoreCase);

    /// <summary>是否为失败（Error/Timeout/Aborted 等均视为失败）。</summary>
    public bool IsFailed =>
        !IsPassed &&
        !string.Equals(Outcome, "NotExecuted", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(Outcome, "Inconclusive", StringComparison.OrdinalIgnoreCase);
}

/// <summary>条款状态。</summary>
public enum ClauseStatus
{
    /// <summary>全部匹配用例通过。</summary>
    Pass,

    /// <summary>存在失败用例。</summary>
    Fail,

    /// <summary>未匹配到任何用例或仅有未执行用例。</summary>
    NotRun,
}

/// <summary>单条款归并结果。</summary>
public sealed record ClauseReport(
    ClauseDefinition Clause,
    ClauseStatus Status,
    IReadOnlyList<TestCaseResult> MatchedTests,
    int PassedCount,
    int FailedCount,
    int NotRunCount,
    TimeSpan Duration,
    string? FailureMessage);

/// <summary>整份合规报告。</summary>
public sealed record ComplianceReport(
    ClauseMap Map,
    IReadOnlyList<ClauseReport> Clauses,
    IReadOnlyList<TestCaseResult> AllTests,
    IReadOnlyList<TestCaseResult> UnmappedTests,
    DateTimeOffset GeneratedAt,
    string SourceTrxPath)
{
    /// <summary>通过条款数。</summary>
    public int PassedClauses => Clauses.Count(c => c.Status == ClauseStatus.Pass);

    /// <summary>失败条款数。</summary>
    public int FailedClauses => Clauses.Count(c => c.Status == ClauseStatus.Fail);

    /// <summary>未运行条款数。</summary>
    public int NotRunClauses => Clauses.Count(c => c.Status == ClauseStatus.NotRun);
}
