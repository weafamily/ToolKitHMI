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

        public void OnBusError(int channel)
            => Interlocked.Increment(ref Get(channel).BusErrors);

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

            internal ChannelCounters(int channel) => Channel = channel;

            internal CanChannelMetrics ToSnapshot() => new(
                Channel,
                Interlocked.Read(ref RxFrames),
                Interlocked.Read(ref RxFilteredOut),
                Interlocked.Read(ref RxDelivered),
                Interlocked.Read(ref TxEchoFrames),
                Interlocked.Read(ref TxAttempts),
                Interlocked.Read(ref TxSucceeded),
                Interlocked.Read(ref TxAcked),
                Interlocked.Read(ref TxFailed),
                Interlocked.Read(ref BusErrors));
        }
    }
}
