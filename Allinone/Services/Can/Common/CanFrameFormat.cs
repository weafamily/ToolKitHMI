namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// 报文协议格式：经典 CAN 或 CAN FD。
    /// 标准帧/扩展帧（11 位 vs 29 位 ID）由 <c>IsExtended</c> 单独表达，不在此枚举内。
    /// </summary>
    public enum CanFrameFormat
    {
        /// <summary>经典 CAN 帧（非 FD）</summary>
        CAN,

        /// <summary>CAN FD 帧</summary>
        CANFD,
    }
}
