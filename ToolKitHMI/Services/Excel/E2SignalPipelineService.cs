using System.IO;
using System.Text;
using System.Threading;
using ToolKitHMI.Services.Excel.Common;

namespace ToolKitHMI.Services.Excel
{
    /// <summary>
    /// E2 信号处理管道：将解析→富化→排序→合并四阶段串联为一个原子操作。
    /// <para>ViewModel 只需调用一次 <see cref="ProcessAsync"/>，从返回的 <see cref="E2PipelineResult"/> 提取 UI 所需数据。</para>
    /// </summary>
    public interface IE2SignalPipelineService
    {
        /// <summary>
        /// 执行完整的信号处理管道。
        /// </summary>
        /// <param name="signalListPath">B70KS_Model_SignalList_R.xlsx 的绝对路径。</param>
        /// <param name="prevExportPath">上次导出表的绝对路径（可选）。</param>
        /// <param name="rteTypePath">Rte_Type.h 的绝对路径（可选）。</param>
        /// <param name="token">取消令牌，用于中途取消管道处理。</param>
        /// <returns>管道处理结果，含信号记录、导出行、各类计数。</returns>
        Task<E2PipelineResult> ProcessAsync(
            string signalListPath, string? prevExportPath, string? rteTypePath, CancellationToken token = default);
    }

    public sealed class E2SignalPipelineService : IE2SignalPipelineService
    {
        private readonly IEPRMSignalParserService _parser;
        private readonly IRteTypeParserService _rteTypeParser;
        private readonly IE2PreviousExportReader _prevExportReader;
        private readonly IE2SignalSorter _sorter;
        private readonly IE2PortRowBuilder _rowBuilder;

        public E2SignalPipelineService(
            IEPRMSignalParserService parser,
            IRteTypeParserService rteTypeParser,
            IE2PreviousExportReader prevExportReader,
            IE2SignalSorter sorter,
            IE2PortRowBuilder rowBuilder)
        {
            _parser = parser ?? throw new ArgumentNullException(nameof(parser));
            _rteTypeParser = rteTypeParser ?? throw new ArgumentNullException(nameof(rteTypeParser));
            _prevExportReader = prevExportReader ?? throw new ArgumentNullException(nameof(prevExportReader));
            _sorter = sorter ?? throw new ArgumentNullException(nameof(sorter));
            _rowBuilder = rowBuilder ?? throw new ArgumentNullException(nameof(rowBuilder));
        }

        public async Task<E2PipelineResult> ProcessAsync(
            string signalListPath, string? prevExportPath, string? rteTypePath, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();

            // 阶段 1：解析 SignalList
            var records = await _parser.ParseEprmSignalsAsync(signalListPath, token);

            // 阶段 2：读取上次导出表（排序基准 + 占位保留数据源）
            List<PreviousE2Row>? prevExportRows = null;
            List<string>? prevWritePorts = null;
            if (!string.IsNullOrWhiteSpace(prevExportPath) && File.Exists(prevExportPath))
            {
                token.ThrowIfCancellationRequested();
                prevExportRows = await _prevExportReader.ReadAsync(prevExportPath, token);
                prevWritePorts = prevExportRows.Select(r => r.SwcE2WritePort).ToList();
            }

            // 阶段 3：解析 Rte_Type.h（结构体定义 → 导出时填充 VALUE_MEMBER 等列）
            Dictionary<string, RteStructInfo>? rteTypeDict = null;
            if (!string.IsNullOrWhiteSpace(rteTypePath) && File.Exists(rteTypePath))
            {
                token.ThrowIfCancellationRequested();
                rteTypeDict = await _rteTypeParser.ParseRteTypeAsync(rteTypePath, token);
            }

            // 阶段 4：按上次导出表顺序重排
            records = _sorter.Reorder(records, prevWritePorts);

            // 阶段 5：构建 E2 端口行（合并上次导出表 → 已有组刷新 + 占位保留 + 新增追加）
            var e2PortRows = _rowBuilder.BuildWithPreviousExport(
                records, prevExportRows, rteTypeDict, out int placeholderCount, out int newCount);

            // 计算统计计数
            int matchedGroupCount = records
                .Where(r => r.IsPaired)
                .Select(r => r.GroupName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            int cfgCount = records
                .Where(r => !r.IsPaired && r.Category == SignalCategory.CddE2)
                .Select(r => r.InterfaceName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            int ioInputCount = records
                .Where(r => r.Category == SignalCategory.CddIo && r.SignalType == SignalType.Input)
                .Select(r => r.InterfaceName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            int ioOutputCount = records
                .Where(r => r.Category == SignalCategory.CddIo && r.SignalType == SignalType.Output)
                .Select(r => r.InterfaceName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            int bswCount = records
                .Where(r => r.Category == SignalCategory.CddBsw)
                .Select(r => r.InterfaceName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();

            int existingCount = 0;
            if (prevExportRows != null && prevExportRows.Count > 0)
            {
                var currentWritePorts = records
                    .Where(r => r.IsPaired && r.SignalType == SignalType.Output)
                    .Select(r => r.InterfaceName)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var prevSet = prevExportRows
                    .Where(x => !string.IsNullOrWhiteSpace(x.SwcE2WritePort))
                    .Select(x => x.SwcE2WritePort)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                existingCount = currentWritePorts.Count(w => prevSet.Contains(w));
            }

            return new E2PipelineResult
            {
                SignalRecords = records,
                E2PortRows = e2PortRows,
                PrevExportRows = prevExportRows,
                MatchedGroupCount = matchedGroupCount,
                ExistingCount = existingCount,
                NewCount = newCount,
                PlaceholderCount = placeholderCount,
                CfgCount = cfgCount,
                IoInputCount = ioInputCount,
                IoOutputCount = ioOutputCount,
                BswCount = bswCount,
                TotalRecordCount = records.Count
            };
        }
    }
}
