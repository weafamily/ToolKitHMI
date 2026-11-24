namespace Allinone.Services.Uds.Common
{
    /// <summary>DTC 组清除类型 (SID 0x14)，值即 3 字节 GroupOfDTC。</summary>
    public enum DtcGroupClearType : uint
    {
        AllDTCs = 0xFFFFFF
    }
}
