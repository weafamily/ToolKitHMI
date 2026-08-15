namespace ToolKitHMI.Services.Can.Common
{
    /// <summary>
    /// CAN 连接状态快照（不可变值对象）。
    /// 由 <see cref="Abstractions.ICanServiceManager.GetConnectionSnapshot"/> 返回，
    /// 封装"驱动未初始化 / 已释放 / 查询失败"等 Manager 内部状态，保证调用方
    /// 无需捕获任何异常即可获得安全、一致的状态描述（Tell, Don't Ask）。
    /// </summary>
    public sealed class CanConnectionSnapshot
    {
        /// <summary>
        /// 驱动不可用（未初始化/已释放）时的安全默认快照。
        /// 工厂方法集中表达降级语义，避免调用方自行拼装降级值。
        /// </summary>
        /// <param name="driverType">当前配置的硬件类型（降级时仍如实返回，便于 UI 展示）</param>
        /// <returns>不可用状态的快照（IsAvailable=false, Channel=-1, ChannelName="—"）</returns>
        public static CanConnectionSnapshot Unavailable(CanHardwareType driverType) =>
            new(driverType, isAvailable: false, channel: -1, channelName: "—");

        /// <summary>当前配置的硬件类型</summary>
        public CanHardwareType DriverType { get; }

        /// <summary>硬件服务是否可用（驱动加载成功且未释放）</summary>
        public bool IsAvailable { get; }

        /// <summary>当前已连接的通道编号；-1 表示未连接</summary>
        public int Channel { get; }

        /// <summary>通道显示名称（如 "Channel 0"）；未连接时为 "—"</summary>
        public string ChannelName { get; }

        /// <summary>是否已连接（由 <see cref="Channel"/> 派生，单一事实来源）</summary>
        public bool IsConnected => Channel >= 0;

        /// <summary>创建连接状态快照。</summary>
        /// <param name="driverType">当前配置的硬件类型</param>
        /// <param name="isAvailable">硬件服务是否可用</param>
        /// <param name="channel">已连接通道编号；-1 表示未连接</param>
        /// <param name="channelName">通道显示名称</param>
        public CanConnectionSnapshot(CanHardwareType driverType, bool isAvailable, int channel, string channelName)
        {
            DriverType = driverType;
            IsAvailable = isAvailable;
            Channel = channel;
            ChannelName = channelName ?? string.Empty;
        }
    }
}
