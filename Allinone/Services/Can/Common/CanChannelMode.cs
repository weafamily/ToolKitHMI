namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// CAN 通道工作模式（阶段 4）。
    /// </summary>
    public enum CanChannelMode
    {
        /// <summary>正常收发模式。</summary>
        Normal = 0,

        /// <summary>
        /// 只听模式：不向总线发送 ACK，禁止发送报文。
        /// 是否需要重新连接取决于驱动实现（Kvaser 在连接时设置）。
        /// </summary>
        ListenOnly = 1,
    }
}
