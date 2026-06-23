using System;
using System.Collections.Concurrent;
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
        private readonly ILogService _log;
        private int _channel = -1;
        private uint _txId;
        private uint _rxId;
        private volatile bool _isOpen;
        private volatile bool _observerRegistered;
        private volatile bool _disposed;
        private bool _useCanFd;
        private bool _bitRateSwitch;

        // 按 CAN ID 分组的待接收任务队列，支持同 ID 并发接收（如 TesterPresent + 诊断请求并行）
        private readonly ConcurrentDictionary<uint, ConcurrentQueue<PendingReceiver>> _pendingQueues = new();

        public bool IsOpen => _isOpen && !_disposed;
        public uint TxId => _txId;
        public uint RxId => _rxId;

        string ICanMessageObserver.ObserverId => $"UdsAdapter_Ch{_channel}";

        public CanControllerAdapter(ICanServiceManager canManager, ILogService log = null)
        {
            _canManager = canManager ?? throw new ArgumentNullException(nameof(canManager));
            _log = log;
        }

        public void Open(int channelIndex, uint txId, uint rxId, bool useCanFd = false, bool bitRateSwitch = false)
        {
            ThrowIfDisposed();
            _channel = channelIndex;
            _txId = txId;
            _rxId = rxId;
            _useCanFd = useCanFd;
            _bitRateSwitch = useCanFd && bitRateSwitch;
            _isOpen = true;

            // 注册观察者以接收 CAN 报文
            if (!_observerRegistered)
            {
                _canManager.AttachObserver(this);
                _observerRegistered = true;
            }
            _log?.Info($"[Adapter] CAN 适配器已打开 Ch={channelIndex} TX=0x{txId:X} RX=0x{rxId:X}" +
                       (_useCanFd ? $" FD BRS={_bitRateSwitch}" : ""));
        }

        public void Close()
        {
            _isOpen = false;
            _channel = -1;

            // 取消所有待接收任务
            foreach (var kvp in _pendingQueues)
            {
                while (kvp.Value.TryDequeue(out var pr))
                {
                    pr.Cts?.Cancel();
                    pr.Cts?.Dispose();
                }
            }
            _pendingQueues.Clear();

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
            // CAN FD 支持最多 64 字节，经典 CAN 最多 8 字节
            int maxLen = _useCanFd ? 64 : 8;
            if (data.Length > maxLen) throw new ArgumentException($"CAN 帧数据最多 {maxLen} 字节");

            // ★ 修复: 经典 CAN 帧必须填充到 8 字节 (ISO 15765-2 要求)
            //   ECU 期望完整的 8 字节帧，DLC < 8 会导致不响应（如 TesterPresent 02 3E 00）
            if (!_useCanFd && data.Length < 8)
            {
                var padded = new byte[8];
                Array.Copy(data, 0, padded, 0, data.Length);
                data = padded;
            }

            var msg = new CanMessage(0, (byte)_channel, canId, data, CanDirectionType.Tx, CanFrameType.STD,
                isCanFd: _useCanFd, bitRateSwitch: _bitRateSwitch);
            _log?.Debug($"[Adapter] TX CAN ID=0x{canId:X} [{data.Length}字节]" +
                        (_useCanFd ? " FD" : "") + (_bitRateSwitch ? " BRS" : "") +
                        $" {BitConverter.ToString(data).Replace("-", " ")}");
            await _canManager.SendAsync(msg, ct);
        }

        public async Task<byte[]> ReceiveAsync(uint canId, int timeoutMs, CancellationToken ct = default)
        {
            ThrowIfNotOpen();

            var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var receiver = new PendingReceiver(tcs, cts);

            // 入队到对应 CAN ID 的等待队列（支持同 ID 并发接收）
            var queue = _pendingQueues.GetOrAdd(canId, _ => new ConcurrentQueue<PendingReceiver>());
            queue.Enqueue(receiver);

            try
            {
                // 设置超时
                using var timeoutCts = new CancellationTokenSource(timeoutMs);
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, timeoutCts.Token);

                linkedCts.Token.Register(() =>
                {
                    // 标记为超时/取消，让 OnMessageReceived 跳过此 receiver
                    receiver.IsCancelled = true;
                    tcs.TrySetException(new TimeoutException(
                        $"接收超时: CAN ID=0x{canId:X} ({timeoutMs}ms)"));
                }, useSynchronizationContext: false);

                return await tcs.Task;
            }
            finally
            {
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

            // ★ 入口全量日志（DEBUG 级），不漏任何帧
            _log?.Debug($"[Adapter] ◉ RX Ch={message.Channel} ID=0x{canId:X} len={message.DataLength}" +
                        (message.IsCanFd ? " FD" : "") + (message.BitRateSwitch ? " BRS" : ""));

            // 从队列中取出第一个未取消的等待者
            if (!_pendingQueues.TryGetValue(canId, out var queue))
            {
                // 收的是非目标 ID 的帧（可能 ECU 在其他 ID 响应），定期采样诊断
                if (canId == _rxId)
                    _log?.Warn($"[Adapter] ⚠ 收到目标 RxId=0x{canId:X} 的帧，但没有等待中的请求！");
                return;
            }

            // 提取数据
            var data = new byte[message.DataLength];
            Array.Copy(message.Data, data, Math.Min(data.Length, message.DataLength));

            // 遍历队列，跳过已取消的，找到第一个有效的
            while (queue.TryDequeue(out var receiver))
            {
                if (receiver.IsCancelled)
                {
                    receiver.Cts.Dispose();
                    continue;
                }

                if (receiver.Tcs.TrySetResult(data))
                {
                    receiver.Cts.Dispose();
                    // ★ 增强日志: 输出帧数据前 20 字节 hex dump，便于诊断 ECU 格式
                    int dumpLen = Math.Min(data.Length, 20);
                    string hexDump = BitConverter.ToString(data, 0, dumpLen).Replace("-", " ");
                    _log?.Debug($"[Adapter] RX CAN ID=0x{canId:X} [{data.Length}字节] [{hexDump}{(data.Length > 20 ? "..." : "")}]");
                    return;
                }
            }
        }

        void ICanMessageObserver.OnChannelStatusChanged(object sender, ChannelStatusInfo status)
        {
            // 通道状态变化，目前不需要特殊处理
            if (_channel >= 0 && status.ChannelNumber == _channel)
            {
                _log?.Debug($"[Adapter] Ch={status.ChannelNumber} 状态变更: Connected={status.IsConnected}");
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
            public volatile bool IsCancelled;

            public PendingReceiver(TaskCompletionSource<byte[]> tcs, CancellationTokenSource cts)
            {
                Tcs = tcs;
                Cts = cts;
            }
        }
    }
}