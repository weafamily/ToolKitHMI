using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Common;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Services.Uds.Adapter
{
    /// <summary>
    /// <b>适配器模式 (Adapter Pattern)</b> — CAN 控制器适配器。
    /// 
    /// 将项目现有的 <c>ICanServiceManager</c> 适配为 <see cref="ICanControllerAdapter"/> 标准接口。
    /// 接收侧通过 Manager 的观察者模式订阅报文，
    /// 使用 TaskCompletionSource 将其转换为 async/await 模型。
    /// 
    /// 修复 P0：ReceiveAsync 从占位实现改为基于观察者模式的实时 CAN 接收。
    /// </summary>
    public class CanControllerAdapter : ICanControllerAdapter, ICanMessageObserver, IDisposable
    {
        private readonly ICanServiceManager _canManager;
        private int _channel = -1;
        private uint _txId;
        private uint _rxId;
        private volatile bool _isOpen;
        private volatile bool _observerRegistered;
        private volatile bool _disposed;

        // 按 CAN ID 分组的待接收任务，支持同 ID 多帧（如 ISO-TP 多帧响应）
        private readonly ConcurrentDictionary<uint, PendingReceiver> _pendingReceivers = new();

        public bool IsOpen => _isOpen && !_disposed;
        public uint TxId => _txId;
        public uint RxId => _rxId;

        string ICanMessageObserver.ObserverId => $"UdsAdapter_Ch{_channel}";

        public CanControllerAdapter(ICanServiceManager canManager)
        {
            _canManager = canManager ?? throw new ArgumentNullException(nameof(canManager));
        }

        public void Open(int channelIndex, uint txId, uint rxId)
        {
            ThrowIfDisposed();
            _channel = channelIndex;
            _txId = txId;
            _rxId = rxId;
            _isOpen = true;

            // 注册观察者以接收 CAN 报文
            if (!_observerRegistered)
            {
                _canManager.AttachObserver(this);
                _observerRegistered = true;
            }
            Debug.WriteLine($"[Adapter] CAN 适配器已打开 Ch={channelIndex} TX=0x{txId:X} RX=0x{rxId:X}");
        }

        public void Close()
        {
            _isOpen = false;
            _channel = -1;

            // 取消所有待接收任务
            var pending = _pendingReceivers.Values.ToArray();
            foreach (var pr in pending)
            {
                pr.Cts?.Cancel();
                pr.Cts?.Dispose();
            }
            _pendingReceivers.Clear();

            // 注销观察者
            if (_observerRegistered)
            {
                try { _canManager.DetachObserver(this); } catch { }
                _observerRegistered = false;
            }
        }

        public async Task SendAsync(uint canId, byte[] data, bool isExtended, CancellationToken ct = default)
        {
            ThrowIfNotOpen();
            if (data.Length > 8) throw new ArgumentException("CAN 帧数据最多 8 字节");

            var msg = new CanMessage(0, (byte)_channel, canId, data, CanDirectionType.Tx, CanFrameType.STD);
            await _canManager.SendAsync(msg, ct);
        }

        public async Task<byte[]> ReceiveAsync(uint canId, int timeoutMs, CancellationToken ct = default)
        {
            ThrowIfNotOpen();

            var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var receiver = new PendingReceiver(tcs, cts);

            // 注册到待接收字典（按 CAN ID 分组，支持多帧）
            _pendingReceivers[canId] = receiver;

            try
            {
                // 设置超时
                using var timeoutCts = new CancellationTokenSource(timeoutMs);
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, timeoutCts.Token);

                linkedCts.Token.Register(() =>
                {
                    if (_pendingReceivers.TryRemove(canId, out var pr))
                    {
                        pr.Tcs.TrySetException(new TimeoutException(
                            $"接收超时: CAN ID=0x{canId:X} ({timeoutMs}ms)"));
                        pr.Cts.Dispose();
                    }
                }, useSynchronizationContext: false);

                return await tcs.Task;
            }
            finally
            {
                _pendingReceivers.TryRemove(canId, out _);
                cts.Dispose();
            }
        }

        #region ICanMessageObserver 实现 — 观察者模式获取 CAN 响应

        void ICanMessageObserver.OnMessageReceived(object sender, CanMessage message)
        {
            if (!_isOpen || _disposed) return;

            // 只处理接收方向的报文，且匹配当前通道
            if (message.Direction != CanDirectionType.Rx) return;
            if (_channel >= 0 && message.Channel != _channel) return;

            var canId = message.Id;

            // 匹配待接收请求（注意：只匹配当前 CAN ID，不匹配 _rxId）
            if (!_pendingReceivers.TryGetValue(canId, out var receiver)) return;

            // 提取数据
            var data = new byte[message.DataLength];
            Array.Copy(message.Data, data, Math.Min(data.Length, message.DataLength));

            // 完成 TaskCompletionSource
            if (receiver.Tcs.TrySetResult(data))
            {
                receiver.Cts.Dispose();
                Debug.WriteLine($"[Adapter] RX CAN ID=0x{canId:X} [{data.Length}字节]");
            }
        }

        void ICanMessageObserver.OnChannelStatusChanged(object sender, ChannelStatusInfo status)
        {
            // 通道状态变化，目前不需要特殊处理
            if (_channel >= 0 && status.ChannelNumber == _channel)
            {
                Debug.WriteLine($"[Adapter] Ch={status.ChannelNumber} 状态变更: Connected={status.IsConnected}");
            }
        }

        #endregion

        #region IDisposable

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Close();
        }

        #endregion

        #region 辅助

        private void ThrowIfNotOpen()
        {
            if (!_isOpen || _disposed) throw new InvalidOperationException("CAN 适配器未打开");
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(CanControllerAdapter));
        }

        #endregion

        /// <summary>待接收请求的内部结构</summary>
        private sealed class PendingReceiver
        {
            public TaskCompletionSource<byte[]> Tcs { get; }
            public CancellationTokenSource Cts { get; }

            public PendingReceiver(TaskCompletionSource<byte[]> tcs, CancellationTokenSource cts)
            {
                Tcs = tcs;
                Cts = cts;
            }
        }
    }
}