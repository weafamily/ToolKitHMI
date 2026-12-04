using System.Threading;
using System.Threading.Tasks;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// 厂商 GUI 入口能力（可选接口）。
    /// <para>
    /// 需要弹出厂商配置/映射窗口的驱动实现此接口；Manager 只按接口调用，
    /// 不依赖任何具体驱动类型。
    /// </para>
    /// </summary>
    public interface ICanVendorGui
    {
        /// <summary>打开厂商的通道映射/硬件配置窗口；驱动不支持时返回 false。</summary>
        Task<bool> AsyncOpenMappingGui(CancellationToken cancellationToken = default);
    }
}
