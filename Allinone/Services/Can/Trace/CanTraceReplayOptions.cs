using System.Collections.Generic;

namespace Allinone.Services.Can.Trace
{
    /// <summary>
    /// Trace 回放参数。
    /// </summary>
    /// <param name="SpeedFactor">时间倍速（1.0 = 原速；必须为正的有限数值）</param>
    /// <param name="Loop">是否循环回放</param>
    /// <param name="ChannelOverride">可选的发送通道覆盖（null = 使用记录中的通道号）</param>
    /// <param name="ChannelFilter">可选的记录通道过滤（null = 不过滤；按原始帧通道筛选）</param>
    /// <param name="IdFilter">可选的 CAN ID 过滤集合（null 或空 = 不过滤；按原始帧 ID 筛选）</param>
    public sealed record CanTraceReplayOptions(
        double SpeedFactor = 1.0,
        bool Loop = false,
        int? ChannelOverride = null,
        int? ChannelFilter = null,
        IReadOnlySet<uint>? IdFilter = null);
}
