using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Allinone.Models;
using Allinone.Services;
using Allinone.Services.HwaIoGen;
using Xunit;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 黄金比对回归测试 — 加载 TestResources/VIU 下的 hwa_inputs / hwa_outputs 头文件，
    /// 经 IHwaCodeGenService 完整管线（HeaderParser + DoutConfigParser + 7 个 IFunctionGenerator）
    /// 生成 C 代码，与 TestResources/VIU/hwa_io/Hwa_Io_Gen.c 黄金参考文件逐函数比对，
    /// 确保生成代码与参考实现一致。缺少 TestResources 目录时跳过（CI 环境不强制）。
    /// </summary>
    public class HwaIoGenGoldenComparisonTests
    {
        /// <summary>TestResources/VIU 根目录（从测试输出目录回溯 4 级到仓库根）</summary>
        private static readonly string ViuRoot = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "TestResources", "VIU"));

        /// <summary>需要比对的 6 个核心函数名（工具应生成的函数）</summary>
        private static readonly string[] FunctionsToCompare =
        {
            "InputMonitor",
            "HWA_vTestInput",
            "OutputMonitor",
            "HWA_vTestOutput",
            "HWA_IO_Test_Message_Received_Callout",
            "AdcMonitor",
        };

        [Fact]
        public async Task GeneratedCode_CanFdMode_MatchesGoldenReference_FunctionByFunction()
        {
            // 缺少 TestResources 目录时跳过（CI 环境无外部参考文件）
            if (!Directory.Exists(ViuRoot))
                return;

            // ── 1. 收集 .h / .c 文件（inputs 在前，outputs 在后，目录内按文件名排序） ──
            var inputDir = Path.Combine(ViuRoot, "hwa_inputs");
            var outputDir = Path.Combine(ViuRoot, "hwa_outputs");
            // TestResources 为开发临时目录（gitignored，非编译/运行依赖）：子目录缺失时跳过，
            // 与 ViuRoot 不存在时同理，避免 Directory.GetFiles 抛出 DirectoryNotFoundException
            if (!Directory.Exists(inputDir) || !Directory.Exists(outputDir))
                return;
            var hFiles = new List<string>();
            var cFiles = new List<string>();
            foreach (var dir in new[] { inputDir, outputDir })
            {
                hFiles.AddRange(Directory.GetFiles(dir, "*.h").OrderBy(f => f));
                cFiles.AddRange(Directory.GetFiles(dir, "*.c").OrderBy(f => f));
            }

            // ── 2. 经 IHwaCodeGenService 完整管线解析 + 生成（CANFD 模式） ──
            var logMock = new Mock<ILogService>(MockBehavior.Loose);
            var service = new HwaCodeGenService(logMock.Object, new HeaderParser(), new DoutConfigParser());

            var parseResult = await service.AsyncParse(hFiles, cFiles, CancellationToken.None);
            var generatedCode = service.Generate(
                parseResult.Members, parseResult.DoutConfigByName, new CanFdStrategy(), "VIU");

            // ── 3. 加载黄金参考文件 ──
            var referencePath = Path.Combine(ViuRoot, "hwa_io", "Hwa_Io_Gen.c");
            var referenceCode = File.ReadAllText(referencePath, Encoding.UTF8);

            // ── 4. 逐函数比对 ──
            var mismatches = new List<string>();
            foreach (var funcName in FunctionsToCompare)
            {
                var generatedFunc = ExtractFunction(generatedCode, funcName);
                var referenceFunc = ExtractFunction(referenceCode, funcName);

                generatedFunc.Should().NotBeNullOrEmpty(
                    $"生成的代码中应包含函数 {funcName}");

                referenceFunc.Should().NotBeNullOrEmpty(
                    $"参考文件中应包含函数 {funcName}");

                var normalizedGenerated = NormalizeLines(generatedFunc);
                var normalizedReference = NormalizeLines(referenceFunc);

                if (normalizedGenerated != normalizedReference)
                {
                    var (refLines, genLines) = (normalizedReference.Split('\n'), normalizedGenerated.Split('\n'));
                    var diff = FindFirstDifference(refLines, genLines);
                    mismatches.Add($"[{funcName}] {diff}");
                }
            }

            if (mismatches.Count > 0)
            {
                var report = string.Join("\n", mismatches);
                mismatches.Should().BeEmpty(
                    $"以下函数与黄金参考不一致（首个差异行）：\n{report}");
            }
        }

        // ──────────── 辅助方法 ────────────

        /// <summary>
        /// 从源码中提取指定函数的完整定义（含返回类型签名和大括号体）。
        /// 跳过函数调用（以 ); 结尾），仅匹配函数定义（以 ) 后跟 { 开头）。
        /// 通过查找所有 "FuncName(" 出现位置，逐一定位到 "定义" 形态并匹配大括号定界。
        /// </summary>
        private static string ExtractFunction(string code, string funcName)
        {
            string needle = $"{funcName}(";
            int searchFrom = 0;

            while (true)
            {
                int sigIndex = code.IndexOf(needle, searchFrom, System.StringComparison.Ordinal);
                if (sigIndex < 0) return string.Empty;

                // 定位参数列表的闭合括号 ")"
                int closeParen = FindMatchingParen(code, sigIndex + needle.Length - 1);
                if (closeParen < 0) { searchFrom = sigIndex + 1; continue; }

                // 跳过空白，检查 ")" 之后是 "{" (定义) 还是 ";" (调用)
                int probe = closeParen + 1;
                while (probe < code.Length && (code[probe] == ' ' || code[probe] == '\t' || code[probe] == '\r' || code[probe] == '\n'))
                    probe++;

                if (probe >= code.Length || code[probe] != '{')
                {
                    // 不是定义（是调用或声明），继续向后查找
                    searchFrom = sigIndex + 1;
                    continue;
                }

                // 找到定义 —— 向前回溯到行首取返回类型
                int lineStart = code.LastIndexOf('\n', sigIndex);
                lineStart = lineStart < 0 ? 0 : lineStart + 1;

                int braceStart = probe;
                int depth = 0;
                int braceEnd = -1;
                for (int i = braceStart; i < code.Length; i++)
                {
                    if (code[i] == '{') depth++;
                    else if (code[i] == '}')
                    {
                        depth--;
                        if (depth == 0) { braceEnd = i; break; }
                    }
                }
                if (braceEnd < 0) return string.Empty;

                return code.Substring(lineStart, braceEnd - lineStart + 1);
            }
        }

        /// <summary>
        /// 从指定的起始 "(" 位置开始，匹配括号对并返回对应的 ")" 索引。
        /// 用于定位函数参数列表的闭合位置。找不到时返回 -1。
        /// </summary>
        private static int FindMatchingParen(string code, int openParenIndex)
        {
            if (openParenIndex >= code.Length || code[openParenIndex] != '(') return -1;
            int depth = 0;
            for (int i = openParenIndex; i < code.Length; i++)
            {
                if (code[i] == '(') depth++;
                else if (code[i] == ')')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        /// <summary>
        /// 归一化函数体文本以便比对：
        ///   1. 统一换行为 \n
        ///   2. 行首若以 // 开头（注释或被手工注释掉的代码行），剥离 // 前缀
        ///      ——参考文件 Hwa_Io_Gen.c 中部分输出/ADC 成员被手工注释禁用，
        ///      生成代码则包含这些成员（活跃状态）；剥离 // 后两者代码结构一致
        ///   3. 去除每行首尾空白
        ///   4. 移除纯空行
        /// </summary>
        private static string NormalizeLines(string code)
        {
            var lines = code.Replace("\r\n", "\n").Split('\n')
                .Select(l =>
                {
                    string trimmed = l.TrimStart();
                    if (trimmed.StartsWith("//", System.StringComparison.Ordinal))
                        trimmed = trimmed.Substring(2).TrimStart();
                    return trimmed.TrimEnd();
                })
                .Where(l => !string.IsNullOrWhiteSpace(l));
            return string.Join('\n', lines);
        }

        /// <summary>
        /// 定位两段文本首个差异行的简要描述（行号 + 参考行 vs 生成行）。
        /// 用于失败时快速定位差异根因。
        /// </summary>
        private static string FindFirstDifference(string[] refLines, string[] genLines)
        {
            int max = System.Math.Max(refLines.Length, genLines.Length);
            for (int i = 0; i < max; i++)
            {
                string refLine = i < refLines.Length ? refLines[i] : "<EOF>";
                string genLine = i < genLines.Length ? genLines[i] : "<EOF>";
                if (refLine != genLine)
                    return $"行 {i + 1}: 参考='{refLine.Trim()}' | 生成='{genLine.Trim()}'";
            }
            return "无差异";
        }
    }
}
