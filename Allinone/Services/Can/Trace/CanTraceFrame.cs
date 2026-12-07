using System;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Trace
{
    /// <summary>
    /// 一帧 Trace 记录（录制与回放共用的最小模型）。
    /// <para>
    /// 时间戳统一使用 Unix 纪元微秒，与 <see cref="CanMessage.SystemTimestampUs"/> 语义一致；
    /// <see cref="Data"/> 与源报文共享只读缓冲（零拷贝），录制/回放期间不得原地修改。
    /// </para>
    /// </summary>
    /// <param name="UnixTimeUs">Unix 纪元微秒时间戳</param>
    /// <param name="Channel">通道号（0 基）</param>
    /// <param name="Id">CAN ID（11 位或 29 位，不含扩展标志位）</param>
    /// <param name="IsExtended">是否为 29 位扩展帧</param>
    /// <param name="IsCanFd">是否为 CAN FD 帧</param>
    /// <param name="BitRateSwitch">是否启用比特率切换（仅 CAN FD 有意义）</param>
    /// <param name="IsRemoteFrame">是否为远程帧（仅经典 CAN 有意义）</param>
    /// <param name="Direction">收发方向</param>
    /// <param name="Data">数据段（只读，可能与源报文共享缓冲）</param>
    /// <param name="DecodedSignals">可选的 DBC 解码文本（仅 CSV 记录携带）</param>
    /// <param name="Dlc">原始 DLC（0~15）；-1 表示按数据长度推导</param>
    /// <param name="RawTimestampTicks">驱动原始硬件时间戳计数（0=驱动未提供，仅 CSV 取证导出使用）</param>
    /// <param name="TimestampCorrected">时间戳是否因驱动时基跳变改用接收到达时刻</param>
    public sealed record CanTraceFrame(
        long UnixTimeUs,
        int Channel,
        uint Id,
        bool IsExtended,
        bool IsCanFd,
        bool BitRateSwitch,
        bool IsRemoteFrame,
        CanDirectionType Direction,
        ReadOnlyMemory<byte> Data,
        string? DecodedSignals = null,
        int Dlc = -1,
        long RawTimestampTicks = 0,
        bool TimestampCorrected = false);
}
