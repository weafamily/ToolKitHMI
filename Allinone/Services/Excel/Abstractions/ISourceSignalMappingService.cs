using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Excel.Common;

namespace Allinone.Services.Excel
{
    /// <summary>
    /// 源文件（.c / .h）信号映射服务。
    /// <para><b>职责：</b>将 CDD 拆分得到的信号集合，与用户拖入的 .c / .h 文件（或包含它们的文件夹）做映射比对，
    /// 判定每个信号是否在源码中被引用（即信号名作为标识符出现在源文件中）。</para>
    /// <para><b>匹配语义：</b>以「整标识符」精确匹配（信号名本身即为一个标识符 token，如
    /// <c>VtINP_EPRM_RLDoorLockStsFromEE_struct</c>），不使用子串包含，避免 <c>Door</c> 误命中 <c>DoorLock</c> 之类问题。</para>
    /// </summary>
    public interface ISourceSignalMappingService
    {
        /// <summary>
        /// 扫描源文件，判定 CDD 拆分结果中每个信号是否被映射。
        /// </summary>
        /// <param name="splitResult">CDD 拆分结果（信号集合的数据源）。</param>
        /// <param name="sourcePaths">源文件 / 文件夹路径集合（文件夹递归展开为 .c / .h 文件）。</param>
        /// <param name="token">取消令牌。</param>
        /// <returns>映射结果（每条信号标记是否映射 + 命中文件）。</returns>
        Task<SourceMappingResult> ScanAsync(CddSignalSplitResult splitResult, IReadOnlyList<string> sourcePaths, CancellationToken token = default);
    }
}
