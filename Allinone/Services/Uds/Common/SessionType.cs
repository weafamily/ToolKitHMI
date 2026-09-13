namespace Allinone.Services.Uds.Common
{
    /// <summary>诊断会话类型 (SID 0x10)</summary>
    public enum SessionType : byte
    {
        Default = 0x01,
        Programming = 0x02,
        Extended = 0x03,
        SafetySystem = 0x04
    }
}
