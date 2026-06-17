namespace ToolKitHMI.Services.Can.Common
{
    /// <summary>
    /// 修复 P1：RefreshTosunMappings 改用结构化结果，区分成功 / 失败 / 不支持三种情况，
    /// 避免 VM 端通过 bool 静默吞掉错误。
    /// </summary>
    public enum RefreshTosunMappingsStatus
    {
        Success = 0,
        NotTosunDriver = 1,
        Failed = 2
    }

    public readonly struct RefreshTosunMappingsResult
    {
        public RefreshTosunMappingsStatus Status { get; }
        public string? ErrorMessage { get; }
        public int ChannelCount { get; }

        public RefreshTosunMappingsResult(RefreshTosunMappingsStatus status, string? error = null, int channelCount = 0)
        {
            Status = status;
            ErrorMessage = error;
            ChannelCount = channelCount;
        }

        public static RefreshTosunMappingsResult Success(int count)
            => new(RefreshTosunMappingsStatus.Success, null, count);

        public static RefreshTosunMappingsResult NotSupported()
            => new(RefreshTosunMappingsStatus.NotTosunDriver, "仅 TOSUN 驱动支持刷新真实通道映射");

        public static RefreshTosunMappingsResult Failed(string error)
            => new(RefreshTosunMappingsStatus.Failed, error);

        public bool IsSuccess => Status == RefreshTosunMappingsStatus.Success;
    }
}
