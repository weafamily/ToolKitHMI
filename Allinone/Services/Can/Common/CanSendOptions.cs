namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// 单帧发送选项。
    /// <para>
    /// 默认 <see cref="Default"/> 不等待总线确认：发送成功仅表示驱动已接受/已入队
    /// （<see cref="CanTxDelivery.Queued"/>）。<see cref="WaitForAck"/> 为 true 时，
    /// 驱动应等待总线 ACK（如 Kvaser <c>canWriteWait</c>）；不支持确认的驱动
    /// 返回 <see cref="CanTxDelivery.Queued"/> 并记录降级告警。
    /// </para>
    /// </summary>
    public readonly record struct CanSendOptions(bool WaitForAck, int AckTimeoutMs)
    {
        /// <summary>不等待 ACK 的默认选项（保持既有 SendAsync 语义）。</summary>
        public static readonly CanSendOptions Default = new(false, 0);

        /// <summary>构造等待总线 ACK 的选项；超时单位毫秒。</summary>
        public static CanSendOptions RequireAck(int timeoutMs = 1000) => new(true, timeoutMs);
    }
}
