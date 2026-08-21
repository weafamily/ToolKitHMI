namespace ToolKitHMI.Services.Uds
{
    /// <summary>安全访问等级 (SID 0x27)</summary>
    public enum SecurityAccessLevelType : byte
    {
        RequestSeedLevel1 = 0x01,
        SendKeyLevel1 = 0x02,
        RequestSeedLevel3 = 0x03,
        SendKeyLevel3 = 0x04,
        RequestSeedLevel5 = 0x05,
        SendKeyLevel5 = 0x06
    }
}
