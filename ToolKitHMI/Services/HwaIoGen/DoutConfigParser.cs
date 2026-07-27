using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using ToolKitHMI.Models;

namespace ToolKitHMI.Services.HwaIoGen
{
    /// <summary>
    /// DOUT 配置解析器实现 — 从 .c 源文件中解析 c_s_DOUT_CONFIG 数组。
    /// 每个条目解析为一个 DoutConfigModel，包含 6 个字段：
    /// outputIndex, outputType, grpName, portName, pinIndex, activeLevel。
    /// 
    /// 支持两种格式：
    ///   1. 硬编码格式：{SO_XXX, MCU_OUT, 0, PORT_xxx, PIN_xxx, H}
    ///   2. OUTPUTS_TABLE 宏格式：通过 OUTPUTS_DEFINE(...) 在 .h 文件中定义
    /// </summary>
    public sealed class DoutConfigParser : IDoutConfigParser
    {
        // 预编译正则：匹配 c_s_DOUT_CONFIG 数组中每个条目的 6 个字段
        // {MEMBER, TYPE, GRPNAME, PORTNAME, PININDEX, ACTIVELEVEL}
        // pinIndex 可能为复合宏（如 PwmConf_PwmChannel_xxx），允许字母+数字+下划线
        private static readonly Regex _entryRegex = new(
            @"\{\s*([A-Za-z_][A-Za-z_0-9]*)\s*,\s*" +        // 1: outputIndex
            @"([A-Za-z_][A-Za-z_0-9]*)\s*,\s*" +               // 2: outputType
            @"([A-Za-z_0-9]+)\s*,\s*" +                         // 3: grpName
            @"([A-Za-z_0-9]+)\s*,\s*" +                         // 4: portName
            @"([A-Za-z_0-9]+)\s*,\s*" +                         // 5: pinIndex
            @"([A-Za-z_0-9]+)\s*}",                             // 6: activeLevel
            RegexOptions.Compiled);

        // 匹配 OUTPUTS_DEFINE 宏调用，6 个参数均为 C 标识符
        private static readonly Regex _outputsDefineRegex = new(
            @"OUTPUTS_DEFINE\s*\(\s*" +
            @"([A-Za-z_][A-Za-z_0-9]*)\s*,\s*" +               // 1: outputIndex
            @"([A-Za-z_][A-Za-z_0-9]*)\s*,\s*" +               // 2: outputType
            @"([A-Za-z_0-9]+)\s*,\s*" +                         // 3: grpName
            @"([A-Za-z_0-9]+)\s*,\s*" +                         // 4: portName
            @"([A-Za-z_0-9]+)\s*,\s*" +                         // 5: pinIndex
            @"([A-Za-z_0-9]+)\s*\)",                             // 6: activeLevel
            RegexOptions.Compiled);

        /// <inheritdoc/>
        public List<DoutConfigModel> Parse(string source, IReadOnlyList<string>? headerSources = null)
        {
            // 先尝试硬编码格式（c_s_DOUT_CONFIG 数组中直接列出条目）
            var result = ParseHardcoded(source);
            if (result.Count > 0) return result;

            // 检测 OUTPUTS_TABLE 宏格式：c_s_DOUT_CONFIG[...] = { OUTPUTS_TABLE };
            if (source.Contains("OUTPUTS_TABLE") && headerSources != null)
            {
                result = ParseOutputsTable(headerSources);
            }

            return result;
        }

        /// <summary>
        /// 解析硬编码格式：c_s_DOUT_CONFIG[NUM_OF_OUTPUTS] = { {MEMBER, TYPE, ...}, ... };
        /// </summary>
        private static List<DoutConfigModel> ParseHardcoded(string source)
        {
            var result = new List<DoutConfigModel>();

            int startIdx = source.IndexOf("c_s_DOUT_CONFIG", StringComparison.Ordinal);
            if (startIdx < 0) return result;
            int braceStart = source.IndexOf('{', startIdx);
            if (braceStart < 0) return result;
            int braceEnd = source.IndexOf("};", braceStart, StringComparison.Ordinal);
            if (braceEnd < 0) return result;
            string arrayContent = source.Substring(braceStart, braceEnd - braceStart);

            foreach (Match m in _entryRegex.Matches(arrayContent))
            {
                result.Add(new DoutConfigModel
                {
                    OutputIndex = m.Groups[1].Value,
                    OutputType  = m.Groups[2].Value,
                    GrpName     = m.Groups[3].Value,
                    PortName    = m.Groups[4].Value,
                    PinIndex    = m.Groups[5].Value,
                    ActiveLevel = m.Groups[6].Value
                });
            }

            return result;
        }

        /// <summary>
        /// 解析 OUTPUTS_TABLE 宏格式：从 .h 文件中提取所有 OUTPUTS_DEFINE(...) 调用并映射为 DoutConfigModel。
        /// OUTPUTS_DEFINE(u8_outputIndex, u8_outputType, u8_grpName, u8_portName, u8_pinIndex, u8_activeLevel)
        /// 在 .h 文件中展开为一系列 OUTPUTS_DEFINE(...) 调用（可能在 #define OUTPUTS_TABLE \ 宏定义中，
        /// 也可能在 #if 0 ... #endif 块内以枚举形式存在）。
        /// </summary>
        private static List<DoutConfigModel> ParseOutputsTable(IReadOnlyList<string> headerSources)
        {
            var result = new List<DoutConfigModel>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var headerSource in headerSources)
            {
                // 移除行注释和块注释，避免注释中的 OUTPUTS_DEFINE 被匹配
                var cleanSource = Regex.Replace(headerSource, @"//[^\n]*", " ");
                cleanSource = Regex.Replace(cleanSource, @"/\*.*?\*/", " ", RegexOptions.Singleline);

                foreach (Match m in _outputsDefineRegex.Matches(cleanSource))
                {
                    // 跳过 #define OUTPUTS_DEFINE(...) 声明行（宏定义本身，不是调用）
                    int lineStart = cleanSource.LastIndexOf('\n', m.Index) + 1;
                    if (lineStart < cleanSource.Length && cleanSource[lineStart] == '#')
                        continue;

                    var outputIndex = m.Groups[1].Value;
                    if (!seen.Add(outputIndex)) continue; // 去重，首次出现为准

                    result.Add(new DoutConfigModel
                    {
                        OutputIndex = outputIndex,
                        OutputType  = m.Groups[2].Value,
                        GrpName     = m.Groups[3].Value,
                        PortName    = m.Groups[4].Value,
                        PinIndex    = m.Groups[5].Value,
                        ActiveLevel = m.Groups[6].Value,
                    });
                }
            }

            return result;
        }
    }
}
