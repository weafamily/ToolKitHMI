using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// 通道级计数收集器（P1-0）。全部使用 Interlocked，热路径零锁、单次原子自增。
    /// </summary>
    internal sealed class CanChannelMetricsCollector
    {
        private readonly ConcurrentDictionary<int, ChannelCounters> _channels = new();

        public void OnRxFrame(int channel) => Interlocked.Increment(ref Get(channel).RxFrames);

        public void OnRxFilteredOut(int channel)
            => Interlocked.Increment(ref Get(channel).RxFilteredOut);

        public void OnRxDelivered(int channel)
            => Interlocked.Increment(ref Get(channel).RxDelivered);

        public void OnTxEcho(int channel)
            => Interlocked.Increment(ref Get(channel).TxEchoFrames);

        public void OnTxAttempt(int channel)
            => Interlocked.Increment(ref Get(channel).TxAttempts);

        public void OnTxSucceeded(int channel, bool acknowledged)
        {
            Interlocked.Increment(ref Get(channel).TxSucceeded);
            if (acknowledged)
                Interlocked.Increment(ref Get(channel).TxAcked);
        }

        public void OnTxFailed(int channel)
            => Interlocked.Increment(ref Get(channel).TxFailed);

        public void OnBusError(int channel, CanErrorFrameKind kind = CanErrorFrameKind.None)
        {
            var counters = Get(channel);
            Interlocked.Increment(ref counters.BusErrors);
            // P2-1：按错误子类型分别累计（位标志可能同时命中多种错误）
            for (int i = 0; i < counters.BusErrorsByKind.Length; i++)
            {
                if (((int)kind & (1 << i)) != 0)
                    Interlocked.Increment(ref counters.BusErrorsByKind[i]);
            }
        }

        public IReadOnlyDictionary<int, CanChannelMetrics> Snapshot()
        {
            var result = new Dictionary<int, CanChannelMetrics>(_channels.Count);
            foreach (var pair in _channels)
                result[pair.Key] = pair.Value.ToSnapshot();
            return result;
        }

        private ChannelCounters Get(int channel)
            => _channels.GetOrAdd(channel, static ch => new ChannelCounters(ch));

        private sealed class ChannelCounters
        {
            internal readonly int Channel;
            internal long RxFrames;
            internal long RxFilteredOut;
            internal long RxDelivered;
            internal long TxEchoFrames;
            internal long TxAttempts;
            internal long TxSucceeded;
            internal long TxAcked;
            internal long TxFailed;
            internal long BusErrors;
            /// <summary>P2-1：按 CanErrorFrameKind 位序累计（索引 i 对应 (1 &lt;&lt; i)）。</summary>
            internal readonly long[] BusErrorsByKind = new long[7];

            internal ChannelCounters(int channel) => Channel = channel;

            internal CanChannelMetrics ToSnapshot()
            {
                Dictionary<CanErrorFrameKind, long>? byKind = null;
                for (int i = 0; i < BusErrorsByKind.Length; i++)
                {
                    long value = Interlocked.Read(ref BusErrorsByKind[i]);
                    if (value == 0) continue;
                    byKind ??= new Dictionary<CanErrorFrameKind, long>(4);
                    byKind[(CanErrorFrameKind)(1 << i)] = value;
                }

                return new(
                    Channel,
                    Interlocked.Read(ref RxFrames),
                    Interlocked.Read(ref RxFilteredOut),
                    Interlocked.Read(ref RxDelivered),
                    Interlocked.Read(ref TxEchoFrames),
                    Interlocked.Read(ref TxAttempts),
                    Interlocked.Read(ref TxSucceeded),
                    Interlocked.Read(ref TxAcked),
                    Interlocked.Read(ref TxFailed),
                    Interlocked.Read(ref BusErrors),
                    byKind);
            }
        }
    }
}
