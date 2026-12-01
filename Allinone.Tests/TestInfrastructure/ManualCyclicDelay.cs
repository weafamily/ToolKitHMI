using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Can.Hardware;

namespace Allinone.Tests.TestInfrastructure
{
    /// <summary>
    /// 立即返回的假等待：把“到期时刻”记录下来并推进假时钟，
    /// 让周期调度逻辑（对齐、补发、跳拍）可确定性验证。
    /// </summary>
    public sealed class ManualCyclicDelay : ICyclicDelay
    {
        private readonly ManualCanTimeSource _clock;

        public ManualCyclicDelay(ManualCanTimeSource clock) => _clock = clock;

        /// <summary>每次等待到期的绝对单调时刻（微秒）。</summary>
        public List<long> DueTimes { get; } = new();

        /// <summary>等待结束时的额外超时量（模拟调度落后）。</summary>
        public long OvershootUs { get; set; }

        public ValueTask DelayUntilAsync(long dueMonotonicUs, CancellationToken cancellationToken)
        {
            DueTimes.Add(dueMonotonicUs);

            long now = dueMonotonicUs + OvershootUs;
            _clock.MonotonicUs = now;
            _clock.WallClockUs = now;
            return ValueTask.CompletedTask;
        }
    }
}
