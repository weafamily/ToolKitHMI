using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using ClosedXML.Excel;
using Allinone.Services;
using Allinone.Services.Excel.Common;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Excel
{
    /// <summary>
    /// 基于 ClosedXML 的 SignalList CDD 模块拆分器。
    /// <para><b>解析逻辑：</b></para>
    /// <list type="number">
    /// <item>遍历工作簿所有 Sheet；</item>
    /// <item>自动识别列头行（前 20 行内搜索白名单列名）；</item>
    /// <item>定位 INPUT 输入信号 / OUTPUT 输出信号 / 各自的 Remark 等列；</item>
    /// <item>从 Remark 提取 <c>#CDD_XXX#</c> 标记作为 CDD 模块名（如 <c>CDD_E2</c> / <c>CDD_BMS</c>）；</item>
    /// <item>跳过被删除线标记的废弃信号；</item>
    /// <item>输出扁平信号列表，由调用方按模块建 Sheet（每 Sheet 输入在前、输出在后）。</item>
    /// </list>
    /// <para><b>列布局</b>：与 <see cref="EPRMSignalParserService"/> 一致（B70KS_Model_SignalList_R.xlsx 各组件 Sheet，固定 17 列）。
    /// 列名白名单与规范化逻辑直接沿用其已验证实现，确保同一份 Excel 正确解析。</para>
    /// <para><b>关于直接使用 ClosedXML</b>：需要读取单元格删除线样式判断信号是否废弃，通用 Excel 接口不具备该能力，故核心解析保留直接使用 ClosedXML。</para>
    /// </summary>
    public sealed class CddSignalSplitterService : ICddSignalSplitterService
    {
        private readonly ILogService _log;

        /// <summary>逻辑列枚举（用于白名单字典的键）。</summary>
        private enum ColumnKey
        {
            InputSignal,
            OutputSignal,
            DataType,
            EnumStruct,
            InputRemark,
            OutputRemark,
            InputSpecial,
            OutputSpecial,
            InputDescription,
            InputDetailDescription,
            OutputDescription,
            OutputDetailDescription
        }

        /// <summary>列名白名单字典：每个逻辑列对应的所有合法列名别名（精确匹配，不区分大小写）。</summary>
        private static readonly Dictionary<ColumnKey, string[]> _columnAliases = new()
        {
            [ColumnKey.InputSignal] = new[]
            {
                "INPUT输入信号", "INPUT 输入信号", "INPUT信号", "INPUT 信号",
                "输入信号", "INPUT输入", "INPUT 输入",
                "Input Signal", "InputSignal", "INPUT_SIGNAL"
            },
            [ColumnKey.OutputSignal] = new[]
            {
                "OUTPUT输出信号", "OUTPUT 输出信号", "OUTPUT信号", "OUTPUT 信号",
                "输出信号", "OUTPUT输出", "OUTPUT 输出",
                "Output Signal", "OutputSignal", "OUTPUT_SIGNAL"
            },
            [ColumnKey.DataType] = new[]
            {
                "数据类型", "DataType", "Data Type", "DATA_TYPE", "类型"
            },
            [ColumnKey.EnumStruct] = new[]
            {
                "ENUM", "STRUCT", "Enum/Struct", "枚举结构", "枚举/结构",
                "ENUM STRUCT", "ENUM/STRUCT"
            },
            [ColumnKey.InputRemark] = new[]
            {
                "INPUTRemark", "INPUT Remark", "InputRemark", "INPUT_Remark",
                "Input Remark", "输入备注", "备注(输入)", "输入Remark"
            },
            [ColumnKey.OutputRemark] = new[]
            {
                "OUTPUTRemark", "OUTPUT Remark", "OutputRemark", "OUTPUT_Remark",
                "Output Remark", "输出备注", "备注(输出)", "输出Remark"
            },
            [ColumnKey.InputSpecial] = new[]
            {
                "INPUT特殊接口", "INPUT 特殊接口", "INPUT特殊接口信号处理方式",
                "INPUT 特殊接口信号处理方式", "Input Special", "InputSpecial",
                "INPUT_SPECIAL", "特殊接口(输入)", "特殊接口 （输入）",
                "输入特殊接口", "特殊接口(INPUT)", "特殊接口 （INPUT）",
                "CAN/E2信号处理方式(输入)", "CAN/E2 信号处理方式(输入)",
                "CAN/E2(输入)", "CAN/E2 (输入)", "CAN/E2（输入）",
                "特殊接口信号处理方式(输入)", "特殊接口信号处理方式(INPUT)",
                "特殊接口信号处理方式（输入）", "特殊接口信号处理方式（INPUT）",
                "特殊接口(CAN/E2)信号处理方式", "特殊接口(CAN/E2) 信号处理方式",
                "特殊接口 （CAN/E2） 信号处理方式", "特殊接口（CAN/E2）信号处理方式",
                "特殊接口(CAN/E2)", "特殊接口 （CAN/E2）",
                "特殊接口CAN/E2信号处理方式", "特殊接口 CAN/E2 信号处理方式",
                "INPUT特殊接口(CAN/E2)", "INPUT 特殊接口(CAN/E2)",
                "INPUT特殊接口(CAN/E2)信号处理方式",
                "INPUT 特殊接口(CAN/E2) 信号处理方式",
                "特殊接口(CAN/E2)信", "特殊接口(CAN/E2) 信",
                "特殊接口（CAN/E2）信"
            },
            [ColumnKey.OutputSpecial] = new[]
            {
                "OUTPUT特殊接口", "OUTPUT 特殊接口", "OUTPUT特殊接口信号处理方式",
                "OUTPUT 特殊接口信号处理方式", "Output Special", "OutputSpecial",
                "OUTPUT_SPECIAL", "特殊接口(输出)", "特殊接口 （输出）",
                "输出特殊接口", "特殊接口(OUTPUT)", "特殊接口 （OUTPUT）",
                "CAN/E2信号处理方式(输出)", "CAN/E2 信号处理方式(输出)",
                "CAN/E2(输出)", "CAN/E2 (输出)", "CAN/E2（输出）",
                "特殊接口信号处理方式(输出)", "特殊接口信号处理方式(OUTPUT)",
                "特殊接口信号处理方式（输出）", "特殊接口信号处理方式（OUTPUT）",
                "特殊接口(CAN/E2)信号处理方式", "特殊接口(CAN/E2) 信号处理方式",
                "特殊接口 （CAN/E2） 信号处理方式", "特殊接口（CAN/E2）信号处理方式",
                "特殊接口(CAN/E2)", "特殊接口 （CAN/E2）",
                "特殊接口CAN/E2信号处理方式", "特殊接口 CAN/E2 信号处理方式",
                "OUTPUT特殊接口(CAN/E2)", "OUTPUT 特殊接口(CAN/E2)",
                "OUTPUT特殊接口(CAN/E2)信号处理方式",
                "OUTPUT 特殊接口(CAN/E2) 信号处理方式",
                "特殊接口(CAN/E2)信", "特殊接口(CAN/E2) 信",
                "特殊接口（CAN/E2）信"
            },
            [ColumnKey.InputDescription] = new[]
            {
                "输入说明", "INPUT说明", "INPUT 说明",
                "InputDescription", "INPUT_DESCRIPTION",
                "输入信号说明", "INPUT输入说明", "INPUT 输入说明"
            },
            [ColumnKey.InputDetailDescription] = new[]
            {
                "输入详细说明", "INPUT详细说明", "INPUT 详细说明",
                "InputDetailDescription", "INPUT_DETAIL_DESCRIPTION",
                "输入信号详细说明", "INPUT输入详细说明", "INPUT 输入详细说明"
            },
            [ColumnKey.OutputDescription] = new[]
            {
                "输出说明", "OUTPUT说明", "OUTPUT 说明",
                "OutputDescription", "OUTPUT_DESCRIPTION",
                "输出信号说明", "OUTPUT输出说明", "OUTPUT 输出说明"
            },
            [ColumnKey.OutputDetailDescription] = new[]
            {
                "输出详细说明", "OUTPUT详细说明", "OUTPUT 详细说明",
                "OutputDetailDescription", "OUTPUT_DETAIL_DESCRIPTION",
                "输出信号详细说明", "OUTPUT输出详细说明", "OUTPUT 输出详细说明"
            }
        };

        /// <summary>CDD 模块标记正则：<c>#CDD_XXX#</c>，捕获组为模块名（如 <c>CDD_E2</c>）。</summary>
        private static readonly Regex _cddModuleRegex = new Regex(
            @"#(CDD_[^#]+)#",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public CddSignalSplitterService(ILogService log)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        /// <inheritdoc/>
        public async Task<CddSignalSplitResult> SplitByCddModuleAsync(string filePath, CancellationToken token = default)
        {
            return await Task.Run(() => SplitSync(filePath, token), token);
        }

        private CddSignalSplitResult SplitSync(string filePath, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ThrowIfInvalidPath(filePath);
            if (!File.Exists(filePath))
                throw new FileNotFoundException("Excel 文件不存在。", filePath);
            ExcelFileGuard.ThrowIfTooLarge(filePath, context: "CDD 信号拆分");

            var allRecords = new List<CddSignalRecord>();

            try
            {
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var workbook = new XLWorkbook(stream);

                int totalSheets = workbook.Worksheets.Count;
                _log.Info($"[CDD拆分] 开始解析，共 {totalSheets} 个 Sheet");

                foreach (var ws in workbook.Worksheets)
                {
                    token.ThrowIfCancellationRequested();
                    var records = ParseSheetSync(ws, token);
                    allRecords.AddRange(records);
                    _log.Info($"[CDD拆分] Sheet [{ws.Name}] 解析完成，共 {records.Count} 条信号");
                }
            }
            catch (Exception ex)
            {
                _log.Error(ex, $"[CDD拆分] 读取 Excel 文件失败: {filePath}");
                throw;
            }

            int classified = allRecords.Count(r => !string.IsNullOrEmpty(r.CddModule));
            int unclassified = allRecords.Count - classified;
            _log.Info($"[CDD拆分] 全部 {allRecords.Count} 条，已归类 {classified} 条，未分类 {unclassified} 条");
            return new CddSignalSplitResult(allRecords);
        }

        private List<CddSignalRecord> ParseSheetSync(IXLWorksheet ws, CancellationToken token)
        {
            var result = new List<CddSignalRecord>();
            var sheetName = ws.Name;

            try
            {
                var range = ws.RangeUsed();
                if (range == null)
                {
                    _log.Warn($"[CDD拆分] Sheet [{sheetName}] 为空");
                    return result;
                }

                int lastRow = range.LastRow().RowNumber();
                int lastCol = range.LastColumn().ColumnNumber();
                if (lastRow < 1 || lastCol < 1)
                {
                    _log.Warn($"[CDD拆分] Sheet [{sheetName}] 为空");
                    return result;
                }

                int headerRow = FindHeaderRow(ws, lastRow, lastCol);
                if (headerRow == -1)
                {
                    _log.Warn($"[CDD拆分] Sheet [{sheetName}] 未找到包含列头的行");
                    return result;
                }

                var colMap = IdentifyColumns(ws, headerRow, lastCol);
                int inputSignalIdx = colMap.GetValueOrDefault(ColumnKey.InputSignal, -1);
                int outputSignalIdx = colMap.GetValueOrDefault(ColumnKey.OutputSignal, -1);
                int dataTypeIdx = colMap.GetValueOrDefault(ColumnKey.DataType, -1);
                int enumStructIdx = colMap.GetValueOrDefault(ColumnKey.EnumStruct, -1);
                int inputRemarkIdx = colMap.GetValueOrDefault(ColumnKey.InputRemark, -1);
                int outputRemarkIdx = colMap.GetValueOrDefault(ColumnKey.OutputRemark, -1);
                int inputSpecialIdx = colMap.GetValueOrDefault(ColumnKey.InputSpecial, -1);
                int outputSpecialIdx = colMap.GetValueOrDefault(ColumnKey.OutputSpecial, -1);
                int inputDescIdx = colMap.GetValueOrDefault(ColumnKey.InputDescription, -1);
                int inputDetailIdx = colMap.GetValueOrDefault(ColumnKey.InputDetailDescription, -1);
                int outputDescIdx = colMap.GetValueOrDefault(ColumnKey.OutputDescription, -1);
                int outputDetailIdx = colMap.GetValueOrDefault(ColumnKey.OutputDetailDescription, -1);

                if (inputSignalIdx == -1 && outputSignalIdx == -1)
                {
                    _log.Warn($"[CDD拆分] Sheet [{sheetName}] 未找到 INPUT信号 或 OUTPUT信号 列");
                    return result;
                }

                if (inputRemarkIdx == -1 && outputRemarkIdx == -1)
                {
                    _log.Warn($"[CDD拆分] Sheet [{sheetName}] 未找到 Input Remark 或 Output Remark 列，跳过解析");
                    return result;
                }

                for (int r = headerRow + 1; r <= lastRow; r++)
                {
                    if ((r & 0xFF) == 0)
                        token.ThrowIfCancellationRequested();

                    if (inputSignalIdx >= 0 && inputRemarkIdx >= 0)
                    {
                        var signalName = GetCellText(ws.Cell(r, inputSignalIdx))?.Trim() ?? string.Empty;
                        if (!string.IsNullOrWhiteSpace(signalName))
                        {
                            var remarkCell = ws.Cell(r, inputRemarkIdx);
                            var remark = GetCellTextWithFormula(remarkCell)?.Trim() ?? string.Empty;
                            // 无 #CDD_XXX# 标记的信号归入「未分类」（CddModule 为空），避免静默丢数据
                            var module = ExtractCddModule(remark) ?? string.Empty;
                            if (!remarkCell.Style.Font.Strikethrough)
                            {
                                result.Add(new CddSignalRecord
                                {
                                    SignalType = SignalType.Input,
                                    CddModule = module,
                                    SignalName = signalName,
                                    DataType = dataTypeIdx >= 0 ? (GetCellText(ws.Cell(r, dataTypeIdx))?.Trim() ?? string.Empty) : string.Empty,
                                    SpecialProcessing = inputSpecialIdx >= 0 ? (GetCellText(ws.Cell(r, inputSpecialIdx))?.Trim() ?? string.Empty) : string.Empty,
                                    Description = inputDescIdx >= 0 ? (GetCellText(ws.Cell(r, inputDescIdx))?.Trim() ?? string.Empty) : string.Empty,
                                    DetailDescription = inputDetailIdx >= 0 ? (GetCellText(ws.Cell(r, inputDetailIdx))?.Trim() ?? string.Empty) : string.Empty,
                                    SourceSheet = sheetName,
                                    Remark = remark
                                });
                            }
                        }
                    }

                    if (outputSignalIdx >= 0 && outputRemarkIdx >= 0)
                    {
                        var signalName = GetCellText(ws.Cell(r, outputSignalIdx))?.Trim() ?? string.Empty;
                        if (!string.IsNullOrWhiteSpace(signalName))
                        {
                            var remarkCell = ws.Cell(r, outputRemarkIdx);
                            var remark = GetCellTextWithFormula(remarkCell)?.Trim() ?? string.Empty;
                            // 无 #CDD_XXX# 标记的信号归入「未分类」（CddModule 为空），避免静默丢数据
                            var module = ExtractCddModule(remark) ?? string.Empty;
                            if (!remarkCell.Style.Font.Strikethrough)
                            {
                                result.Add(new CddSignalRecord
                                {
                                    SignalType = SignalType.Output,
                                    CddModule = module,
                                    SignalName = signalName,
                                    DataType = enumStructIdx >= 0 ? (GetCellText(ws.Cell(r, enumStructIdx))?.Trim() ?? string.Empty) : string.Empty,
                                    SpecialProcessing = outputSpecialIdx >= 0 ? (GetCellText(ws.Cell(r, outputSpecialIdx))?.Trim() ?? string.Empty) : string.Empty,
                                    Description = outputDescIdx >= 0 ? (GetCellText(ws.Cell(r, outputDescIdx))?.Trim() ?? string.Empty) : string.Empty,
                                    DetailDescription = outputDetailIdx >= 0 ? (GetCellText(ws.Cell(r, outputDetailIdx))?.Trim() ?? string.Empty) : string.Empty,
                                    SourceSheet = sheetName,
                                    Remark = remark
                                });
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _log.Error(ex, $"[CDD拆分] 解析 Sheet [{sheetName}] 失败");
                throw;
            }

            return result;
        }

        /// <summary>从 Remark 文本提取 CDD 模块名（<c>#CDD_XXX#</c> → <c>CDD_XXX</c>）。</summary>
        private static string? ExtractCddModule(string remark)
        {
            if (string.IsNullOrEmpty(remark)) return null;

            string cleaned = remark.StartsWith("=") ? remark.Substring(1) : remark;
            var match = _cddModuleRegex.Match(cleaned);
            return match.Success ? match.Groups[1].Value : null;
        }

        private int FindHeaderRow(IXLWorksheet ws, int lastRow, int lastCol)
        {
            var signalKeys = new[] { ColumnKey.InputSignal, ColumnKey.OutputSignal };
            for (int r = 1; r <= Math.Min(lastRow, 20); r++)
            {
                for (int c = 1; c <= lastCol; c++)
                {
                    var text = GetCellText(ws.Cell(r, c));
                    if (string.IsNullOrWhiteSpace(text)) continue;
                    if (MatchesAnyAlias(text.Trim(), signalKeys))
                        return r;
                }
            }
            return -1;
        }

        private Dictionary<ColumnKey, int> IdentifyColumns(IXLWorksheet ws, int headerRow, int lastCol)
        {
            var result = new Dictionary<ColumnKey, int>();
            var allKeys = Enum.GetValues<ColumnKey>();

            for (int c = 1; c <= lastCol; c++)
            {
                var header = GetCellText(ws.Cell(headerRow, c));
                if (string.IsNullOrWhiteSpace(header)) continue;

                var colName = header.Trim();
                foreach (var key in allKeys)
                {
                    if (MatchesAlias(colName, key) && !result.ContainsKey(key))
                    {
                        result[key] = c;
                        break;
                    }
                }
            }

            return result;
        }

        private static bool MatchesAlias(string colName, ColumnKey key)
        {
            string normalized = NormalizeColumnName(colName);
            if (_columnAliases.TryGetValue(key, out var aliases))
            {
                foreach (var a in aliases)
                {
                    if (string.Equals(NormalizeColumnName(a), normalized, StringComparison.OrdinalIgnoreCase))
                        return true;
                }

                string noSpaceCol = RemoveAllSpaces(normalized);
                foreach (var a in aliases)
                {
                    if (string.Equals(RemoveAllSpaces(a), noSpaceCol, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        private static bool MatchesAnyAlias(string colName, IEnumerable<ColumnKey> keys)
        {
            return keys.Any(k => MatchesAlias(colName, k));
        }

        private static string RemoveAllSpaces(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            var chars = new char[s.Length];
            int len = 0;
            foreach (char c in s)
            {
                if (c != ' ') chars[len++] = c;
            }
            return len == s.Length ? s : new string(chars, 0, len);
        }

        private static string NormalizeColumnName(string colName)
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
                    if (!lastWasSpace && len > 0)
                    {
                        chars[len++] = ' ';
                        lastWasSpace = true;
                    }
                }
                else if (c == ' ')
                {
                    if (!lastWasSpace)
                    {
                        if (len > 0)
                        {
                            chars[len++] = ' ';
                            lastWasSpace = true;
                        }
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

            return new string(chars, 0, len);
        }

        private static string? GetCellText(IXLCell cell)
        {
            if (cell == null || cell.Value.IsBlank) return null;
            return cell.GetString();
        }

        private static string? GetCellTextWithFormula(IXLCell cell)
        {
            if (cell == null || cell.Value.IsBlank) return null;

            string? text = cell.GetString();
            if (!string.IsNullOrEmpty(text)) return text;

            if (cell.HasFormula)
            {
                string? formula = cell.FormulaA1;
                if (!string.IsNullOrEmpty(formula))
                {
                    return formula.StartsWith("=") ? formula.Substring(1) : formula;
                }
            }

            return text;
        }

        private static void ThrowIfInvalidPath(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("文件路径不能为空。", nameof(filePath));

            if (filePath.Length > 260)
                throw new ArgumentException("文件路径长度超过 260 字符限制。", nameof(filePath));

            char[] invalidChars = Path.GetInvalidPathChars();
            if (filePath.Any(c => invalidChars.Contains(c)))
                throw new ArgumentException("文件路径包含非法字符。", nameof(filePath));
        }
    }
}
