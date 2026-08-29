namespace ToolKitHMI.Services.Can.Abstractions
{
    /// <summary>
    /// 系统设备树变更类别，对应 WM_DEVICECHANGE 的不同 wParam。
    /// </summary>
    public enum DeviceChangeKind
    {
        /// <summary>设备树发生变化（DBT_DEVNODES_CHANGED），不携带具体设备信息，需按通用重扫描处理。</summary>
        TreeChanged,

        /// <summary>设备已插入并可用（DBT_DEVICEARRIVAL），携带具体设备路径/VID/序列号。</summary>
        Arrival,

        /// <summary>设备已移除完成（DBT_DEVICEREMOVECOMPLETE），携带具体设备路径/VID/序列号。</summary>
        Removal
    }
}
