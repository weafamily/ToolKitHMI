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
}
