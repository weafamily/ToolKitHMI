using System.Collections.Concurrent;
using System.ComponentModel;
using System.Data;
using System.Globalization;
using System.IO;
using System.Reflection;
using Syncfusion.XlsIO;

namespace ToolKitHMI.Services.Excel
{
    /// <summary>
    /// 基于 Syncfusion.XlsIO 的 <see cref="IExcelService"/> 实现。
    /// <para>
    /// <b>依赖隔离</b>：所有 Syncfusion 专属类型（<see cref="ExcelEngine"/>/IWorkbook/IWorksheet/IRange）
    /// 仅在本文件内部出现，对外仅暴露 <see cref="IExcelService"/> 与标准 .NET 类型，实现对 ViewModel 的完全解耦。
    /// </para>
    /// <para><b>设计说明：</b></para>
    /// <list type="bullet">
    /// <item>每次读写操作创建独立的 <see cref="ExcelEngine"/>（using 包裹自动释放），避免共享状态带来的线程安全问题；
    /// 引擎实例化开销相对文件 IO 可忽略，UI 工具场景下完全可接受，且天然支持并发异步调用。</item>
    /// <item>异步方法通过 <see cref="Task.Run"/> 投递到线程池，避免阻塞 WPF UI 线程。</item>
    /// <item>实体属性→列名映射的反射结果使用 <see cref="ConcurrentDictionary{TKey, TValue}"/> 缓存，减少重复反射开销。</item>
    /// </list>
    /// </summary>
    public sealed class ExcelService : IExcelService
    {
        private readonly ILogService _log;

        /// <summary>实体类型 → 属性/列名映射缓存（每个 T 仅反射一次）。</summary>
        private static readonly ConcurrentDictionary<Type, PropertyColumnMap[]> _mapCache = new();

        public ExcelService(ILogService log)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        #region 读取

        /// <inheritdoc/>
        public DataTable ReadExcelToDataTable(string filePath, string sheetName = "Sheet1")
        {
            ThrowIfInvalidPath(filePath);
            if (!File.Exists(filePath))
                throw new FileNotFoundException("Excel 文件不存在。", filePath);

            try
            {
                using var engine = new ExcelEngine();
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var workbook = engine.Excel.Workbooks.Open(stream);
                var sheet = GetWorksheet(workbook, sheetName);
                var dt = SheetToDataTable(sheet);
                workbook.Close();
                return dt;
            }
            catch (Exception ex)
            {
                _log.Error(ex, $"读取 Excel 到 DataTable 失败: {filePath} [{sheetName}]");
                throw;
            }
        }

        /// <inheritdoc/>
        public Task<DataTable> ReadExcelToDataTableAsync(string filePath, string sheetName = "Sheet1")
            => Task.Run(() => ReadExcelToDataTable(filePath, sheetName));

        /// <inheritdoc/>
        public List<T> ReadExcelToList<T>(string filePath, string sheetName = "Sheet1") where T : new()
        {
            ThrowIfInvalidPath(filePath);
            if (!File.Exists(filePath))
                throw new FileNotFoundException("Excel 文件不存在。", filePath);

            try
            {
                using var engine = new ExcelEngine();
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var workbook = engine.Excel.Workbooks.Open(stream);
                var sheet = GetWorksheet(workbook, sheetName);
                var list = SheetToList<T>(sheet);
                workbook.Close();
                return list;
            }
            catch (Exception ex)
            {
                _log.Error(ex, $"读取 Excel 到实体集合失败: {filePath} [{sheetName}]");
                throw;
            }
        }

        /// <inheritdoc/>
        public Task<List<T>> ReadExcelToListAsync<T>(string filePath, string sheetName = "Sheet1") where T : new()
            => Task.Run(() => ReadExcelToList<T>(filePath, sheetName));

        #endregion

        #region 写入

