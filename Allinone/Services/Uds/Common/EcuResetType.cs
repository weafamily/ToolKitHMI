namespace Allinone.Services.Uds.Common
{
    /// <summary>ECU 复位类型 (SID 0x11)</summary>
    public enum EcuResetType : byte
    {
        HardReset = 0x01,
        KeyOffOnReset = 0x02,
        SoftReset = 0x03
    }
}
