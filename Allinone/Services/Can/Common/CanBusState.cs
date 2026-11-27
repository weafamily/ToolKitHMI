namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// CAN 控制器错误状态（与 <see cref="ChannelConnectionState"/> 的连接状态正交）。
    /// 映射自 Kvaser canSTAT_* 标志，或由 TEC/REC 推算；驱动不支持时返回 <see cref="Unknown"/>。
    /// </summary>
    public enum CanBusState
    {
        /// <summary>未知：驱动不支持查询，或尚未连接/采样。</summary>
        Unknown = 0,

        /// <summary>错误主动（正常通信状态，TEC 与 REC 均小于 128）。</summary>
        ErrorActive = 1,

        /// <summary>错误警告（TEC 或 REC 达到 96，仍可正常通信）。</summary>
        ErrorWarning = 2,

        /// <summary>错误被动（TEC 或 REC 达到 128，发送能力受限）。</summary>
        ErrorPassive = 3,

        /// <summary>总线关闭（TEC 溢出，节点已脱离总线）。</summary>
        BusOff = 4
    }
}
