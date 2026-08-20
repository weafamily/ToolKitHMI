namespace ToolKitHMI.UdsTestRunner
{
    public enum TestOutcome
    {
        Passed,
        Failed,
        Error,
        NotExecuted,
        Timeout,
        Aborted,
        Inconclusive,
        Unknown
    }

    /// <summary>单条用例结果（对应 TRX 中一个 UnitTestResult）。</summary>
    public sealed record TestCaseResult(
        string Name,
        string ClassName,
        TestOutcome Outcome,
        TimeSpan Duration,
        string? ErrorMessage,
        string? StackTrace)
    {
        public double DurationMs => Duration.TotalMilliseconds;

        public bool IsFailed => Outcome is TestOutcome.Failed or TestOutcome.Error
            or TestOutcome.Timeout or TestOutcome.Aborted;
    }

    public sealed record RunCounters(int Total, int Executed, int Passed, int Failed, int Error, int NotExecuted);

    /// <summary>一次测试运行的完整解析结果。</summary>
    public sealed class TestRunReport
    {
        public required string TrxPath { get; init; }

        public required RunCounters Counters { get; init; }

        public required IReadOnlyList<TestCaseResult> Results { get; init; }
    }
}
