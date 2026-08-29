using System.Collections.Generic;
using System.Linq;

namespace Allinone.Services.Excel.Common
{
    /// <summary>
    /// SignalList 按 CDD 模块拆分的结果。
    /// <para>信号以扁平列表 <see cref="Signals"/> 承载；<see cref="ModuleNames"/> 为去重后的 CDD 模块名列表，
    /// 按首次出现顺序稳定排列（导出时作为 Sheet 顺序）。</para>
    /// </summary>
    public class CddSignalSplitResult
    {
        /// <summary>全部信号（扁平，含未分类信号）。</summary>
        public List<CddSignalRecord> Signals { get; }

        /// <summary>已归类信号的 CDD 模块名列表（按首次出现顺序，稳定）。</summary>
        public IReadOnlyList<string> ModuleNames { get; }

        /// <summary>已归类输入信号数。</summary>
        public int InputCount { get; }

        /// <summary>已归类输出信号数。</summary>
        public int OutputCount { get; }

        /// <summary>未分类信号数（Remark 不含 <c>#CDD_XXX#</c> 标记）。</summary>
        public int UnclassifiedCount { get; }

        public CddSignalSplitResult(IEnumerable<CddSignalRecord> signals)
        {
            var list = signals?.ToList() ?? new List<CddSignalRecord>();
            Signals = list;

            var modules = new List<string>();
            foreach (var s in list)
            {
                if (!string.IsNullOrEmpty(s.CddModule) && !modules.Contains(s.CddModule))
                    modules.Add(s.CddModule);
            }

            ModuleNames = modules;
            InputCount = list.Count(s => s.SignalType == SignalType.Input && !string.IsNullOrEmpty(s.CddModule));
            OutputCount = list.Count(s => s.SignalType == SignalType.Output && !string.IsNullOrEmpty(s.CddModule));
            UnclassifiedCount = list.Count(s => string.IsNullOrEmpty(s.CddModule));
        }
    }
}
