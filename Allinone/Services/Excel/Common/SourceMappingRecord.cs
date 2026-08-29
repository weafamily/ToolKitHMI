namespace Allinone.Services.Excel.Common
{
    /// <summary>
    /// 源文件（.c / .h）信号映射结果中的单条记录。
    /// <para>与 <see cref="CddSignalRecord"/> 一一对应：记录该信号是否在某份源文件/文件夹中被引用（映射）。</para>
    /// </summary>
    public class SourceMappingRecord
    {
        /// <summary>CDD 模块名（与 <see cref="CddSignalRecord.CddModule"/> 一致，用于按 Sheet 分组）。</summary>
        public string CddModule { get; set; } = string.Empty;

        /// <summary>信号方向（输入 / 输出）。</summary>
        public SignalType SignalType { get; set; }

        /// <summary>信号接口全名。</summary>
        public string SignalName { get; set; } = string.Empty;

        /// <summary>数据类型。</summary>
        public string DataType { get; set; } = string.Empty;

        /// <summary>信号说明。</summary>
        public string Description { get; set; } = string.Empty;

        /// <summary>是否已映射（信号名出现在任一源文件的标识符集合中）。</summary>
        public bool IsMapped { get; set; }

        /// <summary>首次命中该信号的源文件（含目录的相对/绝对路径）；未映射时为空。</summary>
        public string FirstMatchedFile { get; set; } = string.Empty;

        /// <summary>命中该信号的源文件数量（同一信号可能出现在多份文件中）。</summary>
        public int MatchCount { get; set; }
    }
}
