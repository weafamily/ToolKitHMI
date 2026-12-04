using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Excel.Common;

namespace Allinone.Services.Excel
{
    /// <summary>
    /// SignalList Excel（如 B70KS_Model_SignalList_R.xlsx）按 CDD 模块拆分服务。
    /// <para><b>职责：</b></para>
    /// <list type="bullet">
    /// <item>遍历工作簿所有 Sheet；</item>
    /// <item>识别 INPUT 输入信号列 / OUTPUT 输出信号列，以及对应的 Input Remark / Output Remark 列；</item>
    /// <item>从 Remark 的 <c>#CDD_XXX#</c> 标记提取信号所属 CDD 模块；</item>
    /// <item>输出扁平信号列表 + 稳定模块顺序（导出时按模块建 Sheet，每 Sheet 输入信号在前、输出信号在后）。</item>
    /// </list>
    /// <para><b>与 EPRMSignalParserService 的区别：</b>本服务提取的是<b>可变</b>的 CDD 模块名（而非固定的
    /// CDD_E2 / CDD_IO / CDD_BSW 三分类），并保留原始 Remark 与源 Sheet，专用于「按模块拆分 + 源文件映射」场景。</para>
    /// </summary>
    public interface ICddSignalSplitterService
    {
        /// <summary>
        /// 解析 SignalList 并按 CDD 模块拆分。
        /// </summary>
        /// <param name="filePath">SignalList Excel 绝对路径。</param>
        /// <param name="token">取消令牌。</param>
        /// <returns>拆分结果（含扁平信号列表与模块顺序）。</returns>
        Task<CddSignalSplitResult> AsyncSplitByCddModule(string filePath, CancellationToken token = default);
    }
}
