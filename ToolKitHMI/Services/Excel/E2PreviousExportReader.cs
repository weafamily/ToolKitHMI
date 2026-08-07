using System.IO;
using System.Text;
using System.Threading;
using ToolKitHMI.Services.Excel.Common;

namespace ToolKitHMI.Services.Excel
{
    /// <summary>
    /// 上次导出表读取服务。
    /// <para>读取上次导出 Excel 的 EPRM sheet 全行数据，用于排序基准与已删除信号的占位保留。</para>
    /// </summary>
    public interface IE2PreviousExportReader
    {
        /// <summary>
        /// 异步读取上次导出表全行数据。读取失败或列缺失时返回空列表。
        /// </summary>
        /// <param name="token">取消令牌，用于中途取消读取。</param>
        Task<List<PreviousE2Row>> ReadAsync(string filePath, CancellationToken token = default);
    }

    public sealed class E2PreviousExportReader : IE2PreviousExportReader
    {
        private readonly IExcelService _excelService;
        private readonly ILogService _log;

        public E2PreviousExportReader(IExcelService excelService, ILogService log)
        {
            _excelService = excelService ?? throw new ArgumentNullException(nameof(excelService));
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        public async Task<List<PreviousE2Row>> ReadAsync(string filePath, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var dt = await _excelService.ReadExcelToDataTableAsync(filePath, "EPRM");
                if (dt == null || dt.Rows.Count == 0) return new List<PreviousE2Row>();

                string? Col(string name, params string[] aliases)
                {
                    foreach (System.Data.DataColumn c in dt.Columns)
                    {
                        if (string.Equals(c.ColumnName, name, StringComparison.OrdinalIgnoreCase))
                            return c.ColumnName;
                    }
                    foreach (var a in aliases)
                        foreach (System.Data.DataColumn c in dt.Columns)
                            if (string.Equals(c.ColumnName, a, StringComparison.OrdinalIgnoreCase))
                                return c.ColumnName;
                    return null;
                }

                string? cDataType = Col("SWC_E2_PORT_DATA_TYPE");
                string? cValueMember = Col("SWC_E2_VALUE_MEMBER");
                string? cValueMemberDt = Col("SWC_E2_VALUE_MEMBER_DATA_TYPE");
                string? cBlock = Col("BLOCK");
                string? cNvClass = Col("NV_DATA_TYPE_CALSS");
                string? cWritePort = Col("SWC_E2_WRITE_PORT");
                string? cReadPort = Col("SWC_E2_READ_PORT");
                string? cNvPort = Col("NV_DATA_PORT");
                string? cInitVal = Col("SWC_E2_INIT_VALUE");
                string? cRemark = Col("Remark", "接口初始值备注");

                if (cWritePort == null)
                {
                    _log.Warn($"上次导出表 [{Path.GetFileName(filePath)}] 未找到 SWC_E2_WRITE_PORT 列，忽略排序基准与占位");
                    return new List<PreviousE2Row>();
                }

                static string Str(System.Data.DataRow row, string? col) =>
                    col == null ? string.Empty : (row[col]?.ToString()?.Trim() ?? string.Empty);

                var result = new List<PreviousE2Row>(dt.Rows.Count);
                foreach (System.Data.DataRow row in dt.Rows)
                {
                    result.Add(new PreviousE2Row
                    {
                        SwcE2PortDataType = Str(row, cDataType),
                        SwcE2ValueMember = Str(row, cValueMember),
                        SwcE2ValueMemberDataType = Str(row, cValueMemberDt),
                        Block = Str(row, cBlock),
                        NvDataTypeClass = Str(row, cNvClass),
                        SwcE2WritePort = Str(row, cWritePort),
                        SwcE2ReadPort = Str(row, cReadPort),
                        NvDataPort = Str(row, cNvPort),
                        SwcE2InitValue = Str(row, cInitVal),
                        Remark = Str(row, cRemark)
                    });
                }
                _log.Debug($"读取上次导出表: {result.Count} 行");
                return result;
            }
            catch (Exception ex)
            {
                _log.Error(ex, $"读取上次导出表失败: {filePath}");
                return new List<PreviousE2Row>();
            }
        }
    }
}