        /// <inheritdoc/>
        public void WriteDataTableToExcel(DataTable data, string filePath, string sheetName = "Sheet1", bool createNewFile = true)
        {
            ThrowIfInvalidPath(filePath);
            ArgumentNullException.ThrowIfNull(data);

            try
            {
                using var engine = new ExcelEngine();
                IWorkbook workbook;
                IWorksheet sheet;

                if (createNewFile || !File.Exists(filePath))
                {
                    workbook = engine.Excel.Workbooks.Create(1);
                    sheet = workbook.Worksheets[0];
                    sheet.Name = MakeValidSheetName(sheetName, workbook);
                }
                else
                {
                    using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    workbook = engine.Excel.Workbooks.Open(fs);
                    sheet = FindOrCreateSheet(workbook, sheetName);
                    sheet.UsedRange.Clear(); // 清空原内容，避免残留旧数据
                }

                WriteDataTableToSheet(sheet, data);
                SaveWorkbook(workbook, filePath);
                workbook.Close();
            }
            catch (Exception ex)
            {
                _log.Error(ex, $"写入 DataTable 到 Excel 失败: {filePath} [{sheetName}]");
                throw;
            }
        }

        /// <inheritdoc/>
        public Task WriteDataTableToExcelAsync(DataTable data, string filePath, string sheetName = "Sheet1", bool createNewFile = true)
            => Task.Run(() => WriteDataTableToExcel(data, filePath, sheetName, createNewFile));

        /// <inheritdoc/>
        public void ExportListToExcel<T>(IEnumerable<T> data, string filePath, string sheetName = "Sheet1")
        {
            ThrowIfInvalidPath(filePath);
            ArgumentNullException.ThrowIfNull(data);

            try
            {
                using var engine = new ExcelEngine();
                var workbook = engine.Excel.Workbooks.Create(1);
                var sheet = workbook.Worksheets[0];
                sheet.Name = MakeValidSheetName(sheetName, workbook);

                WriteListToSheet(sheet, data);
                SaveWorkbook(workbook, filePath);
                workbook.Close();
            }
            catch (Exception ex)
            {
                _log.Error(ex, $"导出实体集合到 Excel 失败: {filePath} [{sheetName}]");
                throw;
            }
        }

        /// <inheritdoc/>
        public Task ExportListToExcelAsync<T>(IEnumerable<T> data, string filePath, string sheetName = "Sheet1")
            => Task.Run(() => ExportListToExcel(data, filePath, sheetName));

        #endregion

        #region 读取辅助

        /// <summary>
        /// 将 Sheet 转换为 DataTable。
        /// 策略：首行列头（空列头忽略）、空单元格→DBNull、中间空行保留、尾部连续空行裁剪。
        /// </summary>
        private static DataTable SheetToDataTable(IWorksheet sheet)
        {
            var dt = new DataTable(sheet.Name);
            var used = sheet.UsedRange;
            int lastRow = used.LastRow;
            int lastCol = used.LastColumn;
            if (lastRow < 1 || lastCol < 1) return dt;

            // 第一行作为列头（跳过空列头），处理重名列
            var colIndices = new List<int>();
            for (int c = 1; c <= lastCol; c++)
            {
                var header = GetCellText(sheet[1, c]);
                if (string.IsNullOrWhiteSpace(header)) continue;

                var name = header.Trim();
                var unique = name;
                int suffix = 2;
                while (dt.Columns.Contains(unique)) { unique = $"{name}_{suffix}"; suffix++; }
                dt.Columns.Add(unique, typeof(string));
                colIndices.Add(c);
            }
            if (colIndices.Count == 0) return dt;

            // 从第二行开始读取，暂存连续空行，遇到非空行时再提交（裁剪尾部空行）
            var pendingEmptyRows = new List<DataRow>();
            for (int r = 2; r <= lastRow; r++)
            {
                var row = dt.NewRow();
                bool allEmpty = true;
                for (int i = 0; i < colIndices.Count; i++)
                {
                    var val = GetCellText(sheet[r, colIndices[i]]);
                    if (!string.IsNullOrEmpty(val)) allEmpty = false;
                    row[i] = val ?? (object)DBNull.Value;
                }

                if (allEmpty)
                {
                    pendingEmptyRows.Add(row);
                }
                else
                {
                    foreach (var er in pendingEmptyRows) dt.Rows.Add(er);
                    pendingEmptyRows.Clear();
                    dt.Rows.Add(row);
                }
            }
            // 尾部 pendingEmptyRows 直接丢弃
            return dt;
        }

