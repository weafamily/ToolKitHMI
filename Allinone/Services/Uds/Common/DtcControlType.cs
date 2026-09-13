namespace Allinone.Services.Uds.Common
{
    /// <summary>DTC 控制类型 (SID 0x85)</summary>
    public enum DtcControlType : byte
    {
        EnableDtcSetting = 0x01,
        DisableDtcSetting = 0x02
    }
}
