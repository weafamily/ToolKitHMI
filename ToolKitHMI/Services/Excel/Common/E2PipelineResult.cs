using System.Text;

namespace ToolKitHMI.Services.Excel.Common
{
    /// <summary>
    /// E2 信号处理管道结果。
    /// <para>聚合了解析后的信号记录、导出用 E2 端口行、各类统计计数，
    /// ViewModel 从中提取信息填充 UI 与 StatusText。</para>
    /// </summary>
    public sealed class E2PipelineResult
    {
        /// <summary>解析出的全部信号记录（已按上次顺序重排、组内 Input 在前）。</summary>
        public List<SignalRecord> SignalRecords { get; set; } = new();

        /// <summary>E2 端口导出行列表（含已有组、新增组、占位行）。</summary>
        public List<E2PortRow> E2PortRows { get; set; } = new();

        /// <summary>上次导出表全行数据（缓存，导出时使用）。</summary>
        public List<PreviousE2Row>? PrevExportRows { get; set; }

        /// <summary>信号匹配组总数（同 GroupName 下 Input+Output 配对成功，按 GroupName 去重）。</summary>
        public int MatchedGroupCount { get; set; }

        /// <summary>已有组数（上次有、当前也有）。</summary>
        public int ExistingCount { get; set; }

        /// <summary>新增组数（上次没有、当前有）。</summary>
        public int NewCount { get; set; }

        /// <summary>占位行数（上次有、当前已删除）。</summary>
        public int PlaceholderCount { get; set; }

        /// <summary>CFG（只读配置）记录数（按 InterfaceName 去重）。</summary>
        public int CfgCount { get; set; }

        /// <summary>CDD_IO Input 信号数（去重）。</summary>
        public int IoInputCount { get; set; }

        /// <summary>CDD_IO Output 信号数（去重）。</summary>
        public int IoOutputCount { get; set; }

        /// <summary>CDD_BSW 信号数（去重）。</summary>
        public int BswCount { get; set; }

        /// <summary>全部信号记录数。</summary>
        public int TotalRecordCount { get; set; }
    }
}
