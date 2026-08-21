namespace ToolKitHMI.Services.Excel
{
    /// <summary>
    /// Rte 结构体分类枚举。
    /// </summary>
    public enum RteStructCategory
    {
        /// <summary>未识别（无 Cnt 或无法分类）。</summary>
        None,

        /// <summary>类别 A：Cnt + 单个数据字段（NV_DATA_TYPE_CALSS = BaseType）。</summary>
        BaseType,

        /// <summary>类别 B：Cnt + 多个数据字段（NV_DATA_TYPE_CALSS = StructType）。</summary>
        StructType
    }
}
