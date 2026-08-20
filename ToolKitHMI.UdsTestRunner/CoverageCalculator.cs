using System.Text.Json;
using System.Text.RegularExpressions;

namespace ToolKitHMI.UdsTestRunner
{
    public enum CoverageStatus
    {
        /// <summary>存在关联用例且全部通过。</summary>
        CoveredPassed,

        /// <summary>存在关联用例但至少一条失败/出错。</summary>
        CoveredFailed,

        /// <summary>没有任何关联用例（测试缺口）。</summary>
        NotCovered
    }

    public sealed record CoverageEntry(
        string PointId,
        string Title,
        IReadOnlyList<string> TestNames,
        int PassedCount,
        int FailedCount,
        CoverageStatus Status);

    public sealed class CoverageReport
    {
        public required IReadOnlyList<CoverageEntry> Entries { get; init; }

        /// <summary>既无编号关联、也未出现在映射表中的用例（辅助/回归用例）。</summary>
        public required IReadOnlyList<TestCaseResult> UnmappedTests { get; init; }

        /// <summary>用例名 → 关联覆盖点编号（用于明细表「关联」列）。</summary>
        public required IReadOnlyDictionary<string, IReadOnlyList<string>> TestPointLinks { get; init; }

        public int TotalPointCount => Entries.Count;

        public int CoveredPassedCount => Entries.Count(e => e.Status == CoverageStatus.CoveredPassed);

        public int CoveredFailedCount => Entries.Count(e => e.Status == CoverageStatus.CoveredFailed);

        public int NotCoveredCount => Entries.Count(e => e.Status == CoverageStatus.NotCovered);
    }

    /// <summary>覆盖点编号匹配策略（不同报告体系使用不同编号约定）。</summary>
    public interface IPointIdMatcher
    {
        /// <summary>从用例名提取该体系下的点编号（无则 null），用于自动关联与「关联」列显示。</summary>
        string? ExtractPointId(string testName, IReadOnlyCollection<string> knownIds);

        /// <summary>判断某用例是否关联某点（编号约定或显式映射子串）。</summary>
        bool Matches(string testName, string pointId, IReadOnlyList<string> mapSubstrings);
    }

    /// <summary>
    /// AC 体系匹配：用例名内嵌 AC 编号（约定：方法名以 ACxx 开头，或 DisplayName 含 AC-xx）。
    /// </summary>
    public sealed class AcPointIdMatcher : IPointIdMatcher
    {
        private static readonly Regex AcNameRegex = new(
            @"(?<![A-Za-z])AC[-_]?0?(\d{1,2})",
            RegexOptions.Compiled);

        public string? ExtractPointId(string testName, IReadOnlyCollection<string> knownIds)
        {
            if (string.IsNullOrEmpty(testName))
            {
                return null;
            }

            var match = AcNameRegex.Match(testName);
            if (!match.Success)
            {
                return null;
            }

            var number = int.Parse(match.Groups[1].Value);
            return $"AC-{number:00}";
        }

