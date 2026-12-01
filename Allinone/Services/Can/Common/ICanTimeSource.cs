using System;

namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// CAN 驱动层统一时钟源。
    /// <para>
    /// 接收路径与发送路径必须共享同一时间基准，否则 UI 时间列、Trace 与跨通道对齐会因
    /// “各自取一次进程时间”产生不可控偏差。生产环境使用 <see cref="SystemCanTimeSource"/>，
    /// 单元测试可注入可手工推进的假时钟。
    /// </para>
    /// </summary>
    public interface ICanTimeSource
    {
        /// <summary>进程相对单调时间（微秒），用于 <see cref="CanMessage.TimestampUs"/>。</summary>
        long MonotonicUs { get; }

        /// <summary>墙钟时间（Unix 纪元微秒），用于 <see cref="CanMessage.SystemTimestampUs"/>。</summary>
        long WallClockUs { get; }
    }

    /// <summary>
    /// 默认时钟源：与 <see cref="CanTime"/> 共用同一进程相对纪元，
    /// 保证驱动接收侧与 UI 发送侧的时间列可直接比较。
    /// </summary>
    public sealed class SystemCanTimeSource : ICanTimeSource
    {
        /// <summary>无状态单例。</summary>
        public static readonly SystemCanTimeSource Instance = new();

        private SystemCanTimeSource() { }

        /// <inheritdoc />
        public long MonotonicUs => CanTime.NowProcessMicroseconds();

        /// <inheritdoc />
        public long WallClockUs => CanTime.NowUnixMicroseconds();
    }
}
