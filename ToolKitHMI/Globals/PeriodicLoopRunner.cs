using System;
using System.Threading;
using System.Threading.Tasks;

namespace ToolKitHMI.Globals
{
    /// <summary>
    /// 周期任务执行器：封装 PeriodicTimer + CancellationTokenSource + 循环任务的生命周期（P0-2 修复）。
    /// <para>
    /// 设计要点：
    /// 1. <b>状态内聚</b>：timer/cts/loopTask 全部私有，受 <see cref="_gate"/> 保护，外部代码无法直接修改；
    /// 2. <b>竞态消除</b>：循环体通过参数持有自身的局部 timer/cts 引用，Start/Stop 对字段的替换
    ///    不影响运行中的循环——根除"Stop 置 null 后循环 NRE"缺陷；
    /// 3. <b>任务归属</b>：循环任务创建即挂 ContinueWith(OnlyOnFaulted) 观察；Stop 时取消并等待循环退出
    ///    （带超时）——任务永不丢失、不产生未观察任务异常；
    /// 4. <b>异常隔离</b>：单次 tick 异常经 <see cref="_onTickFaulted"/> 回调后循环继续；
    ///    循环级故障经 <see cref="_onLoopFaulted"/> 上报。
    /// </para>
    /// </summary>
    public sealed class PeriodicLoopRunner : IDisposable
    {
        /// <summary>等待循环退出时的最大超时（硬件调用卡死时兜底，不拖住调用方）</summary>
        private static readonly TimeSpan LoopExitTimeout = TimeSpan.FromSeconds(3);

        private readonly Func<CancellationToken, Task> _tickAction;
        private readonly TimeSpan _interval;
        private readonly Action<Exception>? _onTickFaulted;
        private readonly Action<Exception>? _onLoopFaulted;
        private readonly object _gate = new();

        private CancellationTokenSource? _cts;
        private Task? _loopTask;
        private int _disposed; // 0=未释放, 1=已释放（Interlocked 原子）

        /// <summary>当前是否正在运行（存在未完成的循环任务）。线程安全。</summary>
        public bool IsRunning
        {
            get
            {
                lock (_gate)
                    return _loopTask is { IsCompleted: false };
            }
        }

        /// <summary>创建周期任务执行器。</summary>
        /// <param name="tickAction">每个周期执行的动作（可取消）。调用方负责单次失败的业务处理，抛出的异常由本类隔离。</param>
        /// <param name="interval">周期间隔（&gt; 0）</param>
        /// <param name="onTickFaulted">单次 tick 异常回调（循环继续），可为 null</param>
        /// <param name="onLoopFaulted">循环级故障回调（任务意外退出），可为 null</param>
        public PeriodicLoopRunner(
            Func<CancellationToken, Task> tickAction,
            TimeSpan interval,
            Action<Exception>? onTickFaulted = null,
            Action<Exception>? onLoopFaulted = null)
        {
            _tickAction = tickAction ?? throw new ArgumentNullException(nameof(tickAction));
            if (interval <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(interval), "周期间隔必须大于 0");
            _interval = interval;
            _onTickFaulted = onTickFaulted;
            _onLoopFaulted = onLoopFaulted;
        }

        /// <summary>
        /// 启动周期循环。若已有循环在运行则先停止旧循环（幂等）。
        /// 循环体持有自身的局部引用，本方法返回后即可安全调用 <see cref="Stop"/>。
        /// </summary>
        public void Start()
        {
            Task? previousTask;
            CancellationTokenSource? previousCts;

            lock (_gate)
            {
                ThrowIfDisposed();

                // 先停旧循环：锁内快照并清空字段，等待在锁外执行（不持锁阻塞）
                previousTask = _loopTask;
                previousCts = _cts;
                _loopTask = null;
                _cts = null;

                // 启动新循环：闭包捕获局部 timer/cts，后续字段清空不影响本循环
                var cts = new CancellationTokenSource();
                var timer = new PeriodicTimer(_interval);
                var task = Task.Run(() => RunLoopAsync(timer, cts.Token));
                _cts = cts;
                _loopTask = task;

                // 任务异常观察：即使调用方从不 Stop，循环意外退出也不产生未观察任务异常
                _ = task.ContinueWith(t =>
                {
                    if (t.IsFaulted)
                        _onLoopFaulted?.Invoke(t.Exception!);
                }, TaskContinuationOptions.OnlyOnFaulted);
            }

            WaitLoopExit(previousTask, previousCts);
        }

        /// <summary>
        /// 停止周期循环：取消 → 等待循环退出（最多 3 秒）→ 释放取消源。
        /// 幂等：可重复调用；未在运行时为空操作；释放后调用亦为空操作。
        /// </summary>
        public void Stop()
        {
            Task? task;
            CancellationTokenSource? cts;

            lock (_gate)
            {
                task = _loopTask;
                cts = _cts;
                _loopTask = null;
                _cts = null;
            }

            WaitLoopExit(task, cts);
        }

        /// <summary>释放资源（幂等，异常不外传）：等同停止并禁止再次启动。</summary>
        public void Dispose()
        {
            Task? task;
            CancellationTokenSource? cts;

            lock (_gate)
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                    return;
                task = _loopTask;
                cts = _cts;
                _loopTask = null;
                _cts = null;
            }

            WaitLoopExit(task, cts);
        }

        /// <summary>
        /// 循环主体：仅使用参数局部引用（timer/ct），不读取任何字段，
        /// 与 Start/Stop 之间不存在共享可变状态，天然免竞态。
        /// </summary>
        private async Task RunLoopAsync(PeriodicTimer timer, CancellationToken ct)
        {
            try
            {
                while (await timer.WaitForNextTickAsync(ct))
                {
                    try
                    {
                        await _tickAction(ct);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        // 单次 tick 失败不终止循环，交由调用方决定处理（如 Warn 日志）
                        _onTickFaulted?.Invoke(ex);
                    }
                }
            }
            catch (OperationCanceledException) { /* 正常停止 */ }
            catch (ObjectDisposedException) { /* 正常停止（Stop 已释放取消源） */ }
            finally
            {
                try { timer.Dispose(); } catch { }
            }
        }

        /// <summary>取消并等待循环退出，随后释放取消源。不抛异常。</summary>
        private static void WaitLoopExit(Task? loopTask, CancellationTokenSource? cts)
        {
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
                try { cts.Dispose(); } catch { }
            }

            if (loopTask != null)
            {
                try
                {
                    // 循环内部捕获 OCE/ODE，正常快速退出；超时兜底防止硬件调用卡死拖住调用方
                    loopTask.Wait(LoopExitTimeout);
                }
                catch (AggregateException)
                {
                    // 循环故障已由 ContinueWith(OnlyOnFaulted) 观察并上报，这里仅等待
                }
                catch (Exception)
                {
                    // 等待过程异常不影响停止语义
                }
            }
        }

        private void ThrowIfDisposed()
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(PeriodicLoopRunner));
        }
    }
}
