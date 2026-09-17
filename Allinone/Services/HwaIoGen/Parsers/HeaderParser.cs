using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Allinone.Models;
using Allinone.Services;
using Allinone.Services.Logging.Abstractions;
using Allinone.Models.Hwa;

namespace Allinone.Services.HwaIoGen
{
    /// <summary>
    /// C 头文件解析器实现 — 从 .h 源码中提取 enum 枚举成员。
    /// 支持：typedef enum / enum tag / 匿名 enum、显式值（十六进制/十进制/符号引用/简单表达式）、
    /// 注释剥除（行注释 + 块注释）、条件编译处理（#if 0 / #else / #endif）、
    /// 哨兵成员过滤（NUM_OF_xxx、ADC SLAVE_COUNT）、C 关键字过滤。
    /// </summary>
    public sealed class HeaderParser : IHeaderParser
    {
        private readonly ILogService? _log;

        /// <summary>创建解析器（log 可选：无日志时静默处理，不影响解析功能）。</summary>
        public HeaderParser(ILogService? log = null)
        {
            _log = log;
        }

        // ── C 关键字集合（过滤误匹配的 typedef 名称等） ──
        private static readonly HashSet<string> _cKeywords = new(StringComparer.Ordinal)
        {
            "auto","break","case","char","const","continue","default","do","double",
            "else","enum","extern","float","for","goto","if","inline","int","long",
            "register","restrict","return","short","signed","sizeof","static","struct",
            "switch","typedef","union","unsigned","void","volatile","while","NULL",
            "true","false","bool","uint8_t","uint16_t","uint32_t","uint64_t",
            "int8_t","int16_t","int32_t","int64_t","size_t"
        };

        private static bool IsCKeyword(string name) => _cKeywords.Contains(name);

        // ── IHeaderParser 接口实现 ──

        // 用于从 OUTPUTS_DEFINE(...) 中提取第一个参数（成员名）
        private static readonly Regex _outputsDefineMemberRegex = new(
            @"OUTPUTS_DEFINE\s*\(\s*([A-Za-z_][A-Za-z_0-9]*)",
            RegexOptions.Compiled);

