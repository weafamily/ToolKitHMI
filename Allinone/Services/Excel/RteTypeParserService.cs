using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Excel
{
    /// <summary>
    /// Rte_Type.h 头文件解析器实现。
    /// <para><b>解析逻辑：</b></para>
    /// <list type="number">
    /// <item>按行读取头文件（UTF-8 编码）</item>
    /// <item>识别 "typedef struct" 开始 + "} STRUCT_NAME;" 结束的块</item>
    /// <item>提取块内字段定义（类型 + 名称，按分号分隔）</item>
    /// <item>识别 UInt8 Cnt 字段并判定结构体类别（BaseType / StructType）</item>
    /// <item>同时解析 typedef 别名定义（含数组形式），用于递归判定字段类型是否基础类型</item>
    /// </list>
    /// <para><b>分类规则：</b></para>
    /// <list type="bullet">
    /// <item>必须含 UInt8 Cnt 字段</item>
    /// <item>数据字段数 = 1 且字段类型能递归解析到基础类型 → 类别 A（BaseType）</item>
    /// <item>数据字段数 ≥ 2，或单字段类型无法解析到基础类型 → 类别 B（StructType）</item>
    /// <item>无 Cnt 或字段无法解析 → 类别 None</item>
    /// </list>
    /// </summary>
    public sealed class RteTypeParserService : IRteTypeParserService
    {
        private readonly ILogService _log;

        // 字段定义正则：类型 + 可选字段名 + 可选数组下标 + 分号
        // 例：UInt8 Cnt;  /  UInt8 WR_E2LockSts;  /  UFIX16_SP1_BN100 MirDrLY;  /  LEARNSTS_E WE_CPCLearn;
        private static readonly Regex s_fieldRegex = new(
            @"^\s*(?<type>[A-Za-z_][A-Za-z0-9_]*)\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*(?:\[[^\]]*\])?\s*;",
            RegexOptions.Compiled);

        // 结构体结束正则：} STRUCT_NAME;
        private static readonly Regex s_structEndRegex = new(
            @"^\s*\}\s*(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*;",
            RegexOptions.Compiled);

        // typedef 别名正则：typedef TYPE ALIAS; 或 typedef TYPE ALIAS[N];
        // 例：typedef boolean Boolean;  /  typedef uint8 UInt8;  /  typedef UInt8 rt_Array_UInt8_10[10];
        private static readonly Regex s_typedefAliasRegex = new(
            @"^\s*typedef\s+(?<type>[A-Za-z_][A-Za-z0-9_]*)\s+(?<alias>[A-Za-z_][A-Za-z0-9_]*)\s*(?:\[[^\]]*\])?\s*;",
            RegexOptions.Compiled);

        /// <summary>Autosar 基础类型集合（小写不区分大小写匹配）。</summary>
        private static readonly HashSet<string> s_baseTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            "boolean", "Boolean",
            "uint8", "uint16", "uint32", "uint64",
            "sint8", "sint16", "sint32", "sint64",
            "float32", "float64",
            "UInt8", "UInt16", "UInt32", "UInt64",
            "SInt8", "SInt16", "SInt32", "SInt64",
            "Float"
        };

        /// <summary>
        /// P0-11 修复：typedef 别名字典不再作为实例字段——
        /// 服务注册为 Singleton，可变实例状态在并发解析时会相互覆写。
        /// 改为解析方法内的局部变量逐级传递，服务变为线程安全的无状态单例。
        /// </summary>

        public RteTypeParserService(ILogService log)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        /// <inheritdoc/>
        public async Task<Dictionary<string, RteStructInfo>> ParseRteTypeAsync(string filePath, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            var result = new Dictionary<string, RteStructInfo>(StringComparer.OrdinalIgnoreCase);

            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return result;
            }

            try
            {
                // 将同步 IO（File.ReadAllLines）包装到 Task.Run 中，支持取消令牌
                var lines = await Task.Run(() => File.ReadAllLines(filePath, Encoding.UTF8), token);
                // P0-11：typedef 别名字典为本次解析的局部状态（无状态服务，并发安全）
                var typedefs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                ParseLines(lines, result, typedefs);
                _log.Info($"[RteType] 解析完成: {result.Count} 个结构体, {typedefs.Count} 个 typedef 别名");
            }
            catch (Exception ex)
            {
                _log.Error(ex, $"[RteType] 解析失败: {filePath}");
            }

            return result;
        }

        private void ParseLines(string[] lines, Dictionary<string, RteStructInfo> result,
            Dictionary<string, string> typedefs)
        {
            int i = 0;
            while (i < lines.Length)
            {
                var line = lines[i];

                // 识别 typedef struct 起始行
                if (line.TrimStart().StartsWith("typedef struct", StringComparison.Ordinal))
                {
                    var fields = new List<RteFieldInfo>();
                    int structStart = i;

                    // 向后扫描直到 "} STRUCT_NAME;"
                    int j = i + 1;
                    while (j < lines.Length)
                    {
                        var endMatch = s_structEndRegex.Match(lines[j]);
                        if (endMatch.Success)
                        {
                            // 命中结束行
                            var structName = endMatch.Groups["name"].Value;
                            var info = BuildStructInfo(structName, fields, typedefs);
                            if (info != null)
                            {
                                // 同名结构体首次出现优先保留（Rte_Type.h 中可能存在重复声明）
                                if (!result.ContainsKey(structName))
                                {
                                    result[structName] = info;
                                }
                            }
                            i = j + 1;
                            break;
                        }

                        // 尝试匹配字段定义
                        var fieldMatch = s_fieldRegex.Match(lines[j]);
                        if (fieldMatch.Success)
                        {
                            fields.Add(new RteFieldInfo
                            {
                                Type = fieldMatch.Groups["type"].Value,
                                Name = fieldMatch.Groups["name"].Value
                            });
                        }

                        j++;
                    }

                    // 未找到结束行：跳过避免无限循环
                    if (j >= lines.Length)
                    {
                        _log.Warn($"[RteType] 结构体块未闭合（起始行 {structStart + 1}），跳过");
                        i = j;
                    }
                }
                else
                {
                    // 尝试匹配 typedef 别名（非 struct）
                    var aliasMatch = s_typedefAliasRegex.Match(line);
                    if (aliasMatch.Success
                        && !line.TrimStart().StartsWith("typedef struct", StringComparison.Ordinal))
                    {
                        // 数组形式（typedef TYPE ALIAS[N];）不加入字典：
                        // 数组成员无法作为标量 NVM 字段处理，让其递归查找失败 → StructType
                        // 例：typedef UInt8 rt_Array_UInt8_10[10];
                        bool isArray = line.Contains('[', StringComparison.Ordinal);

                        if (!isArray)
                        {
                            var type = aliasMatch.Groups["type"].Value;
                            var alias = aliasMatch.Groups["alias"].Value;
                            // 同名别名首次出现优先保留
                            if (!typedefs.ContainsKey(alias))
                            {
                                typedefs[alias] = type;
                            }
                        }
                    }
                    i++;
                }
            }
        }

        /// <summary>
        /// 构建结构体信息：判定 Cnt 字段、数据字段、类别。
        /// </summary>
        /// <remarks>
        /// 类别判定细节：
        /// <para>- 必须含 UInt8 Cnt 字段</para>
        /// <para>- 数据字段数 = 1 且字段类型能递归解析到基础类型 → BaseType</para>
        /// <para>- 数据字段数 ≥ 2，或单字段类型无法解析到基础类型（如指向 struct） → StructType</para>
        /// </remarks>
        private RteStructInfo? BuildStructInfo(string structName, List<RteFieldInfo> fields,
            Dictionary<string, string> typedefs)
        {
            if (fields.Count == 0) return null;

            var info = new RteStructInfo { Name = structName, HasCnt = false };

            // 识别 Cnt 字段（UInt8 Cnt，不区分大小写）
            foreach (var f in fields)
            {
                if (string.Equals(f.Name, "Cnt", StringComparison.Ordinal)
                    && string.Equals(f.Type, "UInt8", StringComparison.OrdinalIgnoreCase))
                {
                    info.HasCnt = true;
                }
                else
                {
                    info.DataFields.Add(f);
                }
            }

            // 分类：必须有 Cnt
            if (!info.HasCnt)
            {
                info.Category = RteStructCategory.None;
            }
            else if (info.DataFields.Count == 1)
            {
                // 类别 A：Cnt + 单个数据字段
                // 数据字段类型能递归解析到基础类型 → BaseType；否则 → StructType
                info.Category = IsBaseType(info.DataFields[0].Type, typedefs)
                    ? RteStructCategory.BaseType
                    : RteStructCategory.StructType;
            }
            else if (info.DataFields.Count >= 2)
            {
                info.Category = RteStructCategory.StructType; // 类别 B
            }
            else
            {
                // 有 Cnt 但无数据字段：异常
                info.Category = RteStructCategory.None;
            }

            return info;
        }

        /// <summary>
        /// 判断给定类型名是否为基础类型，或可递归解析到基础类型的 typedef 别名。
        /// <para>递归通过 typedef 字典（本次解析的局部状态）链式查找，
        /// 遇到 <see cref="s_baseTypes"/> 中的基础类型时返回 true。</para>
        /// </summary>
        /// <param name="type">类型名（如 UInt8、A2LAMP_STS_E、rt_Array_UInt8_10）。</param>
        /// <param name="typedefs">本次解析的 typedef 别名字典（P0-11：局部状态，非实例字段）</param>
        /// <returns>能解析到基础类型返回 true；指向 struct 或无法解析返回 false。</returns>
        private static bool IsBaseType(string type, Dictionary<string, string> typedefs)
        {
            if (string.IsNullOrWhiteSpace(type)) return false;

            // 直接是基础类型
            if (s_baseTypes.Contains(type)) return true;

            // 递归查找 typedef 别名链，避免无限循环
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string? current = type;
            while (current != null && visited.Add(current))
            {
                if (s_baseTypes.Contains(current)) return true;
                if (!typedefs.TryGetValue(current, out var next)) return false;
                current = next;
            }
            return false;
        }
    }
}
