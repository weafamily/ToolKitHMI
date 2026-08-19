using System.Collections.Concurrent;
using System.ComponentModel;
using System.Data;
using System.Globalization;
using System.IO;
using System.Reflection;
using ClosedXML.Excel;
using ToolKitHMI.Services.Excel.Common;

namespace ToolKitHMI.Services.Excel
{
    /// <summary>
    /// 基于 ClosedXML 的 <see cref="IExcelService"/> 实现。
    /// <para>
    /// <b>依赖隔离</b>：所有 ClosedXML 专属类型（<see cref="XLWorkbook"/>/IXLWorksheet/IXLCell）
    /// 仅在本文件内部出现，对外仅暴露 <see cref="IExcelService"/> 与标准 .NET 类型。
    /// </para>
    /// </summary>
    public sealed class ClosedXmlExcelService : IExcelService
    {
        private readonly ILogService _log;

        private static readonly ConcurrentDictionary<Type, PropertyColumnMap[]> _mapCache = new();

        public ClosedXmlExcelService(ILogService log)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        #region 读取

        public DataTable ReadExcelToDataTable(string filePath, string sheetName = "Sheet1")
        {
            filePath = ThrowIfInvalidPath(filePath);
            if (!File.Exists(filePath))
                throw new FileNotFoundException("Excel 文件不存在。", filePath);
            // P0-7 修复：AGENTS.md §9.1 文件上限 10MB，超大文件全量载入内存会 OOM 崩溃
            ExcelFileGuard.ThrowIfTooLarge(filePath, context: "读取 Excel 到 DataTable");

            try
            {
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var workbook = new XLWorkbook(stream);
                var ws = GetWorksheet(workbook, sheetName);
                return SheetToDataTable(ws);
            }
            catch (Exception ex)
            {
                _log.Error(ex, $"读取 Excel 到 DataTable 失败: {filePath} [{sheetName}]");
                throw;
            }
        }

        public Task<DataTable> ReadExcelToDataTableAsync(string filePath, string sheetName = "Sheet1")
            => Task.Run(() => ReadExcelToDataTable(filePath, sheetName));

        public List<T> ReadExcelToList<T>(string filePath, string sheetName = "Sheet1") where T : new()
        {
            filePath = ThrowIfInvalidPath(filePath);
            if (!File.Exists(filePath))
                throw new FileNotFoundException("Excel 文件不存在。", filePath);
            // P0-7 修复：AGENTS.md §9.1 文件上限 10MB
            ExcelFileGuard.ThrowIfTooLarge(filePath, context: $"读取 Excel 到实体集合 ({typeof(T).Name})");

            try
            {
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var workbook = new XLWorkbook(stream);
                var ws = GetWorksheet(workbook, sheetName);
                return SheetToList<T>(ws);
            }
            catch (Exception ex)
            {
                _log.Error(ex, $"读取 Excel 到实体集合失败: {filePath} [{sheetName}]");
                throw;
            }
        }

        public Task<List<T>> ReadExcelToListAsync<T>(string filePath, string sheetName = "Sheet1") where T : new()
            => Task.Run(() => ReadExcelToList<T>(filePath, sheetName));

        /// <summary>
        /// 获取工作簿中所有 Sheet 的名称列表。
        /// <para>读取策略：使用 <c>using var workbook</c> 确保资源释放，按工作簿中的顺序返回 Sheet 名称。</para>
        /// </summary>
        /// <param name="filePath">Excel 文件绝对路径。</param>
        /// <returns>Sheet 名称列表（按工作簿原始顺序）。</returns>
        /// <exception cref="ArgumentException">文件路径为空。</exception>
        /// <exception cref="FileNotFoundException">文件不存在。</exception>
        public List<string> GetSheetNames(string filePath)
        {
            filePath = ThrowIfInvalidPath(filePath);
            if (!File.Exists(filePath))
                throw new FileNotFoundException("Excel 文件不存在。", filePath);
            // P0-7 修复：AGENTS.md §9.1 文件上限 10MB
            ExcelFileGuard.ThrowIfTooLarge(filePath, context: "获取 Excel Sheet 名称列表");

            try
            {
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var workbook = new XLWorkbook(stream);
                return workbook.Worksheets.Select(ws => ws.Name).ToList();
            }
            catch (Exception ex)
            {
                _log.Error(ex, $"获取 Excel Sheet 名称列表失败: {filePath}");
                throw;
            }
        }

