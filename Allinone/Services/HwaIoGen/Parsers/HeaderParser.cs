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

        /// <summary>
        /// 通过 <c>#if … #endif</c> 块内「局部展开器」结构识别本应宏展开的 token（未定义宏的静默降级依据）。
        /// 真实 ECU 头文件中对 X-Macro 占位的块注释常为 GBK 编码、按 UTF-8 读取即成乱码，故不采用注释信号；
        /// 而下方标准 X-Macro 模板为纯 ASCII 结构，可靠识别：
        /// <para><c>#define DI1_DEFINE(a,b,c,d) a</c>（仅透传首实参作展开器），</para>
        /// 其调用 token（如 SLAVE1_DIGITAL_INPUT_TABLE）位于该 <c>#define</c> 与 <c>#undef DI1_DEFINE</c> 之间。
        /// 借用「展开器 + #undef」而非裸 <c>#if</c> 判定，可避免把被条件编译包裹的真实大写成员误判为宏。
        /// </summary>
        private static HashSet<string> ExtractExpanderMacroTokens(string source)
        {
            var tokens = new HashSet<string>(StringComparer.Ordinal);
            // 展开器定义：函数宏且展开体恰为其首形参（透传选择器），如「#define DI1_DEFINE(a,b,c,d) a」
            var defineRegex = new Regex(
                @"#define\s+(?<exp>[A-Za-z_]\w*)\s*\((?<params>[^)]*)\)\s*(?<body>[^\r\n]*)",
                RegexOptions.Compiled);
            var tokenRegex = new Regex(@"(?<![A-Za-z0-9_])(?<t>[A-Z][A-Z0-9_]{1,})(?![A-Za-z0-9_])", RegexOptions.Compiled);

            foreach (Match def in defineRegex.Matches(source))
            {
                var paramNames = def.Groups["params"].Value.Split(',',
                    StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                string body = def.Groups["body"].Value.Trim();
                // 仅识别「展开体 = 首形参」的透传展开器（其余宏定义不构成 X-Macro 展开块）
                if (paramNames.Length == 0 || body.Length == 0 || !string.Equals(body, paramNames[0], StringComparison.Ordinal))
                    continue;

                string expander = def.Groups["exp"].Value;
                int start = def.Index + def.Length;
                // 本展开器对应的 #undef（X-Macro 模板中 token 位于 #define 展开器 与 #undef 之间）。
                // 仅识别「瞬态展开器（define+undef 作用域内）」：若无 #undef，说明这是 OUTPUTS_DEFINE 这类
                // 全局展开器，其函数实参是真实成员（如 SO_XX），不得据此剔除以误伤 OUTPUT 枚举。
                int undefSearch = FindUndefIndex(source, start, expander);
                if (undefSearch < 0) continue;
                int end = undefSearch;

                // 收集「#define 展开器 → #undef」这一临时作用域内的「独立大写标识符」。
                // 仅当整行首个标识符与当前 token 相同（裸调用语句，如 SLAVE1_DIGITAL_INPUT_TABLE）
                // 才认定为「本应宏展开」的宏名；若 token 是函数宏调用实参（如 OUTPUTS_DEFINE(SO_XX…) 的
                // SO_XX），其行首标识符不同（为 OUTPUTS_DEFINE），不收集——避免误删真实成员。
                for (Match t = tokenRegex.Match(source, start, end - start); t.Success; t = t.NextMatch())
                {
                    int lineStart = source.LastIndexOf('\n', t.Index);
                    int lineBegin = lineStart >= 0 ? lineStart + 1 : 0;
                    int lineEnd = source.IndexOf('\n', t.Index);
                    if (lineEnd < 0) lineEnd = source.Length;
                    string line = source.Substring(lineBegin, lineEnd - lineBegin).TrimStart();
                    if (line.StartsWith("#", StringComparison.Ordinal)) continue; // 指令行跳过
                    var leading = Regex.Match(line, @"^[A-Za-z_]\w*");
                    if (leading.Success && leading.Value == t.Groups["t"].Value)
                        tokens.Add(t.Groups["t"].Value);
                }
            }
            return tokens;
        }

        /// <summary>在 source[searchFrom..] 中定位「#undef &lt;expander&gt;」的起始索引，找不到返回 -1。</summary>
        private static int FindUndefIndex(string source, int searchFrom, string expander)
        {
            var matcher = new Regex(@"^[ \t]*#undef\s+" + Regex.Escape(expander) + @"\b", RegexOptions.Multiline);
            var m = matcher.Match(source, searchFrom < source.Length ? searchFrom : source.Length);
            return m.Success ? m.Index : -1;
        }

        /// <inheritdoc/>
        public List<EnumMemberModel> ParseEnums(string source, string targetEnumName, MemberCategory category, int startIndex, HeaderMacroTable? macroContext = null, bool expandOutputPlaceholder = true)
        {
            // 0. 宏展开预处理按类别分流为两条相互独立的路径，语义分别由 input/output 两个开关控制：
            //    - OUTPUT 枚举：仅展开 OUTPUTS_TABLE 占位符（受 output 开关 expandOutputPlaceholder 控制），
            //      不存在对象宏 token，故不执行 ExtractExpanderMacroTokens / Expand；
            //      真实成员（SO_XX）绝不能被降级剔除，因此仅当输出宏展开关闭时把占位 token
            //      OUTPUTS_TABLE（非真实成员）加入剔除集合。
            //    - INPUT/ADC 枚举：还原对象宏/函数宏 token（受 input 开关 macroContext 控制），
            //      并收集「本应展开却被剔除」的降级 token；不处理 OUTPUTS_TABLE 占位。
            bool isOutput = category == MemberCategory.Output;
            var expansionMacros = new HashSet<string>(StringComparer.Ordinal);
            if (isOutput)
            {
                // 输出宏展开关闭时，未展开的 OUTPUTS_TABLE 占位 token 并非真实成员，
                // 走下方降级剔除（L193）避免污染输出成员列表（与 INPUT 宏 token 未定义时降级剔除一致）。
                if (!expandOutputPlaceholder)
                    expansionMacros.Add("OUTPUTS_TABLE");
            }
            else
            {
                expansionMacros = ExtractExpanderMacroTokens(source);
            }

            if (!isOutput && macroContext != null && !macroContext.IsEmpty)
                source = macroContext.Expand(source);

            if (isOutput && expandOutputPlaceholder)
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

                    // 未定义宏的静默降级：跳过「本应宏展开却在展开后仍以宏名残留」的 token
                    // （如 SLAVE1_DIGITAL_INPUT_TABLE，说明宏未在加载文件中定义）。#if 展开器结构已证明
                    // 该 token 是宏调用占位（而非真实成员），故不依赖宏展开开关：宏已定义并成功展开时，
                    // 真实成员名不会是该宏名，此判断不误伤；宏未定义/未加载配置源时直接剔除残留 token。
                    if (expansionMacros.Contains(memberName))
                    {
                        _log?.Warn($"[HeaderParser] 宏 {memberName} 未在加载的文件中找到定义，已忽略其展开 token（可能漏拖配置宏文件）");
                        continue;
                    }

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
