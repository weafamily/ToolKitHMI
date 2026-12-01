using System;
using System.Collections.Generic;
using System.Threading;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.J1939
{
    /// <summary>
    /// <see cref="IJ1939TransportReassembler"/> 的默认实现（线程安全）。
    /// <para>
    /// 仅处理 29 位扩展帧中的 TP.CM（PF=0xEC）与 TP.DT（PF=0xEB）：
    /// BAM（控制字节 0x20）按广播会话重组，RTS/CTS（0x10）按点对点会话重组；
    /// CTS/EOMA 仅刷新会话活跃时间，Abort（0xFF）立即丢弃会话。
    /// 会话超过 <see cref="SessionTimeoutUs"/> 无新帧即判定超时。
    /// </para>
    /// <para>
    /// 严格校验（J1939-21）：CM/DT 必须为恰好 8 字节；源地址不得为 0xFF（空地址）；
    /// BAM 必须广播、RTS/CTS/EOMA 必须点对点；声明的总包数必须与总长度自洽；
    /// 禁止把 TP.CM/TP.DT 自身作为被传输 PGN（防止递归重组）。
    /// </para>
    /// </summary>
    public sealed class J1939TransportReassembler : IJ1939TransportReassembler
    {
        /// <summary>J1939-21 允许的最大传输长度（字节）。</summary>
        public const int MaxMessageLength = 1785;

        /// <summary>
        /// 并发会话上限。异常/恶意流量可用大量不同 SA/DA 的 RTS/BAM 在超时窗口内
        /// 创建海量会话（每个最多 1785 字节缓冲）；达到上限时淘汰最久未活动的会话。
        /// </summary>
        public const int MaxConcurrentSessions = 256;

        /// <summary>会话空闲超时（微秒），对应 J1939 T1/T2 量级。</summary>
        private const long SessionTimeoutUs = 2_500_000;

        private const byte ControlRts = 0x10;
        private const byte ControlCts = 0x11;
        private const byte ControlEoma = 0x13;
        private const byte ControlBam = 0x20;
        private const byte ControlAbort = 0xFF;

        private const int TpPayloadSize = 7;

        private readonly object _sync = new();
        private readonly Dictionary<SessionKey, J1939TransportSession> _sessions = new();

        private long _completedCount;
        private long _abortedCount;

        /// <inheritdoc />
        public long CompletedCount => Interlocked.Read(ref _completedCount);

        /// <inheritdoc />
        public long AbortedCount => Interlocked.Read(ref _abortedCount);

        /// <inheritdoc />
        public int ActiveSessionCount
        {
            get
            {
                lock (_sync)
                    return _sessions.Count;
            }
        }

        /// <inheritdoc />
        public bool TryProcess(CanMessage message, out J1939Message? completed)
        {
            completed = null;

            if (!J1939Identifier.TryParse(message, out var identifier))
                return false;

            if (!identifier.IsTransportProtocolConnectionManagement && !identifier.IsTransportProtocolData)
                return false;

            // 空地址（0xFF）不能作为 TP 的源地址，属于非法帧；消费但不建会话
            if (identifier.SourceAddress == 0xFF)
                return true;

            long nowUs = ResolveTimestampUs(message);

            lock (_sync)
            {
                PurgeExpired(nowUs);

                return identifier.IsTransportProtocolConnectionManagement
                    ? HandleConnectionManagement(message, identifier, nowUs, out completed)
                    : HandleDataTransfer(message, identifier, nowUs, out completed);
            }
        }

        /// <inheritdoc />
        public void Maintain(long nowUnixUs)
        {
            lock (_sync)
                PurgeExpired(nowUnixUs, useWallClock: true);
        }

        /// <inheritdoc />
        public void Reset()
        {
            lock (_sync)
                _sessions.Clear();

            Interlocked.Exchange(ref _completedCount, 0);
            Interlocked.Exchange(ref _abortedCount, 0);
        }

        private bool HandleConnectionManagement(
            CanMessage message,
            in J1939Identifier identifier,
            long nowUs,
            out J1939Message? completed)
        {
            completed = null;

            byte[] data = message.DataArray;
            if (data.Length != 8)
                return false; // TP.CM 固定 8 字节，短帧/扩展帧均为非法

            byte control = data[0];
            var key = new SessionKey(message.Channel, identifier.SourceAddress, identifier.DestinationAddress);

            switch (control)
            {
                case ControlAbort:
                    RemoveSession(key);
                    return true;

                case ControlCts:
                case ControlEoma:
                    // 流控仅用于点对点（RTS/CTS）；BAM 为广播发送，不存在 CTS/EOMA
                    if (identifier.DestinationAddress == 0xFF)
                        return true;

                    // CTS/EOMA 由接收方发回发送方，方向与数据传输相反：两个方向都尝试刷新，
                    // 但仅当流控帧携带的 PGN 与会话一致时才认可，避免串用其它传输会话。
                    uint flowPgn = ReadPgn(data);
                    if (RefreshSession(key, flowPgn, nowUs))
                        return true;

                    RefreshSession(
                        new SessionKey(message.Channel, identifier.DestinationAddress, identifier.SourceAddress),
                        flowPgn, nowUs);
                    return true;

                case ControlBam:
                case ControlRts:
                    // BAM 必须广播；RTS 必须点对点（广播多帧只能走 BAM）
                    if (control == ControlBam && identifier.DestinationAddress != 0xFF)
                        return true;
                    if (control == ControlRts && identifier.DestinationAddress == 0xFF)
                        return true;

                    int totalSize = data[1] | (data[2] << 8);
                    byte totalPackets = data[3];
                    uint pgn = ReadPgn(data);

                    // 非法声明、TP 自嵌套或包数与长度不自洽：消费该帧但不建会话
                    if (totalSize <= 0 || totalSize > MaxMessageLength || totalPackets == 0)
                        return true;
                    if (pgn == 0xEC00 || pgn == 0xEB00)
                        return true;

                    int minimumPackets = (totalSize + TpPayloadSize - 1) / TpPayloadSize;
                    if (totalPackets != minimumPackets)
                        return true;

                    // 同一路径上的新会话覆盖旧会话（旧会话视为未完成）
                    AbortSession(key);

                    // 容量保护：达到并发上限时淘汰最久未活动的会话
                    if (_sessions.Count >= MaxConcurrentSessions)
                        EvictOldestSession();

                    _sessions[key] = new J1939TransportSession(
                        pgn, totalSize, control == ControlBam, nowUs);
                    return true;

                default:
                    return true;
            }
        }

        private bool HandleDataTransfer(
            CanMessage message,
            in J1939Identifier identifier,
            long nowUs,
            out J1939Message? completed)
        {
            completed = null;

            byte[] data = message.DataArray;
            var key = new SessionKey(message.Channel, identifier.SourceAddress, identifier.DestinationAddress);

            // TP.DT 固定 8 字节（1 字节序号 + 7 字节负载）；长度异常时丢弃会话，避免继续拼装错位数据
            if (data.Length != 8)
            {
                AbortSession(key);
                return true;
            }

            if (!_sessions.TryGetValue(key, out J1939TransportSession? session))
                return false;

            session.LastUpdatedUs = nowUs;
            session.LastActivityWallUs = CanTime.NowUnixMicroseconds();

            byte sequence = data[0];
            if (sequence == 0)
            {
                AbortSession(key);
                return true;
            }

            if (sequence < session.ExpectedSequence)
                return true; // 重复或迟到包：忽略，不影响会话

            if (sequence > session.ExpectedSequence)
            {
                // J1939-21：序号跳变导致整条消息作废
                AbortSession(key);
                return true;
            }

            int remaining = session.TotalSize - session.ReceivedBytes;
            int copyLength = Math.Min(Math.Min(data.Length - 1, TpPayloadSize), remaining);
            if (copyLength > 0)
            {
                Array.Copy(data, 1, session.Buffer, session.ReceivedBytes, copyLength);
                session.ReceivedBytes += copyLength;
            }

            session.ReceivedPackets++;
            session.ExpectedSequence++;

            if (session.ReceivedBytes < session.TotalSize)
                return true;

            _sessions.Remove(key);
            Interlocked.Increment(ref _completedCount);

            completed = new J1939Message(
                message.Channel,
                identifier.Priority,
                session.Pgn,
                identifier.SourceAddress,
                identifier.DestinationAddress,
                session.IsBroadcast,
                message.Direction,
                nowUs,
                session.Buffer);

            return true;
        }

        /// <summary>
        /// 刷新会话活跃时间；仅当流控帧的 PGN 与会话一致时认可，返回是否命中。
        /// </summary>
        private bool RefreshSession(SessionKey key, uint pgn, long nowUs)
        {
            if (!_sessions.TryGetValue(key, out J1939TransportSession? session))
                return false;
            if (session.Pgn != pgn)
                return false;

            session.LastUpdatedUs = nowUs;
            session.LastActivityWallUs = CanTime.NowUnixMicroseconds();
            return true;
        }

        /// <summary>读取 TP.CM 中的 3 字节被传输 PGN（小端）。</summary>
        private static uint ReadPgn(byte[] data)
            => (uint)(data[5] | (data[6] << 8) | (data[7] << 16));

        private void AbortSession(SessionKey key)
        {
            if (_sessions.Remove(key))
                Interlocked.Increment(ref _abortedCount);
        }

        /// <summary>中止会话：先按当前方向查找，再尝试反向（对端发起的 Abort）。</summary>
        private void RemoveSession(SessionKey key)
        {
            if (_sessions.Remove(key))
            {
                Interlocked.Increment(ref _abortedCount);
                return;
            }

            var reverse = new SessionKey(key.Channel, key.DestinationAddress, key.SourceAddress);
            if (_sessions.Remove(reverse))
                Interlocked.Increment(ref _abortedCount);
        }

        /// <summary>
        /// 清理过期会话。<paramref name="useWallClock"/> 为 false 时使用消息时间戳域
        /// （<see cref="J1939TransportSession.LastUpdatedUs"/>）；为 true 时使用墙钟活动时间
        /// （<see cref="J1939TransportSession.LastActivityWallUs"/>），供无 TP 流量时的 Maintain 使用。
        /// </summary>
        private void PurgeExpired(long nowUs, bool useWallClock = false)
        {
            if (_sessions.Count == 0)
                return;

            List<SessionKey>? expired = null;
            foreach (KeyValuePair<SessionKey, J1939TransportSession> pair in _sessions)
            {
                long lastActivity = useWallClock
                    ? pair.Value.LastActivityWallUs
                    : pair.Value.LastUpdatedUs;

                if (nowUs - lastActivity > SessionTimeoutUs)
                    (expired ??= new List<SessionKey>()).Add(pair.Key);
            }

            if (expired == null)
                return;

            foreach (SessionKey key in expired)
            {
                _sessions.Remove(key);
                Interlocked.Increment(ref _abortedCount);
            }
        }

        /// <summary>会话数达到上限时淘汰最久未活动的会话（计入中止统计）。</summary>
        private void EvictOldestSession()
        {
            SessionKey oldestKey = default;
            long oldestActivity = long.MaxValue;
            bool found = false;

            foreach (KeyValuePair<SessionKey, J1939TransportSession> pair in _sessions)
            {
                if (pair.Value.LastActivityWallUs < oldestActivity)
                {
                    oldestActivity = pair.Value.LastActivityWallUs;
                    oldestKey = pair.Key;
                    found = true;
                }
            }

            if (found && _sessions.Remove(oldestKey))
                Interlocked.Increment(ref _abortedCount);
        }

        private static long ResolveTimestampUs(CanMessage message)
        {
            if (message.TimestampUs > 0)
                return message.TimestampUs;
            if (message.SystemTimestampUs > 0)
                return message.SystemTimestampUs;
            return Environment.TickCount64 * 1000L;
        }

        /// <summary>会话键：同通道同源/目标地址上的 TP 会话。</summary>
        private readonly record struct SessionKey(int Channel, byte SourceAddress, byte DestinationAddress);
    }
}