        /// <summary>异步获取工作簿中所有 Sheet 的名称列表（不阻塞 UI 线程）。</summary>
        public Task<List<string>> GetSheetNamesAsync(string filePath)
            => Task.Run(() => GetSheetNames(filePath));

        #endregion

        #region 写入

        public void WriteDataTableToExcel(DataTable data, string filePath, string sheetName = "Sheet1", bool createNewFile = true)
        {
            filePath = ThrowIfInvalidPath(filePath);
            ArgumentNullException.ThrowIfNull(data);

            try
            {
                if (createNewFile || !File.Exists(filePath))
                {
                    using var workbook = new XLWorkbook();
                    var ws = workbook.Worksheets.Add(MakeValidSheetName(sheetName, workbook));
                    WriteDataTableToSheet(ws, data);
                    SaveWorkbook(workbook, filePath);
                }
                else
                {
                    using var workbook = new XLWorkbook(filePath);
                    var ws = FindOrCreateSheet(workbook, sheetName);
                    if (ws.RangeUsed() != null)
                        _log.Warn($"Sheet '{sheetName}' 已有数据，将被全部清空后重写。");
                    ws.Clear();
                    WriteDataTableToSheet(ws, data);
                    SaveWorkbook(workbook, filePath);
                }
            }
            catch (Exception ex)
            {
                _log.Error(ex, $"写入 DataTable 到 Excel 失败: {filePath} [{sheetName}]");
                throw;
            }
        }

        public Task WriteDataTableToExcelAsync(DataTable data, string filePath, string sheetName = "Sheet1", bool createNewFile = true)
            => Task.Run(() => WriteDataTableToExcel(data, filePath, sheetName, createNewFile));

        public void ExportListToExcel<T>(IEnumerable<T> data, string filePath, string sheetName = "Sheet1")
        {
            filePath = ThrowIfInvalidPath(filePath);
            ArgumentNullException.ThrowIfNull(data);

            try
            {
                using var workbook = new XLWorkbook();
                var ws = workbook.Worksheets.Add(MakeValidSheetName(sheetName, workbook));
                WriteListToSheet(ws, data);
                SaveWorkbook(workbook, filePath);
            }
            catch (Exception ex)
            {
                _log.Error(ex, $"导出实体集合到 Excel 失败: {filePath} [{sheetName}]");
                throw;
            }
        }

        public Task ExportListToExcelAsync<T>(IEnumerable<T> data, string filePath, string sheetName = "Sheet1")
            => Task.Run(() => ExportListToExcel(data, filePath, sheetName));

        /// <inheritdoc/>
        public void ExportListToExcel<T>(IEnumerable<T> data, string filePath, IEnumerable<ExcelColumnMapping<T>> columns, string sheetName = "Sheet1")
        {
            filePath = ThrowIfInvalidPath(filePath);
            ArgumentNullException.ThrowIfNull(data);
            ArgumentNullException.ThrowIfNull(columns);

            var colList = columns.ToList();
            if (colList.Count == 0)
                throw new ArgumentException("列映射列表不能为空。", nameof(columns));

            try
            {
                using var workbook = new XLWorkbook();
                var ws = workbook.Worksheets.Add(MakeValidSheetName(sheetName, workbook));
                WriteMappedListToSheet(ws, data, colList);
                SaveWorkbook(workbook, filePath);
            }
            catch (Exception ex)
            {
                _log.Error(ex, $"按自定义列导出实体集合到 Excel 失败: {filePath} [{sheetName}]");
                throw;
            }
        }

        /// <inheritdoc/>
        public Task ExportListToExcelAsync<T>(IEnumerable<T> data, string filePath, IEnumerable<ExcelColumnMapping<T>> columns, string sheetName = "Sheet1")
            => Task.Run(() => ExportListToExcel(data, filePath, columns, sheetName));

        /// <inheritdoc/>
        public void AppendListToExcel<T>(IEnumerable<T> data, string filePath, IEnumerable<ExcelColumnMapping<T>> columns, string sheetName)
        {
            filePath = ThrowIfInvalidPath(filePath);
            ArgumentNullException.ThrowIfNull(data);
            ArgumentNullException.ThrowIfNull(columns);

            var colList = columns.ToList();
            if (colList.Count == 0)
                throw new ArgumentException("列映射列表不能为空。", nameof(columns));

            try
            {
                // 文件存在时打开追加新 Sheet，不存在时新建
                using var workbook = File.Exists(filePath) ? new XLWorkbook(filePath) : new XLWorkbook();
                var ws = workbook.Worksheets.Add(MakeValidSheetName(sheetName, workbook));
                WriteMappedListToSheet(ws, data, colList);
                SaveWorkbook(workbook, filePath);
            }
            catch (Exception ex)
            {
                _log.Error(ex, $"追加导出实体集合到 Excel 失败: {filePath} [{sheetName}]");
                throw;
            }
        }

