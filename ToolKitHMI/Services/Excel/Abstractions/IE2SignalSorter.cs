using System.Collections.Generic;
using ToolKitHMI.Services.Excel.Common;

namespace ToolKitHMI.Services.Excel
{
    /// <summary>
    /// 信号记录排序器：按上次导出表 WRITE_PORT 顺序重排信号记录。
    /// </summary>
    public interface IE2SignalSorter
    {
        /// <summary>
        /// 按上次导出表顺序重排信号记录。
        /// <para>匹配组（IsPaired）按 <paramref name="prevWritePorts"/> 的出现顺序排列；
        /// 新增匹配组追加到最后（组间按 GroupName 字母序）；
        /// 只读配置信号（!IsPaired）统一放在所有匹配组之后。</para>
        /// </summary>
        /// <param name="records">原始信号记录列表。</param>
        /// <param name="prevWritePorts">上次导出表的 WRITE_PORT 顺序列表；可为 null。</param>
        /// <returns>重排后的记录列表。</returns>
        List<SignalRecord> Reorder(List<SignalRecord> records, List<string>? prevWritePorts);
    }
}
