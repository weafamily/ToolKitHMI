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
            // 修复 P0：检查 PDU 上限 4095 字节
            if (data.Length > UdsTiming.MaxPduSize)
                throw new UdsTransportException($"PDU 长度 {data.Length} 超过 ISO-TP 上限 {UdsTiming.MaxPduSize}");

            var totalLen = (ushort)data.Length;

            // FF (First Frame)
            var ff = new byte[8];
            ff[0] = (byte)(0x10 | ((totalLen >> 8) & 0x0F));
            ff[1] = (byte)(totalLen & 0xFF);
            var firstDataLen = Math.Min(data.Length, UdsTiming.FirstFrameMaxData);
            Array.Copy(data, 0, ff, 2, firstDataLen);
            await _adapter.SendAsync(_txId, ff, false, ct);

            // 修复 P0：等待 ECU 流控帧 (FC) 而非硬编码 CTS
            byte blockSize;
            int stMinDelayMs;

            try
            {
                var fcData = await _adapter.ReceiveAsync(_rxId, UdsTiming.N_BsMs, ct);
                var pciType = (byte)(fcData[0] >> 4);
                if (pciType != 3) // 不是 FC 帧
                    throw new UdsTransportException($"期望 FC 帧，收到 PCI=0x{pciType:X}");

                var flowStatus = (byte)(fcData[0] & 0x0F);
                blockSize = fcData.Length > 1 ? fcData[1] : (byte)UdsTiming.BlockSize;
                byte stMin = fcData.Length > 2 ? fcData[2] : (byte)UdsTiming.STminMs;

                switch (flowStatus)
                {
                    case 0: break; // CTS — 继续发送
                    case 1: throw new UdsTransportException("ECU 请求等待 (FC.WAIT)");
                    case 2: throw new UdsTransportException("ECU 流控溢出 (FC.OVFLW)");
                    default: throw new UdsTransportException($"未知流控状态: 0x{flowStatus:X}");
                }

                // 使用 ECU 提供的参数，缺省时回退到本地默认值
                if (blockSize == 0) blockSize = UdsTiming.BlockSize;
                // STmin：0x01-0x7F 单位为 0.1ms，0xF1-0xF9 单位为 1ms
                if (stMin <= 0x7F) stMinDelayMs = Math.Max(1, stMin / 10);
                else if (stMin >= 0xF1 && stMin <= 0xF9) stMinDelayMs = stMin - 0xF0;
                else stMinDelayMs = UdsTiming.STminMs;
            }
            catch (TimeoutException)
            {
                throw new UdsTransportException("等待 ECU 流控帧超时");
            }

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

                if (stMinDelayMs > 0 && remaining > 0)
                    await Task.Delay(stMinDelayMs, ct);

                // 块大小检查：发送完一个 block 后等待下一个 FC
                if (blockSize > 0 && blockCount >= blockSize && remaining > 0)
                {
                    try
                    {
                        var nextFc = await _adapter.ReceiveAsync(_rxId, UdsTiming.N_BsMs, ct);
                        var nextPci = (byte)(nextFc[0] >> 4);
                        if (nextPci != 3)
                            throw new UdsTransportException($"期望 FC 帧，收到 PCI=0x{nextPci:X}");
                        var nextFs = (byte)(nextFc[0] & 0x0F);
                        if (nextFs != 0)
                            throw new UdsTransportException($"流控错误: 0x{nextFs:X}");
                        blockCount = 0;
                    }
                    catch (TimeoutException)
                    {
                        throw new UdsTransportException("等待后续 FC 帧超时");
                    }
                }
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
