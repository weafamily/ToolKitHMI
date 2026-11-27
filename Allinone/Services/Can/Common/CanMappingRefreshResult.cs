namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// 通道映射刷新结果状态（驱动无关命名，阶段 2 由 RefreshTosunMappingsStatus 更名）。
    /// </summary>
    public enum CanMappingRefreshStatus
    {
        Success = 0,
        NotSupported = 1,
        Failed = 2
    }

    /// <summary>
    /// 通道映射刷新结果：区分成功 / 不支持 / 失败，避免调用方用 bool 静默吞掉错误。
    /// </summary>
    public readonly struct CanMappingRefreshResult
    {
        public CanMappingRefreshStatus Status { get; }
        public string? ErrorMessage { get; }
        public int ChannelCount { get; }

        public CanMappingRefreshResult(CanMappingRefreshStatus status, string? error = null, int channelCount = 0)
        {
            Status = status;
            ErrorMessage = error;
            ChannelCount = channelCount;
        }

        public static CanMappingRefreshResult Success(int count)
            => new(CanMappingRefreshStatus.Success, null, count);

        public static CanMappingRefreshResult NotSupported()
            => new(CanMappingRefreshStatus.NotSupported, "当前驱动不支持刷新真实通道映射");

        public static CanMappingRefreshResult Failed(string error)
            => new(CanMappingRefreshStatus.Failed, error);

        public bool IsSuccess => Status == CanMappingRefreshStatus.Success;
    }
}
