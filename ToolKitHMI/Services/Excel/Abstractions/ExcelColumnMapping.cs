namespace ToolKitHMI.Services.Excel
{
    /// <summary>
    /// Excel 列映射定义，用于自定义导出时的列名、顺序和值提取。
    /// </summary>
    /// <typeparam name="T">源数据实体类型。</typeparam>
    public sealed class ExcelColumnMapping<T>
    {
        /// <summary>Excel 列标题（显示在第一行）。</summary>
        public string ColumnName { get; }

        /// <summary>从实体中提取该列值的委托。</summary>
        public Func<T, object?> ValueSelector { get; }

        /// <summary>列宽（字符数），null 表示使用默认宽度。</summary>
        public double? Width { get; set; }

        /// <summary>
        /// 行级删除线判定委托（可选）。在每行数据写入完成后调用，返回 true 时对该行应用删除线样式。
        /// <para>典型用法：标记占位行（已删除的信号）以与正常行区分。</para>
        /// </summary>
        public Func<T, bool>? IsStrikethroughRow { get; set; }

        public ExcelColumnMapping(string columnName, Func<T, object?> valueSelector)
        {
            ColumnName = columnName ?? throw new ArgumentNullException(nameof(columnName));
            ValueSelector = valueSelector ?? throw new ArgumentNullException(nameof(valueSelector));
        }
    }
}
