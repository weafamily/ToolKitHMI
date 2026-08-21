namespace ToolKitHMI.Models.Uds
{
    /// <summary>
    /// 安全解锁状态 (SID 0x27 解锁后持有的等级)
    /// </summary>
    public enum SecurityUnlockState : byte
    {
        /// <summary>未解锁</summary>
        Locked = 0,
        /// <summary>Level 1 已解锁</summary>
        Level1 = 1,
        /// <summary>Level 3 已解锁</summary>
        Level3 = 3,
        /// <summary>Level 5 已解锁</summary>
        Level5 = 5
    }
}