        /// <inheritdoc/>
        public Task AppendListToExcelAsync<T>(IEnumerable<T> data, string filePath, IEnumerable<ExcelColumnMapping<T>> columns, string sheetName)
            => Task.Run(() => AppendListToExcel(data, filePath, columns, sheetName));

        /// <summary>
        /// 按自定义列映射将数据写入 Sheet。
        /// </summary>
        private static void WriteMappedListToSheet<T>(IXLWorksheet ws, IEnumerable<T> data, List<ExcelColumnMapping<T>> columns)
        {
            // 收集每列的删除线判定委托（避免在循环中重复判断 null）
            var strikeThroughSelectors = columns
                .Select(c => c.IsStrikethroughRow)
                .ToList();
            bool hasStrikeThrough = strikeThroughSelectors.Any(s => s != null);

            // 列头
            for (int i = 0; i < columns.Count; i++)
            {
                var cell = ws.Cell(1, i + 1);
                cell.SetValue(columns[i].ColumnName);
                cell.Style.Font.Bold = true;
                cell.Style.Fill.BackgroundColor = XLColor.FromArgb(25, 118, 210);
                cell.Style.Font.FontColor = XLColor.White;
            }

            // 数据
            int row = 2;
            foreach (var item in data)
            {
                if (item == null) continue;
                for (int i = 0; i < columns.Count; i++)
                {
                    var val = columns[i].ValueSelector(item);
                    SetCellValue(ws.Cell(row, i + 1), val);
                }

                // 行级删除线样式：任一列的 IsStrikethroughRow 返回 true 即应用
                if (hasStrikeThrough)
                {
                    bool applyStrike = false;
                    foreach (var selector in strikeThroughSelectors)
                    {
                        if (selector != null && selector(item))
                        {
                            applyStrike = true;
                            break;
                        }
                    }
                    if (applyStrike)
                    {
                        // 红色删除线：对占位行（已删除信号）更醒目的视觉标记
                        var rowStyle = ws.Row(row).Style;
                        rowStyle.Font.Strikethrough = true;
                        rowStyle.Font.FontColor = XLColor.FromArgb(0xD0, 0x32, 0x2D);
                    }
                }

                row++;
            }

            // 列宽
            for (int i = 0; i < columns.Count; i++)
            {
                if (columns[i].Width is double w)
                    ws.Column(i + 1).Width = w;
                else
                    ws.Column(i + 1).AdjustToContents();
            }

            // 冻结首行
            ws.SheetView.FreezeRows(1);
        }

        #endregion

        #region 读取辅助

