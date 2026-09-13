namespace Allinone.Services.Uds.Common
{
    /// <summary>输入输出控制类型 (SID 0x2F)</summary>
    public enum InputOutputControlType : byte
    {
        ReturnControlToEcu = 0x00,
        ResetToDefault = 0x01,
        FreezeCurrentState = 0x02,
        ShortTermAdjustment = 0x03
    }
}
