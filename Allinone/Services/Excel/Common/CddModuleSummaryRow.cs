namespace Allinone.Services.Excel.Common
{
    /// <summary>
    /// CDD 模块拆分 Excel 的「汇总」Sheet 行模型。
    /// <para>每行对应一个 Sheet（CDD 模块或「未分类」），统计其输入 / 输出信号数量。</para>
    /// </summary>
    public class CddModuleSummaryRow
    {
        /// <summary>CDD 模块名（即 Sheet 名称）。</summary>
        public string CddModule { get; set; } = string.Empty;

        /// <summary>输入信号数。</summary>
        public int InputCount { get; set; }

        /// <summary>输出信号数。</summary>
        public int OutputCount { get; set; }

        /// <summary>合计信号数。</summary>
        public int TotalCount { get; set; }
    }
}
