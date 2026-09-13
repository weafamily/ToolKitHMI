using System.Collections.Generic;
using Allinone.Models;
using Allinone.Models.Can;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// CAN 设备热重扫描能力接口（接口隔离原则）。
    /// 支持设备热插拔后强制重新枚举通道的硬件驱动实现此接口；
    /// Manager 层据此做多态分派，调用方（ViewModel）无需了解具体驱动类型。
    /// </summary>
    public interface ICanDeviceScanner
    {
        /// <summary>
        /// 强制重新扫描硬件设备并返回最新可用通道。
        /// 用于设备热插拔（USB 插入/拔出）后刷新通道列表：实现应重新初始化/重枚举驱动，
        /// 而不是返回构造期定型的缓存。只读枚举，不影响已连接通道。
        /// </summary>
        /// <returns>扫描后的最新可用通道列表；驱动不可用或扫描失败时返回空列表。</returns>
        IReadOnlyList<CanChannelInfo> RescanChannels();
    }
}
