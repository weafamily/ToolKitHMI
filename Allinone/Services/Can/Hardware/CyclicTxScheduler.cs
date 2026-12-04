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
    /// <para>
    /// <b>周期下限（P1-6）</b>：本调度器是<b>软件调度</b>，等待依赖
    /// <see cref="Task.Delay(TimeSpan)"/> 与 1ms 系统定时器分辨率，实际节拍还受线程池调度、
    /// 系统负载与 GC 影响。低于 <see cref="RecommendedMinimumPeriod"/> 的周期只能尽力而为，
    /// 建议以 <see cref="MaxLatenessUs"/>/<see cref="AverageLatenessUs"/> 监控真实抖动；
    /// 需要严格硬实时节拍时应使用驱动/硬件周期发送能力，而不是依赖本调度器。
    /// </para>
    /// </summary>
    public sealed class CyclicTxScheduler
    {
        /// <summary>连续失败上限，达到后自动停止该条周期任务。</summary>
        public const int MaxConsecutiveFailures = 10;

        /// <summary>
        /// 软件调度建议的最小周期（10ms）。
        /// 1~10ms 允许创建（兼容 API 与短时测试），但 1ms 定时器分辨率叠加线程调度延迟后
        /// 无法保证节拍，只能尽力而为；是否达标以 <see cref="MaxLatenessUs"/> 判断。
        /// </summary>
        public static readonly TimeSpan RecommendedMinimumPeriod = TimeSpan.FromMilliseconds(10);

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
        private long _lateBeats;
        private long _totalLatenessUs;
        private long _maxLatenessUs;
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

            // P1-6：软件调度达不到亚 10ms 的硬节拍，显式告警而不是让用户以为周期精确。
            if (period < RecommendedMinimumPeriod)
                _log?.Warn($"[{_owner}] 周期 {period.TotalMilliseconds:0.###}ms 低于软件调度建议下限 " +
                           $"{RecommendedMinimumPeriod.TotalMilliseconds}ms，实际节拍可能抖动/落后，请关注迟到统计");
        }

        /// <summary>成功发送次数。</summary>
        public long SentCount => Interlocked.Read(ref _sentCount);

        /// <summary>因高优先级报文让路而跳过的拍数（相位不后移）。</summary>
        public long SkippedCount => Interlocked.Read(ref _skippedCount);

        /// <summary>因调度落后而丢弃的整周期数。</summary>
        public long OverrunCount => Interlocked.Read(ref _overrunCount);

        /// <summary>节拍迟到（唤醒晚于绝对到期时刻）的拍数（P1-6 jitter 观测）。</summary>
        public long LateBeatCount => Interlocked.Read(ref _lateBeats);

        /// <summary>节拍迟到量的历史最大值（微秒，P1-6 jitter 观测）。</summary>
        public long MaxLatenessUs => Interlocked.Read(ref _maxLatenessUs);

        /// <summary>节拍平均迟到量（微秒；无迟到拍时为 0，P1-6 jitter 观测）。</summary>
        public double AverageLatenessUs
        {
            get
            {
                long beats = Interlocked.Read(ref _lateBeats);
                return beats == 0 ? 0d : (double)Interlocked.Read(ref _totalLatenessUs) / beats;
            }
        }

        /// <summary>当前连续失败次数。</summary>
        public int ConsecutiveFailures => Volatile.Read(ref _consecutiveFailures);

        /// <summary>P1-6：累计节拍迟到量（无迟到拍时忽略）。</summary>
        private void RecordLateness(long latenessUs)
        {
            if (latenessUs <= 0) return;
            Interlocked.Increment(ref _lateBeats);
            Interlocked.Add(ref _totalLatenessUs, latenessUs);

            // 无锁更新最大值：仅当新值更大且 CAS 成功时写入。
            long current;
            while (latenessUs > (current = Interlocked.Read(ref _maxLatenessUs))
                   && Interlocked.CompareExchange(ref _maxLatenessUs, latenessUs, current) != current)
            {
            }
        }

        /// <summary>运行调度循环，直到取消或连续失败达到上限。</summary>
        public async Task AsyncRun(CancellationToken cancellationToken)
        {
            using var resolution = HighResolutionTimer.Enter();

            long periodUs = _periodUs;
            long nextDueUs = _clock.MonotonicUs + periodUs;

            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    await _delay.AsyncDelayUntil(nextDueUs, cancellationToken).ConfigureAwait(false);
                    if (cancellationToken.IsCancellationRequested)
                        break;

                    // 绝对时刻推进：落后超过一个周期则只补发一次并重新对齐。
                    long nowUs = _clock.MonotonicUs;
                    // P1-6：记录相对绝对到期时刻的迟到量（含跨周期落后），暴露真实抖动。
                    RecordLateness(nowUs - nextDueUs);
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
