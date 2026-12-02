namespace Allinone.Models.Can
{
    /// <summary>
    /// CAN 通道信息。
    /// 保留 ComboBox 显示 + connect 时回传给驱动所必需的字段。
    /// </summary>
    public class CanChannelInfo
    {
        /// <summary>通道显示名称（如 "APP CH0 → TC1013 CH0 [6603670B83DC]"）。</summary>
        public string ChannelName { get; set; } = "";

        /// <summary>
        /// 驱动层通道值，含义随驱动而定：
        /// Kvaser = canOpenChannel/canGetChannelData 的全局通道编号（0..N-1，含虚拟通道造成的空洞）；
        /// TOSUN = 传给 tsapp_set_mapping_verbose 的 FAppChannelIndex。
        /// 注意：Kvaser 不能用 CHAN_NO_ON_CARD（卡内通道号）填充，多卡时会与全局编号错位。
        /// </summary>
        public int ChannelValue { get; set; }

        /// <summary>
        /// 硬件设备索引（<c>tsapp_enumerate_hw_devices</c> 的下标，0,1,2...）。
        /// 仅 TOSUN 通道枚举时填充，-1 表示无效。
        /// </summary>
        public int HardwareIndex { get; set; } = -1;

        /// <summary>
        /// 硬件设备上的物理通道号（0,1,2...）。
        /// TOSUN：connect 时回传给映射 API；Kvaser：仅用于热插拔后按物理通道保持选中状态（不用于打开）。
        /// -1 表示无效。
        /// 例如 TC1016 有 2 个通道，则两个条目的 HardwareChannel 分别为 0 和 1。
        /// </summary>
        public int HardwareChannel { get; set; } = -1;

        /// <summary>
        /// TOSUN 设备子类型（如 TC1016=11, TC1013=13）。
        /// 仅 TOSUN 通道枚举时填充，connect 时回传给 tsapp_set_mapping_verbose。
        /// </summary>
        public int TosunDeviceSubType { get; set; }

        /// <summary>
        /// 硬件设备名称（如 "TC1013"、"TS Virtual Device 1"）。
        /// 从 tsapp_get_mapping 的 FHWDeviceName 字段解码得到，
        /// 用于 tsapp_set_mapping_verbose 的 FDeviceName 参数，
        /// 确保虚拟设备等特殊设备类型能正确匹配。
        /// </summary>
        public string HardwareDeviceName { get; set; } = "";

        /// <summary>
        /// 硬件设备类型（对应 TLIBBusToolDeviceType 枚举的 int 值）。
        /// 从 tsapp_get_mapping 的 FHWDeviceType 字段读取，
        /// 用于 tsapp_set_mapping_verbose 的 FDeviceType 参数，
        /// 确保虚拟设备等特殊设备类型能正确匹配。
        /// </summary>
        public int HardwareDeviceType { get; set; }

        /// <summary>
        /// 应用通道类型（对应 TLIBApplicationChannelType 枚举的 int 值）。
        /// 从 tsapp_get_mapping 的 FAppChannelType 字段读取。
        /// </summary>
        public int AppChannelType { get; set; }

        /// <summary>
        /// 硬件设备序列号（Kvaser: canCHANNELDATA_CARD_SERIAL_NO；TOSUN: 从映射反查）。
        /// 与 <see cref="HardwareChannel"/> 组合作为热插拔后保持选中状态的稳定身份。
        /// 设备无序列号时为空，此时退化为按通道名匹配。
        /// </summary>
        public string Serial { get; set; } = "";
    }
}
