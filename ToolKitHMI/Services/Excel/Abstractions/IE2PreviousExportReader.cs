using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Services.Excel.Common;

namespace ToolKitHMI.Services.Excel
{
    /// <summary>
    /// 上次导出表读取服务。
    /// <para>读取上次导出 Excel 的 EPRM sheet 全行数据，用于排序基准与已删除信号的占位保留。</para>
    /// </summary>
    public interface IE2PreviousExportReader
    {
        /// <summary>
        /// 异步读取上次导出表全行数据。读取失败或列缺失时返回空列表。
        /// </summary>
        /// <param name="token">取消令牌，用于中途取消读取。</param>
        Task<List<PreviousE2Row>> ReadAsync(string filePath, CancellationToken token = default);
    }
}
