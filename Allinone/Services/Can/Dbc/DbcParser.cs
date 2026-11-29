using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Allinone.Services.Can.Dbc
{
    /// <summary>
    /// DBC 文本解析器。
    /// <para>
    /// 支持本项目所需的 DBC 子集：<c>BO_</c> 帧、<c>SG_</c> 信号、<c>VAL_</c> 值表、
    /// <c>SIG_VALTYPE_</c> 浮点类型；其余段落（<c>CM_</c>/<c>BA_</c>/<c>NS_</c> 等）忽略。
    /// 解析采用“容错跳过”策略：单行语法不合法不影响其它帧，但整个文件没有任何帧时抛
    /// <see cref="DbcFormatException"/>。
    /// </para>
    /// </summary>
    public sealed class DbcParser
    {
        private static readonly Regex FrameRegex = new(
            @"^BO_\s+(?<id>\d+)\s+(?<name>\S+)\s*:\s*(?<dlc>\d+)\s*(?<tx>\S*)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex SignalRegex = new(
            @"^SG_\s+(?<name>[\w.]+)\s*(?<mux>M|m\d+M?)?\s*:\s*" +
            @"(?<start>\d+)\|(?<len>\d+)@(?<order>[01])(?<sign>[+-])\s*" +
            @"\((?<factor>[^,]+),(?<offset>[^)]+)\)\s*" +
            @"\[(?<min>[^|]*)\|(?<max>[^\]]*)\]\s*" +
            @"""(?<unit>[^""]*)""\s*(?<rx>.*)$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex ValRegex = new(
            @"^VAL_\s+(?<id>\d+)\s+(?<sig>[\w.]+)\s+(?<pairs>.*?);",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline);

        private static readonly Regex ValPairRegex = new(
            @"(?<num>-?(?:\d+|0x[0-9A-Fa-f]+))\s+""(?<txt>[^""]*)""",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex ValueTypeRegex = new(
            @"^SIG_VALTYPE_\s+(?<id>\d+)\s+(?<sig>[\w.]+)\s*:\s*(?<type>\d+)\s*;",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private sealed class FrameDraft
        {
            public uint RawId;
            public uint Id;
            public bool IsExtended;
            public string Name = string.Empty;
            public int Dlc;
            public string Transmitter = string.Empty;
            public readonly List<SignalDraft> Signals = new();
        }

        private sealed class SignalDraft
        {
            public string Name = string.Empty;
            public int StartBit;
            public int Length;
            public bool IsLittleEndian;
            public bool IsSigned;
            public double Factor = 1;
            public double Offset;
            public double Minimum;
            public double Maximum;
            public string Unit = string.Empty;
            public string Receivers = string.Empty;
            public bool IsMultiplexer;
            public int? MultiplexerValue;
            public DbcSignalValueType ValueType = DbcSignalValueType.Integer;
            public readonly Dictionary<long, string> ValueTable = new();
        }

        /// <summary>
        /// 解析 DBC 文本。
        /// </summary>
        /// <param name="content">DBC 文件内容</param>
        /// <param name="name">数据库名称（通常为文件名）</param>
        public DbcDatabase Parse(string content, string name)
        {
            if (content == null)
                throw new ArgumentNullException(nameof(content));

            var lines = BuildLogicalLines(content);
            var framesByRawId = new Dictionary<uint, FrameDraft>();
            FrameDraft? currentFrame = null;
            int frameCandidateLines = 0;

            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
                    continue;

                if (line.StartsWith("BO_", StringComparison.Ordinal))
                {
                    frameCandidateLines++;
                    var match = FrameRegex.Match(line);
                    if (!match.Success)
                        continue;

                    if (!uint.TryParse(match.Groups["id"].Value, NumberStyles.None,
                            CultureInfo.InvariantCulture, out uint rawId))
                    {
                        continue;
                    }

                    var (id, isExtended) = NormalizeId(rawId);
                    currentFrame = new FrameDraft
                    {
                        RawId = rawId,
                        Id = id,
                        IsExtended = isExtended,
                        Name = match.Groups["name"].Value,
                        Dlc = ParseInt(match.Groups["dlc"].Value, 8),
                        Transmitter = match.Groups["tx"].Value,
                    };
                    framesByRawId[rawId] = currentFrame;
                    continue;
                }

                if (line.StartsWith("SG_", StringComparison.Ordinal))
                {
                    if (currentFrame == null)
                        continue;

                    var signal = ParseSignal(line);
                    if (signal != null)
                        currentFrame.Signals.Add(signal);
                    continue;
                }

                if (line.StartsWith("VAL_", StringComparison.Ordinal))
                {
                    ApplyValueTable(line, framesByRawId);
                    continue;
                }

                if (line.StartsWith("SIG_VALTYPE_", StringComparison.Ordinal))
                {
                    ApplyValueType(line, framesByRawId);
                }
            }

            if (framesByRawId.Count == 0)
            {
                // 区分“根本不是 DBC”与“有帧定义但解析失败”，便于定位文件损坏或解析器问题
                throw frameCandidateLines == 0
                    ? new DbcFormatException("DBC 中未找到任何 BO_ 帧定义，文件可能不是有效的 DBC。")
                    : new DbcFormatException(
                        $"DBC 中检测到 {frameCandidateLines} 行 BO_ 定义但均无法解析，文件格式可能损坏。");
            }

            var frames = new Dictionary<(uint Id, bool IsExtended), DbcFrame>(framesByRawId.Count);
            foreach (var draft in framesByRawId.Values)
            {
                var signals = new List<DbcSignal>(draft.Signals.Count);
                foreach (var signalDraft in draft.Signals)
                {
                    signals.Add(new DbcSignal(
                        signalDraft.Name,
                        signalDraft.StartBit,
                        signalDraft.Length,
                        signalDraft.IsLittleEndian,
                        signalDraft.IsSigned,
                        signalDraft.Factor,
                        signalDraft.Offset,
                        signalDraft.Minimum,
                        signalDraft.Maximum,
                        signalDraft.Unit,
                        signalDraft.Receivers,
                        signalDraft.IsMultiplexer,
                        signalDraft.MultiplexerValue,
                        signalDraft.ValueType,
                        signalDraft.ValueTable.Count == 0 ? null : signalDraft.ValueTable));
                }

                var frame = new DbcFrame(
                    draft.Id,
                    draft.IsExtended,
                    draft.Name,
                    draft.Dlc,
                    draft.Transmitter,
                    signals);

                // 同一 ID 重复定义时以文件后出现的为准（与主流 DBC 工具一致）
                frames[(draft.Id, draft.IsExtended)] = frame;
            }

            return new DbcDatabase(name, frames);
        }

        /// <summary>
        /// 把跨行的 VAL_/CM_ 等段落合并为逻辑行（以分号结束）。
        /// <para>
        /// NS_ 段是符号清单（每行一个名称、不含分号），必须整段原样通过：
        /// 否则清单中的裸 <c>CM_</c> 会被误判为多行语句起点，吞掉后续全部 BO_/SG_ 定义。
        /// </para>
        /// </summary>
        private static List<string> BuildLogicalLines(string content)
        {
            var rawLines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var result = new List<string>(rawLines.Length);
            bool inNameSection = false;

            for (int i = 0; i < rawLines.Length; i++)
            {
                string line = rawLines[i];
                string trimmed = line.TrimStart();

                if (trimmed.Length == 0)
                {
                    result.Add(line);
                    continue;
                }

                // 进入 NS_ 名称清单：清单项不是语句，不能参与跨行合并
                if (!inNameSection && IsKeyword(trimmed, "NS_"))
                {
                    inNameSection = true;
                    result.Add(line);
                    continue;
                }

                if (inNameSection)
                {
                    // 标准 DBC 以 BS_: 结束清单；兼容缺失 BS_ 的文件：遇到真正的语句即结束
                    if (IsKeyword(trimmed, "BS_") || IsKeyword(trimmed, "BU_")
                        || IsStatementStart(trimmed, "BO_") || IsStatementStart(trimmed, "SG_")
                        || IsStatementStart(trimmed, "VAL_") || IsStatementStart(trimmed, "CM_"))
                    {
                        inNameSection = false;
                    }
                    else
                    {
                        result.Add(line);   // 清单项原样通过，不参与合并
                        continue;
                    }
                }

                if (IsStatementStart(trimmed, "CM_") || IsStatementStart(trimmed, "VAL_"))
                {
                    if (TryMergeStatement(rawLines, i, out string statement, out int lastLine))
                    {
                        result.Add(statement);
                        i = lastLine;
                    }
                    else
                    {
                        result.Add(line);   // 未闭合或跨入新语句：放弃合并，避免吞行
                    }
                    continue;
                }

                result.Add(line);
            }

            return result;
        }

        /// <summary>
        /// 关键字判定：关键字后必须是空白或冒号，
        /// 排除 NS_ 清单中 <c>NS_DESC_</c>、<c>BU_SG_REL_</c>、<c>SG_MUL_VAL_</c> 等前缀相同项。
        /// </summary>
        private static bool IsKeyword(string trimmed, string keyword)
            => trimmed.StartsWith(keyword, StringComparison.Ordinal)
               && trimmed.Length > keyword.Length
               && (char.IsWhiteSpace(trimmed[keyword.Length]) || trimmed[keyword.Length] == ':');

        /// <summary>语句起点：关键字后必须是空白（CM_ 后接目标、VAL_ 后接 ID）。</summary>
        private static bool IsStatementStart(string trimmed, string keyword)
            => trimmed.StartsWith(keyword, StringComparison.Ordinal)
               && trimmed.Length > keyword.Length
               && char.IsWhiteSpace(trimmed[keyword.Length]);

        /// <summary>
        /// 从 <paramref name="startLine"/> 起尝试合并一条以分号结束的语句。
        /// 只在确认闭合后提交（<paramref name="lastLine"/> 为末行索引）；
        /// 探测失败时调用方按单行处理，避免异常文件把后续 BO_/SG_ 定义整段吞掉。
        /// </summary>
        private static bool TryMergeStatement(
            IReadOnlyList<string> rawLines, int startLine, out string statement, out int lastLine)
        {
            const int MaxContinuationLines = 512;

            statement = rawLines[startLine];
            lastLine = startLine;

            bool inQuotes = false;
            if (IndexOfUnquotedSemicolon(statement, ref inQuotes) >= 0)
                return true;   // 单行语句，无需合并

            var builder = new StringBuilder(statement);
            int end = startLine;

            for (int scanned = 0; scanned < MaxContinuationLines; scanned++)
            {
                int next = end + 1;
                if (next >= rawLines.Count)
                    return false;

                string nextLine = rawLines[next];
                string nextTrimmed = nextLine.TrimStart();

                // 防御：未闭合语句不得跨入新的顶层定义
                if (IsStatementStart(nextTrimmed, "BO_")
                    || IsStatementStart(nextTrimmed, "SG_")
                    || IsStatementStart(nextTrimmed, "BU_")
                    || IsStatementStart(nextTrimmed, "VAL_")
                    || IsStatementStart(nextTrimmed, "CM_")
                    || IsKeyword(nextTrimmed, "BS_"))
                {
                    return false;
                }

                builder.Append(' ').Append(nextLine);
                end = next;

                if (IndexOfUnquotedSemicolon(nextLine, ref inQuotes) >= 0)
                {
                    statement = builder.ToString();
                    lastLine = end;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 查找引号外的分号；<paramref name="inQuotes"/> 跨行保持状态，
        /// 以便正确处理多行注释中跨行的引号文本（注释里的分号不代表语句结束）。
        /// </summary>
        private static int IndexOfUnquotedSemicolon(string line, ref bool inQuotes)
        {
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"')
                {
                    inQuotes = !inQuotes;
                }
                else if (c == ';' && !inQuotes)
                {
                    return i;
                }
            }
            return -1;
        }

        private static SignalDraft? ParseSignal(string line)
        {
            var match = SignalRegex.Match(line);
            if (!match.Success)
                return null;

            int length = ParseInt(match.Groups["len"].Value, 0);
            if (length <= 0 || length > 64)
                return null;

            var draft = new SignalDraft
            {
                Name = match.Groups["name"].Value,
                StartBit = ParseInt(match.Groups["start"].Value, 0),
                Length = length,
                IsLittleEndian = match.Groups["order"].Value == "1",
                IsSigned = match.Groups["sign"].Value == "-",
                Factor = ParseDouble(match.Groups["factor"].Value, 1),
                Offset = ParseDouble(match.Groups["offset"].Value, 0),
                Minimum = ParseDouble(match.Groups["min"].Value, 0),
                Maximum = ParseDouble(match.Groups["max"].Value, 0),
                Unit = match.Groups["unit"].Value,
                Receivers = match.Groups["rx"].Value.Trim(),
            };

            string mux = match.Groups["mux"].Value;
            if (mux.Length > 0)
            {
                if (mux[0] == 'M')
                {
                    draft.IsMultiplexer = true;
                }
                else
                {
                    // m0 / m0M：前导 m 后为多路复用值，末尾 M 表示同时是选择器
                    string digits = mux.TrimStart('m').TrimEnd('M');
                    if (int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int muxValue))
                        draft.MultiplexerValue = muxValue;
                    draft.IsMultiplexer = mux.EndsWith("M", StringComparison.Ordinal);
                }
            }

            return draft;
        }

        private static void ApplyValueTable(string line, Dictionary<uint, FrameDraft> frames)
        {
            var match = ValRegex.Match(line);
            if (!match.Success)
                return;

            if (!uint.TryParse(match.Groups["id"].Value, NumberStyles.None,
                    CultureInfo.InvariantCulture, out uint rawId))
            {
                return;
            }

            if (!frames.TryGetValue(rawId, out var frame))
                return;

            string signalName = match.Groups["sig"].Value;
            var signal = frame.Signals.Find(s => string.Equals(s.Name, signalName, StringComparison.Ordinal));
            if (signal == null)
                return;

            foreach (Match pair in ValPairRegex.Matches(match.Groups["pairs"].Value))
            {
                if (!TryParseLong(pair.Groups["num"].Value, out long value))
                    continue;

                signal.ValueTable[value] = pair.Groups["txt"].Value;
            }
        }

        private static void ApplyValueType(string line, Dictionary<uint, FrameDraft> frames)
        {
            var match = ValueTypeRegex.Match(line);
            if (!match.Success)
                return;

            if (!uint.TryParse(match.Groups["id"].Value, NumberStyles.None,
                    CultureInfo.InvariantCulture, out uint rawId))
            {
                return;
            }

            if (!frames.TryGetValue(rawId, out var frame))
                return;

            string signalName = match.Groups["sig"].Value;
            var signal = frame.Signals.Find(s => string.Equals(s.Name, signalName, StringComparison.Ordinal));
            if (signal == null)
                return;

            signal.ValueType = match.Groups["type"].Value switch
            {
                "1" => DbcSignalValueType.Float,
                "2" => DbcSignalValueType.Double,
                _ => DbcSignalValueType.Integer,
            };
        }

        /// <summary>
        /// DBC 扩展帧约定：ID 最高位（bit31）置位表示 29 位扩展帧；
        /// 部分工具直接写 29 位数值（&gt; 0x7FF），此处一并归一化。
        /// </summary>
        private static (uint Id, bool IsExtended) NormalizeId(uint rawId)
        {
            if ((rawId & 0x80000000u) != 0)
                return (rawId & 0x1FFFFFFFu, true);

            return rawId > 0x7FFu ? (rawId, true) : (rawId, false);
        }

        private static int ParseInt(string text, int fallback)
            => int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
                ? value
                : fallback;

        private static double ParseDouble(string text, double fallback)
            => double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                ? value
                : fallback;

        private static bool TryParseLong(string text, out long value)
        {
            string trimmed = text.Trim();
            if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                && long.TryParse(trimmed.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
            {
                return true;
            }

            return long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        /// <summary>
        /// 读取 DBC 文本：优先严格 UTF-8，失败后尝试 GB18030（中文注释常见编码），最后退回 Latin-1。
        /// </summary>
        public static string ReadFileText(string filePath)
        {
            byte[] bytes = File.ReadAllBytes(filePath);
            if (bytes.Length == 0)
                return string.Empty;

            try
            {
                return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
            }
            catch (DecoderFallbackException)
            {
                // 非 UTF-8：尝试 GB18030（需要 CodePages 提供程序；不可用时退回 Latin-1）
                try
                {
                    return Encoding.GetEncoding("GB18030").GetString(bytes).TrimStart('\uFEFF');
                }
                catch (ArgumentException)
                {
                    return Encoding.Latin1.GetString(bytes).TrimStart('\uFEFF');
                }
            }
        }
    }
}