        /// <summary>
        /// 将 Sheet 转换为实体集合。列名匹配优先级：[DisplayName] &gt; 属性名（忽略大小写）。
        /// </summary>
        private List<T> SheetToList<T>(IWorksheet sheet) where T : new()
        {
            var result = new List<T>();
            var used = sheet.UsedRange;
            int lastRow = used.LastRow;
            int lastCol = used.LastColumn;
            if (lastRow < 1 || lastCol < 1) return result;

            // 收集首行列头（按列索引）
            var headers = new string?[lastCol + 1]; // 1-based
            for (int c = 1; c <= lastCol; c++)
                headers[c] = GetCellText(sheet[1, c])?.Trim();

            // 属性→列索引映射
            var maps = GetPropertyMaps<T>();
            var propToCol = new List<(PropertyColumnMap Map, int Col)>();
            foreach (var map in maps)
            {
                for (int c = 1; c <= lastCol; c++)
                {
                    if (string.Equals(headers[c], map.ColumnName, StringComparison.OrdinalIgnoreCase))
                    {
                        propToCol.Add((map, c));
                        break;
                    }
                }
            }
            if (propToCol.Count == 0) return result;

            for (int r = 2; r <= lastRow; r++)
            {
                var obj = new T();
                bool anyValue = false;
                foreach (var (map, col) in propToCol)
                {
                    var raw = GetCellText(sheet[r, col]);
                    if (string.IsNullOrEmpty(raw)) continue; // 空单元格保持默认值

                    anyValue = true;
                    var converted = ConvertValue(raw, map.Property, r, map.ColumnName);
                    if (converted != null)
                        map.Property.SetValue(obj, converted);
                }
                if (anyValue) result.Add(obj); // 跳过全空行
            }
            return result;
        }

        /// <summary>获取单元格文本，空单元格返回 null。</summary>
        private static string? GetCellText(IRange range)
        {
            var v = range.Value;
            return string.IsNullOrEmpty(v) ? null : v;
        }

        /// <summary>获取指定名称的 Sheet，不存在时回退到第一个 Sheet。</summary>
        private IWorksheet GetWorksheet(IWorkbook workbook, string sheetName)
        {
            for (int i = 0; i < workbook.Worksheets.Count; i++)
            {
                if (string.Equals(workbook.Worksheets[i].Name, sheetName, StringComparison.OrdinalIgnoreCase))
                    return workbook.Worksheets[i];
            }
            if (workbook.Worksheets.Count > 0)
            {
                _log.Warn($"Sheet '{sheetName}' 不存在，回退到第一个 Sheet '{workbook.Worksheets[0].Name}'。");
                return workbook.Worksheets[0];
            }
            throw new InvalidOperationException($"工作簿中不存在名为 '{sheetName}' 的 Sheet，且无任何 Sheet 可回退。");
        }

        #endregion

        #region 写入辅助

        private static void WriteDataTableToSheet(IWorksheet sheet, DataTable data)
        {
            // 列头
            for (int c = 0; c < data.Columns.Count; c++)
                sheet[1, c + 1].Value = data.Columns[c].ColumnName;

            // 数据
            for (int r = 0; r < data.Rows.Count; r++)
            {
                for (int c = 0; c < data.Columns.Count; c++)
                    SetCellValue(sheet[r + 2, c + 1], data.Rows[r][c]);
            }
        }

        private static void WriteListToSheet<T>(IWorksheet sheet, IEnumerable<T> data)
        {
            var maps = GetPropertyMaps<T>();

            // 列头
            for (int i = 0; i < maps.Length; i++)
                sheet[1, i + 1].Value = maps[i].ColumnName;

            // 数据
            int row = 2;
            foreach (var item in data)
            {
                if (item == null) continue;
                for (int i = 0; i < maps.Length; i++)
                {
                    var val = maps[i].Property.GetValue(item);
                    SetCellValue(sheet[row, i + 1], val);
                }
                row++;
            }
        }

