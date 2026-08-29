using System;

namespace ToolKitHMI.Services.Can.Abstractions
{
    /// <summary>
    /// 硬件设备热插拔监视器接口。
    /// 监听系统设备变更（USB 等），在 CAN 设备插入/拔出时触发 <see cref="DeviceChanged"/>，
    /// 供 ViewModel 重新枚举通道。实现负责与具体窗口句柄（WPF HwndSource / Win32）的挂接，
    /// View 层仅调用 <see cref="Attach"/> 传入窗口句柄源。
    /// </summary>
    public interface IHardwareDeviceMonitor
    {
        /// <summary>
        /// 设备配置变更事件（设备插入或拔出，WM_DEVICECHANGE DBT_DEVICEARRIVAL/REMOVECOMPLETE/DEVNODES_CHANGED）。
        /// 事件参数 <see cref="DeviceChangeEventArgs"/> 携带被变更设备的具体标识（VID/序列号等），
        /// 供上层按物理在位精准裁剪通道。订阅回调内异常需自行隔离，不影响监视器后续通知。
        /// </summary>
        event EventHandler<DeviceChangeEventArgs>? DeviceChanged;

        /// <summary>
        /// 挂接到指定窗口句柄源，开始监听设备变更消息。
        /// 幂等——重复调用不应重复挂接。
        /// </summary>
        /// <param name="handleSource">承载消息循环的窗口句柄源（WPF 中为 HwndSource）。</param>
        void Attach(object handleSource);

        /// <summary>解除挂接并停止监听（幂等）。</summary>
        void Detach();
    }
}
