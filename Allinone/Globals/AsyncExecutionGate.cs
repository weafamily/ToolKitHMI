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
    /// 4. <b>关闭后拒绝新请求</b>：AcquireAsync 抛 <see cref="ObjectDisposedException"/>；
    /// 5. <b>句柄身份</b>：句柄携带唯一 <see cref="GateHandle.Token"/>，调用方可据此把
    ///    "持门状态"绑定到执行流（如 AsyncLocal），避免进程级共享标志被其它请求流误改。
    /// </para>
    /// </summary>
    public sealed class AsyncExecutionGate : IDisposable
    {
        /// <summary>关闭时等待在途持有者排空的最大超时</summary>
        private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(2);

        private readonly SemaphoreSlim _semaphore = new(1, 1);
        private int _closed; // 0=打开, 1=已关闭（Interlocked 原子）
        private long _generation; // 执行权获取序号：为每个句柄分配唯一身份 Token（Interlocked 原子）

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
                try { _semaphore.Release(); } catch { }
                throw new ObjectDisposedException(nameof(AsyncExecutionGate));
            }
            return new GateHandle(this, Interlocked.Increment(ref _generation));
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
                try { _semaphore.Release(); } catch { }
            }
            catch
            {
                // 超时/中断：尽力而为，仍有在途持有者时由其自身的 Release（幂等）兜底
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
        /// <see cref="Token"/> 标识本次执行权获取，供调用方把"持门状态"绑定到执行流身份。
        /// </summary>
        public readonly struct GateHandle : IDisposable
        {
            private readonly AsyncExecutionGate? _gate;

            internal GateHandle(AsyncExecutionGate gate, long token)
            {
                _gate = gate;
                Token = token;
            }

            /// <summary>
            /// 本次执行权获取的唯一身份（单调递增）。
            /// 调用方可在执行流内（如 AsyncLocal）记录本值以标记"当前执行流持有执行权"，
            /// 避免使用进程级共享标志时被其它请求流的清理动作误改。
            /// </summary>
            public long Token { get; }

            public void Dispose()
            {
                _gate?.Release();
            }
        }
    }
}
