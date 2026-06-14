namespace ToolKitHMI.Models
{
    /// <summary>
    /// CAN 通道信息，包含通道逻辑编号和硬件名称。
    /// </summary>
    public class CanChannelInfo
    {
        /// <summary>通道显示名称（如 "Kvaser USBcan II 4-Channel #0"）</summary>
        public string ChannelName { get; set; } = "";

        /// <summary>通道值（板卡上的物理通道编号）</summary>
        public int ChannelValue { get; set; }
    }
}
