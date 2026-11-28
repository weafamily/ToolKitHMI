using System;
using System.Collections.Generic;

namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// CAN 指标快照（P1-0）。只读、可序列化友好，用于观测吞吐、丢弃与队列健康度。
    /// </summary>
    public sealed record CanMetricsSnapshot(
        DateTimeOffset CapturedAt,
        IReadOnlyDictionary<int, CanChannelMetrics> Channels,
        CanQueueMetrics Queue,
        CanDispatchMetrics Dispatch)
    {
        public static CanMetricsSnapshot Empty { get; } = new(
            DateTimeOffset.MinValue,
            new Dictionary<int, CanChannelMetrics>(),
            CanQueueMetrics.Empty,
            CanDispatchMetrics.Empty);
    }

    /// <summary>单通道计数（连接生命周期内累计）。</summary>
    public sealed record CanChannelMetrics(
        int Channel,
        long RxFrames,
        long RxFilteredOut,
        long RxDelivered,
        long TxEchoFrames,
        long TxAttempts,
        long TxSucceeded,
        long TxAcked,
        long TxFailed,
        long BusErrors,
        IReadOnlyDictionary<CanErrorFrameKind, long>? BusErrorsByKind = null);

    /// <summary>发送队列指标。</summary>
    public sealed record CanQueueMetrics(
        int Depth,
        int Capacity,
        long Enqueued,
        long Dequeued,
        long Succeeded,
        long Failed,
        long Evicted,
        long Rejected,
        long Canceled,
        double AverageWaitMs)
    {
        public static CanQueueMetrics Empty { get; } = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
    }

    /// <summary>派发层指标（Manager 统一主题）。</summary>
    public sealed record CanDispatchMetrics(
        long Forwarded,
        long Dropped,
        int Pending,
        int Observers)
    {
        public static CanDispatchMetrics Empty { get; } = new(0, 0, 0, 0);
    }
}