        /// <summary>
        /// 将 Sheet 转换为 <see cref="DataTable"/>。
        /// <para><b>读取策略：</b></para>
        /// <list type="bullet">
        /// <item>首行作为列头，空白列头的列将被忽略</item>
        /// <item>列名重复时自动追加 _2/_3 后缀，避免 <see cref="DuplicateNameException"/></item>
        /// <item>空单元格填充为 <see cref="DBNull.Value"/>，保持 DataTable 语义一致</item>
        /// <item>中间全空行保留（值为 DBNull），尾部连续全空行自动裁剪（Excel 常误报多余空行）</item>
        /// <item>所有列类型统一为 <see cref="string"/>，避免类型推断错误</item>
        /// </list>
        /// </summary>
        /// <param name="ws">目标工作表。</param>
        /// <returns>填充后的 DataTable，TableName 为 Sheet 名称。</returns>
        private static DataTable SheetToDataTable(IXLWorksheet ws)
        {
            var dt = new DataTable(ws.Name);
            var range = ws.RangeUsed();
            if (range == null) return dt;

            var firstRow = range.FirstRow();
            var lastRow = range.LastRow();
            int lastCol = range.LastColumn().ColumnNumber();
            if (lastCol < 1) return dt;

            // 第一行作为列头（跳过空列头），处理重名列
            var colIndices = new List<int>();
            for (int c = 1; c <= lastCol; c++)
            {
                var cell = firstRow.Cell(c);
                var header = GetCellText(cell);
                if (string.IsNullOrWhiteSpace(header)) continue;

                var name = NormalizeColumnName(header);
                if (string.IsNullOrEmpty(name)) continue;

                var unique = name;
                int suffix = 2;
                while (dt.Columns.Contains(unique)) { unique = $"{name}_{suffix}"; suffix++; }
                dt.Columns.Add(unique, typeof(string));
                colIndices.Add(c);
            }
            if (colIndices.Count == 0) return dt;

            // 从第二行开始读取，暂存连续空行，遇到非空行时再提交（裁剪尾部空行）
            var pendingEmptyRows = new List<DataRow>();
            foreach (var row in range.Rows())
            {
                if (row.RowNumber() == firstRow.RowNumber()) continue;

                var dr = dt.NewRow();
                bool allEmpty = true;
                for (int i = 0; i < colIndices.Count; i++)
                {
                    var val = GetCellText(row.Cell(colIndices[i]));
                    if (!string.IsNullOrEmpty(val)) allEmpty = false;
                    dr[i] = val ?? (object)DBNull.Value;
                }

                if (allEmpty)
                {
                    pendingEmptyRows.Add(dr);
                }
                else
                {
                    foreach (var er in pendingEmptyRows) dt.Rows.Add(er);
                    pendingEmptyRows.Clear();
                    dt.Rows.Add(dr);
                }
            }
            // 尾部 pendingEmptyRows 直接丢弃
            return dt;
        }

        /// <summary>
        /// 将 Sheet 转换为强类型实体集合。
        /// <para><b>列名匹配优先级：</b>[DisplayName] 特性值 &gt; 属性名（忽略大小写）。</para>
        /// <para><b>空值处理：</b>空白单元格跳过，保持属性默认值（即 <c>new T()</c> 的初始值）。</para>
        /// <para><b>行过滤：</b>全空行自动跳过，避免导入大量空对象。</para>
        /// <para><b>类型转换：</b>支持 int/double/decimal/bool/DateTime/枚举等常见类型，
        /// 转换失败记录警告日志并使用默认值，不中断整体导入流程。</para>
        /// </summary>
        /// <typeparam name="T">目标实体类型，必须有无参构造函数。</typeparam>
        /// <param name="ws">目标工作表。</param>
        /// <returns>实体集合，列表顺序与 Excel 行顺序一致。</returns>
        private List<T> SheetToList<T>(IXLWorksheet ws) where T : new()
        {
            var result = new List<T>();
            var range = ws.RangeUsed();
            if (range == null) return result;

            var firstRow = range.FirstRow();
            int lastCol = range.LastColumn().ColumnNumber();
            if (lastCol < 1) return result;

            // 收集首行列头（按列索引）
            var headers = new string?[lastCol + 1]; // 1-based
            for (int c = 1; c <= lastCol; c++)
                headers[c] = NormalizeColumnName(GetCellText(firstRow.Cell(c)));

            // 属性→列索引映射
            var maps = GetPropertyMaps<T>();
            var propToCol = new List<(PropertyColumnMap Map, int Col)>();
            foreach (var map in maps)
            {
                for (int c = 1; c <= lastCol; c++)
                {
                    if (headers[c] != null && string.Equals(headers[c], map.ColumnName, StringComparison.OrdinalIgnoreCase))
                    {
                        propToCol.Add((map, c));
                        break;
                    }
                }
            }
            if (propToCol.Count == 0) return result;

            int failedCells = 0;
            int totalCells = 0;

            foreach (var row in range.Rows())
            {
                if (row.RowNumber() == firstRow.RowNumber()) continue;

                var obj = new T();
                bool anyValue = false;
                foreach (var (map, col) in propToCol)
                {
                    var cell = row.Cell(col);
                    if (cell.Value.IsBlank) continue;

                    anyValue = true;
                    totalCells++;
                    var raw = cell.GetString();
                    var converted = ConvertValue(raw, map.Property, row.RowNumber(), map.ColumnName);
                    if (converted != null)
                        map.Property.SetValue(obj, converted);
                    else
                        failedCells++;
                }
                if (anyValue) result.Add(obj);
            }

            if (failedCells > 0)
                _log.Warn($"Sheet [{ws.Name}] 类型转换完成：共 {totalCells} 个单元格，失败 {failedCells} 个（已使用默认值）。");

            return result;
        }