        /// <inheritdoc/>
        public List<EnumMemberModel> ParseEnums(string source, string targetEnumName, MemberCategory category, int startIndex, HeaderMacroTable? macroContext = null)
        {
            // 0. X-Macro 宏展开预处理：还原对象宏/函数宏 token 为真实成员名序列。
            //    必须在剥注释与移除 #define 行之前执行——宏定义（SLAVE1_DIGITAL_INPUT_TABLE
            //    等）来自独立的 hwa_YTM32Config*.h，宏上下文由调用方传入。
            if (macroContext != null && !macroContext.IsEmpty)
                source = macroContext.Expand(source);

            // 1. 展开 OUTPUTS_TABLE 宏占位符（在枚举定义中替换为实际成员名列表）
            source = ExpandOutputTablePlaceholder(source);

            // 2. 去掉行注释 // ... 和块注释 /* ... */
            source = Regex.Replace(source, @"//[^\n]*", " ");
            source = Regex.Replace(source, @"/\*.*?\*/", " ", RegexOptions.Singleline);

            // 2. 处理条件编译指令
            //    #if 0 ... #else <keep> #endif → 保留 #else 到 #endif 之间的内容
            source = Regex.Replace(source, @"#[ \t]*if\s+0\b.*?#[ \t]*else\b", " ", RegexOptions.Singleline);
            //    移除剩余的 #if 0 ... #endif 块（不含 #else 的情况）
            source = Regex.Replace(source, @"#[ \t]*if\s+0\b.*?#[ \t]*endif", " ", RegexOptions.Singleline);
            //    移除所有其它预处理指令行（#if, #endif, #else, #define, #include 等），
            //    这些指令不影响枚举成员解析，移除后可避免 #endif 等被误解析为枚举成员
            source = Regex.Replace(source, @"^[ \t]*#[^\n]*", " ", RegexOptions.Multiline);

            var result = new List<EnumMemberModel>();
            int currentEnumValue = startIndex;  // 运行计数器（自动递增或被显式值跳转）
            var valueMap = new Dictionary<string, int>(StringComparer.Ordinal);  // 成员名 → 值（用于符号引用解析）
            bool hasTarget = !string.IsNullOrWhiteSpace(targetEnumName);
            string target = (targetEnumName ?? string.Empty).Trim();

            // 3. 匹配枚举块
            //    typedef enum [TagName] { ... } TypedefName;
            //    enum [TagName] { ... };
            var enumBlockPattern = new Regex(
                @"(?:typedef\s+)?enum\s*(?<tag>\w+)?\s*\{(?<body>[^}]*)\}\s*(?<alias>\w+)?\s*;",
                RegexOptions.Singleline | RegexOptions.Compiled);

            foreach (Match blockMatch in enumBlockPattern.Matches(source))
            {
                string tag = blockMatch.Groups["tag"].Value.Trim();
                string alias = blockMatch.Groups["alias"].Value.Trim();
                string body = blockMatch.Groups["body"].Value;

                // 类型名优先用 typedef 别名，其次用 tag，都没有则用 anonymous
                string typeName = !string.IsNullOrEmpty(alias) ? alias
                                : !string.IsNullOrEmpty(tag) ? tag
                                : "anonymous";

                // 仅解析目标枚举（如 INPUTS_ENUM），跳过其它枚举块；
                // Legacy 模式（targetEnumName 空）则解析所有枚举
                if (hasTarget &&
                    !string.Equals(typeName, target, StringComparison.OrdinalIgnoreCase))
                    continue;

                // 4. 按逗号拆分成员，逐一解析
                var memberPattern = new Regex(
                    @"(?<name>[A-Za-z_]\w*)\s*(?:=\s*(?<val>[^,\n]+))?",
                    RegexOptions.Compiled);

                foreach (var segment in body.Split(','))
                {
                    string seg = segment.Trim();
                    if (string.IsNullOrWhiteSpace(seg)) continue;

                    var m = memberPattern.Match(seg);
                    if (!m.Success) continue;

                    string memberName = m.Groups["name"].Value.Trim();
                    string explicitVal = m.Groups["val"].Value.Trim();

                    // 过滤掉 C 关键字和全小写 typedef 名称漏进来的情况
                    if (IsCKeyword(memberName)) continue;

                    // 剔除 NUM_OF_xxx 计数结尾标记（如 NUM_OF_INPUTS），它们不是真实输入
                    if (memberName.StartsWith("NUM_OF_", StringComparison.Ordinal))
                        continue;

                    // Adc 类别过滤：剔除 ADC 信号计数哨兵成员。
                    // hwa_inputs_cfg.h 中：
                    //   - AIN_MCU_SLAVE_COUNT_AN  (AN_MCU_ENUM 中的计数哨兵，非真实 ADC 通道)
                    //   - AN_MUX_SLAVE_COUNT      (AN_MUX_ENUM 中的计数哨兵)
                    // 后续真实成员通过 =XXX_SLAVE_COUNT 引用哨兵值作为起点（如
                    //   AIN_R_WIPER_LOW_SPEED_OUT_DIAG_AN = AIN_MCU_SLAVE_COUNT_AN），
                    // 这些引用者是真实 ADC 成员，必须保留。
                    // 因此过滤依据是成员名（"="左边）包含 "SLAVE_COUNT"，而非显式值。
                    if ((category == MemberCategory.AdcMcu || category == MemberCategory.AdcMux)
                        && memberName.Contains("SLAVE_COUNT", StringComparison.Ordinal))
                    {
                        // 哨兵成员仍需记录其值（通常为 0），供后续成员的符号引用解析
                        if (!string.IsNullOrEmpty(explicitVal) && TryParseEnumValue(explicitVal, valueMap, out int sentinelVal))
                            currentEnumValue = sentinelVal;
                        valueMap[memberName] = currentEnumValue;
                        currentEnumValue++;
                        continue;
                    }

                    // 解析显式枚举值：成功则跳转 currentEnumValue，失败则使用当前计数器
                    int memberValue = currentEnumValue;
                    if (!string.IsNullOrEmpty(explicitVal))
                    {
                        if (TryParseEnumValue(explicitVal, valueMap, out int resolvedVal))
                        {
                            // P1-10：负 GlobalIndex 无位打包语义（生成端 arr[-1] / << -1 非法 C 代码）。
                            // 解析层保证"GlobalIndex ≥ 0"不变量：负值告警并回退为自动计数，
                            // 不跳转计数器——生成端消费时无需防御负值。
                            if (resolvedVal < 0)
                            {
                                _log?.Warn($"[HeaderParser] 枚举成员 {memberName} 的显式值 '{explicitVal}' 为负数，" +
                                           $"GlobalIndex 回退为自动计数 {currentEnumValue}（负值无法位打包）");
                            }
                            else
                            {
                                currentEnumValue = resolvedVal;  // 跳转到显式值
                            }
                        }
                        memberValue = currentEnumValue;
                    }

                    result.Add(new EnumMemberModel
                    {
                        EnumTypeName = typeName,
                        MemberName = memberName,
                        ExplicitValue = string.IsNullOrEmpty(explicitVal) ? null : explicitVal,
                        Category = category,
                        GlobalIndex = memberValue,
                        IsSelected = true
                    });

                    // 记录成员值供后续符号引用解析
                    valueMap[memberName] = memberValue;
                    currentEnumValue++;
                }
            }

            return result;
        }

