using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.J1939
{
    /// <summary>
    /// 由 J1939 传输协议（TP.CM/TP.DT）重组完成的多帧消息。
    /// </summary>
    /// <param name="Channel">通道号（0 基）</param>
    /// <param name="Priority">最后一帧 TP.DT 的优先级</param>
    /// <param name="Pgn">被传输消息的 PGN</param>
    /// <param name="SourceAddress">源地址</param>
    /// <param name="DestinationAddress">目标地址（BAM/广播为 0xFF）</param>
    /// <param name="IsBroadcast">是否为 BAM/广播传输</param>
    /// <param name="Direction">最后一帧 TP.DT 的收发方向</param>
    /// <param name="TimestampUs">最后一帧 TP.DT 的时间戳（驱动相对微秒）</param>
    /// <param name="Data">重组后的完整数据（长度 = 传输声明长度）</param>
    public sealed record J1939Message(
        int Channel,
        byte Priority,
        uint Pgn,
        byte SourceAddress,
        byte DestinationAddress,
        bool IsBroadcast,
        CanDirectionType Direction,
        long TimestampUs,
        byte[] Data)
    {
        /// <summary>消息字节数。</summary>
        public int Length => Data.Length;

        /// <summary>简短诊断文本（PGN/SA/DA/长度）。</summary>
        public string GetDisplayText()
            => $"PGN 0x{Pgn:X4} SA 0x{SourceAddress:X2} DA 0x{DestinationAddress:X2} {Length}B";
    }
}
