namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// BusOff 自动恢复策略（P2-2）。始终启用有限重试：
    /// 连续两次采样确认 BusOff 后触发，退避 200/400/800/1600/3200ms，最多 5 次；
    /// 任一次采样发现已脱离 BusOff 即复位重试计数。重试耗尽后上报 Faulted 并停止。
    /// </summary>
    /// <param name="MaxAttempts">最大连续恢复次数（0 表示只上报不重试）</param>
    /// <param name="InitialDelayMs">首次退避时长（ms），之后按 2 倍递增</param>
    /// <param name="MaxDelayMs">单次退避上限（ms）</param>
    /// <param name="PollIntervalMs">总线状态采样周期（ms）；默认 20ms，保证 BusOff 在 ~2 次采样内被检出</param>
    /// <param name="RefreshIntervalMs">
    /// 强制驱动刷新诊断缓存的节流周期（ms），默认 200ms。采样本身仍按
    /// <paramref name="PollIntervalMs"/> 进行，但只有超过该周期才绕过驱动内部采样缓存，
    /// 避免默认 20ms 轮询下每通道每秒触发数十次原生统计调用（P0-2）。
    /// </param>
    public sealed record CanBusRecoveryOptions(
        int MaxAttempts = 5,
        int InitialDelayMs = 200,
        int MaxDelayMs = 5000,
        int PollIntervalMs = 20,
        int RefreshIntervalMs = 200)
    {
        /// <summary>默认策略实例（不可变）。</summary>
        public static CanBusRecoveryOptions Default { get; } = new();
    }

    /// <summary>BusOff 恢复进展状态。</summary>
    public enum CanBusRecoveryStatus
    {
        /// <summary>正在退避重试。</summary>
        Recovering = 0,

        /// <summary>本次恢复成功（驱动已接受重启命令）。</summary>
        Recovered = 1,

        /// <summary>重试次数耗尽，已停止自动恢复并上报 Faulted。</summary>
        Exhausted = 2,
    }

    /// <summary>BusOff 恢复事件（日志/UI/测试观测点）。</summary>
    /// <param name="Channel">通道号</param>
    /// <param name="Status">恢复状态</param>
    /// <param name="Attempt">当前第几次尝试（Exhausted 时为总尝试次数）</param>
    /// <param name="Detail">补充说明（可空）</param>
    public sealed record CanBusRecoveryEvent(
        int Channel,
        CanBusRecoveryStatus Status,
        int Attempt,
        string? Detail = null);
}
