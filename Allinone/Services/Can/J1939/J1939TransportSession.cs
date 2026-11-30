using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.J1939
{
    /// <summary>
    /// 单个 J1939 传输协议会话的接收状态。
    /// </summary>
    internal sealed class J1939TransportSession
    {
        internal J1939TransportSession(uint pgn, int totalSize, bool isBroadcast, long timestampUs)
        {
            Pgn = pgn;
            TotalSize = totalSize;
            IsBroadcast = isBroadcast;
            Buffer = new byte[totalSize];
            LastUpdatedUs = timestampUs;
            LastActivityWallUs = CanTime.NowUnixMicroseconds();
        }

        internal uint Pgn { get; }

        internal int TotalSize { get; }

        internal bool IsBroadcast { get; }

        internal byte[] Buffer { get; }

        /// <summary>下一个期望的 TP.DT 序号（1 基）。</summary>
        internal byte ExpectedSequence { get; set; } = 1;

        internal int ReceivedBytes { get; set; }

        internal byte ReceivedPackets { get; set; }

        internal long LastUpdatedUs { get; set; }

        /// <summary>
        /// 最近一次会话活动的墙钟时间（Unix 微秒）。与 <see cref="LastUpdatedUs"/>
        /// （驱动消息时间戳域）独立，仅用于无 TP 流量时的空闲清理与容量淘汰。
        /// </summary>
        internal long LastActivityWallUs { get; set; }
    }
}
