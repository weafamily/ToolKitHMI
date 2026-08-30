namespace Allinone.Services.Excel.Common
{
    /// <summary>
    /// 源文件映射结果 Excel 的导出行模型。
    /// <para>每个 CDD 模块 Sheet 由「全部输入信号」+「全部输出信号」构成，并标注该信号是否在源码中被映射。</para>
    /// </summary>
    public class SourceMappingExportRow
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

        /// <summary>是否映射文本（是 / 否）。</summary>
        public string IsMappedText { get; set; } = string.Empty;

        /// <summary>首次命中的源文件；未映射时为空。</summary>
        public string FirstMatchedFile { get; set; } = string.Empty;

        /// <summary>命中该信号的源文件数量。</summary>
        public int MatchCount { get; set; }
    }
}
