using System;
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
    /// </summary>
    public class CanControllerAdapter : ICanControllerAdapter, IDisposable
    {
        private readonly ICanServiceManager _canManager;
        private int _channel = -1;
        private uint _txId;
        private uint _rxId;
        private bool _isOpen;

        public bool IsOpen => _isOpen;
        public uint TxId => _txId;
        public uint RxId => _rxId;

        public CanControllerAdapter(ICanServiceManager canManager)
        {
            _canManager = canManager ?? throw new ArgumentNullException(nameof(canManager));
        }

        public void Open(int channelIndex, uint txId, uint rxId)
        {
            _channel = channelIndex;
            _txId = txId;
            _rxId = rxId;
            _isOpen = true;
            Debug.WriteLine($"[Adapter] CAN 适配器已打开 Ch={channelIndex}");
        }

        public void Close()
        {
            _isOpen = false;
            _channel = -1;
        }

        public async Task SendAsync(uint canId, byte[] data, bool isExtended, CancellationToken ct = default)
        {
            if (!_isOpen) throw new InvalidOperationException("CAN 适配器未打开");
            if (data.Length > 8) throw new ArgumentException("CAN 帧数据最多 8 字节");

            var msg = new CanMessage(0, (byte)_channel, canId, data, CanDirectionType.Tx, CanFrameType.STD);
            await _canManager.SendAsync(msg, ct);
        }

        public async Task<byte[]> ReceiveAsync(uint canId, int timeoutMs, CancellationToken ct = default)
        {
            if (!_isOpen) throw new InvalidOperationException("CAN 适配器未打开");
            // 实际部署时通过 Manager.MessageSubject.Attach 订阅 RX 帧
            // 此处为占位实现，后续接入实时 CAN 接收流
            await Task.Delay(timeoutMs, ct);
            throw new TimeoutException($"接收超时 ({timeoutMs}ms)");
        }

        public void Dispose() => Close();
    }
}
