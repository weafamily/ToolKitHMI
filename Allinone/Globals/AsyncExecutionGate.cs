using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Allinone.Globals
{
    /// <summary>单持有者执行门闩。关闭入口会唤醒排队者，排空任务只在持有者实际退出后完成。</summary>
    public sealed class AsyncExecutionGate : IDisposable, IAsyncDisposable
    {
        private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(2);
        private readonly Channel<byte> _permit = Channel.CreateBounded<byte>(1);
        private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // 保护关闭与授予/归还的顺序；通道续体异步运行，不在锁内执行调用方代码。
        private readonly object _state = new();
        private bool _closed;
        private bool _held;

        /// <summary>创建初始可用的门闩。</summary>
        public AsyncExecutionGate() => _permit.Writer.TryWrite(0);

        /// <summary>取得唯一执行权；排队取消抛取消异常，关闭则抛 ObjectDisposedException。</summary>
        public async Task<GateHandle> AcquireAsync(CancellationToken ct = default)
        {
            try { await _permit.Reader.ReadAsync(ct).ConfigureAwait(false); }
            catch (ChannelClosedException) { throw new ObjectDisposedException(nameof(AsyncExecutionGate)); }

            lock (_state)
            {
                if (_closed) throw new ObjectDisposedException(nameof(AsyncExecutionGate));
                _held = true;
                return new GateHandle(this);
            }
        }

        private void Release()
        {
            lock (_state)
            {
                _held = false;
                if (_closed) _drained.TrySetResult();
                else _permit.Writer.TryWrite(0);
            }
        }

        private Task CloseAsync()
        {
            lock (_state)
            {
                _closed = true;
                _permit.Writer.TryComplete();
                if (!_held) _drained.TrySetResult();
                return _drained.Task;
            }
        }

        /// <summary>立即关闭入口，同步最多等待两秒；超时不归还仍被占用的执行权。</summary>
        public void Dispose() => CloseAsync().Wait(DrainTimeout);

        /// <summary>关闭入口并异步等待真实排空；即使先前同步等待已超时也使用同一排空任务。</summary>
        public ValueTask DisposeAsync() => new(CloseAsync());

        /// <summary>执行权句柄。所有引用共享同一次归还，重复释放不影响后继持有者。</summary>
        public sealed class GateHandle : IDisposable
        {
            private AsyncExecutionGate? _gate;

            internal GateHandle(AsyncExecutionGate gate) => _gate = gate;

            /// <summary>归还本次获取的执行权。</summary>
            public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Release();
        }
    }
}