        /// <summary>
        /// 获取单元格文本，空白单元格返回 <c>null</c>。
        /// <para>统一封装 ClosedXML 的空白判断，避免调用方重复处理 <see cref="BlankValue"/>。</para>
        /// </summary>
        /// <param name="cell">目标单元格。</param>
        /// <returns>单元格字符串内容；空白时返回 null。</returns>
        private static string? GetCellText(IXLCell cell)
        {
            if (cell.Value.IsBlank) return null;
            return cell.GetString();
        }

        /// <summary>
        /// 规范化列名字符串：去除换行符、制表符，合并多个连续空格为单个空格，并去除两端空白。
        /// <para>用于处理 Excel 列头单元格内换行（Alt+Enter）导致列名匹配失败的问题。</para>
        /// </summary>
        /// <param name="colName">原始列名（可为 null）。</param>
        /// <returns>规范化后的列名；null 或空白返回 null。</returns>
        private static string? NormalizeColumnName(string? colName)
        {
            if (string.IsNullOrEmpty(colName)) return colName;

            var chars = new char[colName.Length];
            int len = 0;
            bool lastWasSpace = false;

            for (int i = 0; i < colName.Length; i++)
            {
                char c = colName[i];
                if (c == '\r' || c == '\n' || c == '\t')
                {
                    if (len > 0 && !lastWasSpace)
                    {
                        chars[len++] = ' ';
                        lastWasSpace = true;
                    }
                }
                else if (c == ' ')
                {
                    if (len == 0) continue; // 跳过开头空格
                    if (!lastWasSpace)
                    {
                        chars[len++] = ' ';
                        lastWasSpace = true;
                    }
                }
                else
                {
                    chars[len++] = c;
                    lastWasSpace = false;
                }
            }

            while (len > 0 && chars[len - 1] == ' ')
                len--;

            return len == 0 ? null : new string(chars, 0, len);
        }

        /// <summary>
        /// 按名称查找 Sheet，不存在时回退到第一个 Sheet。
        /// <para><b>容错策略：</b>用户指定的 Sheet 名不存在时，自动降级使用第一个可用 Sheet，
        /// 并记录警告日志，避免因 Sheet 名拼写差异导致导入完全失败。</para>
        /// </summary>
        /// <param name="workbook">工作簿对象。</param>
        /// <param name="sheetName">期望的 Sheet 名称。</param>
        /// <returns>找到的工作表。</returns>
        /// <exception cref="InvalidOperationException">工作簿中没有任何 Sheet 时抛出。</exception>
        private IXLWorksheet GetWorksheet(XLWorkbook workbook, string sheetName)
        {
            if (workbook.Worksheets.TryGetWorksheet(sheetName, out var ws))
                return ws;

            if (workbook.Worksheets.Count > 0)
            {
                _log.Warn($"Sheet '{sheetName}' 不存在，回退到第一个 Sheet '{workbook.Worksheets.First().Name}'。");
                return workbook.Worksheets.First();
            }
            throw new InvalidOperationException($"工作簿中不存在名为 '{sheetName}' 的 Sheet，且无任何 Sheet 可回退。");
        }

        #endregion

        #region 写入辅助

        /// <summary>
        /// 将 <see cref="DataTable"/> 写入工作表。
        /// <para>第 1 行写列头，第 2 行起写数据；列顺序与 <see cref="DataColumnCollection"/> 一致。</para>
        /// </summary>
        /// <param name="ws">目标工作表。</param>
        /// <param name="data">源数据表。</param>
        private static void WriteDataTableToSheet(IXLWorksheet ws, DataTable data)
        {
            // 列头
            for (int c = 0; c < data.Columns.Count; c++)
                ws.Cell(1, c + 1).SetValue(data.Columns[c].ColumnName);

            // 数据
            for (int r = 0; r < data.Rows.Count; r++)
            {
                for (int c = 0; c < data.Columns.Count; c++)
                    SetCellValue(ws.Cell(r + 2, c + 1), data.Rows[r][c]);
            }
        }

