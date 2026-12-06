namespace Allinone.Services.Uds.Common
{
    /// <summary>通讯控制类型 (SID 0x28)</summary>
    public enum CommunicationControlType : byte
    {
        EnableRxAndTx = 0x00,
        EnableRxAndDisableTx = 0x01,
        DisableRxAndEnableTx = 0x02,
        DisableRxAndTx = 0x03,
        /// <summary>增强寻址：使能收/禁止发（请求额外携带 2 字节子网标识）</summary>
        EnableRxAndDisableTxWithEnhancedAddressInformation = 0x04,
        /// <summary>增强寻址：使能收发（请求额外携带 2 字节子网标识）</summary>
        EnableRxAndTxWithEnhancedAddressInformation = 0x05
    }
}
