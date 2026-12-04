using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClosedXML.Excel;
using FluentAssertions;
using UdsComplianceReport;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>ISO 14229 阶段 3 合规报告（TRX 归并 + Excel 输出）测试。</summary>
    public class UdsComplianceReportTests
    {
        [Fact]
        public void RealClauseMap_LoadsAndCoversAllLayers()
        {
            ClauseMap map = ClauseMapLoader.Load(LocateClauseMap());

            map.Standard.Should().Be("ISO 14229-1:2020");
            map.Clauses.Should().HaveCount(68);
            map.Clauses.Select(c => c.Id).Should().OnlyHaveUniqueItems();
            map.Clauses.Should().OnlyContain(c => c.Tests.Count > 0);

            map.Clauses.Select(c => c.Layer).Distinct()
                .Should().BeEquivalentTo(
                    new[] { "Application", "NRC", "Timing", "Session", "Security", "Transport" });

            map.Clauses.Should().Contain(c => c.Id == "ISO14229-TP-LEN-01");
            map.Clauses.Should().Contain(c => c.Id == "ISO14229-TIM-078-02");
        }

        [Fact]
        public void Build_MapsPassFailAndNotRun()
        {
            var map = new ClauseMap
            {
                Standard = "test",
                Clauses =
                {
                    Clause("C-PASS", "Pass"),
                    Clause("C-FAIL", "Fail"),
                    Clause("C-MISSING", "Missing"),
                    Clause("C-SKIP", "Skip"),
                    Clause("C-MIXED", "Mixed"),
                },
            };

            var tests = new[]
            {
                new TestCaseResult("All.Tests.Pass", "Passed", TimeSpan.FromMilliseconds(10), null),
                new TestCaseResult("All.Tests.Fail", "Failed", TimeSpan.FromMilliseconds(20), "boom"),
                new TestCaseResult("All.Tests.Skip", "NotExecuted", TimeSpan.Zero, null),
                new TestCaseResult("All.Tests.Mixed.Pass", "Passed", TimeSpan.FromMilliseconds(5), null),
                new TestCaseResult("All.Tests.Mixed.Skip", "NotExecuted", TimeSpan.Zero, null),
                new TestCaseResult("All.Tests.Unmapped", "Passed", TimeSpan.Zero, null),
            };

            ComplianceReport report = ComplianceReportBuilder.Build(map, tests, "sample.trx");

            report.Clauses.Single(c => c.Clause.Id == "C-PASS").Status.Should().Be(ClauseStatus.Pass);
            report.Clauses.Single(c => c.Clause.Id == "C-FAIL").Status.Should().Be(ClauseStatus.Fail);
            report.Clauses.Single(c => c.Clause.Id == "C-MISSING").Status.Should().Be(ClauseStatus.NotRun);
            report.Clauses.Single(c => c.Clause.Id == "C-SKIP").Status.Should().Be(ClauseStatus.NotRun);

            ClauseReport mixed = report.Clauses.Single(c => c.Clause.Id == "C-MIXED");
            mixed.Status.Should().Be(ClauseStatus.Pass);
            mixed.NotRunCount.Should().Be(1);

            ClauseReport failed = report.Clauses.Single(c => c.Clause.Id == "C-FAIL");
            failed.FailureMessage.Should().Contain("All.Tests.Fail").And.Contain("boom");

            report.PassedClauses.Should().Be(2);
            report.FailedClauses.Should().Be(1);
            report.NotRunClauses.Should().Be(2);
            report.UnmappedTests.Should().ContainSingle(t => t.TestName == "All.Tests.Unmapped");
        }

        [Fact]
        public void TrxReader_ParsesOutcomeDurationAndFailureMessage()
        {
            string path = Path.Combine(Path.GetTempPath(), $"uds_{Guid.NewGuid():N}.trx");
            File.WriteAllText(path, """
                <?xml version="1.0" encoding="utf-8"?>
                <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                  <Results>
                    <UnitTestResult testName="Suite.Pass" outcome="Passed" duration="00:00:00.1250000" />
                    <UnitTestResult testName="Suite.Fail" outcome="Failed" duration="00:00:00.2500000">
                      <Output><ErrorInfo><Message>assertion failed</Message></ErrorInfo></Output>
                    </UnitTestResult>
                  </Results>
                </TestRun>
                """);

            try
            {
                IReadOnlyList<TestCaseResult> results = TrxReader.Read(path);

                results.Should().HaveCount(2);
                results[0].TestName.Should().Be("Suite.Pass");
                results[0].Outcome.Should().Be("Passed");
                results[0].Duration.Should().Be(TimeSpan.FromMilliseconds(125));
                results[1].IsFailed.Should().BeTrue();
                results[1].FailureMessage.Should().Be("assertion failed");
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public void Writer_CreatesExpectedWorkbook()
        {
            var map = new ClauseMap
            {
                Standard = "ISO 14229-1:2020",
                Clauses =
                {
                    Clause("ISO14229-C-PASS", "Pass"),
                    Clause("ISO14229-C-FAIL", "Fail"),
                    Clause("ISO14229-C-MISSING", "Missing"),
                },
            };

            var tests = new[]
            {
                new TestCaseResult("Suite.Pass", "Passed", TimeSpan.FromMilliseconds(12), null),
                new TestCaseResult("Suite.Fail", "Failed", TimeSpan.FromMilliseconds(34), "boom"),
            };

            string path = Path.Combine(Path.GetTempPath(), $"uds_report_{Guid.NewGuid():N}.xlsx");
            try
            {
                ComplianceReport report = ComplianceReportBuilder.Build(map, tests, "sample.trx");
                ComplianceReportWriter.Write(report, path);

                using var workbook = new XLWorkbook(path);
                workbook.Worksheets.Select(s => s.Name)
                    .Should().BeEquivalentTo("Summary", "Clauses", "Test Results");

                IXLWorksheet clauses = workbook.Worksheet("Clauses");
                clauses.Cell(1, 1).GetString().Should().Be("条款编号");
                clauses.Cell(2, 1).GetString().Should().Be("ISO14229-C-PASS");
                clauses.Cell(2, 4).GetString().Should().Be("PASS");
                clauses.Cell(3, 4).GetString().Should().Be("FAIL");
                clauses.Cell(4, 4).GetString().Should().Be("NOT RUN");

                IXLWorksheet summary = workbook.Worksheet("Summary");
                summary.Cell(6, 2).GetString().Should().Be("3");
                summary.Cell(7, 2).GetString().Should().Be("1");
                summary.Cell(8, 2).GetString().Should().Be("1");
                summary.Cell(9, 2).GetString().Should().Be("1");
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public void EndToEnd_RealMapAndTrx_ProducesPartialReport()
        {
            string trxPath = Path.Combine(Path.GetTempPath(), $"uds_e2e_{Guid.NewGuid():N}.trx");
            File.WriteAllText(trxPath, """
                <?xml version="1.0" encoding="utf-8"?>
                <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                  <Results>
                    <UnitTestResult testName="All.Tests.UdsIso14229ComplianceTests.EncVector_BuildRequest_MatchesExpected(id: &quot;ISO14229-ENC-0x10-P01&quot;, vector: ...)" outcome="Passed" duration="00:00:00.0100000" />
                    <UnitTestResult testName="All.Tests.UdsIso14229TransportTests.ISO14229_TP_SF_01_Classic7Bytes_SendsSingleFrame" outcome="Passed" duration="00:00:00.0200000" />
                  </Results>
                </TestRun>
                """);

            try
            {
                ClauseMap map = ClauseMapLoader.Load(LocateClauseMap());
                ComplianceReport report = ComplianceReportBuilder.Build(
                    map, TrxReader.Read(trxPath), trxPath);

                report.Clauses.Single(c => c.Clause.Id == "ISO14229-ENC-0x10-P01")
                    .Status.Should().Be(ClauseStatus.Pass);
                report.Clauses.Single(c => c.Clause.Id == "ISO14229-TP-SF-01")
                    .Status.Should().Be(ClauseStatus.Pass);
                report.Clauses.Single(c => c.Clause.Id == "ISO14229-TIM-078-02")
                    .Status.Should().Be(ClauseStatus.NotRun);
                report.PassedClauses.Should().Be(2);
                report.FailedClauses.Should().Be(0);
            }
            finally
            {
                TryDelete(trxPath);
            }
        }

        private static ClauseDefinition Clause(string id, string pattern) => new()
        {
            Id = id,
            Layer = "Test",
            Requirement = id,
            Tests = new List<string> { pattern },
        };

        private static string LocateClauseMap()
        {
            DirectoryInfo? directory = new(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Allinone.sln")))
                directory = directory.Parent;

            directory.Should().NotBeNull("测试需从仓库内运行以定位 docs/can-uds");
            return Path.Combine(directory!.FullName, "docs", "can-uds", "iso14229-clause-map.json");
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (IOException)
            {
                // 临时文件清理失败不影响断言结果
            }
        }
    }
}
