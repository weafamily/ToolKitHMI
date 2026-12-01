using System.Collections.Concurrent;
using System.Threading;

namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// CAN 控制器错误计数器快照（TEC/REC/溢出计数）。
    /// <para>
    /// 仅当驱动声明 <see cref="CanCapabilities.ErrorCounters"/> 时可获取；
    /// 数据来自硬件缓存快照，非实时采样（Kvaser 受 1s 最小采样间隔约束）。
    /// </para>
    /// <para>
    /// <see cref="Tec"/> / <see cref="Rec"/> / <see cref="Overrun"/> 允许为 <c>null</c>：
    /// 部分驱动（如 TOSUN 系统变量桥接）只暴露部分计数器，此时用 <c>null</c> 表示"未知/不可用"，
    /// 避免把未知值显示成 0。
    /// </para>
    /// </summary>
    public readonly record struct CanErrorCounters(int? Tec = null, int? Rec = null, int? Overrun = null)
    {
        /// <summary>全 0 快照（已确认无错误）。</summary>
        public static CanErrorCounters Zero => new(0, 0, 0);
    }

    /// <summary>
    /// 按通道独立的错误帧计数器（线程安全）。
    /// 多通道同时连接时互不污染，重置只作用于指定通道。
    /// </summary>
    public sealed class PerChannelErrorFrameCounter
    {
        private sealed class Slot { public long Frames; }
        private readonly ConcurrentDictionary<int, Slot> _slots = new();

        public long Increment(int channel) =>
            Interlocked.Increment(ref _slots.GetOrAdd(channel, static _ => new Slot()).Frames);

        public void Reset(int channel) =>
            Interlocked.Exchange(ref _slots.GetOrAdd(channel, static _ => new Slot()).Frames, 0);

        public long Read(int channel) =>
            _slots.TryGetValue(channel, out var slot) ? Interlocked.Read(ref slot.Frames) : 0L;
    }
}
