using System;

namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// 总线错误类别（阶段 4：结构化错误帧）。
    /// 厂商原始位分别保存在 <see cref="CanBusError.RawMessageFlags"/>（canMSG/canMSGERR/canFDMSG）
    /// 与 <see cref="CanBusError.RawStatusFlags"/>（canSTAT）中，类别只做粗粒度归类。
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

        /// <summary>Bus Off 恢复（重新上线）。</summary>
        Restart = 5,
    }

    /// <summary>
    /// 错误帧子类型（P2-1，位标志：一帧可能同时命中多种错误）。
    /// 仅在 <see cref="CanBusErrorKind.ErrorFrame"/> / <see cref="CanBusErrorKind.Overflow"/> 时有效；
    /// 驱动不提供细分的场景统一归入 <see cref="Other"/>。
    /// </summary>
    [Flags]
    public enum CanErrorFrameKind
    {
        /// <summary>无细分信息（非错误帧事件）。</summary>
        None = 0,

        /// <summary>位填充错误（干扰/波特率不匹配/节点异常）。</summary>
        Stuff = 1 << 0,

        /// <summary>格式错误（帧格式非法，常见于干扰或节点异常）。</summary>
        Form = 1 << 1,

        /// <summary>CRC 校验错误（干扰/线束/终端电阻问题）。</summary>
        Crc = 1 << 2,

        /// <summary>位错误（显性/隐性位回读不一致，常见于波特率不匹配）。</summary>
        Bit = 1 << 3,

        /// <summary>应答错误（官方 SJA1000 错误码明确指示 ACK 槽；无节点 ACK）。</summary>
        Ack = 1 << 4,

        /// <summary>硬件/软件接收溢出（处理不过来或驱动缓冲区不足）。</summary>
        Overrun = 1 << 5,

        /// <summary>其它/驱动未提供细分。</summary>
        Other = 1 << 6,
    }

    /// <summary>
    /// 错误事件发生时刻的控制器快照（TEC/REC/Overrun 可能未知，用 <c>null</c> 表示）。
    /// </summary>
    public readonly record struct CanControllerSnapshot(
        CanBusState State,
        int? Tec,
        int? Rec,
        int? Overrun,
        uint RawStatusFlags);

    /// <summary>
    /// 结构化总线错误事件（不可变值对象）。
    /// <para>
    /// 与 <see cref="CanErrorCounters"/> 的区别：计数器只给累计值，本对象保留发生时刻、
    /// 通道与厂商原始错误码，便于定位“哪一路、什么时候、什么错误”。
    /// </para>
    /// </summary>
    /// <param name="Channel">通道号</param>
    /// <param name="TimestampUs">发生时刻（进程相对微秒）</param>
    /// <param name="Kind">粗粒度类别</param>
    /// <param name="RawMessageFlags">消息标志（canMSG_* / canMSGERR_* / canFDMSG_*）；非消息事件为 0</param>
    /// <param name="Detail">补充说明（可空）</param>
    /// <param name="ErrorFrameKind">错误帧子类型（P2-1；非错误帧为 None）</param>
    /// <param name="IsTransmitError">是否发送侧错误（驱动可判定时；无法判定为 false）</param>
    /// <param name="SubtypeInferred">
    /// 子类型是否为驱动未提供细分时的兜底推断。为 true 时不得把 <paramref name="ErrorFrameKind"/>
    /// 当作确定的 ACK/位/CRC 错误，只能视为"总线错误（未细分）"。
    /// </param>
    /// <param name="Snapshot">事件发生时刻的控制器快照（P1；不可用时为 <c>null</c>）。</param>
    /// <param name="RawStatusFlags">控制器状态标志（canSTAT_*）；消息事件为 0</param>
    /// <param name="RawId">驱动返回的原始 ID/保留字段；TOSUN 错误帧不保证其语义，未记录为 null</param>
    public sealed record CanBusError(
        int Channel,
        long TimestampUs,
        CanBusErrorKind Kind,
        uint RawMessageFlags,
        string? Detail = null,
        CanErrorFrameKind ErrorFrameKind = CanErrorFrameKind.None,
        bool IsTransmitError = false,
        bool SubtypeInferred = false,
        CanControllerSnapshot? Snapshot = null,
        uint RawStatusFlags = 0,
        uint? RawId = null)
    {
        /// <summary>错误帧子类型的中文说明（日志/UI 展示用）。</summary>
        public string ErrorFrameKindText => DescribeKind(ErrorFrameKind);

        internal static string DescribeKind(CanErrorFrameKind kind)
        {
            if (kind == CanErrorFrameKind.None) return "无细分";

            var text = string.Empty;
            void Append(string name)
            {
                text = text.Length == 0 ? name : text + "/" + name;
            }

            if ((kind & CanErrorFrameKind.Stuff) != 0) Append("填充错误");
            if ((kind & CanErrorFrameKind.Form) != 0) Append("格式错误");
            if ((kind & CanErrorFrameKind.Crc) != 0) Append("CRC错误");
            if ((kind & CanErrorFrameKind.Bit) != 0) Append("位错误");
            if ((kind & CanErrorFrameKind.Ack) != 0) Append("应答错误");
            if ((kind & CanErrorFrameKind.Overrun) != 0) Append("溢出");
            if ((kind & CanErrorFrameKind.Other) != 0) Append("其它");

            return text;
        }
    }

    /// <summary>
    /// 控制器状态迁移 → 结构化错误事件的判定。
    /// 仅在进入 BusOff / 从 BusOff 恢复时产生事件；初次状态（Unknown→X）不产生。
    /// </summary>
    public static class CanBusStateTransitions
    {
        public static CanBusErrorKind? Detect(CanBusState previous, CanBusState current)
        {
            if (previous == CanBusState.Unknown || current == CanBusState.Unknown)
                return null;
            if (previous == current)
                return null;
            if (current == CanBusState.BusOff)
                return CanBusErrorKind.BusOff;
            if (previous == CanBusState.BusOff)
                return CanBusErrorKind.Restart;
            return null;
        }
    }
}
