using System;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Hardware
{
    /// <summary>
    /// 周期调度的等待接缝：生产实现走系统时钟，单测可注入立即返回的假实现，
    /// 使“发送时刻/补发/跳拍”等逻辑可确定性验证。
    /// </summary>
    public interface ICyclicDelay
    {
        /// <summary>等待到指定的单调时刻（微秒）；到期或取消后返回。</summary>
        ValueTask AsyncDelayUntil(long dueMonotonicUs, CancellationToken cancellationToken);
    }

    /// <summary>基于 <see cref="ICanTimeSource"/> 与 <see cref="Task.Delay(TimeSpan)"/> 的系统等待实现。</summary>
    public sealed class SystemCyclicDelay : ICyclicDelay
    {
        private readonly ICanTimeSource _clock;

        public SystemCyclicDelay(ICanTimeSource clock)
            => _clock = clock ?? throw new ArgumentNullException(nameof(clock));

        public async ValueTask AsyncDelayUntil(long dueMonotonicUs, CancellationToken cancellationToken)
        {
            while (true)
            {
                long remainingUs = dueMonotonicUs - _clock.MonotonicUs;
                if (remainingUs <= 0 || cancellationToken.IsCancellationRequested)
                    return;

                // 向上取整到毫秒；绝对时刻调度保证误差不累积。
                long delayMs = (remainingUs + 999) / 1000;
                if (delayMs > int.MaxValue)
                    delayMs = int.MaxValue;

                await Task.Delay((int)delayMs, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
