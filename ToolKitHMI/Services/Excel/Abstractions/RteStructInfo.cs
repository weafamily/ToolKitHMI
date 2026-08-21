using System.Collections.Generic;

namespace ToolKitHMI.Services.Excel
{
    /// <summary>
    /// Rte_Type.h 中单个结构体的解析结果。
    /// </summary>
    public sealed class RteStructInfo
    {
        /// <summary>结构体名称（如 DLK_LOCKSTS_STRUCT）。</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>结构体字段列表（不含 UInt8 Cnt 计数字段）。</summary>
        public List<RteFieldInfo> DataFields { get; set; } = new();

        /// <summary>结构体是否包含 UInt8 Cnt 字段。</summary>
        public bool HasCnt { get; set; }

        /// <summary>
        /// 结构体类别：
        /// <para>A = Cnt + 单个数据字段（BaseType）</para>
        /// <para>B = Cnt + 多个数据字段（StructType）</para>
        /// <para>None = 无 Cnt 或未识别</para>
        /// </summary>
        public RteStructCategory Category { get; set; }
    }
}
