namespace Allinone.Services.Uds.Common
{
    /// <summary>通讯控制类型 (SID 0x28)</summary>
    public enum CommunicationControlType : byte
    {
        EnableRxAndTx = 0x00,
        EnableRxAndDisableTx = 0x01,
        DisableRxAndEnableTx = 0x02,
        DisableRxAndTx = 0x03
    }
}
