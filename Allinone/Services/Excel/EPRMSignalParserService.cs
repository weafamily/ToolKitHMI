using System.Collections.ObjectModel;
using System.IO;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Allinone.Services.Excel.Common;
using Allinone.Services;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Excel
{
    /// <summary>
    /// 基于 ClosedXML 的 EPRM 信号 Excel 解析器。
    /// <para><b>解析逻辑：</b></para>
    /// <list type="number">
    /// <item>遍历工作簿所有 Sheet</item>
    /// <item>自动识别列头行（前 20 行内搜索白名单列名）</item>
    /// <item>定位 INPUT信号、OUTPUT信号、数据类型、Remark 等列</item>
    /// <item>提取 Remark 含 "CDD_E2" 且未被删除线标记的信号</item>
    /// <item>按接口名提取分组名（正则 + 下划线分割兜底）</item>
    /// <item>校验同组 INPUT/OUTPUT 的数据类型一致性</item>
    /// <item>按规则过滤：组内 2 条全留，否则只保留数据类型一致的</item>
    /// </list>
    /// <para><b>关于直接使用 ClosedXML：</b>本服务需要读取单元格删除线样式（<c>Style.Font.Strikethrough</c>）
    /// 来判断信号是否已废弃，这是通用 Excel 接口不具备的业务特殊能力，因此核心解析部分保留直接使用 ClosedXML。</para>
    /// </summary>
    public sealed class EPRMSignalParserService : IEPRMSignalParserService
    {
        private readonly ILogService _log;
        private readonly IExcelService _excelService;

        /// <summary>
        /// 逻辑列枚举，用于白名单字典的键。
        /// </summary>
        /// <remarks>
        /// <b>输入表列布局（B70KS_Model_SignalList_R.xlsx 各组件 Sheet，固定 17 列）</b><para />
        /// 列头在第 1 行，部分列头含 Alt+Enter 换行（下表用 <c>\n</c> 表示）：<para />
        /// <list type="table">
        /// <listheader><term>Col</term><term>表头原文</term><term>是否解析</term><term>对应枚举</term></listheader>
        /// <item><term>1</term><description>No.</description><description>❌ 未解析</description><description>—（行序号，无业务意义）</description></item>
        /// <item><term>2</term><description>INPUT 输入信号</description><description>✅</description><description><see cref="InputSignal"/></description></item>
        /// <item><term>3</term><description>输入模块</description><description>❌ 未解析</description><description>—（EPRM/CAN/HWA/BSW/CFG/SP 等）</description></item>
        /// <item><term>4</term><description>数据类型</description><description>✅</description><description><see cref="DataType"/></description></item>
        /// <item><term>5</term><description>输入说明</description><description>✅</description><description><see cref="InputDescription"/></description></item>
        /// <item><term>6</term><description>输入详细说明</description><description>✅</description><description><see cref="InputDetailDescription"/></description></item>
        /// <item><term>7</term><description>Input \n Remark</description><description>✅</description><description><see cref="InputRemark"/></description></item>
        /// <item><term>8</term><description>对应信号应用场景</description><description>❌ 未解析</description><description>—（如 0x227/0x320 报文 ID）</description></item>
        /// <item><term>9</term><description>特殊接口（CAN/E2）信号处理方式</description><description>✅</description><description><see cref="InputSpecial"/></description></item>
        /// <item><term>10</term><description>OUTPUT 输出信号</description><description>✅</description><description><see cref="OutputSignal"/></description></item>
        /// <item><term>11</term><description>输出模块</description><description>❌ 未解析</description><description>—（如 DLK/CPC/PLG）</description></item>
        /// <item><term>12</term><description>ENUM/\n STRUCT</description><description>✅</description><description><see cref="EnumStruct"/></description></item>
        /// <item><term>13</term><description>输出说明</description><description>✅</description><description><see cref="OutputDescription"/></description></item>
        /// <item><term>14</term><description>输出详细说明</description><description>✅</description><description><see cref="OutputDetailDescription"/></description></item>
        /// <item><term>15</term><description>Output \n Remark</description><description>✅</description><description><see cref="OutputRemark"/></description></item>
        /// <item><term>16</term><description>对应信号应用场景</description><description>❌ 未解析</description><description>—（输出侧应用场景）</description></item>
        /// <item><term>17</term><description>特殊接口（CAN/E2）信号处理方式</description><description>✅</description><description><see cref="OutputSpecial"/></description></item>
        /// </list>
        /// <para>
        /// <b>合计</b>：17 列中 12 列已解析（Col 2/4/5/6/7/9/10/12/13/14/15/17），
        /// 5 列未解析（Col 1/3/8/11/16）。未解析列在 <see cref="IdentifyColumns"/> 中不会被采集，
        /// 如后续业务需要（如按"输入模块"过滤 EPRM 来源、或输出"对应信号应用场景"报文 ID），需新增枚举项并在白名单中补充别名。
        /// </para>
        /// </remarks>
        private enum ColumnKey
        {
            /// <summary>Col 2「INPUT 输入信号」：输入信号接口全名（如 VtINP_EPRM_RLDoorLockStsFromEE_struct）。</summary>
            InputSignal,
            /// <summary>Col 10「OUTPUT 输出信号」：输出信号接口全名（如 VtOUT_DLK_RLDoorLockStsToEE_struct）。</summary>
            OutputSignal,
            /// <summary>Col 4「数据类型」：输入信号数据类型（结构体/枚举/基础类型名，如 DLK_LOCKSTS_STRUCT）。</summary>
            DataType,
            /// <summary>Col 12「ENUM/\n STRUCT」：输出信号数据类型（结构体/枚举名）。</summary>
            EnumStruct,
            /// <summary>Col 7「Input \n Remark」：输入侧 Remark，含 #CDD_E2#/#CDD_IO#/#CDD_COM# 等分类标识。</summary>
            InputRemark,
            /// <summary>Col 15「Output \n Remark」：输出侧 Remark，含 #CDD_E2# 等分类标识。</summary>
            OutputRemark,
            /// <summary>Col 9「特殊接口（CAN/E2）信号处理方式」：输入侧 E2 默认值/有效范围/无效值处理说明。</summary>
            InputSpecial,
            /// <summary>Col 17「特殊接口（CAN/E2）信号处理方式」：输出侧 E2 处理说明。</summary>
            OutputSpecial,
            /// <summary>Col 5「输入说明」：输入信号简短描述。</summary>
            InputDescription,
            /// <summary>Col 6「输入详细说明」：输入信号详细描述（含枚举值定义等）。</summary>
            InputDetailDescription,
            /// <summary>Col 13「输出说明」：输出信号简短描述。</summary>
            OutputDescription,
            /// <summary>Col 14「输出详细说明」：输出信号详细描述。</summary>
            OutputDetailDescription
        }

        /// <summary>
        /// 列名白名单字典：每个逻辑列对应的所有合法列名别名（精确匹配，不区分大小写）。
        /// <para>使用白名单模式替代 <c>Contains</c> 模糊匹配，避免误识别。</para>
        /// <para>命名注意：同时收录带空格和不带空格的常见变体，兼容不同 Excel 模板的列头写法。</para>
        /// </summary>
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

        /// <summary>
        /// 接口名提取分组名的正则表达式。
        /// <para>使用 <see cref="RegexOptions.Compiled"/> 编译，提升高频调用性能。</para>
        /// </summary>
        private static readonly Regex _groupNameRegex = new Regex(
            @"^(?:VtOUT_|VtINP_|VinINP_|VinOUT_|VmOUT_|VoutOUT_|VoutINP_)?[A-Z]+_([A-Za-z0-9_]+?)(?:FromEE|ToEE|From|To|_struct|_enum|$)",
            RegexOptions.Compiled);

        /// <summary>
        /// 初始化 EPRM 信号解析服务。
        /// </summary>
        /// <param name="log">日志服务。</param>
        /// <param name="excelService">通用 Excel 服务（用于通用读取能力）。</param>
        public EPRMSignalParserService(ILogService log, IExcelService excelService)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _excelService = excelService ?? throw new ArgumentNullException(nameof(excelService));
        }

        /// <inheritdoc/>
        public async Task<List<SignalRecord>> ParseEprmSignalsAsync(string filePath, CancellationToken token = default)
        {
            // P0-8 修复：取消令牌下沉到解析核心（而非只作用于 Task.Run 调度层），
            // 使大文件解析可被真正中断
            return await Task.Run(() => ParseEprmSignalsSync(filePath, token), token);
        }

        /// <summary>
        /// 同步解析 EPRM 信号 Excel（核心实现）。
        /// </summary>
        /// <param name="filePath">Excel 文件绝对路径。</param>
        /// <param name="token">取消令牌（入口与 Sheet/行循环内检查，P0-8 修复）</param>
        /// <returns>过滤后的信号记录列表。</returns>
        /// <exception cref="ArgumentException">文件路径为空。</exception>
        /// <exception cref="FileNotFoundException">文件不存在。</exception>
        private List<SignalRecord> ParseEprmSignalsSync(string filePath, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ThrowIfInvalidPath(filePath);
            if (!File.Exists(filePath))
                throw new FileNotFoundException("Excel 文件不存在。", filePath);
            // P0-7 修复：AGENTS.md §9.1 文件上限 10MB，超大文件全量载入内存会 OOM 崩溃
            ExcelFileGuard.ThrowIfTooLarge(filePath, context: "EPRM 信号解析");

            var allRecords = new List<SignalRecord>();
            var sheetSummary = new List<(string Name, int Count, string Status)>();

            try
            {
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var workbook = new XLWorkbook(stream);

                int totalSheets = workbook.Worksheets.Count;
                _log.Info($"[EPRM解析] 开始解析，共 {totalSheets} 个 Sheet");

                foreach (var ws in workbook.Worksheets)
                {
                    token.ThrowIfCancellationRequested(); // P0-8：Sheet 间可取消
                    var records = ParseSheetSync(ws, token);
                    allRecords.AddRange(records);
                    string status = records.Count > 0 ? "✅ 有数据" : "❌ 0 条";
                    sheetSummary.Add((ws.Name, records.Count, status));
                    _log.Info($"[EPRM解析] Sheet [{ws.Name}] 解析完成，共 {records.Count} 条信号");
                }
            }
            catch (Exception ex)
            {
                _log.Error(ex, $"[EPRM解析] 读取 Excel 文件失败: {filePath}");
                throw;
            }

            AssignGroupNames(allRecords);
            CheckDataTypeConsistency(allRecords);

            // 不再过滤：返回全部记录，由调用方通过 IsPaired 区分配对信号 vs 只读配置信号。
            // 配对信号（IsPaired=true）→ E2 Ports 表
            // 只读配置信号（IsPaired=false）→ Cfg 表
            int pairedCount = allRecords.Count(r => r.IsPaired);
            _log.Info($"[EPRM解析] 全部 {allRecords.Count} 条，配对信号 {pairedCount} 条，只读配置 {allRecords.Count - pairedCount} 条");
            return allRecords;
        }

        /// <summary>
        /// 为所有信号记录分配分组名。
        /// <para>遍历列表并调用 <see cref="ExtractGroupName(string)"/> 填充 <see cref="SignalRecord.GroupName"/>。</para>
        /// </summary>
        /// <param name="records">信号记录列表（就地修改）。</param>
        private void AssignGroupNames(List<SignalRecord> records)
        {
            foreach (var record in records)
            {
                record.GroupName = ExtractGroupName(record.InterfaceName);
            }
        }

        /// <summary>
        /// 校验同组信号的数据类型一致性，并标记是否为配对信号。
        /// <para>按 <see cref="SignalRecord.GroupName"/> 分组：</para>
        /// <list type="bullet">
        /// <item>组内恰好两条 → <see cref="SignalRecord.IsPaired"/> = true，校验数据类型一致性。</item>
        /// <item>组内非两条 → <see cref="SignalRecord.IsPaired"/> = false，标记为只读配置信号。</item>
        /// </list>
        /// <para><b>注意：</b>仅对 <see cref="SignalCategory.CddE2"/> 类别的信号进行配对判定，
        /// <see cref="SignalCategory.CddIo"/> / <see cref="SignalCategory.CddBsw"/> 信号永远 IsPaired=false（不需要配对）。</para>
        /// </summary>
        /// <param name="records">信号记录列表（就地修改 <see cref="SignalRecord.DataTypeConsistent"/> 和 <see cref="SignalRecord.IsPaired"/>）。</param>
        private void CheckDataTypeConsistency(List<SignalRecord> records)
        {
            // CDD_IO / CDD_BSW 信号永远不配对
            foreach (var record in records)
            {
                if (record.Category == SignalCategory.CddIo
                    || record.Category == SignalCategory.CddBsw)
                {
                    record.DataTypeConsistent = DataTypeConsistency.No;
                    record.IsPaired = false;
                }
            }

            // 仅对 CDD_E2 信号按 GroupName 分组判定配对
            var cddE2Records = records.Where(r => r.Category == SignalCategory.CddE2).ToList();
            var groups = cddE2Records.GroupBy(r => r.GroupName).ToList();

            foreach (var group in groups)
            {
                var groupList = group.ToList();
                if (groupList.Count != 2)
                {
                    foreach (var record in groupList)
                    {
                        record.DataTypeConsistent = DataTypeConsistency.No;
                        record.IsPaired = false;
                    }
                    continue;
                }

                var dataTypes = groupList.Select(r => r.DataType.Trim())
                    .Where(t => !string.IsNullOrEmpty(t))
                    .Distinct()
                    .ToList();
                bool isConsistent = dataTypes.Count <= 1;

                foreach (var record in groupList)
                {
                    record.DataTypeConsistent = isConsistent ? DataTypeConsistency.Yes : DataTypeConsistency.No;
                    record.IsPaired = true;
                }
            }
        }

        /// <summary>
        /// 从接口名中提取分组名。
        /// <para><b>提取优先级：</b></para>
        /// <list type="number">
        /// <item>正则匹配：匹配前缀 + 模块名 + 后缀模式，提取第 1 组</item>
        /// <item>兜底：按下划线分割，取第 3 段（索引 2）</item>
        /// <item>最终兜底：返回原接口名</item>
        /// </list>
        /// </summary>
        /// <param name="interfaceName">信号接口全名。</param>
        /// <returns>提取的分组名；提取失败返回原接口名。</returns>
        private string ExtractGroupName(string interfaceName)
        {
            if (string.IsNullOrWhiteSpace(interfaceName))
                return "未知";

            var match = _groupNameRegex.Match(interfaceName);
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

        /// <summary>
        /// 解析单个 Sheet，提取 EPRM 信号记录。
        /// <para>包含列头自动定位、列索引识别、行级过滤（CDD_E2 + 非删除线）。</para>
        /// </summary>
        /// <param name="ws">目标工作表。</param>
        /// <param name="token">取消令牌（行循环内周期检查，P0-8 修复）</param>
        /// <returns>从该 Sheet 提取的信号记录列表。</returns>
        private List<SignalRecord> ParseSheetSync(IXLWorksheet ws, CancellationToken token)
        {
            var result = new List<SignalRecord>();
            var sheetName = ws.Name;

            try
            {
                var range = ws.RangeUsed();
                if (range == null)
                {
                    _log.Warn($"[EPRM解析] Sheet [{sheetName}] 为空");
                    return result;
                }

                int lastRow = range.LastRow().RowNumber();
                int lastCol = range.LastColumn().ColumnNumber();
                if (lastRow < 1 || lastCol < 1)
                {
                    _log.Warn($"[EPRM解析] Sheet [{sheetName}] 为空");
                    return result;
                }

                // 定位列头行（前 20 行内搜索白名单关键词）
                int headerRow = FindHeaderRow(ws, lastRow, lastCol);
                if (headerRow == -1)
                {
                    _log.Warn($"[EPRM解析] Sheet [{sheetName}] 未找到包含列头的行");
                    DumpHeaderRowForDebug(ws, sheetName, lastCol, searchEndRow: Math.Min(lastRow, 20));
                    return result;
                }

                _log.Info($"[EPRM解析] Sheet [{sheetName}] 列头在行 {headerRow}");

                // 识别各列索引（白名单精确匹配）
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

                _log.Info($"[EPRM解析] Sheet [{sheetName}] 列索引: " +
                    $"INPUT信号={inputSignalIdx}, INPUTRemark={inputRemarkIdx}, INPUTSpecial={inputSpecialIdx}, " +
                    $"OUTPUT信号={outputSignalIdx}, OUTPUTRemark={outputRemarkIdx}, OUTPUTSpecial={outputSpecialIdx}");

                // 至少要有一个信号列 + 一个 Remark 列才能解析
                if (inputSignalIdx == -1 && outputSignalIdx == -1)
                {
                    _log.Warn($"[EPRM解析] Sheet [{sheetName}] 未找到 INPUT信号 或 OUTPUT信号 列");
                    DumpHeaderRowForDebug(ws, sheetName, lastCol, headerRow);
                    return result;
                }

                if (inputRemarkIdx == -1 && outputRemarkIdx == -1)
                {
                    _log.Warn($"[EPRM解析] Sheet [{sheetName}] 未找到 Input Remark 或 Output Remark 列，跳过解析");
                    DumpHeaderRowForDebug(ws, sheetName, lastCol, headerRow);
                    return result;
                }

                // 逐行解析数据（附带统计，便于排查）
                int totalRows = 0;
                int rowsWithRemark = 0;     // 有多少行 Remark 非空
                int rowsWithCddE2 = 0;      // 有多少行 Remark 含 CDD_E2
                int rowsWithCddIo = 0;      // 有多少行 Remark 含 CDD_IO
                int rowsWithCddBsw = 0;     // 有多少行 Remark 含 CDD_BSW
                int rowsStrikethrough = 0;  // 含 CDD_E2/IO/BSW 但被删除线过滤的
                var remarkSamples = new List<string>();
                int sampleLimit = 5;

                for (int r = headerRow + 1; r <= lastRow; r++)
                {
                    // P0-8：行循环内周期检查取消（每 256 行一次，ThrowIfCancellationRequested 开销极低）
                    if ((r & 0xFF) == 0)
                        token.ThrowIfCancellationRequested();

                    bool rowHasSignal = false;

                    // INPUT 信号
                    if (inputSignalIdx >= 0 && inputRemarkIdx >= 0)
                    {
                        var signalName = GetCellText(ws.Cell(r, inputSignalIdx))?.Trim() ?? string.Empty;
                        if (!string.IsNullOrWhiteSpace(signalName))
                        {
                            rowHasSignal = true;
                            var remarkCell = ws.Cell(r, inputRemarkIdx);
                            var remark = GetCellTextWithFormula(remarkCell)?.Trim() ?? string.Empty;

                            if (remarkSamples.Count < sampleLimit && !string.IsNullOrEmpty(remark))
                                remarkSamples.Add($"IN[{r}]: \"{Truncate(remark, 40)}\"");

                            if (!string.IsNullOrEmpty(remark)) rowsWithRemark++;

                            // 类别判定优先级：CDD_E2 > CDD_IO > CDD_BSW
                            // P2-7：Style 访问延迟到类别命中后（ClosedXML 每单元格 Style 解析开销大——
                            // 万行中绝大多数无 CDD 类别，跳过其 Strikethrough 检查显著提速）
                            SignalCategory? cat = null;
                            if (ContainsCddE2(remark)) { cat = SignalCategory.CddE2; rowsWithCddE2++; }
                            else if (ContainsCddIo(remark)) { cat = SignalCategory.CddIo; rowsWithCddIo++; }
                            else if (ContainsCddBsw(remark)) { cat = SignalCategory.CddBsw; rowsWithCddBsw++; }

                            if (cat.HasValue)
                            {
                                bool isStrike = remarkCell.Style.Font.Strikethrough;
                                if (isStrike) rowsStrikethrough++;
                                if (!isStrike)
                                {
                                    result.Add(new SignalRecord
                                    {
                                        SignalType = SignalType.Input,
                                        InterfaceName = signalName,
                                        DataType = dataTypeIdx >= 0 ? (GetCellText(ws.Cell(r, dataTypeIdx))?.Trim() ?? string.Empty) : string.Empty,
                                        SpecialProcessing = inputSpecialIdx >= 0 ? (GetCellText(ws.Cell(r, inputSpecialIdx))?.Trim() ?? string.Empty) : string.Empty,
                                        Description = inputDescIdx >= 0 ? (GetCellText(ws.Cell(r, inputDescIdx))?.Trim() ?? string.Empty) : string.Empty,
                                        DetailDescription = inputDetailIdx >= 0 ? (GetCellText(ws.Cell(r, inputDetailIdx))?.Trim() ?? string.Empty) : string.Empty,
                                        Category = cat.Value
                                    });
                                }
                            }
                        }
                    }

                    // OUTPUT 信号
                    if (outputSignalIdx >= 0 && outputRemarkIdx >= 0)
                    {
                        var signalName = GetCellText(ws.Cell(r, outputSignalIdx))?.Trim() ?? string.Empty;
                        if (!string.IsNullOrWhiteSpace(signalName))
                        {
                            rowHasSignal = true;
                            var remarkCell = ws.Cell(r, outputRemarkIdx);
                            var remark = GetCellTextWithFormula(remarkCell)?.Trim() ?? string.Empty;

                            if (remarkSamples.Count < sampleLimit && !string.IsNullOrEmpty(remark))
                                remarkSamples.Add($"OUT[{r}]: \"{Truncate(remark, 40)}\"");

                            if (!string.IsNullOrEmpty(remark)) rowsWithRemark++;

                            // 类别判定优先级：CDD_E2 > CDD_IO > CDD_BSW
                            // P2-7：Style 访问延迟到类别命中后（同 INPUT 分支优化）
                            SignalCategory? cat = null;
                            if (ContainsCddE2(remark)) { cat = SignalCategory.CddE2; rowsWithCddE2++; }
                            else if (ContainsCddIo(remark)) { cat = SignalCategory.CddIo; rowsWithCddIo++; }
                            else if (ContainsCddBsw(remark)) { cat = SignalCategory.CddBsw; rowsWithCddBsw++; }

                            if (cat.HasValue)
                            {
                                bool isStrike = remarkCell.Style.Font.Strikethrough;
                                if (isStrike) rowsStrikethrough++;
                                if (!isStrike)
                                {
                                    result.Add(new SignalRecord
                                    {
                                        SignalType = SignalType.Output,
                                        InterfaceName = signalName,
                                        DataType = enumStructIdx >= 0 ? (GetCellText(ws.Cell(r, enumStructIdx))?.Trim() ?? string.Empty) : string.Empty,
                                        SpecialProcessing = outputSpecialIdx >= 0 ? (GetCellText(ws.Cell(r, outputSpecialIdx))?.Trim() ?? string.Empty) : string.Empty,
                                        Description = outputDescIdx >= 0 ? (GetCellText(ws.Cell(r, outputDescIdx))?.Trim() ?? string.Empty) : string.Empty,
                                        DetailDescription = outputDetailIdx >= 0 ? (GetCellText(ws.Cell(r, outputDetailIdx))?.Trim() ?? string.Empty) : string.Empty,
                                        Category = cat.Value
                                    });
                                }
                            }
                        }
                    }

                    if (rowHasSignal) totalRows++;
                }

                string sampleLog = remarkSamples.Count > 0 ? $" Remark采样=[{string.Join(" | ", remarkSamples)}]" : string.Empty;
                _log.Info($"[EPRM解析] Sheet [{sheetName}] 解析统计: 数据行={totalRows}, " +
                    $"Remark非空={rowsWithRemark}, 含CDD_E2={rowsWithCddE2}, 含CDD_IO={rowsWithCddIo}, 含CDD_BSW={rowsWithCddBsw}, " +
                    $"删除线过滤={rowsStrikethrough}, 最终通过={result.Count}{sampleLog}");

                // 诊断：数据行 > 0 但结果 = 0 时，给出可能的原因
                if (totalRows > 0 && result.Count == 0)
                {
                    if (rowsWithRemark == 0)
                        _log.Warn($"[EPRM解析] Sheet [{sheetName}] 诊断: Remark 列全为空，检查是否选错了 Remark 列");
                    else if (rowsWithCddE2 == 0 && rowsWithCddIo == 0 && rowsWithCddBsw == 0)
                        _log.Warn($"[EPRM解析] Sheet [{sheetName}] 诊断: 共 {rowsWithRemark} 行有 Remark，但没有一行含 'CDD_E2' / 'CDD_IO' / 'CDD_BSW' 关键词。" +
                            $"Remark 实际内容见上方采样。如果筛选条件不对，需要调整匹配规则。");
                    else if (rowsStrikethrough == (rowsWithCddE2 + rowsWithCddIo + rowsWithCddBsw))
                        _log.Warn($"[EPRM解析] Sheet [{sheetName}] 诊断: 所有含 CDD_E2/IO/BSW 的行都被删除线过滤了（标记为已废弃）");
                }
            }
            catch (Exception ex)
            {
                _log.Error(ex, $"[EPRM解析] 解析 Sheet [{sheetName}] 失败");
                throw;
            }

            return result;
        }

        /// <summary>
        /// 在 Sheet 前 N 行中查找列头行。
        /// <para>搜索范围：第 1 行 ~ min(最后行, 20)，找到含白名单列名的行即返回行号。</para>
        /// </summary>
        /// <param name="ws">目标工作表。</param>
        /// <param name="lastRow">数据最后一行（限制搜索上限）。</param>
        /// <param name="lastCol">数据最后一列。</param>
        /// <returns>列头所在行号（1-based）；未找到返回 -1。</returns>
        private int FindHeaderRow(IXLWorksheet ws, int lastRow, int lastCol)
        {
            var signalKeys = new[] { ColumnKey.InputSignal, ColumnKey.OutputSignal };
            for (int r = 1; r <= Math.Min(lastRow, 20); r++)
            {
                for (int c = 1; c <= lastCol; c++)
                {
                    var text = GetCellText(ws.Cell(r, c));
                    if (string.IsNullOrWhiteSpace(text)) continue;

                    var trimmed = text.Trim();
                    if (MatchesAnyAlias(trimmed, signalKeys))
                    {
                        return r;
                    }
                }
            }
            return -1;
        }

        /// <summary>
        /// 识别列头行中各逻辑列的列索引。
        /// <para>使用白名单精确匹配（不区分大小写），避免 <c>Contains</c> 模糊匹配导致的误识别。</para>
        /// </summary>
        /// <param name="ws">目标工作表。</param>
        /// <param name="headerRow">列头所在行号。</param>
        /// <param name="lastCol">最后一列号。</param>
        /// <returns>逻辑列 → 列索引的映射字典。</returns>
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

        /// <summary>
        /// 判断列名是否匹配指定逻辑列的任意一个别名（精确匹配，不区分大小写）。
        /// <para>匹配前会先调用 <see cref="NormalizeColumnName(string)"/> 规范化列名（去除换行符、合并空格等），
        /// 以应对 Excel 中列头单元格内换行的情况。</para>
        /// </summary>
        /// <param name="colName">列名字符串。</param>
        /// <param name="key">逻辑列键。</param>
        /// <returns>匹配返回 true。</returns>
        private static bool MatchesAlias(string colName, ColumnKey key)
        {
            string normalized = NormalizeColumnName(colName);
            if (_columnAliases.TryGetValue(key, out var aliases))
            {
                // 第一次：规范化后精确匹配（保留合理空格）
                foreach (var a in aliases)
                {
                    if (string.Equals(NormalizeColumnName(a), normalized, StringComparison.OrdinalIgnoreCase))
                        return true;
                }

                // 第二次兜底：去掉所有空格后再匹配（处理换行后空格位置不确定的情况）
                string noSpaceCol = RemoveAllSpaces(normalized);
                foreach (var a in aliases)
                {
                    if (string.Equals(RemoveAllSpaces(a), noSpaceCol, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 移除字符串中所有空格字符。
        /// <para>用于列名匹配的兜底比较，消除换行、空格位置差异带来的匹配失败。</para>
        /// </summary>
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

        /// <summary>
        /// 规范化列名字符串，去除换行符、制表符，合并多个连续空格为单个空格，并去除两端空白。
        /// <para>用于处理 Excel 列头单元格内换行（Alt+Enter）导致精确匹配失败的问题。</para>
        /// </summary>
        /// <param name="colName">原始列名。</param>
        /// <returns>规范化后的列名。</returns>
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
                    // 合并连续空格为一个；开头空格直接跳过
                    if (!lastWasSpace)
                    {
                        if (len > 0)
                        {
                            chars[len++] = ' ';
                            lastWasSpace = true;
                        }
                        // else: 开头空格，跳过
                    }
                    // else: 前一个已经是空格，跳过重复空格
                }
                else
                {
                    chars[len++] = c;
                    lastWasSpace = false;
                }
            }

            // 去掉末尾空格
            while (len > 0 && chars[len - 1] == ' ')
                len--;

            return new string(chars, 0, len);
        }

        /// <summary>
        /// 判断列名是否匹配多个逻辑列中的任意一个。
        /// </summary>
        /// <param name="colName">列名字符串。</param>
        /// <param name="keys">待检查的逻辑列键数组。</param>
        /// <returns>任意一个匹配返回 true。</returns>
        private static bool MatchesAnyAlias(string colName, IEnumerable<ColumnKey> keys)
        {
            return keys.Any(k => MatchesAlias(colName, k));
        }

        /// <summary>
        /// 打印列头行所有列的原始值和规范化值，用于调试列名匹配失败的问题。
        /// <para>仅在 WARN 日志级别输出，方便定位 Excel 模板列头与白名单不匹配的原因。</para>
        /// </summary>
        /// <param name="ws">目标工作表。</param>
        /// <param name="sheetName">Sheet 名称（用于日志）。</param>
        /// <param name="lastCol">最后一列号。</param>
        /// <param name="headerRow">列头所在行号；如果是搜索多行则传搜索结束行。</param>
        /// <param name="searchEndRow">搜索范围的结束行（当 headerRow 不确定时使用）。</param>
        private void DumpHeaderRowForDebug(IXLWorksheet ws, string sheetName, int lastCol, int headerRow = -1, int searchEndRow = -1)
        {
            int startRow = headerRow > 0 ? headerRow : 1;
            int endRow = searchEndRow > 0 ? searchEndRow : startRow;

            for (int r = startRow; r <= endRow; r++)
            {
                var parts = new List<string>();
                for (int c = 1; c <= Math.Min(lastCol, 20); c++)
                {
                    var raw = GetCellText(ws.Cell(r, c));
                    if (string.IsNullOrWhiteSpace(raw)) continue;

                    string normalized = NormalizeColumnName(raw) ?? string.Empty;
                    string display = raw.Length > 30 ? raw.Substring(0, 30) + "..." : raw;
                    parts.Add($"[col{c}] \"{display}\" -> \"{normalized}\"");
                }
                if (parts.Count > 0)
                {
                    _log.Warn($"[EPRM解析] Sheet [{sheetName}] 第{r}行列头: {string.Join(" | ", parts)}");
                }
            }
        }

        /// <summary>
        /// 获取单元格文本，空单元格返回 <c>null</c>。
        /// </summary>
        /// <param name="cell">目标单元格。</param>
        /// <returns>单元格字符串；空白或 null 时返回 null。</returns>
        private static string? GetCellText(IXLCell cell)
        {
            if (cell == null || cell.Value.IsBlank) return null;
            return cell.GetString();
        }

        /// <summary>
        /// 获取单元格文本，优先返回显示值；若为公式且显示值为空，则回退到公式文本。
        /// <para>某些 Excel 模板中 Remark 列使用公式（如 <c>=CDD_E2_xxx</c>），当缓存值缺失时，
        /// ClosedXML 的 <c>GetString()</c> 可能返回空，此方法通过读取 <c>FormulaA1</c> 兜底。</para>
        /// </summary>
        /// <param name="cell">目标单元格。</param>
        /// <returns>单元格显示值或公式文本；空单元格返回 null。</returns>
        private static string? GetCellTextWithFormula(IXLCell cell)
        {
            if (cell == null || cell.Value.IsBlank) return null;

            string? text = cell.GetString();
            if (!string.IsNullOrEmpty(text)) return text;

            // 回退：读取公式文本（去掉开头的 = 号）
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

        /// <summary>
        /// 判断 Remark 内容是否包含 CDD_E2 标识。
        /// <para>支持多种格式：直接包含 "CDD_E2"、以 "=CDD_E2" 开头的公式、
        /// 以及 "CDDE2"（下划线丢失的兼容写法）。</para>
        /// </summary>
        /// <param name="remark">Remark 列内容。</param>
        /// <returns>包含 CDD_E2 标识返回 true。</returns>
        private static bool ContainsCddE2(string remark)
        {
            if (string.IsNullOrEmpty(remark)) return false;

            // 去掉开头的 = 号（公式场景）
            string cleaned = remark.StartsWith("=") ? remark.Substring(1) : remark;

            return cleaned.Contains("CDD_E2", StringComparison.OrdinalIgnoreCase)
                   || cleaned.Contains("CDDE2", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 判断 Remark 内容是否包含 CDD_IO 标识。
        /// <para>支持多种格式：直接包含 "CDD_IO"、以 "=CDD_IO" 开头的公式、
        /// 以及 "CDDIO"（下划线丢失的兼容写法）。</para>
        /// </summary>
        /// <param name="remark">Remark 列内容。</param>
        /// <returns>包含 CDD_IO 标识返回 true。</returns>
        private static bool ContainsCddIo(string remark)
        {
            if (string.IsNullOrEmpty(remark)) return false;

            // 去掉开头的 = 号（公式场景）
            string cleaned = remark.StartsWith("=") ? remark.Substring(1) : remark;

            return cleaned.Contains("CDD_IO", StringComparison.OrdinalIgnoreCase)
                   || cleaned.Contains("CDDIO", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 判断 Remark 内容是否包含 CDD_BSW 标识。
        /// <para>支持多种格式：直接包含 "CDD_BSW"、以 "=CDD_BSW" 开头的公式、
        /// 以及 "CDDBSW"（下划线丢失的兼容写法）。</para>
        /// </summary>
        /// <param name="remark">Remark 列内容。</param>
        /// <returns>包含 CDD_BSW 标识返回 true。</returns>
        private static bool ContainsCddBsw(string remark)
        {
            if (string.IsNullOrEmpty(remark)) return false;

            // 去掉开头的 = 号（公式场景）
            string cleaned = remark.StartsWith("=") ? remark.Substring(1) : remark;

            return cleaned.Contains("CDD_BSW", StringComparison.OrdinalIgnoreCase)
                   || cleaned.Contains("CDDBSW", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 截断字符串到指定长度，用于日志输出。
        /// </summary>
        private static string Truncate(string s, int maxLen)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return s.Length <= maxLen ? s : s.Substring(0, maxLen) + "...";
        }

        /// <summary>
        /// 校验文件路径参数，为空/空白/含非法字符时抛出异常。
        /// <para>与 <see cref="ClosedXmlExcelService.ThrowIfInvalidPath"/> 保持一致的守卫模式，
        /// 确保 Excel 相关服务的参数校验行为统一。</para>
        /// </summary>
        /// <param name="filePath">待校验的文件路径。</param>
        /// <exception cref="ArgumentException">路径为空、空白或包含非法字符。</exception>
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
