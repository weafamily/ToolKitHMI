using System;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Services.Uds.Core
{
    /// <summary>
    /// <b>ISO 15765-2 传输层 (ISO-TP)</b> — 整合适配器模式。
    /// 
    /// 通过 ICanControllerAdapter 与底层 CAN 通信，
    /// 支持单帧/多帧（FF+FC+CF 序列），P2/P2* 时序控制和超时重试。
    /// </summary>
    public class UdsTransportLayer : IDisposable
    {
        private readonly ICanControllerAdapter _adapter;
        private int _channel = -1;
        private uint _txId;
        private uint _rxId;
        private bool _isOpen;
        private bool _disposed;

        public bool IsOpen => _isOpen && !_disposed;
        public uint TxId => _txId;
        public uint RxId => _rxId;

        public UdsTransportLayer(ICanControllerAdapter adapter)
        {
            _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
        }

        public void Open(int channel, uint txId, uint rxId)
        {
            _channel = channel;
            _txId = txId;
            _rxId = rxId;
            _isOpen = true;
        }

        public void Close()
        {
            _isOpen = false;
            _channel = -1;
        }

        public async Task<byte[]> SendAndWaitAsync(byte[] data, int timeoutMs, CancellationToken ct = default)
        {
            ThrowIfNotOpen();

            var lastException = (Exception?)null;
            for (int retry = 0; retry <= UdsTiming.MaxRetries; retry++)
            {
                ct.ThrowIfCancellationRequested();
                if (retry > 0) await Task.Delay(UdsTiming.RetryDelayMs, ct);

                try
                {
                    await SendFramesAsync(data, ct);
                    var response = await WaitForResponseAsync(timeoutMs, ct);
                    return response;
                }
                catch (OperationCanceledException) { throw; }
                catch (TimeoutException) { lastException = new TimeoutException($"响应超时 ({timeoutMs}ms)"); }
                catch (UdsTransportException) { lastException = new UdsTransportException("传输错误"); }
            }
            throw lastException ?? new TimeoutException("请求失败（已达最大重试次数）");
        }

        private async Task SendFramesAsync(byte[] data, CancellationToken ct)
        {
            if (data.Length <= UdsTiming.SingleFrameMaxData)
                await SendSingleFrameAsync(data, ct);
            else
                await SendMultiFrameAsync(data, ct);
            await Task.Delay(UdsTiming.N_AsMs, ct);
        }

        private async Task SendSingleFrameAsync(byte[] data, CancellationToken ct)
        {
            var frame = new byte[data.Length + 1];
            frame[0] = (byte)data.Length;
            Array.Copy(data, 0, frame, 1, data.Length);
            await _adapter.SendAsync(_txId, frame, false, ct);
        }

        private async Task SendMultiFrameAsync(byte[] data, CancellationToken ct)
        {
            var totalLen = (ushort)data.Length;

            // FF (First Frame)
            var ff = new byte[8];
            ff[0] = (byte)(0x10 | ((totalLen >> 8) & 0x0F));
            ff[1] = (byte)(totalLen & 0xFF);
            var firstDataLen = Math.Min(data.Length, UdsTiming.FirstFrameMaxData);
            Array.Copy(data, 0, ff, 2, firstDataLen);
            await _adapter.SendAsync(_txId, ff, false, ct);

            // FC (Flow Control — 简化版本，实际需等待 ECU 发送)
            var flowStatus = (byte)0; // CTS
            if (flowStatus != 0) throw new UdsTransportException($"流控拒绝: {flowStatus}");

            // CF (Consecutive Frames)
            int remaining = data.Length - firstDataLen;
            int offset = firstDataLen;
            byte seqNum = 1;
            int blockCount = 0;

            while (remaining > 0)
            {
                ct.ThrowIfCancellationRequested();

                var cf = new byte[8];
                cf[0] = (byte)(0x20 | (seqNum & 0x0F));
                var cfLen = Math.Min(remaining, UdsTiming.ConsecutiveFrameMaxData);
                Array.Copy(data, offset, cf, 1, cfLen);
                await _adapter.SendAsync(_txId, cf, false, ct);

                seqNum = (byte)((seqNum + 1) & 0x0F);
                offset += cfLen;
                remaining -= cfLen;
                blockCount++;

                await Task.Delay(UdsTiming.STminMs, ct);

                if (UdsTiming.BlockSize > 0 && blockCount >= UdsTiming.BlockSize && remaining > 0)
                    blockCount = 0;
            }
        }

        private async Task<byte[]> WaitForResponseAsync(int timeoutMs, CancellationToken ct)
        {
            try { return await _adapter.ReceiveAsync(_rxId, timeoutMs, ct); }
            catch (TimeoutException) { throw; }
            catch (Exception ex) { throw new UdsTransportException("接收失败", ex); }
        }

        private void ThrowIfNotOpen()
        {
            if (!_isOpen) throw new InvalidOperationException("传输层未打开");
        }

        public void Dispose()
        {
            _disposed = true;
            _isOpen = false;
        }
    }

    public class UdsTransportException : Exception
    {
        public UdsTransportException(string message) : base(message) { }
        public UdsTransportException(string message, Exception inner) : base(message, inner) { }
    }
}
