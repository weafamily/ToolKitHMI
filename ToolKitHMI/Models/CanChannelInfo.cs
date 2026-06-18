namespace ToolKitHMI.Models
{
    /// <summary>
    /// CAN 通道信息。
    /// 只保留 ComboBox 显示 + connect 时回传给 TSMaster 所必需的字段。
    /// </summary>
    public class CanChannelInfo
    {
        /// <summary>通道显示名称（如 "APP CH0 → TC1013 CH0 [6603670B83DC]"）。</summary>
        public string ChannelName { get; set; } = "";

        /// <summary>应用逻辑通道号（0,1,2...，传给 tsapp_set_mapping_verbose 的 FAppChannelIndex）。</summary>
        public int ChannelValue { get; set; }

        /// <summary>
        /// 硬件设备索引（<c>tsapp_enumerate_hw_devices</c> 的下标，0,1,2...）。
        /// 仅 TOSUN 通道枚举时填充，-1 表示无效。
        /// </summary>
        public int HardwareIndex { get; set; } = -1;

        /// <summary>
        /// 硬件设备上的物理通道号（0,1,2...）。
        /// 仅 TOSUN 通道枚举时填充，-1 表示无效。
        /// 例如 TC1016 有 2 个通道，则两个条目的 HardwareChannel 分别为 0 和 1。
        /// </summary>
        public int HardwareChannel { get; set; } = -1;

        /// <summary>
        /// TOSUN 设备子类型（如 TC1016=11, TC1013=13）。
        /// 仅 TOSUN 通道枚举时填充，connect 时回传给 tsapp_set_mapping_verbose。
        /// </summary>
        public int TosunDeviceSubType { get; set; }
    }
}
