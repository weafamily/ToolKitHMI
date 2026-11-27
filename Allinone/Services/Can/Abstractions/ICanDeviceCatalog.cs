using System.Collections.Generic;
using Allinone.Models.Can;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// 通道与波特率目录（接口隔离：设备枚举与能力展示）。
    /// </summary>
    public interface ICanDeviceCatalog
    {
        /// <summary>枚举当前计算机上该硬件驱动可用的 CAN 通道信息列表。</summary>
        IReadOnlyList<CanChannelInfo> GetAvailableChannels();

        /// <summary>获取当前服务支持的可用波特率列表。</summary>
        IReadOnlyList<CanBaudrateInfo> GetBaudrateInfos(bool isCanFd);
    }
}
