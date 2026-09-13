namespace Allinone.Services.Uds.Common
{
    /// <summary>
    /// 流控帧状态 (Flow Status)。
    /// </summary>
    public enum FlowStatus : byte
    {
        /// <summary>继续发送 (CTS)</summary>
        ContinueToSend = 0x0,

        /// <summary>等待 (WT)</summary>
        Wait = 0x1,

        /// <summary>溢出/中止 (OVFLW)</summary>
        Overflow = 0x2
    }
}
