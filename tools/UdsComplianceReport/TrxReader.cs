using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace UdsComplianceReport;

/// <summary>读取 Visual Studio TRX 测试结果。</summary>
public static class TrxReader
{
    private static readonly XNamespace TrxNamespace =
        "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

    /// <summary>读取 TRX 中的全部测试结果。</summary>
    /// <exception cref="FileNotFoundException">文件不存在。</exception>
    /// <exception cref="InvalidDataException">TRX 结构不合法。</exception>
    public static IReadOnlyList<TestCaseResult> Read(string path)
    {
        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"TRX 文件不存在: {fullPath}", fullPath);

        XDocument document;
        try
        {
            document = XDocument.Load(fullPath, LoadOptions.None);
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException($"TRX 文件解析失败: {ex.Message}", ex);
        }

        XElement? results = document.Root?.Element(TrxNamespace + "Results");
        if (results is null)
            throw new InvalidDataException("TRX 缺少 Results 节点。");

        var list = new List<TestCaseResult>();
        foreach (XElement element in results.Elements(TrxNamespace + "UnitTestResult"))
        {
            string? testName = (string?)element.Attribute("testName");
            if (string.IsNullOrWhiteSpace(testName))
                continue;

            string outcome = (string?)element.Attribute("outcome") ?? "Unknown";
            TimeSpan duration = ParseDuration((string?)element.Attribute("duration"));
            string? message = element
                .Element(TrxNamespace + "Output")
                ?.Element(TrxNamespace + "ErrorInfo")
                ?.Element(TrxNamespace + "Message")
                ?.Value;

            list.Add(new TestCaseResult(testName, outcome, duration, NormalizeMessage(message)));
        }

        return list;
    }

    private static TimeSpan ParseDuration(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return TimeSpan.Zero;

        try
        {
            return XmlConvert.ToTimeSpan(value);
        }
        catch (FormatException)
        {
            // 兼容非 ISO 8601 的 "00:00:00.1250000" 写法
            return TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out TimeSpan parsed)
                ? parsed
                : TimeSpan.Zero;
        }
    }

    private static string? NormalizeMessage(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return null;

        string trimmed = message.Trim();
        const int maxLength = 2000;
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength] + "…";
    }
}
