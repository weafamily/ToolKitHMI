using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Allinone.Globals
{
    /// <summary>
    /// Windows 定时器分辨率租约。
    /// <para>
    /// 默认系统定时器粒度约 15.6ms，<see cref="System.Threading.Tasks.Task.Delay(int)"/> 与
    /// <see cref="System.Threading.PeriodicTimer"/> 都会受其影响，10ms/20ms 周期报文会出现成簇抖动。
    /// 进入本租约期间把分辨率提升到 1ms；引用计数保证多处并发使用时只在首位/末位调用
    /// timeBeginPeriod/timeEndPeriod。
    /// </para>
    /// <para>非 Windows 或 winmm 不可用时静默降级，不改变调用方语义。</para>
    /// </summary>
    public static class HighResolutionTimer
    {
        private const uint TargetResolutionMs = 1;

        private static readonly object Sync = new();
        private static int _refCount;
        private static bool _periodActive;
        private static bool _unavailable;

        /// <summary>提升定时器分辨率，释放返回值时恢复。</summary>
        public static IDisposable Enter()
        {
            lock (Sync)
            {
                _refCount++;
                if (_refCount == 1 && !_unavailable)
                {
                    try
                    {
                        _periodActive = TimeBeginPeriod(TargetResolutionMs) == 0;
                    }
                    catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
                    {
                        _unavailable = true;
                        _periodActive = false;
                    }
                }
            }

            return new Lease();
        }

        private sealed class Lease : IDisposable
        {
            private int _disposed;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                    return;

                lock (Sync)
                {
                    if (_refCount > 0)
                        _refCount--;

                    if (_refCount == 0 && _periodActive)
                    {
                        try { TimeEndPeriod(TargetResolutionMs); }
                        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { _unavailable = true; }
                        _periodActive = false;
                    }
                }
            }
        }

        [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
        private static extern uint TimeBeginPeriod(uint periodMs);

        [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
        private static extern uint TimeEndPeriod(uint periodMs);
    }
}
