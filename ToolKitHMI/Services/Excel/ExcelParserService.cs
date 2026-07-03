using System.Collections.ObjectModel;
using System.Data;
using System.IO;
using System.Text.RegularExpressions;
using Syncfusion.XlsIO;
using ToolKitHMI.Models.ExcelParser;
using ToolKitHMI.Services;

namespace ToolKitHMI.Services.Excel
{
    public interface IExcelParserService
    {
        Task<List<SignalRecord>> ParseEprmSignalsAsync(string filePath);
    }

    public sealed class ExcelParserService : IExcelParserService
    {
        private readonly ILogService _log;

        private const string InputSignalColumn = "INPUT输入信号";
        private const string DataTypeColumn = "数据类型";
        private const string OutputSignalColumn = "OUTPUT输出信号";

        public ExcelParserService(ILogService log)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        public async Task<List<SignalRecord>> ParseEprmSignalsAsync(string filePath)
        {
            return await Task.Run(() => ParseEprmSignalsSync(filePath));
        }

        private List<SignalRecord> ParseEprmSignalsSync(string filePath)
        {
            var allRecords = new List<SignalRecord>();

            using var engine = new Syncfusion.XlsIO.ExcelEngine();
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            IWorkbook? workbook = null;
            try
            {
                workbook = engine.Excel.Workbooks.Open(stream);

                for (int i = 0; i < workbook.Worksheets.Count; i++)
                {
                    var sheetName = workbook.Worksheets[i].Name;
                    var records = ParseSheetSync(workbook, sheetName);
                    allRecords.AddRange(records);
                    _log.Info($"Sheet [{sheetName}] 解析完成，共 {records.Count} 条 EPRM 信号");
                }
            }
            finally
            {
                workbook?.Close();
            }

            AssignGroupNames(allRecords);
            CheckDataTypeConsistency(allRecords);

            // 过滤规则：
            //   - 组条目数 == 2 时，始终显示（即使 DataTypeConsistent == No）
            //   - 组条目数 != 2 且 DataTypeConsistent == No 时，不显示
            var displayRecords = allRecords.GroupBy(r => r.GroupName)
                .Where(g => g.Count() == 2 || g.All(r => r.DataTypeConsistent == DataTypeConsistency.Yes))
                .SelectMany(g => g)
                .ToList();

            return displayRecords;
        }

        private void AssignGroupNames(List<SignalRecord> records)
        {
            foreach (var record in records)
            {
                record.GroupName = ExtractGroupName(record.InterfaceName);
            }
        }

        private void CheckDataTypeConsistency(List<SignalRecord> records)
        {
            var groups = records.GroupBy(r => r.GroupName).ToList();
            
            foreach (var group in groups)
            {
                if (group.Count() != 2)
                {
                    foreach (var record in group)
                    {
                        record.DataTypeConsistent = DataTypeConsistency.No;
                    }
                    continue;
                }

                var dataTypes = group.Select(r => r.DataType.Trim()).Distinct().ToList();
                bool isConsistent = dataTypes.Count <= 1 || 
                                   (dataTypes.Count == 2 && dataTypes.Contains(string.Empty));
                
                foreach (var record in group)
                {
                    record.DataTypeConsistent = isConsistent ? DataTypeConsistency.Yes : DataTypeConsistency.No;
                }
            }
        }

        private string ExtractGroupName(string interfaceName)
        {
            if (string.IsNullOrWhiteSpace(interfaceName))
                return "未知";

            var pattern = @"^(?:VtOUT_|VtINP_|VinINP_|VinOUT_|VmOUT_|VoutOUT_|VoutINP_)?[A-Z]+_([A-Za-z0-9_]+?)(?:FromEE|ToEE|From|To|_struct|_enum|$)";
            
            var match = Regex.Match(interfaceName, pattern);
            if (match.Success && !string.IsNullOrEmpty(match.Groups[1].Value))
            {
                return match.Groups[1].Value;
            }

            var parts = interfaceName.Split('_');
            if (parts.Length >= 3)
            {
                return parts[2];
            }

            return interfaceName;
        }