        /// <summary>
        /// 将实体集合写入工作表。
        /// <para>第 1 行写列头（[DisplayName] > 属性名），第 2 行起写数据。</para>
        /// <para>仅写入可写的公共实例属性；空对象跳过（保留行连续性，不占位）。</para>
        /// </summary>
        /// <typeparam name="T">实体类型。</typeparam>
        /// <param name="ws">目标工作表。</param>
        /// <param name="data">源数据集合。</param>
        private static void WriteListToSheet<T>(IXLWorksheet ws, IEnumerable<T> data)
        {
            var maps = GetPropertyMaps<T>();

            // 列头
            for (int i = 0; i < maps.Length; i++)
                ws.Cell(1, i + 1).SetValue(maps[i].ColumnName);

            // 数据
            int row = 2;
            foreach (var item in data)
            {
                if (item == null) continue;
                for (int i = 0; i < maps.Length; i++)
                {
                    var val = maps[i].Property.GetValue(item);
                    SetCellValue(ws.Cell(row, i + 1), val);
                }
                row++;
            }
        }

        /// <summary>
        /// 按值类型写入单元格，保留原生类型信息。
        /// <para><b>类型映射策略：</b></para>
        /// <list type="bullet">
        /// <item><see cref="DateTime"/>：写入日期值 + 自定义格式 "yyyy-MM-dd HH:mm:ss"</item>
        /// <item><see cref="bool"/>：写入布尔值（Excel 显示 TRUE/FALSE）</item>
        /// <item><see cref="string"/>：直接写入文本</item>
        /// <item><see cref="decimal"/>：直接写入 decimal 值（避免转 double 丢精度）</item>
        /// <item><see cref="long"/>/<see cref="ulong"/>：直接写入原值（避免大值溢出 double 精度）</item>
        /// <item>其他数值类型（实现 <see cref="IConvertible"/>）：转为 double 写入，避免"数字存为文本"警告</item>
        /// <item>其他类型：调用 <see cref="object.ToString()"/> 写入文本</item>
        /// </list>
        /// <para>null / <see cref="DBNull"/> 跳过，保持单元格空白。</para>
        /// </summary>
        /// <param name="cell">目标单元格。</param>
        /// <param name="value">待写入的值。</param>
        private static void SetCellValue(IXLCell cell, object? value)
        {
            if (value == null || value == DBNull.Value) return;
            switch (value)
            {
                case DateTime dt:
                    cell.Value = dt;
                    cell.Style.NumberFormat.Format = "yyyy-MM-dd HH:mm:ss";
                    break;
                case bool b:
                    cell.Value = b;
                    break;
                case string s:
                    cell.Value = s;
                    break;
                case decimal d:
                    cell.Value = d;
                    break;
                case long l:
                    cell.Value = l;
                    break;
                case ulong ul:
                    cell.Value = ul;
                    break;
                default:
                    // 其他数值类型
                    if (value is IConvertible)
                    {
                        try { cell.Value = Convert.ToDouble(value, CultureInfo.InvariantCulture); }
                        catch (Exception ex)
                        {
                            // P2-1：转换失败回退为字符串（保留数据），补日志可诊断
                            //（静态工具方法无法访问 _log——用 Debug 输出）
                            System.Diagnostics.Debug.WriteLine(
                                $"[ClosedXmlExcel] 数值类型 {value.GetType().Name} 转 double 失败，回退字符串写入: {ex.Message}");
                            cell.Value = value.ToString();
                        }
                    }
                    else
                    {
                        cell.Value = value.ToString();
                    }
                    break;
            }
        }

        /// <summary>
        /// 查找指定名称的 Sheet，不存在则创建新 Sheet。
        /// <para>用于追加写入模式（<c>createNewFile = false</c>），确保目标 Sheet 始终存在。</para>
        /// </summary>
        /// <param name="workbook">工作簿对象。</param>
        /// <param name="sheetName">目标 Sheet 名称。</param>
        /// <returns>找到或新建的工作表。</returns>
        private static IXLWorksheet FindOrCreateSheet(XLWorkbook workbook, string sheetName)
        {
            if (workbook.Worksheets.TryGetWorksheet(sheetName, out var ws))
                return ws;

            return workbook.Worksheets.Add(MakeValidSheetName(sheetName, workbook));
        }