        /// <summary>
        /// 按值类型写入单元格，避免数值被存为文本。
        /// </summary>
        private static void SetCellValue(IRange range, object? value)
        {
            if (value == null || value == DBNull.Value) return;
            switch (value)
            {
                case DateTime dt:
                    range.DateTime = dt;
                    range.NumberFormat = "yyyy-MM-dd HH:mm:ss";
                    break;
                case bool b:
                    range.Boolean = b;
                    break;
                case string s:
                    range.Value = s;
                    break;
                default:
                    // 数值类型统一转 double 写入（兼容 int/long/float/decimal/short/byte 等）
                    if (value is IConvertible)
                    {
                        try { range.Number = Convert.ToDouble(value, CultureInfo.InvariantCulture); }
                        catch { range.Value = value.ToString(); }
                    }
                    else
                    {
                        range.Value = value.ToString();
                    }
                    break;
            }
        }

        /// <summary>查找已存在 Sheet，不存在则创建。</summary>
        private static IWorksheet FindOrCreateSheet(IWorkbook workbook, string sheetName)
        {
            for (int i = 0; i < workbook.Worksheets.Count; i++)
            {
                if (string.Equals(workbook.Worksheets[i].Name, sheetName, StringComparison.OrdinalIgnoreCase))
                    return workbook.Worksheets[i];
            }
            var sheet = workbook.Worksheets.Create();
            sheet.Name = MakeValidSheetName(sheetName, workbook);
            return sheet;
        }

        /// <summary>
        /// 生成合法且不重复的 Sheet 名称（Syncfusion 限制：≤31 字符，且不含 \ / ? * [ ] :）。
        /// </summary>
        private static string MakeValidSheetName(string name, IWorkbook workbook)
        {
            if (string.IsNullOrWhiteSpace(name)) name = "Sheet1";
            foreach (var ch in new[] { '\\', '/', '?', '*', '[', ']', ':' })
                name = name.Replace(ch, '_');

            var existing = new HashSet<string>(workbook.Worksheets.Count, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < workbook.Worksheets.Count; i++)
                existing.Add(workbook.Worksheets[i].Name);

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
        /// 使用路径重载 <see cref="IWorkbook.SaveAs(string)"/>，由 Syncfusion 按扩展名
        /// （.xlsx/.xls/.csv）自动识别保存格式，避免对不存在枚举值 ExcelVersion.CSV 的依赖。
        /// </summary>
        private static void SaveWorkbook(IWorkbook workbook, string filePath)
        {
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            workbook.SaveAs(filePath);
        }

        #endregion

        #region 反射与类型转换

        /// <summary>
        /// 获取类型 T 的可写属性及其对应列名（[DisplayName] &gt; 属性名），带缓存。
        /// </summary>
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
        /// 将单元格文本转换为目标属性类型。空值返回 null（由调用方保持默认值）；转换失败记录日志并返回 null。
        /// </summary>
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
                    // 兼容 Excel 日期序列号
                    if (double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var serial))
                        return DateTime.FromOADate(serial);
                    throw new FormatException("无法识别的日期格式");
                }

                // 数值类型：先解析为 double 再转换，兼容 "1.00" 等带格式字符串
                if (double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var num))
                    return Convert.ChangeType(num, targetType, CultureInfo.InvariantCulture);

                // 兜底
                return Convert.ChangeType(raw, targetType, CultureInfo.InvariantCulture);
            }
            catch (Exception ex)
            {
                _log.Warn($"第 {row} 行列 '{column}' 值 \"{raw}\" 转换为 {property.PropertyType.Name} 失败，已使用默认值。({ex.Message})");
                return null;
            }
        }

        #endregion

        private static void ThrowIfInvalidPath(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("文件路径不能为空。", nameof(filePath));
        }

        /// <summary>属性与列名映射。</summary>
        private sealed class PropertyColumnMap
        {
            public PropertyInfo Property { get; }
            public string ColumnName { get; }
            public PropertyColumnMap(PropertyInfo property, string columnName)
            {
                Property = property;
                ColumnName = columnName;
            }
        }
    }
}
