using System.Collections.Generic;
using System.Linq;

namespace Allinone.Services.Excel.Common
{
    /// <summary>
    /// 源文件信号映射的结果。
    /// <para>记录以扁平列表 <see cref="Records"/> 承载；<see cref="ModuleNames"/> 为去重后的 CDD 模块名列表
    /// （按首次出现顺序，导出时作为 Sheet 顺序）。</para>
    /// </summary>
    public class SourceMappingResult
    {
        /// <summary>全部映射记录（扁平）。</summary>
        public List<SourceMappingRecord> Records { get; }

        /// <summary>CDD 模块名列表（按首次出现顺序，稳定）。</summary>
        public IReadOnlyList<string> ModuleNames { get; }

        /// <summary>已映射信号数。</summary>
        public int MappedCount { get; }

        /// <summary>未映射信号数。</summary>
        public int UnmappedCount { get; }

        public SourceMappingResult(IEnumerable<SourceMappingRecord> records)
        {
            var list = records?.ToList() ?? new List<SourceMappingRecord>();
            Records = list;

            var modules = new List<string>();
            foreach (var r in list)
            {
                if (!modules.Contains(r.CddModule))
                    modules.Add(r.CddModule);
            }

            ModuleNames = modules;
            MappedCount = list.Count(r => r.IsMapped);
            UnmappedCount = list.Count(r => !r.IsMapped);
        }
    }
}