        /// <inheritdoc/>
        public List<(string target, MemberCategory category)> InferTargetsAndCategories(string fileName)
        {
            string fn = (fileName ?? string.Empty).ToUpperInvariant();
            if (fn.Contains("INPUT"))
                return new()
                {
                    ("INPUTS_ENUM", MemberCategory.Input),
                    ("AN_MCU_ENUM", MemberCategory.AdcMcu),
                    ("AN_MUX_ENUM", MemberCategory.AdcMux),
                };
            if (fn.Contains("OUTPUT"))
                return new() { ("OUTPUTS_ENUM", MemberCategory.Output) };
            // 无法识别的文件名返回空列表，调用方自然跳过不解析
            return new();
        }

        /// <inheritdoc/>
        public (string target, MemberCategory category)? InferTargetAndCategory(string fileName)
        {
            var list = InferTargetsAndCategories(fileName);
            return list.Count > 0 ? list[0] : null;
        }

        // ── 私有辅助方法 ──

        /// <summary>
        /// 展开源代码中的 OUTPUTS_TABLE 宏占位符。
        /// 在 "副本" 格式的 .h 文件中，枚举定义使用 OUTPUTS_TABLE 宏：
        ///   typedef enum { OUTPUTS_TABLE, NUM_OF_OUTPUTS } OUTPUTS_ENUM;
        /// 该方法扫描整个源文件中所有 OUTPUTS_DEFINE(X, ...) 调用（排除 #define 声明行），
        /// 提取第一个参数 X（成员名），并**仅在 enum { ... } 块内**将 OUTPUTS_TABLE 替换为逗号分隔的成员名列表。
        /// </summary>
        private static string ExpandOutputTablePlaceholder(string source)
        {
            if (!source.Contains("OUTPUTS_TABLE"))
                return source;

            // 先移除注释，避免注释中的 OUTPUTS_TABLE 被替换后注入换行符破坏枚举解析
            var cleanSource = Regex.Replace(source, @"//[^\n]*", " ");
            cleanSource = Regex.Replace(cleanSource, @"/\*.*?\*/", " ", RegexOptions.Singleline);

            // 扫描全部 OUTPUTS_DEFINE(X, ...) 调用，排除 #define 声明行
            var memberNames = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (Match m in _outputsDefineMemberRegex.Matches(cleanSource))
            {
                // 跳过 #define OUTPUTS_DEFINE(...) 声明行（宏定义本身，不是调用）
                int lineStart = cleanSource.LastIndexOf('\n', m.Index) + 1;
                if (lineStart < cleanSource.Length && cleanSource[lineStart] == '#')
                    continue;

                var name = m.Groups[1].Value;
                if (IsCKeyword(name) || name.StartsWith("NUM_OF_", StringComparison.Ordinal))
                    continue;

                if (seen.Add(name))
                    memberNames.Add(name);
            }

            if (memberNames.Count == 0) return source;

            string replacement = string.Join(",\n", memberNames);

            // 使用 MatchEvaluator 替换，避免 replacement 中的字符被 Regex 替换字符串语法误解释
            // 仅在 enum { ... } 块内替换 OUTPUTS_TABLE
            return Regex.Replace(cleanSource,
                @"(\benum\s*(?:\w+\s*)?\{[^}]*?)OUTPUTS_TABLE\b",
                m => m.Groups[1].Value + replacement,
                RegexOptions.Singleline);
        }

        /// <summary>
        /// 尝试解析 C 枚举显式值表达式，支持以下格式：
        ///   - 十六进制：0x10, 0X1F
        ///   - 十进制：0, 1, 42
        ///   - 符号引用：OTHER_MEMBER（从 valueMap 查找）
        ///   - 简单表达式：SYMBOL + offset, SYMBOL - offset
        /// </summary>
        private static bool TryParseEnumValue(string expr, Dictionary<string, int> valueMap, out int value)
        {
            value = 0;
            expr = expr.Trim();

            // 十六进制：0x10, 0X1F
            if (expr.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                return int.TryParse(expr.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
            }

            // 十进制整数
            if (int.TryParse(expr, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                return true;

            // 符号引用：直接查找
            if (valueMap.TryGetValue(expr, out value))
                return true;

            // 简单表达式：SYMBOL ± offset
            // P2-17：offset 用 TryParse——超长 offset 抛 OverflowException 会中断整个头文件解析
            var m = Regex.Match(expr, @"^(\w+)\s*([+-])\s*(\d+)$");
            if (m.Success && valueMap.TryGetValue(m.Groups[1].Value, out int baseVal)
                && int.TryParse(m.Groups[3].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int offset))
            {
                value = m.Groups[2].Value == "+" ? baseVal + offset : baseVal - offset;
                return true;
            }

            return false;
        }
    }
}
