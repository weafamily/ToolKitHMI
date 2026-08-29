using System;

namespace ToolKitHMI.Services.Can.Abstractions
{
    /// <summary>
    /// 硬件设备变更事件参数。
    /// 由 <see cref="IHardwareDeviceMonitor"/> 在 WM_DEVICECHANGE 设备到达/移除时抛出，
    /// 携带被变更设备的具体标识（USB 设备实例路径、VID、PID、序列号），
    /// 供上层按"物理在位"精准裁剪通道，而非依赖驱动层持久化配置。
    /// </summary>
    public sealed class DeviceChangeEventArgs : EventArgs
    {
        /// <summary>变更类别（到达 / 移除 / 设备树变化）。</summary>
        public DeviceChangeKind Kind { get; }

        /// <summary>设备接口实例路径（DBT_DEVICEINTERFACE 的 dbcc_name），如 <c>\\?\USB#VID_1D50&PID_60C0#SN#{guid}</c>；TreeChanged 时为 null。</summary>
        public string? DevicePath { get; }

        /// <summary>USB 厂商 ID（4 位十六进制，大写），如 "1D50"；无法解析时为 null。</summary>
        public string? Vid { get; }

        /// <summary>USB 产品 ID（4 位十六进制，大写），如 "60C0"；无法解析时为 null。</summary>
        public string? Pid { get; }

        /// <summary>设备序列号（USB 实例 ID 中段）；无法解析时为 null。</summary>
        public string? Serial { get; }

        /// <summary>构造事件参数。</summary>
        public DeviceChangeEventArgs(DeviceChangeKind kind, string? devicePath, string? vid, string? pid, string? serial)
        {
            Kind = kind;
            DevicePath = devicePath;
            Vid = vid;
            Pid = pid;
            Serial = serial;
        }
    }
}
