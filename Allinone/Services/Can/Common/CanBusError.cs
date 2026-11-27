namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// 总线错误类别（阶段 4：结构化错误帧）。
    /// 厂商原始错误位保存在 <see cref="CanBusError.RawCode"/>，类别只做粗粒度归类。
    /// </summary>
    public enum CanBusErrorKind
    {
        /// <summary>未知/厂商私有。</summary>
        Unknown = 0,

        /// <summary>总线错误帧（位填充/CRC/格式/ACK 等）。</summary>
        ErrorFrame = 1,

        /// <summary>控制器状态变化（NERR、错误被动/警告等）。</summary>
        ControllerStatus = 2,

        /// <summary>硬件/软件接收溢出。</summary>
        Overflow = 3,

        /// <summary>Bus Off。</summary>
        BusOff = 4,
    }

    /// <summary>
    /// 结构化总线错误事件（不可变值对象）。
    /// <para>
    /// 与 <see cref="CanErrorCounters"/> 的区别：计数器只给累计值，本对象保留发生时刻、
    /// 通道与厂商原始错误码，便于定位“哪一路、什么时候、什么错误”。
    /// </para>
    /// </summary>
    public sealed record CanBusError(
        int Channel,
        long TimestampUs,
        CanBusErrorKind Kind,
        uint RawCode,
        string? Detail = null);
}
