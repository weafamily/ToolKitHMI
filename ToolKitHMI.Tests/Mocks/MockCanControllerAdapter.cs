using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Tests.Mocks
{
    /// <summary>
    /// 模拟 CAN 控制器适配器 — 用于 UDS 协议栈单元测试。
    /// 模拟 ECU 行为：接收请求帧后自动生成响应帧。
    /// </summary>
    public class MockCanControllerAdapter : ICanControllerAdapter
    {
        private readonly ConcurrentQueue<byte[]> _sentFrames = new();
        private readonly ConcurrentDictionary<uint, ConcurrentQueue<TaskCompletionSource<byte[]>>> _pendingReceivers = new();
        private volatile bool _isOpen;
        private volatile bool _disposed;
        private uint _txId;
        private uint _rxId;
        private bool _useCanFd;

        /// <summary>已发送帧的只读快照</summary>
        public byte[][] SentFrames => _sentFrames.ToArray();

        /// <summary>已发送帧数量</summary>
        public int SentFrameCount => _sentFrames.Count;

        public bool IsOpen => _isOpen && !_disposed;
        public uint TxId => _txId;
        public uint RxId => _rxId;

        /// <summary>是否启用了 CAN FD 模式</summary>
        public bool UseCanFd => _useCanFd;

        public void Open(int channelIndex, uint txId, uint rxId, bool useCanFd = false, bool bitRateSwitch = false)
        {
            _txId = txId;
            _rxId = rxId;
            _useCanFd = useCanFd;
            _isOpen = true;
        }

        public void Close()
        {
            _isOpen = false;
            foreach (var kvp in _pendingReceivers)
            {
                while (kvp.Value.TryDequeue(out var tcs))
                    tcs.TrySetException(new ObjectDisposedException("MockAdapter"));
            }
            _pendingReceivers.Clear();
        }

        public Task SendAsync(uint canId, byte[] data, bool isExtended, CancellationToken ct = default)
        {
            if (!_isOpen) throw new InvalidOperationException("适配器未打开");

            // 经典 CAN 帧填充到 8 字节（与真实适配器行为一致）
            if (!_useCanFd && data.Length < 8)
            {
                var padded = new byte[8];
                Array.Copy(data, 0, padded, 0, data.Length);
                data = padded;
            }

            _sentFrames.Enqueue(data);
            return Task.CompletedTask;
        }

        public Task<byte[]> ReceiveAsync(uint canId, int timeoutMs, CancellationToken ct = default)
        {
            if (!_isOpen) throw new InvalidOperationException("适配器未打开");

            var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var queue = _pendingReceivers.GetOrAdd(canId, _ => new ConcurrentQueue<TaskCompletionSource<byte[]>>());
            queue.Enqueue(tcs);

            // 超时处理
            var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.Token.Register(() => tcs.TrySetException(new TimeoutException($"Mock 接收超时 ({timeoutMs}ms)")), useSynchronizationContext: false);
            cts.CancelAfter(timeoutMs);

            return tcs.Task;
        }

        /// <summary>模拟 ECU 发送响应帧（供测试代码调用以注入响应）</summary>
        public void SimulateReceive(uint canId, byte[] data)
        {
            if (_pendingReceivers.TryGetValue(canId, out var queue))
            {
                while (queue.TryDequeue(out var tcs))
                {
                    if (tcs.TrySetResult(data))
                        return;
                }
            }
            // 无等待者时丢弃
        }

        /// <summary>清空已发送帧记录</summary>
        public void ClearSentFrames()
        {
            while (_sentFrames.TryDequeue(out _)) { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Close();
        }
    }
}
