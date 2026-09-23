using System;
using System.Threading;
using System.Threading.Tasks;

namespace Allinone.Globals
{
        /// <summary>
        /// 周期任务执行器：封装 PeriodicTimer + CancellationTokenSource + 循环任务的生命周期（P0-2 修复）。
        /// <para>
        /// 设计要点：
        /// 1. <b>状态内聚</b>：timer/cts/loopTask 全部私有，受 <see cref="_gate"/> 保护，外部代码无法直接修改；
        /// 2. <b>竞态消除</b>：循环体通过参数持有自身的局部 timer/cts 引用，Start/Stop 对字段的替换
        ///    不影响运行中的循环——根除"Stop 置 null 后循环 NRE"缺陷；
        /// 3. <b>任务归属</b>：循环任务创建即挂 ContinueWith(OnlyOnFaulted) 观察；Stop 仅<b>取消并释放取消源</b>
        ///    （<b>不阻塞调用方</b>），循环体捕获 OCE/ODE 后于下一拍自行退出——任务永不丢失、不产生未观察任务异常；
        /// 4. <b>异常隔离</b>：单次 tick 异常经 <see cref="_onTickFaulted"/> 回调后循环继续；
        ///    循环级故障经 <see cref="_onLoopFaulted"/> 上报。
        /// </para>
        /// <para>
        /// <b>停止零阻塞</b>：<see cref="Stop"/> 与 <see cref="Dispose"/> 调用方常位于 UI 线程
        /// （如 SendPeriod setter 触发 RestartPeriodic→StopPeriodic→Stop）。若在此同步 <c>Task.Wait</c>，
        /// 切换周期时会冻结界面，甚至与 tick 内经 Dispatcher 回到 UI 线程的 SendAsync/Log 形成死锁。
        /// 故停止仅做取消+释放，循环靠自身取消语义退出，调用方无需（也不应）阻塞等待。
        /// </para>
        /// </summary>
    public sealed class PeriodicLoopRunner : IDisposable
    {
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
                // 必须在 cts 仍存活时同步取出 Token（结构体）：闭包延迟读取 cts.Token
                // 会在 Stop/Dispose 之后执行而抛 ObjectDisposedException（周期重启高频触发该竞态）
                var token = cts.Token;
                var timer = new PeriodicTimer(_interval);
                var task = Task.Run(() => RunLoopAsync(timer, token));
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
        /// 停止周期循环：取消并释放取消源（<b>不阻塞调用方</b>）。
        /// 循环体捕获 OCE/ODE 后于下一拍自行退出，故本方法立即返回，UI 线程不会被冻结。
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
                // 释放路径（AGENTS §5.2.1-1）：PeriodicTimer 可能已被并发释放，忽略即可
                try { timer.Dispose(); }
                catch (ObjectDisposedException) { }
            }
        }

        /// <summary>
        /// 取消并释放取消源，<b>不阻塞</b>地让循环于下一拍自行退出。
        /// <para>
        /// 旧实现在此同步 <c>loopTask.Wait(3s)</c>，会在调用方为 UI 线程（SendPeriod setter
        /// → RestartPeriodic → StopPeriodic → Stop）时冻结界面，甚至与 tick 内经 Dispatcher
        /// 回到 UI 线程的 SendAsync/Log 形成死锁。循环体已捕获 OCE/ODE，取消后必于下一拍退出，
        /// 无需调用方阻塞等待；任务故障已由 <see cref="Start"/> 的 ContinueWith(OnlyOnFaulted) 观察上报。
        /// </para>
        /// </summary>
        private static void WaitLoopExit(Task? loopTask, CancellationTokenSource? cts)
        {
            if (cts != null)
            {
                // CTS 触发点（AGENTS §5.2.1-2）：CancellationTokenSource 可能已被并发释放
                try { cts.Cancel(); } catch (ObjectDisposedException) { }
                // 释放路径（AGENTS §5.2.1-1）：CancellationTokenSource 可能已被并发释放
                try { cts.Dispose(); } catch (ObjectDisposedException) { }
            }

            // 不再同步 Task.Wait：火并遗忘式续体观察任务完成，避免未观察任务异常
            // （故障路径已由 Start 的 ContinueWith(OnlyOnFaulted) 上报，这里仅作兜底观察）。
            if (loopTask != null)
            {
                _ = loopTask.ContinueWith(
                    _ => { },
                    TaskScheduler.Default);
            }
        }

        private void ThrowIfDisposed()
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(PeriodicLoopRunner));
        }
    }
}