        private List<SignalRecord> ParseSheetSync(IWorkbook workbook, string sheetName)
        {
            var result = new List<SignalRecord>();

            try
            {
                var sheet = GetWorksheet(workbook, sheetName);
                var used = sheet.UsedRange;
                int lastRow = used.LastRow;
                int lastCol = used.LastColumn;

                if (lastRow < 1 || lastCol < 1)
                {
                    _log.Warn($"Sheet [{sheetName}] 为空");
                    return result;
                }

                int headerRow = FindHeaderRow(sheet, lastRow, lastCol);
                if (headerRow == -1)
                {
                    _log.Warn($"Sheet [{sheetName}] 未找到包含列头的行");
                    return result;
                }

                _log.Info($"Sheet [{sheetName}] 列头在行 {headerRow}");

                int inputSignalIdx = -1;
                int inputRemarkIdx = -1;
                int dataTypeIdx = -1;
                int outputSignalIdx = -1;
                int outputRemarkIdx = -1;
                int enumStructIdx = -1;

                for (int c = 1; c <= lastCol; c++)
                {
                    var header = GetCellText(sheet[headerRow, c]);
                    if (string.IsNullOrWhiteSpace(header)) continue;

                    var colName = header.Trim();
                    if (colName.Contains(InputSignalColumn) || 
                        colName.Contains("INPUT") && colName.Contains("信号") ||
                        colName.Contains("INPUT") && colName.Contains("输入") ||
                        colName.Contains("INPUT") && !colName.Contains("OUTPUT"))
                        inputSignalIdx = c;
                    else if (colName.Contains(DataTypeColumn) || 
                             colName.Contains("数据") && colName.Contains("类型"))
                        dataTypeIdx = c;
                    else if (colName.Contains(OutputSignalColumn) || 
                             colName.Contains("OUTPUT") && colName.Contains("信号") ||
                             colName.Contains("OUTPUT") && colName.Contains("输出") ||
                             colName.Contains("OUTPUT"))
                        outputSignalIdx = c;
                    else if (colName.Contains("ENUM") || colName.Contains("STRUCT"))
                        enumStructIdx = c;
                }

                for (int c = 1; c <= lastCol; c++)
                {
                    var header = GetCellText(sheet[headerRow, c]);
                    if (string.IsNullOrWhiteSpace(header)) continue;

                    var colName = header.Trim();
                    if (colName.Contains("Remark", StringComparison.OrdinalIgnoreCase))
                    {
                        if (outputSignalIdx >= 0 && c > outputSignalIdx)
                            outputRemarkIdx = c;
                        else if (inputSignalIdx >= 0 && c > inputSignalIdx)
                            inputRemarkIdx = c;
                    }
                }

                _log.Info($"Sheet [{sheetName}] 列索引: " +
                    $"INPUT信号={inputSignalIdx}, INPUTRemark={inputRemarkIdx}, " +
                    $"OUTPUT信号={outputSignalIdx}, OUTPUTRemark={outputRemarkIdx}");

                if (inputSignalIdx == -1 && outputSignalIdx == -1)
                {
                    _log.Warn($"Sheet [{sheetName}] 未找到 INPUT信号 或 OUTPUT信号 列");
                    return result;
                }

                if (inputRemarkIdx == -1 && outputRemarkIdx == -1)
                {
                    _log.Warn($"Sheet [{sheetName}] 未找到 Input Remark 或 Output Remark 列，跳过解析");
                    return result;
                }

                for (int r = headerRow + 1; r <= lastRow; r++)
                {
                    if (inputSignalIdx >= 0 && inputRemarkIdx >= 0)
                    {
                        var signalName = GetCellText(sheet[r, inputSignalIdx])?.Trim() ?? string.Empty;
                        if (!string.IsNullOrWhiteSpace(signalName))
                        {
                            var remark = GetCellText(sheet[r, inputRemarkIdx])?.Trim() ?? string.Empty;
                            if (remark.Contains("CDD_E2", StringComparison.OrdinalIgnoreCase) && 
                                !HasStrikethrough(sheet[r, inputRemarkIdx]))
                            {
                                result.Add(new SignalRecord
                                {
                                    SignalType = SignalType.Input,
                                    InterfaceName = signalName,
                                    DataType = dataTypeIdx >= 0 ? (GetCellText(sheet[r, dataTypeIdx])?.Trim() ?? string.Empty) : string.Empty
                                });
                            }
                        }
                    }

                    if (outputSignalIdx >= 0 && outputRemarkIdx >= 0)
                    {
                        var signalName = GetCellText(sheet[r, outputSignalIdx])?.Trim() ?? string.Empty;
                        if (!string.IsNullOrWhiteSpace(signalName))
                        {
                            var remark = GetCellText(sheet[r, outputRemarkIdx])?.Trim() ?? string.Empty;
                            if (remark.Contains("CDD_E2", StringComparison.OrdinalIgnoreCase) && 
                                !HasStrikethrough(sheet[r, outputRemarkIdx]))
                            {
                                result.Add(new SignalRecord
                                {
                                    SignalType = SignalType.Output,
                                    InterfaceName = signalName,
                                    DataType = enumStructIdx >= 0 ? (GetCellText(sheet[r, enumStructIdx])?.Trim() ?? string.Empty) : string.Empty
                                });
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _log.Error(ex, $"解析 Sheet [{sheetName}] 失败");
                throw;
            }

            return result;
        }

        private bool HasStrikethrough(IRange cell)
        {
            if (cell == null) return false;
            
            var font = cell.CellStyle.Font;
            if (font != null)
            {
                return font.Strikethrough;
            }
            
            return false;
        }

        private int FindHeaderRow(Syncfusion.XlsIO.IWorksheet sheet, int lastRow, int lastCol)
        {
            for (int r = 1; r <= Math.Min(lastRow, 20); r++)
            {
                for (int c = 1; c <= lastCol; c++)
                {
                    var text = GetCellText(sheet[r, c]);
                    if (string.IsNullOrWhiteSpace(text)) continue;

                    var trimmed = text.Trim();
                    if (trimmed.Contains(InputSignalColumn) || 
                        trimmed.Contains(OutputSignalColumn) ||
                        (trimmed.Contains("INPUT") && trimmed.Contains("信号")) ||
                        (trimmed.Contains("OUTPUT") && trimmed.Contains("信号")))
                    {
                        return r;
                    }
                }
            }
            return -1;
        }

        private static string? GetCellText(Syncfusion.XlsIO.IRange range)
        {
            if (range == null) return null;
            var v = range.Value;
            return string.IsNullOrEmpty(v) ? null : v;
        }

        private Syncfusion.XlsIO.IWorksheet GetWorksheet(IWorkbook workbook, string sheetName)
        {
            for (int i = 0; i < workbook.Worksheets.Count; i++)
            {
                if (string.Equals(workbook.Worksheets[i].Name, sheetName, StringComparison.OrdinalIgnoreCase))
                    return workbook.Worksheets[i];
            }
            if (workbook.Worksheets.Count > 0)
            {
                _log.Warn($"Sheet '{sheetName}' 不存在，回退到第一个 Sheet '{workbook.Worksheets[0].Name}'");
                return workbook.Worksheets[0];
            }
            throw new InvalidOperationException($"工作簿中不存在名为 '{sheetName}' 的 Sheet，且无任何 Sheet 可回退");
        }
    }
}