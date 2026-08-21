using ToolKitHMI.Services.Excel.Common;

namespace ToolKitHMI.Services.Excel
{
    /// <summary>
    /// E2 端口行构建器。
    /// <para>负责将解析出的信号记录（SignalRecord）与 Rte_Type.h 结构体定义（RteStructInfo）合并为
    /// 导出用的 <see cref="E2PortRow"/>，并支持与上次导出表（PreviousE2Row）合并产生占位行。</para>
    /// </summary>
    public interface IE2PortRowBuilder
    {
        /// <summary>
        /// 构建 E2 端口导出行列表：按上次导出表顺序合并当前组与占位组。
        /// </summary>
        /// <param name="records">当前输入表解析出的全部信号记录（已排序）。</param>
        /// <param name="prevRows">上次导出表的全行数据（按行序）；可为 null。</param>
        /// <param name="rteTypeDict">Rte_Type.h 解析出的结构体字典；可为 null。</param>
        /// <param name="placeholderCount">输出：占位行数。</param>
        /// <param name="newCount">输出：新增组数。</param>
        List<E2PortRow> BuildWithPreviousExport(
            IReadOnlyList<SignalRecord> records,
            IReadOnlyList<PreviousE2Row>? prevRows,
            Dictionary<string, RteStructInfo>? rteTypeDict,
            out int placeholderCount,
            out int newCount);
    }
}
