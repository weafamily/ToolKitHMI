using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Allinone.Services.Can.Manager
{
    /// <summary>
    /// 诊断快照缓存（P1-1）：TTL + 单飞（single-flight）合并并发请求。
    /// <para>
    /// 语义：
    /// 1. TTL 内直接返回缓存，不调用驱动；
    /// 2. TTL 过期后的并发请求共享同一个后台采样任务，避免 UI 多个轮询同时打驱动；
    /// 3. 单个调用方取消只影响自身等待，不会取消共享采样，也不会污染缓存；
    /// 4. 采样异常时不缓存，清理单飞状态，下次请求重新尝试。
    /// </para>
    /// </summary>
    internal sealed class SnapshotCache<T>
    {
        private readonly object _gate = new();
        private readonly long _ttlTicks;
        private Task<T>? _inflight;
        private T? _cached;
        private bool _hasCached;
        private long _cachedAt;

        public SnapshotCache(TimeSpan ttl)
        {
            _ttlTicks = ttl <= TimeSpan.Zero
                ? 0
                : (long)(ttl.TotalSeconds * Stopwatch.Frequency);
        }

        public Task<T> GetAsync(Func<CancellationToken, Task<T>> factory, CancellationToken ct, bool forceRefresh = false)
        {
            Task<T> task;
            lock (_gate)
            {
                if (!forceRefresh && _hasCached && Stopwatch.GetTimestamp() - _cachedAt < _ttlTicks)
                    return Task.FromResult(_cached!);

                if (_inflight is { IsCompleted: false })
                    return _inflight.WaitAsync(ct);

                _inflight = ExecuteAsync(factory);
                task = _inflight;
            }

            return task.WaitAsync(ct);
        }

        private async Task<T> ExecuteAsync(Func<CancellationToken, Task<T>> factory)
        {
            try
            {
                var value = await factory(CancellationToken.None).ConfigureAwait(false);
                lock (_gate)
                {
                    _cached = value;
                    _hasCached = true;
                    _cachedAt = Stopwatch.GetTimestamp();
                    _inflight = null;
                }
                return value;
            }
            catch
            {
                lock (_gate) { _inflight = null; }
                throw;
            }
        }
    }
}
