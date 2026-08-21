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
}
