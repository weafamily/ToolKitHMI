using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Services.Excel.Common;

namespace ToolKitHMI.Services.Excel
{
    /// <summary>
    /// EPRM 信号 Excel 解析服务接口。
    /// <para>专门用于解析特定格式的 EPRM 信号定义表，提取 INPUT/OUTPUT 信号并按组校验数据类型一致性。</para>
    /// <para><b>架构定位</b>：构建在 <see cref="IExcelService"/> 之上的业务解析服务，
    /// 通用 Excel 操作（如获取 Sheet 列表、文件校验）复用通用服务，
    /// 仅在需要读取单元格样式（如删除线）等业务特殊能力时直接使用 ClosedXML。</para>
    /// </summary>
    public interface IEPRMSignalParserService
    {
        /// <summary>
        /// 异步解析 EPRM 信号 Excel 文件。
        /// </summary>
        /// <param name="filePath">Excel 文件绝对路径。</param>
        /// <param name="token">取消令牌，用于中途取消解析。</param>
        /// <returns>解析后的信号记录列表（已按过滤规则筛选）。</returns>
        Task<List<SignalRecord>> ParseEprmSignalsAsync(string filePath, CancellationToken token = default);
    }
}
