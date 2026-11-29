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
    }
}
