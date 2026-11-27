using System;
using System.Threading;
using System.Threading.Tasks;

namespace Allinone.Globals
{
    /// <summary>
    /// 带生命周期语义的异步执行门闩（P0-4 修复）。
    /// 封装"互斥执行 + 优雅关闭"的并发协调不变量：
    /// <para>
    /// 1. <b>RAII 作用域释放</b>：<see cref="AcquireAsync"/> 返回作用域句柄 <see cref="GateHandle"/>，
    ///    using 作用域结束（含异常路径）自动 Release，消除手工 WaitAsync/Release 配对遗漏；
    /// 2. <b>Release 幂等</b>：锁已关闭或重复释放时静默忽略——调用方的 finally/句柄释放永不抛异常，
    ///    根除"Dispose 与在途请求并发时 finally 抛 ObjectDisposedException"缺陷；
    /// 3. <b>Dispose 排空</b>：关闭后先等待在途持有者释放（带超时，尽力而为）再释放底层信号量；幂等；
    /// 4. <b>关闭后拒绝新请求</b>：AcquireAsync 抛 <see cref="ObjectDisposedException"/>。
    /// </para>
    /// </summary>
    public sealed class AsyncExecutionGate : IDisposable, IAsyncDisposable
    {
        /// <summary>关闭时等待在途持有者排空的最大超时</summary>
        private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(2);

        private readonly SemaphoreSlim _semaphore = new(1, 1);
        private int _closed; // 0=打开, 1=已关闭（Interlocked 原子）

        /// <summary>
        /// 获取执行权。调用方应通过 <c>using var gate = await AcquireAsync(ct)</c> 使用，
        /// 作用域结束自动释放；获取后抛出的任何异常都不会导致锁泄漏。
        /// </summary>
        /// <param name="ct">取消令牌（取消时抛出 OperationCanceledException，不获取执行权）</param>
        /// <returns>作用域句柄（Dispose 时释放执行权）</returns>
        /// <exception cref="ObjectDisposedException">门闩已关闭</exception>
        public async Task<GateHandle> AcquireAsync(CancellationToken ct = default)
        {
            ThrowIfClosed();
            await _semaphore.WaitAsync(ct);
            // 等待期间可能被并发关闭：若已关闭则释放刚获得的执行权并拒绝（避免在已关闭锁上持有）
            if (Volatile.Read(ref _closed) != 0)
            {
                // 信号量 Release（AGENTS §5.2.1-3）：已关闭（ODE）/重复释放（SemaphoreFullException）均幂等忽略
                try { _semaphore.Release(); }
                catch (ObjectDisposedException) { }
                catch (SemaphoreFullException) { }
                throw new ObjectDisposedException(nameof(AsyncExecutionGate));
            }
            return new GateHandle(this);
        }

        /// <summary>
        /// 释放执行权。幂等：门闩已关闭或重复释放时静默忽略，保证调用方不抛异常。
        /// 一般通过 <see cref="GateHandle.Dispose"/> 调用，无需直接调用。
        /// </summary>
        public void Release()
        {
            try { _semaphore.Release(); }
            catch (ObjectDisposedException) { /* 已关闭：幂等忽略 */ }
            catch (SemaphoreFullException) { /* 重复释放：幂等忽略 */ }
        }

        /// <summary>
        /// 关闭门闩：拒绝新请求 → 等待在途持有者排空（最多 2 秒，尽力而为）→ 释放底层信号量。
        /// 幂等：重复调用安全；在途持有者的 Release 在关闭后调用不抛异常。
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0)
                return;

            try
            {
                // 等待在途持有者释放执行权（在途请求的 await 点不依赖调用方线程，同步等待安全）
                _semaphore.Wait(DrainTimeout);
                // 若等待成功（无在途持有者），补偿一次 Release 归零计数
                // 信号量 Release（AGENTS §5.2.1-3）：已关闭（ODE）/重复释放（SemaphoreFullException）均幂等忽略
                try { _semaphore.Release(); }
                catch (ObjectDisposedException) { }
                catch (SemaphoreFullException) { }
            }
            catch (ObjectDisposedException)
            {
                // 释放路径（AGENTS §5.2.1-1）：信号量已被并发释放时尽力而为（超时经返回值判定，不抛异常），
                // 仍有在途持有者时由其自身的 Release（幂等）兜底
            }

            _semaphore.Dispose();
        }

        /// <summary>
        /// 异步关闭：与 <see cref="Dispose"/> 语义一致（拒绝新请求 → 等待在途持有者排空 → 释放信号量），
        /// 但排空等待不阻塞调用线程；幂等。
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0)
                return;

            try
            {
                await _semaphore.WaitAsync(DrainTimeout).ConfigureAwait(false);
                // 与同步 Dispose 一致：等待成功后补偿一次 Release 归零计数
                try { _semaphore.Release(); }
                catch (ObjectDisposedException) { }
                catch (SemaphoreFullException) { }
            }
            catch (ObjectDisposedException)
            {
                // 信号量已被并发释放时尽力而为，语义同同步 Dispose
            }

            _semaphore.Dispose();
        }

        private void ThrowIfClosed()
        {
            if (Volatile.Read(ref _closed) != 0)
                throw new ObjectDisposedException(nameof(AsyncExecutionGate));
        }

        /// <summary>
        /// RAII 作用域句柄：持有期间表示占用执行权，Dispose 时释放（可安全重复调用）。
        /// </summary>
        public readonly struct GateHandle : IDisposable
        {
            private readonly AsyncExecutionGate? _gate;

            internal GateHandle(AsyncExecutionGate gate)
            {
                _gate = gate;
            }

            public void Dispose()
            {
                _gate?.Release();
            }
        }
    }
}
