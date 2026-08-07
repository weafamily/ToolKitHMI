using System.ComponentModel;

namespace ToolKitHMI.Services.Excel.Common
{
    /// <summary>
    /// 信号类别（按 Remark 列标记区分）。
    /// </summary>
    public enum SignalCategory
    {
        /// <summary>#CDD_E2# 标记：E2 读写信号（导出至 EPRM + CFG Sheet）</summary>
        CddE2,

        /// <summary>#CDD_IO# 标记：IO 信号（导出至 CDD_IO_INPUT / CDD_IO_OUTPUT Sheet）</summary>
        CddIo,

        /// <summary>#CDD_BSW# 标记：BSW 信号（导出至 CDD_BSW Sheet）</summary>
        CddBsw
    }

    public class SignalRecord
    {
        [DisplayName("信号类型")]
        public SignalType SignalType { get; set; }

        [DisplayName("接口名")]
        public string InterfaceName { get; set; } = string.Empty;

        [DisplayName("数据类型")]
        public string DataType { get; set; } = string.Empty;

        [DisplayName("特殊接口处理")]
        public string SpecialProcessing { get; set; } = string.Empty;

        [DisplayName("类型一致")]
        public DataTypeConsistency DataTypeConsistent { get; set; }

        public string GroupName { get; set; } = string.Empty;

        /// <summary>是否为配对信号（同组 Input+Output 各一条），用于区分 E2 读写对 vs 只读配置信号。</summary>
        public bool IsPaired { get; set; }

        [DisplayName("信号说明")]
        public string Description { get; set; } = string.Empty;

        [DisplayName("详细说明")]
        public string DetailDescription { get; set; } = string.Empty;

        /// <summary>
        /// 信号类别（按 Remark 标记区分 CDD_E2 / CDD_IO）。
        /// <para>同一行的 Input 和 Output 可能属于不同类别（如 Input 是 CDD_E2，Output 是 CDD_IO）。</para>
        /// </summary>
        public SignalCategory Category { get; set; } = SignalCategory.CddE2;
    }
}
