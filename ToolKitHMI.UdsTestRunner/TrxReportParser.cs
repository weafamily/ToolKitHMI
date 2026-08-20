using System.Xml.Linq;

namespace ToolKitHMI.UdsTestRunner
{
    /// <summary>解析 Visual Studio TRX（xunit trx logger 输出）。</summary>
    public static class TrxReportParser
    {
        private static readonly XNamespace Ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

        public static TestRunReport Parse(string trxPath)
        {
            if (!File.Exists(trxPath))
            {
                throw new FileNotFoundException("TRX 文件不存在", trxPath);
            }

            var doc = XDocument.Load(trxPath);

            var definitionNames = new Dictionary<string, (string Name, string Class)>();
            foreach (var unitTest in doc.Descendants(Ns + "UnitTest"))
            {
                var id = (string?)unitTest.Attribute("id");
                if (id is null)
                {
                    continue;
                }

                var name = (string?)unitTest.Attribute("name");
                var method = unitTest.Element(Ns + "TestMethod");
                var className = (string?)method?.Attribute("className");
                definitionNames[id] = (name ?? string.Empty, className ?? string.Empty);
            }

            var results = new List<TestCaseResult>();
            foreach (var unitTestResult in doc.Descendants(Ns + "UnitTestResult"))
            {
                var testId = (string?)unitTestResult.Attribute("testId");
                var testName = (string?)unitTestResult.Attribute("testName") ?? string.Empty;
                var outcome = ParseOutcome((string?)unitTestResult.Attribute("outcome"));
                var duration = ParseDuration((string?)unitTestResult.Attribute("duration"));

                var errorInfo = unitTestResult.Element(Ns + "Output")?.Element(Ns + "ErrorInfo");
                var message = (string?)errorInfo?.Element(Ns + "Message");
                var stackTrace = (string?)errorInfo?.Element(Ns + "StackTrace");

                var className = string.Empty;
                if (testId is not null && definitionNames.TryGetValue(testId, out var definition))
                {
                    className = definition.Class;
                    if (string.IsNullOrEmpty(testName))
                    {
                        testName = definition.Name;
                    }
                }

                results.Add(new TestCaseResult(testName, className, outcome, duration, message, stackTrace));
            }

            var counters = ParseCounters(doc);
            return new TestRunReport
            {
                TrxPath = trxPath,
                Counters = counters,
                Results = results
            };
        }

        private static RunCounters ParseCounters(XDocument doc)
        {
            var countersElement = doc.Descendants(Ns + "Counters").FirstOrDefault();
            int Get(string name)
            {
                var value = (string?)countersElement?.Attribute(name);
                return int.TryParse(value, out var parsed) ? parsed : 0;
            }

            return new RunCounters(
                Total: Get("total"),
                Executed: Get("executed"),
                Passed: Get("passed"),
                Failed: Get("failed"),
                Error: Get("error"),
                NotExecuted: Get("notExecuted"));
        }

        private static TestOutcome ParseOutcome(string? value)
        {
            return value switch
            {
                "Passed" => TestOutcome.Passed,
                "Failed" => TestOutcome.Failed,
                "Error" => TestOutcome.Error,
                "NotExecuted" => TestOutcome.NotExecuted,
                "Timeout" => TestOutcome.Timeout,
                "Aborted" => TestOutcome.Aborted,
                "Inconclusive" => TestOutcome.Inconclusive,
                _ => TestOutcome.Unknown
            };
        }

        private static TimeSpan ParseDuration(string? value)
        {
            return TimeSpan.TryParse(value, out var parsed) ? parsed : TimeSpan.Zero;
        }
    }
}
