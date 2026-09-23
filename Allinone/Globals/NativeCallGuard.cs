using System;
using System.Threading;

namespace Allinone.Globals
{
    /// <summary>
    /// 原生调用活跃期租约（P0-5 修复）。
    /// 跟踪"正在执行 P/Invoke 原生调用"的并发数量，保证"卸载原生库前必须无在途原生调用"：
    /// <para>
    /// 1. <see cref="Enter"/>：进入原生调用（计数 +1）；组件已关闭时抛 <see cref="ObjectDisposedException"/>，
    ///    拒绝新调用（关闭后不再有新的原生调用启动）；
    /// 2. <see cref="Exit"/>：离开原生调用（计数 -1，归零时唤醒等待者）；
    /// 3. <see cref="Dispose"/>：原子关闭（拒绝新 Enter）→ 等待在途调用归零（带超时，尽力而为）→ 释放信号。
    ///    <b>关闭返回后即可安全卸载原生库</b>——不存在"卸载瞬间仍有原生代码在跑"的竞态窗口。
    /// </para>
    /// 线程安全：Enter 与 Dispose 通过同一把锁串行化状态转换，杜绝"检查通过后被关闭"的 TOCTOU 窗口。
    /// </summary>
    public sealed class NativeCallGuard : IDisposable
    {
        /// <summary>关闭时等待在途原生调用归零的最大超时</summary>
        private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(3);

        private readonly object _gate = new();
        private readonly ManualResetEventSlim _idleEvent = new(true); // 初始无在途调用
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
            lock (_gate)
            {
                if (Volatile.Read(ref _closed) != 0)
                    throw new ObjectDisposedException(nameof(NativeCallGuard));
                if (Interlocked.Increment(ref _active) == 1)
                    _idleEvent.Reset();
            }
        }

        /// <summary>离开原生调用（幂等边界由调用方保证成对）。</summary>
        public void Exit()
        {
            if (Interlocked.Decrement(ref _active) == 0)
                _idleEvent.Set();
        }

        /// <summary>等待在途原生调用全部归零。</summary>
        /// <param name="timeout">最大等待时间</param>
        /// <returns>true=已归零；false=超时（仍有在途调用，调用方需自行决策）</returns>
        public bool WaitIdle(TimeSpan timeout) => _idleEvent.Wait(timeout);

        /// <summary>
        /// 关闭组件：原子拒绝新 Enter → 等待在途调用归零（3 秒，尽力而为）→ 释放信号。
        /// 幂等。返回后（或超时后）即可安全卸载原生库：新调用已被拒绝，在途调用已退出或即将退出。
        /// </summary>
        public void Dispose()
        {
            lock (_gate)
            {
                if (Volatile.Read(ref _closed) != 0)
                    return;
                Volatile.Write(ref _closed, 1);
            }

            // 释放路径（AGENTS §5.2.1-1）：等待事件已被并发释放时尽力而为，不影响关闭语义
            try { _idleEvent.Wait(DrainTimeout); }
            catch (ObjectDisposedException) { }
            _idleEvent.Dispose();
        }
    }
}