        public bool Matches(string testName, string pointId, IReadOnlyList<string> mapSubstrings)
        {
            if (ExtractPointId(testName, Array.Empty<string>()) == pointId)
            {
                return true;
            }

            return mapSubstrings.Count > 0
                && mapSubstrings.Any(s => testName.Contains(s, StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// ISO 14229 体系匹配：编号形如 ISO14229-ENC-0x22-P01。用例名中编号可能以连字符原样出现
    /// （Theory 参数 id: "ISO14229-ENC-0x22-P01"）或以下划线出现（Fact 方法名 ISO14229_TP_SF_01_…），
    /// 因此两侧统一规范化为下划线后做包含匹配。
    /// </summary>
    public sealed class Iso14229PointIdMatcher : IPointIdMatcher
    {
        private static string Canonical(string value) => value.Replace('-', '_');

        public string? ExtractPointId(string testName, IReadOnlyCollection<string> knownIds)
        {
            if (string.IsNullOrEmpty(testName))
            {
                return null;
            }

            var normalized = Canonical(testName);
            foreach (var id in knownIds)
            {
                if (normalized.Contains(Canonical(id), StringComparison.Ordinal))
                {
                    return id;
                }
            }

            return null;
        }

        public bool Matches(string testName, string pointId, IReadOnlyList<string> mapSubstrings)
        {
            var normalized = Canonical(testName);
            if (normalized.Contains(Canonical(pointId), StringComparison.Ordinal))
            {
                return true;
            }

            return mapSubstrings.Count > 0
                && mapSubstrings.Any(s => testName.Contains(s, StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// 覆盖点统计：
    /// 1) 编号约定（IPointIdMatcher）自动关联；
    /// 2) 映射 JSON 中显式声明的「既有用例名子串 → 点」关联；
    /// 3) 规格文档表格（| 编号 | 标题 | …）提供标题（单一事实来源）。
    /// </summary>
    public static class CoverageCalculator
    {
        public static CoverageReport Calculate(
            TestRunReport run,
            string mapPath,
            string specPath,
            IPointIdMatcher matcher)
        {
            var map = LoadMap(mapPath);
            var titles = SpecTitleLoader.Load(specPath, matcher is AcPointIdMatcher ? "AC-" : "ISO14229-");

            // 全部点编号：映射表 ∪ 标题表
            var knownIds = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var id in map.Keys)
            {
                knownIds.Add(id);
            }
            foreach (var id in titles.Keys)
            {
                knownIds.Add(id);
            }

            // 编号约定出现在用例名中的点也纳入（如 AC05_… 或 ISO14229_TP_SF_01_…）
            foreach (var result in run.Results)
            {
                var extracted = matcher.ExtractPointId(result.Name, knownIds);
                if (extracted is not null)
                {
                    knownIds.Add(extracted);
                }
            }

            var matchedTestNames = new HashSet<string>(StringComparer.Ordinal);
            var testPointLinks = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var entries = new List<CoverageEntry>();
            foreach (var pointId in knownIds)
            {
                var substrings = map.TryGetValue(pointId, out var value) ? value : Array.Empty<string>();
                var tests = run.Results
                    .Where(r => matcher.Matches(r.Name, pointId, substrings))
                    .ToList();

                foreach (var test in tests)
                {
                    matchedTestNames.Add(test.Name);
                    if (!testPointLinks.TryGetValue(test.Name, out var links))
                    {
                        links = new List<string>();
                        testPointLinks[test.Name] = links;
                    }
                    if (!links.Contains(pointId))
                    {
                        links.Add(pointId);
                    }
                }

                var passed = tests.Count(t => t.Outcome == TestOutcome.Passed);
                var failed = tests.Count(t => t.IsFailed);
                var status = tests.Count == 0
                    ? CoverageStatus.NotCovered
                    : failed > 0
                        ? CoverageStatus.CoveredFailed
                        : CoverageStatus.CoveredPassed;

                var title = titles.TryGetValue(pointId, out var text) ? text : string.Empty;
                entries.Add(new CoverageEntry(
                    pointId,
                    title,
                    tests.Select(t => t.Name).ToList(),
                    passed,
                    failed,
                    status));
            }

            var unmapped = run.Results
                .Where(r => !matchedTestNames.Contains(r.Name))
                .ToList();

            return new CoverageReport
            {
                Entries = entries,
                UnmappedTests = unmapped,
                TestPointLinks = testPointLinks.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value)
            };
        }

        private static Dictionary<string, string[]> LoadMap(string mapPath)
        {
            if (!File.Exists(mapPath))
            {
                throw new FileNotFoundException("映射文件不存在", mapPath);
            }

            var json = File.ReadAllText(mapPath);
            return JsonSerializer.Deserialize<Dictionary<string, string[]>>(json)
                ?? throw new InvalidOperationException("映射文件格式错误（应为 { \"编号\": [\"用例名子串\", ...] }）");
        }
    }

    /// <summary>从规格文档表格解析点标题（| 编号 | 标题 | … 行，支持 "X-01/02" 多编号合并行）。</summary>
    public static class SpecTitleLoader
    {
        public static Dictionary<string, string> Load(string specPath, string idPrefix)
        {
            var titles = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!File.Exists(specPath))
            {
                return titles;
            }

            foreach (var line in File.ReadLines(specPath))
            {
                var trimmed = line.TrimStart();
                if (!trimmed.StartsWith($"| {idPrefix}", StringComparison.Ordinal))
                {
                    continue;
                }

                var cells = trimmed.Split('|');
                if (cells.Length < 3)
                {
                    continue;
                }

                var idCell = cells[1].Trim();
                var title = cells[2].Trim().Replace("`", string.Empty);
                foreach (var id in ExpandIdCell(idCell))
                {
                    titles[id] = title;
                }
            }

            return titles;
        }

        /// <summary>展开 "ISO14229-TP-SF-01/02" 形式的合并编号为两个独立编号。</summary>
        private static IEnumerable<string> ExpandIdCell(string idCell)
        {
            var segments = idCell.Split('/');
            if (segments.Length == 1)
            {
                yield return idCell;
                yield break;
            }

            // 后续纯数字段继承首段的非数字前缀（如 "ISO14229-TP-SF-" + "02"）
            var prefix = Regex.Replace(segments[0], @"\d+$", string.Empty);
            foreach (var segment in segments)
            {
                yield return Regex.IsMatch(segment, @"^\d+$") ? prefix + segment : segment;
            }
        }
    }
}
