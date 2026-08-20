using System;
using System.Threading;

namespace ToolKitHMI.Globals
{
    /// <summary>
    /// UI 动作固定窗口尾沿节流器：窗口期内多次 <see cref="Trigger"/> 至多执行一次 action
    /// （窗口结束时执行）。用于合并高频 UI 通知（如 DataGrid 自动滚动）——
    /// 把"每条日志一次强制布局"降为"每个窗口至多一次"。
    /// <para>
    /// action 经 <see cref="UiDispatcher.TryBeginInvoke"/> 投递到 UI 线程（可配置优先级），
    /// 无 UI 上下文时安全丢弃；Dispose 后不再执行。
    /// </para>
    /// </summary>
    public sealed class DispatcherThrottle : IDisposable
    {
        private readonly TimeSpan _window;
        private readonly Action _action;
        private readonly System.Windows.Threading.DispatcherPriority _priority;

        private int _scheduled;   // 0/1：窗口内是否已有调度在途
        private int _disposed;
        private CancellationTokenSource? _cts;

        public DispatcherThrottle(
            TimeSpan window,
            Action action,
            System.Windows.Threading.DispatcherPriority priority = System.Windows.Threading.DispatcherPriority.ContextIdle)
        {
            if (window <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(window));
            _window = window;
            _action = action ?? throw new ArgumentNullException(nameof(action));
            _priority = priority;
        }

        /// <summary>触发一次：若窗口内已有调度在途则忽略（合并），否则启动新窗口。</summary>
        public void Trigger()
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            if (Interlocked.Exchange(ref _scheduled, 1) != 0)
                return;

            var cts = new CancellationTokenSource();
            var old = Interlocked.Exchange(ref _cts, cts);
            old?.Cancel();
            old?.Dispose();
            _ = RunAsync(cts.Token);
        }

        private async Task RunAsync(CancellationToken ct)
        {
            try
            {
                await Task.Delay(_window, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            Volatile.Write(ref _scheduled, 0);
            if (Volatile.Read(ref _disposed) != 0)
                return;

            UiDispatcher.TryBeginInvoke(_action, _priority);
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref _disposed, 1);
            var cts = Interlocked.Exchange(ref _cts, null);
            cts?.Cancel();
            cts?.Dispose();
        }
    }
}