        /// <summary>
        /// 生成合法且不重复的 Sheet 名称。
        /// <para><b>Excel / ClosedXML 限制：</b></para>
        /// <list type="bullet">
        /// <item>最大长度 31 字符</item>
        /// <item>不能包含以下字符：\ / ? * [ ] :</item>
        /// <item>同一工作簿内名称不区分大小写且不能重复</item>
        /// </list>
        /// <para><b>处理逻辑：</b>非法字符替换为下划线 → 截断到 31 字符 → 重名时追加 _2/_3 后缀（同样截断到 31 字符）。</para>
        /// </summary>
        /// <param name="name">原始 Sheet 名称。</param>
        /// <param name="workbook">工作簿（用于查重）。</param>
        /// <returns>合法且唯一的 Sheet 名称。</returns>
        private static string MakeValidSheetName(string name, XLWorkbook workbook)
        {
            if (string.IsNullOrWhiteSpace(name)) name = "Sheet1";
            foreach (var ch in new[] { '\\', '/', '?', '*', '[', ']', ':' })
                name = name.Replace(ch, '_');

            var existing = new HashSet<string>(workbook.Worksheets.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var sheet in workbook.Worksheets)
                existing.Add(sheet.Name);

            var unique = name.Length > 31 ? name[..31] : name;
            int suffix = 2;
            while (existing.Contains(unique))
            {
                var suf = "_" + suffix;
                unique = (name.Length + suf.Length <= 31)
                    ? name + suf
                    : name[..(31 - suf.Length)] + suf;
                suffix++;
            }
            return unique;
        }

        /// <summary>
        /// 保存工作簿，自动创建目录。
        /// <para>调用 <see cref="Directory.CreateDirectory(string)"/> 确保目录存在，
        /// 避免因目录不存在导致的 <see cref="DirectoryNotFoundException"/>。</para>
        /// </summary>
        /// <param name="workbook">待保存的工作簿。</param>
        /// <param name="filePath">目标文件绝对路径。</param>
        private static void SaveWorkbook(XLWorkbook workbook, string filePath)
        {
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            workbook.SaveAs(filePath);
        }

        #endregion

        #region 反射与类型转换

        /// <summary>
        /// 获取实体类型的属性→列名映射（带缓存）。
        /// <para>使用 <see cref="ConcurrentDictionary{TKey, TValue}"/> 缓存反射结果，
        /// 避免每次读取都重复反射，提升批量导入性能。</para>
        /// <para><b>列名匹配优先级：</b><see cref="DisplayNameAttribute.DisplayName"/> &gt; 属性名。</para>
        /// <para>仅包含可写的公共实例属性；只读属性（无 set）会被跳过。</para>
        /// </summary>
        /// <typeparam name="T">实体类型。</typeparam>
        /// <returns>属性-列名映射数组。</returns>
        private static PropertyColumnMap[] GetPropertyMaps<T>()
        {
            return _mapCache.GetOrAdd(typeof(T), t =>
            {
                var props = t.GetProperties(BindingFlags.Public | BindingFlags.Instance);
                var list = new List<PropertyColumnMap>(props.Length);
                foreach (var p in props)
                {
                    if (!p.CanWrite) continue;
                    var name = p.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName ?? p.Name;
                    list.Add(new PropertyColumnMap(p, name));
                }
                return list.ToArray();
            });
        }

        /// <summary>
        /// 将字符串值转换为目标属性类型。
        /// <para><b>支持的类型与转换规则：</b></para>
        /// <list type="bullet">
        /// <item><see cref="string"/>：直接返回原值</item>
        /// <item>枚举：<see cref="Enum.Parse(Type, string, bool)"/> 忽略大小写</item>
        /// <item><see cref="bool"/>：支持 1/0、true/false、是/否 多种表示</item>
        /// <item><see cref="DateTime"/>：优先字符串解析，失败则尝试 Excel 日期序列值（OADate）</item>
        /// <item>数值类型：先按数值解析（保留精度），失败再按字符串通用转换</item>
        /// </list>
        /// <para><b>可空类型处理：</b>自动解包 <see cref="Nullable{T}"/>，使用底层类型转换。</para>
        /// <para><b>失败降级：</b>转换异常时记录警告日志并返回 null，调用方跳过赋值（保留默认值）。</para>
        /// </summary>
        /// <param name="raw">原始字符串值。</param>
        /// <param name="property">目标属性信息。</param>
        /// <param name="row">行号（仅用于日志定位）。</param>
        /// <param name="column">列名（仅用于日志定位）。</param>
        /// <returns>转换后的值；失败返回 null。</returns>
        private object? ConvertValue(string raw, PropertyInfo property, int row, string column)
        {
            var type = property.PropertyType;
            var targetType = Nullable.GetUnderlyingType(type) ?? type;

