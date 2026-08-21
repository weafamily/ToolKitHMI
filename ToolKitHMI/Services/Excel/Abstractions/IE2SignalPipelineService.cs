using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Services.Excel.Common;

namespace ToolKitHMI.Services.Excel
{
    /// <summary>
    /// E2 信号处理管道：将解析→富化→排序→合并四阶段串联为一个原子操作。
    /// <para>ViewModel 只需调用一次 <see cref="ProcessAsync"/>，从返回的 <see cref="E2PipelineResult"/> 提取 UI 所需数据。</para>
    /// </summary>
    public interface IE2SignalPipelineService
    {
        /// <summary>
        /// 执行完整的信号处理管道。
        /// </summary>
        /// <param name="signalListPath">B70KS_Model_SignalList_R.xlsx 的绝对路径。</param>
        /// <param name="prevExportPath">上次导出表的绝对路径（可选）。</param>
        /// <param name="rteTypePath">Rte_Type.h 的绝对路径（可选）。</param>
        /// <param name="token">取消令牌，用于中途取消管道处理。</param>
        /// <returns>管道处理结果，含信号记录、导出行、各类计数。</returns>
        Task<E2PipelineResult> ProcessAsync(
            string signalListPath, string? prevExportPath, string? rteTypePath, CancellationToken token = default);
    }
}
