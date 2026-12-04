using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Allinone.Globals
{
    /// <summary>
    /// 原生调用活跃期租约（P0-5 修复）。
    /// 跟踪"正在执行 P/Invoke 原生调用"的并发数量，保证"卸载原生库前必须无在途原生调用"：
    /// <para>
    /// 1. <see cref="Enter"/>：进入原生调用（计数 +1）；组件已关闭时抛 <see cref="ObjectDisposedException"/>，
    ///    拒绝新调用（关闭后不再有新的原生调用启动）；
    /// 2. <see cref="Exit"/>：离开原生调用（计数 -1，归零时唤醒等待者）；
    /// 3. <see cref="AsyncClose"/>：拒绝新租约，返回的任务仅在所有在途调用退出后完成。
    /// 卸库必须等待此任务；同步 Dispose 的有界等待不是卸库凭证。
    /// </para>
    /// 线程安全：Enter 与 Dispose 通过同一把锁串行化状态转换，杜绝"检查通过后被关闭"的 TOCTOU 窗口。
    /// </summary>
    public sealed class NativeCallGuard : IDisposable
    {
        /// <summary>关闭时等待在途原生调用归零的最大超时</summary>
        private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(3);

        private readonly object _gate = new();
        private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _active;
        private int _closed; // 0=打开, 1=已关闭（Interlocked 原子）

        /// <summary>当前是否有在途原生调用</summary>
        public bool IsIdle => Volatile.Read(ref _active) == 0;

        /// <summary>
        /// 进入原生调用。与 <see cref="Exit"/> 必须成对（建议经 RunNative 门卫自动配对）。
        /// </summary>
        /// <exception cref="ObjectDisposedException">组件已关闭，拒绝新的原生调用</exception>
        public void Enter()
        {
            if (!TryEnter()) throw new ObjectDisposedException(nameof(NativeCallGuard));
        }

        internal bool TryEnter()
        {
            lock (_gate)
            {
                if (_closed != 0) return false;
                _active++;
                return true;
            }
        }

        /// <summary>离开原生调用（幂等边界由调用方保证成对）。</summary>
        public void Exit()
        {
            lock (_gate)
            {
                if (--_active != 0) return;
                Monitor.PulseAll(_gate);
                if (_closed != 0) _drained.TrySetResult();
            }
        }

        /// <summary>等待在途原生调用全部归零。</summary>
        /// <param name="timeout">最大等待时间</param>
        /// <returns>true=已归零；false=超时（仍有在途调用，调用方需自行决策）</returns>
        public bool WaitIdle(TimeSpan timeout)
        {
            var start = Stopwatch.GetTimestamp();
            lock (_gate)
            {
                while (_active != 0)
                {
                    var remaining = timeout == Timeout.InfiniteTimeSpan
                        ? timeout : timeout - Stopwatch.GetElapsedTime(start);
                    if (timeout != Timeout.InfiniteTimeSpan && remaining <= TimeSpan.Zero) return false;
                    Monitor.Wait(_gate, remaining);
                }
                return true;
            }
        }

        /// <summary>
        /// 关闭入口；重复调用返回同一个排空任务。即使调用方停止等待，最后一个 Exit 仍可正常完成。
        /// </summary>
        public Task AsyncClose()
        {
            lock (_gate)
            {
                _closed = 1;
                if (_active == 0) _drained.TrySetResult();
                return _drained.Task;
            }
        }

        /// <summary>拒绝新租约，最多同步等待三秒；资源所有者应以 AsyncClose 完成为清理条件。</summary>
        public void Dispose() => AsyncClose().Wait(DrainTimeout);

        internal IDisposable Acquire()
        {
            Enter();
            return new Lease(this);
        }

        internal IDisposable? TryAcquire() => TryEnter() ? new Lease(this) : null;

        /// <summary>事务范围内持有的租约，异步续体可在不同线程归还。</summary>
        private sealed class Lease(NativeCallGuard owner) : IDisposable
        {
            private NativeCallGuard? _owner = owner;

            public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Exit();
        }
    }
}
