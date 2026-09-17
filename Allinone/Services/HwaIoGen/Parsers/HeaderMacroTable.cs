using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Allinone.Services.HwaIoGen
{
    /// <summary>
    /// C 宏定义上下文 — 收集 C 头文件中的 #define 宏（对象宏与函数宏），
    /// 供 HeaderParser 在解析枚举前做宏展开预处理。
    /// 解决 X-Macro（宏展开枚举）问题：如
    ///   #define DI1_DEFINE(name, type, mux, ch) u8_signalName
    ///   #define SLAVE1_DIGITAL_INPUT_TABLE \ DI1_DEFINE(SI_S1_xx_IN, ...), ...
    /// 在 enum { SLAVE1_DIGITAL_INPUT_TABLE } 中，该 token 需先还原为真实的成员名序列，
    /// 否则会被 HeaderParser 误判为一个字面伪成员，导致索引错位。
    /// 注意：实现为 C 预处理器的受分子集（支持对象宏内联、函数宏实参替换、续行拼接、注释剥除），
    /// 不做 ## / # 拼接与条件展开。
    /// </summary>
    public sealed class HeaderMacroTable
    {
        /// <summary>函数宏结构：形参名列表 + 展开体。</summary>
        private sealed record FunctionMacro(string[] ParamNames, string Body);

        /// <summary>对象宏名 → 展开体（宏名即 N 标识符）。</summary>
        private readonly Dictionary<string, string> _objectMacros = new(StringComparer.Ordinal);

        /// <summary>函数宏名 → 形参 + 展开体。</summary>
        private readonly Dictionary<string, FunctionMacro> _functionMacros = new(StringComparer.Ordinal);

        /// <summary>展开最大轮数，防止宏自引用导致无限循环。</summary>
        private const int MaxExpandPasses = 8;

        /// <summary>是否未收集到任何宏定义（无需展开）。</summary>
        public bool IsEmpty => _objectMacros.Count == 0 && _functionMacros.Count == 0;

        /// <summary>
        /// 从一份 C 头文件源码中解析宏定义（对象宏 + 函数宏）。
        /// 自动剥除注释、拼接反斜杠续行。可多次调用以累积多个文件的宏定义。
        /// </summary>
        public void Capture(string source)
        {
            if (string.IsNullOrEmpty(source)) return;

            // 剥除注释（行注释 + 块注释），避免注释中的文本被误解析
            var clean = Regex.Replace(source, @"//[^\n]*", " ");
            clean = Regex.Replace(clean, @"/\*.*?\*/", " ", RegexOptions.Singleline);

            // 拼接反斜杠续行（\ 行尾 + 下一行前导空白）
            clean = Regex.Replace(clean, @"\\\r?\n[ \t]*", "");

            // 匹配 #define NAME / #define NAME(params) body
            var definePattern = new Regex(
                @"^\s*#\s*define\s+(?<name>[A-Za-z_]\w*)\s*(?<params>\([^()]*\))?\s*(?<body>.*)$",
                RegexOptions.Multiline);

            foreach (Match m in definePattern.Matches(clean))
            {
                var name = m.Groups["name"].Value;
                var paramsText = m.Groups["params"].Value;
                var body = m.Groups["body"].Value.Trim();

                if (!string.IsNullOrEmpty(paramsText))
                {
                    // 函数宏：形参名列表 + 展开体
                    var paramNames = paramsText.Trim('(', ')')
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    _functionMacros[name] = new FunctionMacro(paramNames, body);
                }
                else
                {
                    _objectMacros[name] = body;
                }
            }
        }

        /// <summary>
        /// 对源码做宏展开预处理：先将对象宏 token 内联为其展开体，再将函数宏调用替换为实参替换体。
        /// 多轮直到稳定（限制 MaxExpandPasses 轮，防止宏自引用死循环）。
        /// </summary>
        public string Expand(string source)
        {
            if (IsEmpty || string.IsNullOrEmpty(source)) return source;

            string current = source;
            for (int pass = 0; pass < MaxExpandPasses; pass++)
            {
                string next = ExpandPass(current);
                if (next == current) break;
                current = next;
            }
            return current;
        }

        /// <summary>单轮展开：对象宏内联（整词边界）+ 函数宏调用实参替换。</summary>
        private string ExpandPass(string source)
        {
            string result = source;

            // 1) 对象宏：整词替换（不命中函数宏名本身）
            foreach (var kv in _objectMacros)
            {
                // 先用占位符保护函数宏调用形态（NAME(...)），对象宏替换时不触碰 NAME(
                var placeholder = "\u0001" + kv.Key + "\u0002";
                result = Regex.Replace(result,
                    @"\b" + Regex.Escape(kv.Key) + @"\b(?!\s*\()", new MatchEvaluator(_ => placeholder));
            }
            result = Regex.Replace(result, "\u0001([A-Za-z_][A-Za-z_0-9]*)\u0002",
                new MatchEvaluator(m => _objectMacros.TryGetValue(m.Groups[1].Value, out var body) ? body : m.Value));

            // 2) 函数宏：NAME(args) → 实参替换进 body
            foreach (var kv in _functionMacros)
            {
                result = Regex.Replace(result,
                    @"\b" + Regex.Escape(kv.Key) + @"\s*\(([^()]*)\)",
                    new MatchEvaluator(m => ExpandFunctionCall(kv.Key, m.Groups[1].Value)));
            }

            return result;
        }

        /// <summary>解析一次函数宏调用，把实参按序绑定形参并替换进展开体。</summary>
        private string ExpandFunctionCall(string macroName, string argsText)
        {
            if (!_functionMacros.TryGetValue(macroName, out var macro))
                return macroName + "(" + argsText + ")";

            var argList = argsText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string body = macro.Body;
            for (int i = 0; i < macro.ParamNames.Length; i++)
            {
                string param = macro.ParamNames[i];
                string arg = i < argList.Length ? argList[i].Trim() : "";
                body = Regex.Replace(body, @"\b" + Regex.Escape(param) + @"\b", arg);
            }
            return body.Replace("  ", " ").Trim();
        }
    }
}