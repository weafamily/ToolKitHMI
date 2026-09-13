namespace Allinone.Services.Uds.Common
{
    /// <summary>安全访问等级 (SID 0x27)</summary>
    public enum SecurityAccessLevelType : byte
    {
        RequestSeedLevel1 = 0x01,
        SendKeyLevel1 = 0x02,
        RequestSeedLevel3 = 0x03,
        SendKeyLevel3 = 0x04,
        RequestSeedLevel5 = 0x05,
        SendKeyLevel5 = 0x06,
        // 扩展等级：0x11 / 0x61（ISO 14229-1 中亦常见的扩展安全访问等级对）
        RequestSeedLevel17 = 0x11,
        SendKeyLevel17 = 0x12,
        RequestSeedLevel97 = 0x61,
        SendKeyLevel97 = 0x62
    }
}
