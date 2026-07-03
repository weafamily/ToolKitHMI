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

        /// <inheritdoc/>
        public List<DoutConfigModel> Parse(string source)
        {
            var result = new List<DoutConfigModel>();

            // 定位 c_s_DOUT_CONFIG[...] = { ... } 数组内容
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
    }
}
