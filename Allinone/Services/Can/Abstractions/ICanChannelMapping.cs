using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// 厂商通道映射能力（可选接口）。
    /// <para>
    /// 需要把"应用逻辑通道 → 物理硬件"映射从厂商 server 读回的驱动实现此接口；
    /// Manager 依据接口存在性多态分派，不再判断具体驱动类型。
    /// </para>
    /// </summary>
    public interface ICanChannelMapping
    {
        /// <summary>当前驱动是否已加载通道映射。</summary>
        bool IsMappingLoaded { get; }

        /// <summary>从厂商 server 重新读取并覆盖本地通道映射。</summary>
        CanMappingRefreshResult RefreshMappings();
    }
}
