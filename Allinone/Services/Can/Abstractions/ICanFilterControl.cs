using System.Collections.Generic;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// 运行期接收过滤控制（可选接口）。
    /// <para>
    /// 阶段 4：软件过滤由 <c>HardwareServiceBase</c> 统一实现，所有硬件驱动天然具备；
    /// 接入硬件过滤器时，按驱动能力位 <see cref="CanCapabilities.MaskFilter"/> /
    /// <see cref="CanCapabilities.RangeFilter"/> 决定是否下沉到驱动
    /// （Kvaser 已把单条 IdMask 与对齐的 Range 区间下沉到 canSetAcceptanceFilter）。
    /// </para>
    /// </summary>
    public interface ICanFilterControl
    {
        /// <summary>
        /// 设置指定通道的接收过滤规则（多规则为“或”关系，空列表表示全部接收）。
        /// </summary>
        void SetReceiveFilters(int channel, IReadOnlyList<CanFilter> filters);

        /// <summary>读取指定通道当前生效的接收过滤规则。</summary>
        IReadOnlyList<CanFilter> GetReceiveFilters(int channel);
    }
}
