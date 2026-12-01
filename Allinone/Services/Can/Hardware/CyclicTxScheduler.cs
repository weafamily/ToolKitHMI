using System;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Globals;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Can.Hardware
{
    /// <summary>
    /// 单条周期报文的软件调度器。
    /// <para>
    /// 与旧实现（每通道一个 <see cref="System.Threading.PeriodicTimer"/>）相比：
    /// 1) 每条报文独立调度，同一通道可并存多条不同周期；
    /// 2) 按“绝对到期时刻”推进，处理耗时不会累积成漂移；
    /// 3) 落后超过一个周期时只补发一次并重新对齐相位，同时累计 Overrun；
    /// 4) 调度期间持有 <see cref="HighResolutionTimer"/> 租约（1ms 定时器分辨率）；
    /// 5) 连续失败达到 <see cref="MaxConsecutiveFailures"/> 次自动停止。
    /// </para>
    /// </summary>
    public sealed class CyclicTxScheduler
    {
        /// <summary>连续失败上限，达到后自动停止该条周期任务。</summary>
        public const int MaxConsecutiveFailures = 10;

        private readonly CanMessage _frame;
        private readonly TimeSpan _period;
        private readonly long _periodUs;
        private readonly Func<CanMessage, CancellationToken, Task<TransmitResult>> _transmit;
        private readonly Func<bool>? _shouldYield;
        private readonly ICanTimeSource _clock;
        private readonly ICyclicDelay _delay;
        private readonly ILogService? _log;
        private readonly string _owner;

        private long _sentCount;
        private long _skippedCount;
        private long _overrunCount;
        private int _consecutiveFailures;

        public CyclicTxScheduler(
            CanMessage frame,
            TimeSpan period,
            Func<CanMessage, CancellationToken, Task<TransmitResult>> transmit,
            ICanTimeSource clock,
            ICyclicDelay? delay = null,
            Func<bool>? shouldYield = null,
            ILogService? log = null,
            string? owner = null)
        {
            _frame = frame ?? throw new ArgumentNullException(nameof(frame));
            if (period < TimeSpan.FromMilliseconds(1))
                throw new ArgumentOutOfRangeException(nameof(period), "周期发送间隔不得小于 1ms");

            _period = period;
            _periodUs = Math.Max(1, (long)(period.TotalMilliseconds * 1000.0));
            _transmit = transmit ?? throw new ArgumentNullException(nameof(transmit));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _delay = delay ?? new SystemCyclicDelay(clock);
            _shouldYield = shouldYield;
            _log = log;
            _owner = owner ?? $"CH{frame.Channel} 0x{frame.Id:X}";
        }

        /// <summary>成功发送次数。</summary>
        public long SentCount => Interlocked.Read(ref _sentCount);

        /// <summary>因高优先级报文让路而跳过的拍数（相位不后移）。</summary>
        public long SkippedCount => Interlocked.Read(ref _skippedCount);

        /// <summary>因调度落后而丢弃的整周期数。</summary>
        public long OverrunCount => Interlocked.Read(ref _overrunCount);

        /// <summary>当前连续失败次数。</summary>
        public int ConsecutiveFailures => Volatile.Read(ref _consecutiveFailures);

        /// <summary>运行调度循环，直到取消或连续失败达到上限。</summary>
        public async Task RunAsync(CancellationToken cancellationToken)
        {
            using var resolution = HighResolutionTimer.Enter();

            long periodUs = _periodUs;
            long nextDueUs = _clock.MonotonicUs + periodUs;

            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    await _delay.DelayUntilAsync(nextDueUs, cancellationToken).ConfigureAwait(false);
                    if (cancellationToken.IsCancellationRequested)
                        break;

                    // 绝对时刻推进：落后超过一个周期则只补发一次并重新对齐。
                    long nowUs = _clock.MonotonicUs;
                    if (nowUs >= nextDueUs + periodUs)
                    {
                        long missed = (nowUs - nextDueUs) / periodUs;
                        Interlocked.Add(ref _overrunCount, missed);
                        nextDueUs += (missed + 1) * periodUs;
                    }
                    else
                    {
                        nextDueUs += periodUs;
                    }

                    if (_shouldYield?.Invoke() == true)
                    {
                        Interlocked.Increment(ref _skippedCount);
                        continue;
                    }

                    try
                    {
                        TransmitResult result = await _transmit(_frame, cancellationToken).ConfigureAwait(false);
                        if (result.Success)
                        {
                            Interlocked.Increment(ref _sentCount);
                            Volatile.Write(ref _consecutiveFailures, 0);
                        }
                        else if (++_consecutiveFailures >= MaxConsecutiveFailures)
                        {
                            _log?.Warn($"[{_owner}] 周期发送连续失败 {MaxConsecutiveFailures} 次，" +
                                       $"已自动停止（最后状态: {result.Status}）");
                            break;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        if (FatalExceptionClassifier.IsFatal(ex))
                            throw;

                        if (++_consecutiveFailures >= MaxConsecutiveFailures)
                        {
                            _log?.Warn($"[{_owner}] 周期发送异常，已自动停止: {ex.Message}");
                            break;
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // 正常停止
            }
            catch (Exception ex)
            {
                if (!FatalExceptionClassifier.IsFatal(ex))
                    _log?.Warn($"[{_owner}] 周期发送循环异常退出: {ex.Message}");
                else
                    throw;
            }
        }
    }
}
