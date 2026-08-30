namespace Allinone.Services.Excel.Common
{
    /// <summary>
    /// CDD 模块拆分 Excel 的信号导出行模型。
    /// <para>每个 CDD 模块 Sheet 由「全部输入信号」+「全部输出信号」构成，<see cref="No"/> 为 Sheet 内行序号。</para>
    /// </summary>
    public class CddSignalExportRow
    {
        /// <summary>Sheet 内行序号。</summary>
        public int No { get; set; }

        /// <summary>信号方向文本（输入 / 输出）。</summary>
        public string SignalType { get; set; } = string.Empty;

        /// <summary>信号接口全名。</summary>
        public string SignalName { get; set; } = string.Empty;

        /// <summary>数据类型。</summary>
        public string DataType { get; set; } = string.Empty;

        /// <summary>信号说明。</summary>
        public string Description { get; set; } = string.Empty;

        /// <summary>信号详细说明。</summary>
        public string DetailDescription { get; set; } = string.Empty;

        /// <summary>特殊接口处理。</summary>
        public string SpecialProcessing { get; set; } = string.Empty;

        /// <summary>来源 Sheet 名称。</summary>
        public string SourceSheet { get; set; } = string.Empty;

        /// <summary>原始 Remark（含 <c>#CDD_XXX#</c> 标记）。</summary>
        public string Remark { get; set; } = string.Empty;
    }
}
