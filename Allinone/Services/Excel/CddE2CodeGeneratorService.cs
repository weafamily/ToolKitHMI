using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Allinone.Services.Excel.Common;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Excel
{
    /// <summary>
    /// <see cref="ICddE2CodeGeneratorService"/> 实现：读取 EPRM Sheet，独立生成完整 CDD_E2.c 源码（UTF-8 无 BOM）。
    /// <para>生成四个段：Struct Defined / ReadNvm / Function Declaration / Call Function。</para>
    /// <para>占位行（Excel 删除线）的 ReadNvm 3 行、Function Declaration 整个函数、Call Function 调用
    /// 均以 <c>//</c> 单行注释屏蔽，其余代码按源格式生成。</para>
    /// </summary>
    public sealed class CddE2CodeGeneratorService : ICddE2CodeGeneratorService
    {
        private readonly ILogService _log;

        /// <summary>
        /// 从 WritePort 名称提取 GroupName 的正则（与 Python 脚本一致）。
        /// </summary>
        private static readonly Regex GroupNameRegex = new(
            @"^(?:VtOUT_|VtINP_|VinINP_|VinOUT_|VmOUT_|VoutOUT_|VoutINP_)?[A-Z]+_([A-Za-z0-9_]+?)(?:FromEE|ToEE|From|To|_struct|_enum|$)",
            RegexOptions.Compiled);

        public CddE2CodeGeneratorService(ILogService log)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        public async Task<CddE2CodeResult> AsyncGenerate(string excelFilePath, string outputCFilePath)
        {
            var bytesResult = await AsyncGenerateBytes(excelFilePath);
            var result = new CddE2CodeResult
            {
                Success = bytesResult.Success,
                ErrorMessage = bytesResult.ErrorMessage,
                TotalRows = bytesResult.TotalRows,
                BaseTypeCount = bytesResult.BaseTypeCount,
                StructTypeCount = bytesResult.StructTypeCount,
                PlaceholderCount = bytesResult.PlaceholderCount,
                ByteCount = bytesResult.Content.Length,
                OutputPath = outputCFilePath
            };

            if (bytesResult.Success)
            {
                try
                {
                    // P2-17：写前创建目录（与 ClosedXmlExcelService 一致）——
                    // 原输出目录缺失时 DirectoryNotFoundException 被吞为失败
                    var outputDir = Path.GetDirectoryName(outputCFilePath);
                    if (!string.IsNullOrEmpty(outputDir) && !Directory.Exists(outputDir))
                        Directory.CreateDirectory(outputDir);

                    await File.WriteAllBytesAsync(outputCFilePath, bytesResult.Content);
                    _log.Info($"CDD_E2.c 生成完成: {outputCFilePath} ({result.TotalRows} rows, {result.PlaceholderCount} placeholder, {result.ByteCount} bytes)");
                }
                catch (Exception ex)
                {
                    result.Success = false;
                    result.ErrorMessage = ex.Message;
                    _log.Error(ex, $"CDD_E2.c 写入文件失败: {outputCFilePath}");
                }
            }
            return result;
        }

        public async Task<CddE2CodeGenBytes> AsyncGenerateBytes(string excelFilePath)
        {
            var result = new CddE2CodeGenBytes();
            try
            {
                var rows = await Task.Run(() => ReadExcelRows(excelFilePath));
                result.TotalRows = rows.Count;
                result.BaseTypeCount = rows.Count(r => r.IsBaseType);
                result.StructTypeCount = rows.Count(r => r.IsStructType);
                result.PlaceholderCount = rows.Count(r => r.IsPlaceholder);

                result.Content = await Task.Run(() => GenerateCCode(rows));
                result.Success = true;
                _log.Info($"CDD_E2.c 代码生成: {result.TotalRows} rows, {result.PlaceholderCount} placeholder, {result.Content.Length} bytes");
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.ErrorMessage = ex.Message;
                _log.Error(ex, $"CDD_E2.c 生成失败: {excelFilePath}");
            }
            return result;
        }

        // =====================================================================
        // Excel 读取
        // =====================================================================

        /// <summary>
        /// 读取 EPRM Sheet 的有效行（BaseType + StructType），并检测删除线标记占位行。
        /// <para>列映射（1-based，与 Python 脚本一致）：
        /// B=struct_name, C=value_member, D=value_member_dt, F=nv_class,
        /// G=write_port, H=read_port, I=nv_data_port</para>
        /// </summary>
        private List<E2Row> ReadExcelRows(string filePath)
        {
            // P0-7 修复：AGENTS.md §9.1 文件上限 10MB，超大文件全量载入内存会 OOM 崩溃
            ExcelFileGuard.ThrowIfTooLarge(filePath, context: "生成 CDD_E2 代码（读取 Excel）");

            var rows = new List<E2Row>();
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var workbook = new XLWorkbook(stream);
            var ws = workbook.Worksheets.FirstOrDefault(w =>
                string.Equals(w.Name, "EPRM", StringComparison.OrdinalIgnoreCase))
                ?? workbook.Worksheet(1);

            int maxRow = ws.LastRowUsed()?.RowNumber() ?? 1;
            for (int r = 2; r <= maxRow; r++)
            {
                var row = new E2Row
                {
                    StructName = GetCellString(ws.Cell(r, 2)),
                    ValueMember = GetCellString(ws.Cell(r, 3)),
                    ValueMemberDt = GetCellString(ws.Cell(r, 4)),
                    NvClass = GetCellString(ws.Cell(r, 6)),
                    WritePort = GetCellString(ws.Cell(r, 7)),
                    ReadPort = GetCellString(ws.Cell(r, 8)),
                    NvDataPort = GetCellString(ws.Cell(r, 9))
                };

                if (string.IsNullOrEmpty(row.WritePort))
                    continue;

                // 检测删除线（占位行）：检查 WritePort 列(G=7)的字体 StrikeThrough
                if (ws.Cell(r, 7).Style.Font.Strikethrough)
                    row.IsPlaceholder = true;

                row.GroupName = ExtractGroupName(row.WritePort);

                if (row.IsValid)
                    rows.Add(row);
            }

            _log.Info($"[Excel] 读取 {rows.Count} 有效行 (BaseType + StructType), {rows.Count(x => x.IsPlaceholder)} 占位行");
            return rows;
        }

        private static string GetCellString(IXLCell cell)
        {
            if (cell == null || cell.IsEmpty()) return string.Empty;
            return cell.Value.ToString().Trim();
        }

        /// <summary>
        /// 从 WritePort 名称提取 GroupName（与 Python 脚本 extract_group_name 一致）。
        /// </summary>
        private static string ExtractGroupName(string portName)
        {
            if (string.IsNullOrWhiteSpace(portName))
                return "未知";

            var match = GroupNameRegex.Match(portName);
            if (match.Success && match.Groups[1].Success && !string.IsNullOrEmpty(match.Groups[1].Value))
                return match.Groups[1].Value;

            var parts = portName.Split('_');
            if (parts.Length >= 3)
                return parts[2];

            return portName;
        }

        // =====================================================================
        // C 代码生成（独立模式，字节级格式与 generate_cdd_e2_c.py 一致）
        // =====================================================================

        /// <summary>
        /// 独立生成完整 .c 文件，字节级格式：CRLF 换行，裸 \r 分隔结构体字段与函数调用。
        /// </summary>
        private static byte[] GenerateCCode(List<E2Row> rows)
        {
            var baseTypeRows = rows.Where(r => r.IsBaseType).ToList();
            var sb = new StringBuilder();
            const string BARE_CR = "\r";

            // === 顶部 include 与代码段起始宏 ===
            sb.Append("#include \"Rte_CDD_E2.h\"\r\n");
            sb.Append("#include \"system.h\"\r\n");
            sb.Append("\r\n");
            sb.Append("#define CDD_E2_START_SEC_CODE\r\n");
            sb.Append("#include \"CDD_E2_MemMap.h\"\r\n");
            sb.Append("\r\n");

            // === Section 1: Struct Defined Begin ===
            sb.Append("/***************************************************** Struct Defined Begin ******************************************/");
            sb.Append("\r\r\n");
            sb.Append("typedef struct __NVM_Block1 {\r\n");

            // 结构体字段：用裸 \r 分隔
            var fields = baseTypeRows.Select(r => $"   {r.ValueMemberDt} {r.GroupName};").ToList();
            sb.Append(string.Join(BARE_CR, fields));
            sb.Append(BARE_CR);
            sb.Append("}NVM_Block1_S;\r\n");

            sb.Append("typedef union __Block1_U {\r\n");
            sb.Append("    NVM_Block1_S block;\r\n");
            sb.Append("    UINT8 buff[128];\r\n");
            sb.Append("}Block1_U;\r\n");
            sb.Append("Block1_U u_Block1 = {\r\n");
            sb.Append("    " + string.Join(",", Enumerable.Repeat("0", baseTypeRows.Count)) + ",\r\n");
            sb.Append("};\r\n");
            sb.Append("Boolean b_Block1_flg = FALSE;\r\n");

            // === Section 1 End + Section 2: Function Declaration Begin ===
            sb.Append("/***************************************************** Struct Defined End ******************************************/");
            sb.Append("\r\r\r");
            sb.Append("/***************************************************** Function Declaration Begin ******************************************/");
            sb.Append("\r\r\n");

            // === Section 2: Function Declaration content ===
            bool firstFunc = true;
            foreach (var r in rows)
            {
                if (!firstFunc)
                    sb.Append("\r\n\r\n");
                firstFunc = false;

                string funcName = $"CDD_E2_Write_{r.GroupName}";
                string p = r.IsPlaceholder ? "//" : "";

                if (r.IsBaseType)
                {
                    sb.Append($"{p}FUNC(void, CDD_E2_CODE) {funcName}(void)\r\n");
                    sb.Append($"{p}{{\r\n");
                    sb.Append($"{p}    static UINT8 NvWriteCnt = 0;\r\n");
                    sb.Append($"{p}    {r.StructName} Tmp_Val;\r\n");
                    sb.Append($"{p}    Rte_Read_{r.WritePort}_{r.WritePort}(&Tmp_Val);\r\n");
                    sb.Append($"{p}    if (NvWriteCnt != Tmp_Val.Cnt)\r\n");
                    sb.Append($"{p}    {{\r\n");
                    sb.Append($"{p}        NvWriteCnt = Tmp_Val.Cnt;\r\n");
                    sb.Append($"{p}        if (Tmp_Val.{r.ValueMember} != u_Block1.block.{r.GroupName}) \r\n");
                    sb.Append($"{p}        {{\r\n");
                    sb.Append($"{p}            u_Block1.block.{r.GroupName} = Tmp_Val.{r.ValueMember};\r\n");
                    sb.Append($"{p}            Rte_Write_{r.ReadPort}_{r.ReadPort}(&Tmp_Val);\r\n");
                    sb.Append($"{p}            b_Block1_flg = TRUE;\r\n");
                    sb.Append($"{p}        }}\r\n");
                    sb.Append($"{p}    }}\r\n");
                    sb.Append($"{p}}}");
                }
                else if (r.IsStructType)
                {
                    sb.Append($"{p}FUNC(void, CDD_E2_CODE) {funcName}(void)\r\n");
                    sb.Append($"{p}{{\r\n");
                    sb.Append($"{p}    static UINT8 NvWriteCnt = 0;\r\n");
                    sb.Append($"{p}    {r.StructName} Tmp_Val;\r\n");
                    sb.Append($"{p}    {r.StructName} Nv_Val;\r\n");
                    sb.Append($"{p}    \r\n");
                    sb.Append($"{p}    Rte_Read_{r.WritePort}_{r.WritePort}(&Tmp_Val);\r\n");
                    sb.Append($"{p}    if (NvWriteCnt != Tmp_Val.Cnt)\r\n");
                    sb.Append($"{p}    {{\r\n");
                    sb.Append($"{p}        NvWriteCnt = Tmp_Val.Cnt;\r\n");
                    sb.Append($"{p}        Rte_Read_{r.NvDataPort}_{r.NvDataPort}(&Nv_Val);\r\n");
                    sb.Append($"{p}        Nv_Val.Cnt = Tmp_Val.Cnt;\r\n");
                    sb.Append($"{p}        if (memcmp(&Tmp_Val, &Nv_Val, sizeof({r.StructName})) != 0) \r\n");
                    sb.Append($"{p}        {{\r\n");
                    sb.Append($"{p}            Rte_Write_{r.ReadPort}_{r.ReadPort}(&Tmp_Val);\r\n");
                    sb.Append($"{p}            Rte_Write_{r.NvDataPort}_{r.NvDataPort}(&Tmp_Val);\r\n");
                    sb.Append($"{p}        }}\r\n");
                    sb.Append($"{p}    }}\r\n");
                    sb.Append($"{p}}}");
                }
            }

            // === Section 2 End + Section 3: ReadNvm Begin (CDD_E2_Init) ===
            sb.Append("\r\n");
            sb.Append("/***************************************************** Function Declaration End ******************************************/");
            sb.Append("\r\r\r");
            sb.Append("/***************************************************** ReadNvm Begin ******************************************/");
            sb.Append("\r\r\r");
            sb.Append("FUNC(void, CDD_E2_CODE) CDD_E2_Init(void)\r\n");
            sb.Append("{\r\n");

            // === Section 3: ReadNvm content ===
            foreach (var r in rows)
            {
                string prefix = r.IsPlaceholder ? "//" : "";
                if (r.IsBaseType)
                {
                    sb.Append($"{prefix}    {r.StructName} {r.GroupName}_Val = {{0,0}};\r\n");
                    sb.Append($"{prefix}    {r.GroupName}_Val.{r.ValueMember} = u_Block1.block.{r.GroupName};\r\n");
                    sb.Append($"{prefix}    Rte_Write_{r.ReadPort}_{r.ReadPort}(&{r.GroupName}_Val);\r\n");
                }
                else if (r.IsStructType)
                {
                    sb.Append($"{prefix}    {r.StructName} {r.GroupName}_Val;\r\n");
                    sb.Append($"{prefix}    Rte_Read_{r.NvDataPort}_{r.NvDataPort}(&{r.GroupName}_Val);\r\n");
                    sb.Append($"{prefix}    Rte_Write_{r.ReadPort}_{r.ReadPort}(&{r.GroupName}_Val);\r\n");
                }
            }
            sb.Append("}\r\n");

            // ReadNvm End 注释独占一行
            sb.Append("/***************************************************** ReadNvm End ******************************************/");
            sb.Append("\r\r\r");

            // === Section 3 End + Section 4: Call Function Begin (CDD_E2_Step) ===
            sb.Append("/***************************************************** Call Function Start ******************************************/");
            sb.Append("\r\r\r");
            sb.Append("FUNC(void, CDD_E2_CODE) CDD_E2_Step(void)\r\n");
            sb.Append("{\r\n");

            // 所有函数调用用裸 \r 分隔
            var calls = rows.Select(r =>
            {
                string p = r.IsPlaceholder ? "//" : "";
                return $"{p}    CDD_E2_Write_{r.GroupName}();";
            }).ToList();
            sb.Append(string.Join(BARE_CR, calls));
            sb.Append("\r\n");
            sb.Append("}\r\n");

            // === Section 4 End ===
            sb.Append("/***************************************************** Call Function End ******************************************/");
            sb.Append("\r\r\r");

            // === 底部代码段结束宏 ===
            sb.Append("#define CDD_E2_STOP_SEC_CODE\r\n");
            sb.Append("#include \"CDD_E2_MemMap.h\"\r\n");

            // UTF-8 无 BOM
            return new UTF8Encoding(false).GetBytes(sb.ToString());
        }

        // =====================================================================
        // 行数据模型
        // =====================================================================

        private sealed class E2Row
        {
            public string StructName { get; set; } = string.Empty;
            public string ValueMember { get; set; } = string.Empty;
            public string ValueMemberDt { get; set; } = string.Empty;
            public string NvClass { get; set; } = string.Empty;
            public string WritePort { get; set; } = string.Empty;
            public string ReadPort { get; set; } = string.Empty;
            public string NvDataPort { get; set; } = string.Empty;
            public string GroupName { get; set; } = string.Empty;
            public bool IsPlaceholder { get; set; }

            public bool IsBaseType => NvClass == "BaseType";
            public bool IsStructType => NvClass == "StructType";
            public bool IsValid => IsBaseType || IsStructType;
        }
    }
}
