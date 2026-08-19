using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ToolKitHMI.Services.Excel
{
    /// <summary>
    /// Rte_Type.h 头文件解析服务接口。
    /// <para>解析 C 头文件中的 typedef struct 定义，按结构体名称索引其字段列表，
    /// 用于 EPRM 信号导出时根据 SWC_E2_PORT_DATA_TYPE 列填充 VALUE_MEMBER 等列。</para>
    /// </summary>
    public interface IRteTypeParserService
    {
        /// <summary>
        /// 异步解析 Rte_Type.h 头文件，返回结构体名 → 结构体信息的字典。
        /// </summary>
        /// <param name="filePath">头文件绝对路径。</param>
        /// <param name="token">取消令牌，用于中途取消解析。</param>
        /// <returns>结构体字典（键为结构体名，如 DLK_LOCKSTS_STRUCT；忽略大小写）。</returns>
        Task<Dictionary<string, RteStructInfo>> ParseRteTypeAsync(string filePath, CancellationToken token = default);
    }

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

    /// <summary>
    /// Rte 结构体字段信息。
    /// </summary>
    public sealed class RteFieldInfo
    {
        /// <summary>字段类型（如 UInt8、UInt16、SInt16、Boolean、LEARNSTS_E 等）。</summary>
        public string Type { get; set; } = string.Empty;

        /// <summary>字段名称（如 WR_E2LockSts、Cnt）。</summary>
        public string Name { get; set; } = string.Empty;
    }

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
