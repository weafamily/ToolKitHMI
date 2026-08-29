using System.ComponentModel;

namespace Allinone.Services.Excel.Common
{
    /// <summary>
    /// CDD 模块拆分后的单条信号记录。
    /// <para>输入信号（INPUT 输入信号列）与输出信号（OUTPUT 输出信号列）统一归约为该类型，
    /// 通过 <see cref="SignalType"/> 区分方向，<see cref="CddModule"/> 为从对应 Remark 列的
    /// <c>#CDD_XXX#</c> 标记提取的 CDD 模块名（如 <c>CDD_E2</c> / <c>CDD_BMS</c>）。</para>
    /// </summary>
    public class CddSignalRecord
    {
        /// <summary>信号方向（输入 / 输出）。</summary>
        [DisplayName("信号类型")]
        public SignalType SignalType { get; set; }

        /// <summary>
        /// CDD 模块名（如 <c>CDD_E2</c> / <c>CDD_BMS</c>），由 Remark 的 <c>#CDD_XXX#</c> 标记提取。
        /// <para>无标记（未归类到任何 CDD 模块）时为空字符串，导出时归入「未分类」Sheet。</para>
        /// </summary>
        [DisplayName("CDD模块")]
        public string CddModule { get; set; } = string.Empty;

        /// <summary>信号接口全名（如 <c>VtINP_EPRM_RLDoorLockStsFromEE_struct</c>）。</summary>
        [DisplayName("信号名")]
        public string SignalName { get; set; } = string.Empty;

        /// <summary>数据类型（输入侧取「数据类型」列，输出侧取「ENUM/STRUCT」列）。</summary>
        [DisplayName("数据类型")]
        public string DataType { get; set; } = string.Empty;

        /// <summary>信号说明（输入侧「输入说明」/ 输出侧「输出说明」）。</summary>
        [DisplayName("说明")]
        public string Description { get; set; } = string.Empty;

        /// <summary>信号详细说明（输入侧「输入详细说明」/ 输出侧「输出详细说明」）。</summary>
        [DisplayName("详细说明")]
        public string DetailDescription { get; set; } = string.Empty;

        /// <summary>特殊接口处理（输入侧 / 输出侧「特殊接口（CAN/E2）信号处理方式」列）。</summary>
        [DisplayName("特殊接口处理")]
        public string SpecialProcessing { get; set; } = string.Empty;

        /// <summary>来源 Sheet 名称（SignalList 中的组件 Sheet，如 <c>B70KS</c>）。</summary>
        [DisplayName("源Sheet")]
        public string SourceSheet { get; set; } = string.Empty;

        /// <summary>原始 Remark 文本（含 <c>#CDD_XXX#</c> 标记，便于审计追溯）。</summary>
        [DisplayName("Remark")]
        public string Remark { get; set; } = string.Empty;
    }
}
