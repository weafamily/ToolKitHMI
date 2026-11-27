namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// 发送投递语义。
    /// <para>
    /// <see cref="Queued"/> 表示驱动已接受/已写入发送缓冲，但不保证总线 ACK；
    /// <see cref="BusAck"/> 表示驱动确认该帧已成功发送到总线（收到 ACK）。
    /// </para>
    /// </summary>
    public enum CanTxDelivery
    {
        /// <summary>失败，无投递语义。</summary>
        None = 0,

        /// <summary>已提交驱动/发送缓冲，未确认总线 ACK。</summary>
        Queued = 1,

        /// <summary>驱动确认已成功发送到总线（收到 ACK）。</summary>
        BusAck = 2,
    }
}
