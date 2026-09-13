namespace Allinone.Services.Uds.Common
{
    /// <summary>DTC 组清除类型 (SID 0x14)，值即 3 字节 GroupOfDTC。</summary>
    public enum DtcGroupClearType : uint
    {
        EmissionsRelatedSystems = 0xFFFF33,
        PowertrainGroup = 0x100000,
        ChassisGroup = 0x400000,
        BodyGroup = 0x800000,
        NetworkCommunicationGroup = 0xC00000,
        AllDTCs = 0xFFFFFF
    }
}
