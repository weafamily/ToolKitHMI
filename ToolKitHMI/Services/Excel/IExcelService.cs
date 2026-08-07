using System.Data;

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

    /// <summary>
    /// Excel 读写服务接口（当前基于 ClosedXML 实现 <see cref="ClosedXmlExcelService"/>）。
    /// <para>
    /// <b>解耦原则</b>：本接口仅暴露标准 .NET 类型（<see cref="DataTable"/>、<see cref="List{T}"/>、<see cref="string"/>），
    /// 完全屏蔽底层实现细节。上层 ViewModel 仅依赖本接口，便于单元测试与底层库替换。
    /// </para>
    /// <para>
    /// 同步方法为阻塞调用，<see cref="Task"/> 异步方法通过线程池调度，避免阻塞 WPF UI 线程。
    /// </para>
    /// </summary>
    public interface IExcelService
    {
        /// <summary>
        /// 读取指定 Sheet 内容到 <see cref="DataTable"/>。
        /// <para><b>读取策略：</b></para>
        /// <list type="bullet">
        /// <item>第一行作为列头（列名）；空列头所在列将被忽略。</item>
        /// <item>空单元格填充为 <see cref="DBNull"/>。</item>
        /// <item>中间全空行保留（值为 <see cref="DBNull"/>），尾部连续全空行自动裁剪（Excel 常误报多余的空行）。</item>
        /// <item>列类型统一为 <see cref="string"/>；如需强类型映射请使用 <see cref="ReadExcelToList{T}"/>。</item>
        /// </list>
        /// </summary>
        /// <param name="filePath">Excel 文件绝对路径。</param>
        /// <param name="sheetName">目标 Sheet 名称（默认 "Sheet1"，不存在时回退到第一个 Sheet）。</param>
        DataTable ReadExcelToDataTable(string filePath, string sheetName = "Sheet1");

        /// <summary>异步读取指定 Sheet 到 <see cref="DataTable"/>（不阻塞 UI 线程）。</summary>
        Task<DataTable> ReadExcelToDataTableAsync(string filePath, string sheetName = "Sheet1");

        /// <summary>
        /// 读取指定 Sheet 并映射为实体集合。
        /// <para><b>列名匹配优先级：</b>[DisplayName] 特性值 &gt; 属性名（忽略大小写）。</para>
        /// <para>未匹配的列将被忽略；空单元格使用类型默认值（保持 <c>new T()</c> 初始值）；全空行跳过。</para>
        /// <para>支持 int/double/decimal/bool/DateTime/枚举 等常见类型转换，转换失败记录日志并使用默认值。</para>
        /// </summary>
        /// <typeparam name="T">目标实体类型，须有无参构造函数。</typeparam>
        /// <param name="filePath">Excel 文件绝对路径。</param>
        /// <param name="sheetName">目标 Sheet 名称（默认 "Sheet1"）。</param>
        List<T> ReadExcelToList<T>(string filePath, string sheetName = "Sheet1") where T : new();

        /// <summary>异步读取并映射为实体集合（不阻塞 UI 线程）。</summary>
        Task<List<T>> ReadExcelToListAsync<T>(string filePath, string sheetName = "Sheet1") where T : new();

        /// <summary>
        /// 将 <see cref="DataTable"/> 导出为 Excel 文件。
        /// </summary>
        /// <param name="data">待导出数据。</param>
        /// <param name="filePath">目标文件路径（按扩展名 .xlsx/.xls/.csv 自动选择格式，目录不存在时自动创建）。</param>
        /// <param name="sheetName">写入的 Sheet 名称（默认 "Sheet1"）。</param>
        /// <param name="createNewFile">
        /// true（默认）：新建文件并覆盖同名 Sheet；false：写入已存在文件的同名 Sheet（不存在则创建，原内容会被清空）。
        /// </param>
        void WriteDataTableToExcel(DataTable data, string filePath, string sheetName = "Sheet1", bool createNewFile = true);

        /// <summary>异步将 <see cref="DataTable"/> 导出为 Excel 文件（不阻塞 UI 线程）。</summary>
        Task WriteDataTableToExcelAsync(DataTable data, string filePath, string sheetName = "Sheet1", bool createNewFile = true);

        /// <summary>
        /// 将实体集合导出为 Excel 文件（始终新建文件）。
        /// <para>列标题使用 [DisplayName] 特性值，未标注则使用属性名。</para>
        /// <para>数值/日期/布尔类型按原类型写入，避免 Excel "数字存为文本"警告。</para>
        /// </summary>
        /// <typeparam name="T">实体类型。</typeparam>
        /// <param name="data">待导出集合。</param>
        /// <param name="filePath">目标文件路径。</param>
        /// <param name="sheetName">写入的 Sheet 名称（默认 "Sheet1"）。</param>
        void ExportListToExcel<T>(IEnumerable<T> data, string filePath, string sheetName = "Sheet1");

        /// <summary>异步将实体集合导出为 Excel 文件（不阻塞 UI 线程）。</summary>
        Task ExportListToExcelAsync<T>(IEnumerable<T> data, string filePath, string sheetName = "Sheet1");

        /// <summary>
        /// 将实体集合按自定义列映射导出为 Excel 文件。
        /// <para>可自由控制列顺序、列名、以及每列要显示的值，不受实体属性和 [DisplayName] 约束。</para>
        /// </summary>
        /// <typeparam name="T">实体类型。</typeparam>
        /// <param name="data">待导出集合。</param>
        /// <param name="filePath">目标文件路径。</param>
        /// <param name="columns">自定义列映射列表（顺序即 Excel 中列的顺序）。</param>
        /// <param name="sheetName">写入的 Sheet 名称（默认 "Sheet1"）。</param>
        void ExportListToExcel<T>(IEnumerable<T> data, string filePath, IEnumerable<ExcelColumnMapping<T>> columns, string sheetName = "Sheet1");

        /// <summary>异步按自定义列映射导出为 Excel 文件（不阻塞 UI 线程）。</summary>
        Task ExportListToExcelAsync<T>(IEnumerable<T> data, string filePath, IEnumerable<ExcelColumnMapping<T>> columns, string sheetName = "Sheet1");

        /// <summary>
        /// 将实体集合按自定义列映射追加到已存在 Excel 文件的新 Sheet 中。
        /// <para>如果目标文件不存在则新建文件。用于多 Sheet 导出场景：先调用 <see cref="ExportListToExcel{T}(IEnumerable{T}, string, IEnumerable{ExcelColumnMapping{T}}, string)"/> 创建第一个 Sheet，
        /// 再调用本方法追加后续 Sheet。</para>
        /// </summary>
        /// <typeparam name="T">实体类型。</typeparam>
        /// <param name="data">待导出集合。</param>
        /// <param name="filePath">已存在的目标文件路径。</param>
        /// <param name="columns">自定义列映射列表（顺序即 Excel 中列的顺序）。</param>
        /// <param name="sheetName">追加的 Sheet 名称。</param>
        void AppendListToExcel<T>(IEnumerable<T> data, string filePath, IEnumerable<ExcelColumnMapping<T>> columns, string sheetName);

        /// <summary>异步追加实体集合到已存在 Excel 文件的新 Sheet（不阻塞 UI 线程）。</summary>
        Task AppendListToExcelAsync<T>(IEnumerable<T> data, string filePath, IEnumerable<ExcelColumnMapping<T>> columns, string sheetName);

        /// <summary>
        /// 获取工作簿中所有 Sheet 的名称列表。
        /// </summary>
        /// <param name="filePath">Excel 文件绝对路径。</param>
        /// <returns>Sheet 名称的有序列表（按工作簿中的顺序）。</returns>
        List<string> GetSheetNames(string filePath);

        /// <summary>异步获取工作簿中所有 Sheet 的名称列表（不阻塞 UI 线程）。</summary>
        Task<List<string>> GetSheetNamesAsync(string filePath);
    }
}