            if (targetType == typeof(string))
                return raw;

            if (string.IsNullOrWhiteSpace(raw))
                return null;

            try
            {
                if (targetType.IsEnum)
                    return Enum.Parse(targetType, raw.Trim(), ignoreCase: true);

                if (targetType == typeof(bool))
                {
                    var t = raw.Trim();
                    if (t == "1" || string.Equals(t, "true", StringComparison.OrdinalIgnoreCase) || t == "是") return true;
                    if (t == "0" || string.Equals(t, "false", StringComparison.OrdinalIgnoreCase) || t == "否") return false;
                    return bool.Parse(t);
                }

                if (targetType == typeof(DateTime))
                {
                    if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                        return dt;
                    if (double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var serial))
                        return DateTime.FromOADate(serial);
                    throw new FormatException("无法识别的日期格式");
                }

                if (double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var num))
                    return Convert.ChangeType(num, targetType, CultureInfo.InvariantCulture);

                return Convert.ChangeType(raw, targetType, CultureInfo.InvariantCulture);
            }
            catch (Exception ex)
            {
                _log.Warn($"第 {row} 行列 '{column}' 值 \"{raw}\" 转换为 {property.PropertyType.Name} 失败，已使用默认值。({ex.Message})");
                return null;
            }
        }

        #endregion

        /// <summary>
        /// 校验文件路径参数，为空/空白/含非法字符时抛出异常，并返回规范化后的路径。
        /// <para>作为所有读写方法的前置守卫（guard clause），确保路径参数基本合法。
        /// 对于超过 MAX_PATH(260) 的绝对路径，自动添加 <c>\\?\</c> 长路径前缀以突破 Windows 路径长度限制。</para>
        /// </summary>
        /// <param name="filePath">待校验的文件路径。</param>
        /// <returns>规范化后的路径（长路径已添加 <c>\\?\</c> 前缀）。</returns>
        /// <exception cref="ArgumentException">路径为空、空白或包含非法字符。</exception>
        private static string ThrowIfInvalidPath(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("文件路径不能为空。", nameof(filePath));

            char[] invalidChars = Path.GetInvalidPathChars();
            if (filePath.Any(c => invalidChars.Contains(c)))
                throw new ArgumentException("文件路径包含非法字符。", nameof(filePath));

            // Windows 长路径支持：对超过 MAX_PATH(260) 的绝对路径添加 \\?\ 前缀以突破限制
            return NormalizeLongPath(filePath);
        }

        /// <summary>
        /// 为绝对路径添加 <c>\\?\</c> 长路径前缀以突破 Windows MAX_PATH(260) 限制。
        /// <para>仅对超过 260 字符的绝对路径生效；相对路径和已带前缀的路径原样返回。
        /// 注意：添加 <c>\\?\</c> 前缀后路径不再支持 <c>.</c>/<c>..</c> 相对组件，调用方应传入绝对路径。</para>
        /// </summary>
        /// <param name="filePath">原始文件路径。</param>
        /// <returns>规范化后的路径；短路径原样返回。</returns>
        private static string NormalizeLongPath(string filePath)
        {
            // 短路径无需处理
            if (filePath.Length <= 260)
                return filePath;

            // 已带长路径前缀
            if (filePath.StartsWith(@"\\?\", StringComparison.Ordinal))
                return filePath;

            // UNC 路径：\\server\share\... → \\?\UNC\server\share\...
            if (filePath.StartsWith(@"\\", StringComparison.Ordinal))
                return @"\\?\UNC\" + filePath.Substring(2);

            // 盘符绝对路径：C:\... → \\?\C:\...
            if (filePath.Length >= 2 && filePath[1] == ':')
                return @"\\?\" + filePath;

            // 相对路径无法添加前缀，原样返回
            return filePath;
        }

        /// <summary>
        /// 属性与 Excel 列名的映射关系。
        /// <para>用于 <see cref="GetPropertyMaps{T}"/> 缓存，避免每次导入都反射 + 查特性。</para>
        /// </summary>
        private sealed class PropertyColumnMap
        {
            /// <summary>属性反射信息。</summary>
            public PropertyInfo Property { get; }

            /// <summary>Excel 列名（[DisplayName] 优先，否则属性名）。</summary>
            public string ColumnName { get; }

            public PropertyColumnMap(PropertyInfo property, string columnName)
            {
                Property = property;
                ColumnName = columnName;
            }
        }
    }
}