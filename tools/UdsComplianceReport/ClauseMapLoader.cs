using System.Text.Json;

namespace UdsComplianceReport;

/// <summary>加载并校验条款映射 JSON。</summary>
public static class ClauseMapLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>从文件加载条款映射。</summary>
    /// <exception cref="FileNotFoundException">文件不存在。</exception>
    /// <exception cref="InvalidDataException">JSON 结构或条款内容不合法。</exception>
    public static ClauseMap Load(string path)
    {
        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"条款映射文件不存在: {fullPath}", fullPath);

        ClauseMap? map;
        try
        {
            string json = File.ReadAllText(fullPath, System.Text.Encoding.UTF8);
            map = JsonSerializer.Deserialize<ClauseMap>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"条款映射 JSON 解析失败: {ex.Message}", ex);
        }

        if (map is null)
            throw new InvalidDataException("条款映射内容为空。");

        if (map.Clauses.Count == 0)
            throw new InvalidDataException("条款映射未包含任何条款。");

        var duplicateIds = map.Clauses
            .GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToArray();

        if (duplicateIds.Length > 0)
            throw new InvalidDataException($"条款编号重复: {string.Join(", ", duplicateIds)}");

        for (int i = 0; i < map.Clauses.Count; i++)
        {
            ClauseDefinition clause = map.Clauses[i];
            if (string.IsNullOrWhiteSpace(clause.Id))
                throw new InvalidDataException($"第 {i + 1} 个条款缺少 id。");

            if (clause.Tests.Count == 0 || clause.Tests.All(string.IsNullOrWhiteSpace))
                throw new InvalidDataException($"条款 {clause.Id} 未配置 tests 匹配片段。");
        }

        return map;
    }
}
