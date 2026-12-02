using System;
using System.Threading;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Hardware
{
    /// <summary>
    /// RX 存活看门狗：检测“曾收到过报文、随后长时间无新帧”的通道，用于发现
    /// 厂商回调停止触发 / 驱动静默失联。
    /// <para>
    /// 设计约束：
    /// <list type="bullet">
    /// <item>默认关闭（超时 ≤0）；空闲总线场景下开启会产生误报，需按测试台场景显式启用。</item>
    /// <item>仅当通道收到首帧后才开始计时（<see cref="Arm"/> 只清零），因此完全静默的通道不会误报。</item>
    /// <item>热路径 <see cref="Touch"/> 为无锁 Volatile 写，可在原生接收回调内直接调用。</item>
    /// <item>每个超时事件只上报一次：<see cref="Evaluate"/> 触发前先解除武装。</item>
    /// </list>
    /// </para>
    /// </summary>
    internal sealed class RxLivenessWatchdog
    {
        private const int Capacity = CanLimits.MaxChannelNumber + 1;

        private readonly long _timeoutMs;
        private readonly int[] _armed = new int[Capacity];
        private readonly long[] _lastFrameTick = new long[Capacity];

        public RxLivenessWatchdog(int timeoutMs)
        {
            _timeoutMs = timeoutMs;
        }

        /// <summary>超时 &gt;0 时启用。</summary>
        public bool Enabled => _timeoutMs > 0;

        /// <summary>通道开始接收时调用；只标记“待首帧”，不启动计时，避免空闲总线误报。</summary>
        public void Arm(int channel, long nowTick)
        {
            if (!Enabled || (uint)channel >= (uint)Capacity) return;
            // 先清时间戳再置武装：与并发的 Touch 竞争时，Touch 只能看到 armed=0（忽略）
            // 或 armed=1（其后写入的时间戳不会被覆盖）。
            Volatile.Write(ref _lastFrameTick[channel], 0);
            Volatile.Write(ref _armed[channel], 1);
        }

        /// <summary>收到任意帧（含错误帧）时调用，证明接收链路仍然存活。</summary>
        public void Touch(int channel, long nowTick)
        {
            if (!Enabled || (uint)channel >= (uint)Capacity) return;
            if (Volatile.Read(ref _armed[channel]) == 0) return;
            Volatile.Write(ref _lastFrameTick[channel], nowTick);
        }

        /// <summary>通道停止接收/断开时调用。</summary>
        public void Disarm(int channel)
        {
            if ((uint)channel >= (uint)Capacity) return;
            Volatile.Write(ref _armed[channel], 0);
            Volatile.Write(ref _lastFrameTick[channel], 0);
        }

        /// <summary>全部解除武装（断开全部通道 / 致命异常恢复 / Dispose）。</summary>
        public void DisarmAll()
        {
            for (int ch = 0; ch < Capacity; ch++)
            {
                Volatile.Write(ref _armed[ch], 0);
                Volatile.Write(ref _lastFrameTick[ch], 0);
            }
        }

        /// <summary>
        /// 检查所有已武装通道；对超时通道调用 <paramref name="onExpired"/>，每个超时事件只触发一次。
        /// </summary>
        public void Evaluate(long nowTick, Action<int> onExpired)
        {
            if (!Enabled) return;
            for (int ch = 0; ch < Capacity; ch++)
            {
                if (Volatile.Read(ref _armed[ch]) == 0) continue;

                long last = Volatile.Read(ref _lastFrameTick[ch]);
                if (last == 0) continue; // 尚未收到首帧：不判失联

                if (nowTick - last <= _timeoutMs) continue;

                // 抢占式解除武装，保证并发 Evaluate / Disarm 下只上报一次
                if (Interlocked.Exchange(ref _armed[ch], 0) == 0) continue;
                Volatile.Write(ref _lastFrameTick[ch], 0);
                onExpired(ch);
            }
        }
    }
}
