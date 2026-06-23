using System;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Services;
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
        private readonly ILogService? _log;
        private int _channel = -1;
        private uint _txId;
        private uint _rxId;
        private bool _isOpen;
        private bool _useCanFd;
        private bool _disposed;

        public bool IsOpen => _isOpen && !_disposed;
        public uint TxId => _txId;
        public uint RxId => _rxId;

        public UdsTransportLayer(ICanControllerAdapter adapter, ILogService? log = null)
        {
            _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
            _log = log;
        }

        public void Open(int channel, uint txId, uint rxId, bool useCanFd = false)
        {
            _channel = channel;
            _txId = txId;
            _rxId = rxId;
            _useCanFd = useCanFd;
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
                    //    先注册接收器，再发送帧，消除 25ms N_As 竞态窗口。
                    //    否则 ECU 响应在 N_As 延迟期间到达时，CanControllerAdapter
                    //    _pendingQueues 中尚未入队，帧被静默丢弃。
                    var receiveTask = _adapter.ReceiveAsync(_rxId, timeoutMs, ct);
                    await SendFramesAsync(data, ct);
                    var rawResponse = await receiveTask;
                    _log?.Debug($"[ISO-TP] 收到原始帧 len={rawResponse.Length} pci=0x{rawResponse[0]:X2} raw[0..19]={BitConverter.ToString(rawResponse, 0, Math.Min(rawResponse.Length, 20)).Replace("-", " ")}{(rawResponse.Length > 20 ? "..." : "")}");
                    var result = await UnpackIsoTpResponse(rawResponse, timeoutMs, ct);
                    _log?.Debug($"[ISO-TP] 解包完成 len={result.Length} data=0x{result[0]:X2}...");
                    return result;
                }
                catch (OperationCanceledException) { throw; }
                catch (TimeoutException) { lastException = new TimeoutException($"响应超时 ({timeoutMs}ms)"); }
                catch (UdsTransportException ex) { _log?.Warn($"[ISO-TP] 传输异常: {ex.Message}"); lastException = new UdsTransportException("传输错误"); }
                catch (Exception ex) { _log?.Error(ex, "[ISO-TP] 未预期的异常"); lastException = ex; }
            }
            throw lastException ?? new TimeoutException("请求失败（已达最大重试次数）");
        }

        private async Task SendFramesAsync(byte[] data, CancellationToken ct)
        {
            var sfMax = _useCanFd ? UdsTiming.CanFdSingleFrameMaxData : UdsTiming.SingleFrameMaxData;
            if (data.Length <= sfMax)
                await SendSingleFrameAsync(data, ct);
            else
                await SendMultiFrameAsync(data, ct);
            await Task.Delay(UdsTiming.N_AsMs, ct);
        }

        /// <summary>
        /// 仅发送帧不等待响应 — 用于功能寻址 TesterPresent (0x3E 0x80 抑制正响应)。
        /// 不注册接收器，避免与并发的诊断请求竞争 _rxId 接收队列。
        /// </summary>
        public async Task SendFramesWithoutWaitAsync(byte[] data, CancellationToken ct)
        {
            ThrowIfNotOpen();
            await SendFramesAsync(data, ct);
        }

        /// <summary>
        /// 仅发送帧不等待响应，使用指定的 CAN ID（功能寻址）。
        /// 用于 TesterPresent 功能寻址广播 (0x7DF)。
        /// </summary>
        public async Task SendFramesWithoutWaitAsync(uint canId, byte[] data, CancellationToken ct)
        {
            ThrowIfNotOpen();
            var sfMax = _useCanFd ? UdsTiming.CanFdSingleFrameMaxData : UdsTiming.SingleFrameMaxData;
            if (data.Length <= sfMax)
                await SendSingleFrameAsync(canId, data, ct);
            else
                throw new InvalidOperationException("功能寻址 TesterPresent 不支持多帧");
            await Task.Delay(UdsTiming.N_AsMs, ct);
        }

        private async Task SendSingleFrameAsync(byte[] data, CancellationToken ct)
        {
            await SendSingleFrameAsync(_txId, data, ct);
        }

        /// <summary>发送单帧到指定 CAN ID（支持功能寻址 0x7DF）</summary>
        private async Task SendSingleFrameAsync(uint canId, byte[] data, CancellationToken ct)
        {
            var frame = new byte[data.Length + 1];
            // ★ PCI 编码差异 (ISO 15765-2):
            //   经典 CAN SF: PCI = 0x0L (高4位=0, 低4位=长度 1-7)
            //   CAN FD SF:   PCI = 数据长度 (1-63, 直接编码)
            //   注: 长度 1-7 时两种编码数值相同，但语义不同
            if (_useCanFd)
            {
                // CAN FD: PCI byte 直接等于数据长度 (1-63)
                frame[0] = (byte)(data.Length & 0x3F);
            }
            else
            {
                // 经典 CAN: PCI = 0x00 | (长度 & 0x0F)，高 4 位必须为 0
                frame[0] = (byte)(data.Length & 0x0F);
            }
            Array.Copy(data, 0, frame, 1, data.Length);
            await _adapter.SendAsync(canId, frame, false, ct);
        }

        private async Task SendMultiFrameAsync(byte[] data, CancellationToken ct)
        {
            // 修复 P0：检查 PDU 上限 4095 字节
            if (data.Length > UdsTiming.MaxPduSize)
                throw new UdsTransportException($"PDU 长度 {data.Length} 超过 ISO-TP 上限 {UdsTiming.MaxPduSize}");

            var totalLen = (ushort)data.Length;
            var frameSize = _useCanFd ? UdsTiming.CanFdFrameSize : 8;
            var ffMaxData = _useCanFd ? UdsTiming.CanFdFirstFrameMaxData : UdsTiming.FirstFrameMaxData;
            var cfMaxData = _useCanFd ? UdsTiming.CanFdConsecutiveFrameMaxData : UdsTiming.ConsecutiveFrameMaxData;

            // FF (First Frame) — 动态帧大小: 8 字节 (经典 CAN) / 64 字节 (CAN FD)
            var ff = new byte[frameSize];
            ff[0] = (byte)(0x10 | ((totalLen >> 8) & 0x0F));
            ff[1] = (byte)(totalLen & 0xFF);
            var firstDataLen = Math.Min(data.Length, ffMaxData);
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

                var cf = new byte[_useCanFd ? UdsTiming.CanFdFrameSize : 8];
                cf[0] = (byte)(0x20 | (seqNum & 0x0F));
                var cfLen = Math.Min(remaining, cfMaxData);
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

        private void ThrowIfNotOpen()
        {
            if (!_isOpen) throw new InvalidOperationException("传输层未打开");
        }

        public void Dispose()
        {
            _disposed = true;
            _isOpen = false;
        }

        /// <summary>
        /// ISO-TP 响应解包: 自动处理单帧 (SF)、多帧 (FF+CF) 和流控帧。
        /// </summary>
        private byte[] UnpackSingleFrame(byte[] rawFrame)
        {
            if (rawFrame == null || rawFrame.Length < 2)
                return rawFrame ?? Array.Empty<byte>();

            byte pci = rawFrame[0];

            // ★ CAN FD Single Frame: PCI byte 直接等于数据长度 (1-62)
            //    例如: 0x30 = 48 字节 UDS 数据
            //    经典 CAN SF: PCI = 0x0L (L=1-7 低4位)
            //    判断依据: _useCanFd 标志 或 帧 > 8 字节（必然是 FD）
            bool isFd = _useCanFd || rawFrame.Length > 8;

            if (isFd && pci >= 1 && pci <= UdsTiming.CanFdSingleFrameMaxData)
            {
                int extractLen = Math.Min(pci, rawFrame.Length - 1);
                var udsData = new byte[extractLen];
                Array.Copy(rawFrame, 1, udsData, 0, extractLen);
                return udsData;
            }

            // 经典 CAN SF: type=0, dataLen=低4位 (1-7)
            int type = pci >> 4;
            int dataLen = pci & 0x0F;
            if (type == 0 && dataLen > 0 && dataLen <= 7)
            {
                int extractLen = Math.Min(dataLen, rawFrame.Length - 1);
                var udsData = new byte[extractLen];
                Array.Copy(rawFrame, 1, udsData, 0, extractLen);
                return udsData;
            }

            // 非单帧（FF/FC/CF 等），原样返回（由 UnpackIsoTpResponse 统一处理）
            return rawFrame;
        }

        /// <summary>
        /// ISO-TP 响应解包入口: 区分 SF / FF / FC，多帧自动重组成完整 UDS 净荷。
        /// 支持经典 CAN (8 字节帧) 和 CAN FD (12~64 字节帧)。
        /// 
        /// ★ CAN FD PCI 编码差异:
        ///   经典 CAN SF:  PCI = 0x0L (L=1-7 低4位)
        ///   CAN FD SF:    PCI byte 直接等于数据长度 (1-62)
        ///   部分 ECU 使用 0x30 FF (非标准): [0x30, totalHi, totalLo, data...]
        /// </summary>
        private async Task<byte[]> UnpackIsoTpResponse(byte[] rawFrame, int cfTimeoutMs, CancellationToken ct)
        {
            if (rawFrame == null || rawFrame.Length < 2)
                return rawFrame ?? Array.Empty<byte>();

            byte pci = rawFrame[0];
            bool isFd = _useCanFd || rawFrame.Length > 8;

            // ★ 增强日志: hex dump 前 20 字节，便于诊断 ECU 实际帧格式
            int dumpLen = Math.Min(rawFrame.Length, 20);
            string dump = BitConverter.ToString(rawFrame, 0, dumpLen).Replace("-", " ");
            _log?.Debug($"[ISO-TP] Unpack pci=0x{pci:X2} len={rawFrame.Length} isFd={isFd} useCanFd={_useCanFd} raw=[{dump}{(rawFrame.Length > 20 ? "..." : "")}]");

            // ★ ECU 非标准首帧检测 — 支持两种前缀: 0x30 和 0x00
            //    格式: [prefix, totalLenHi, totalLenLo, UDS data...]
            //    prefix 同时作为 FF + 隐式 CTS，数据从 offset=3 开始。
            //    ★ 独立检测 — 不依赖 isFd，防止任何边界条件下被跳过。
            if ((pci == 0x30 || pci == 0x00) && rawFrame.Length >= 4)
            {
                int totalLenEcuFf = (rawFrame[1] << 8) | rawFrame[2];
                _log?.Debug($"[ISO-TP] 检测到 0x{pci:X2} FF: totalLen={totalLenEcuFf} frameLen={rawFrame.Length} isFd={isFd}");
                if (totalLenEcuFf > 0 && totalLenEcuFf <= UdsTiming.MaxPduSize)
                {
                    // ★ SID 启发式: 若 offset=3 的字节是有效 UDS 响应 SID (正响应 0x40-0x7F, 负响应 0x7F),
                    //    则确认这是我们自定义 FF 格式而非随机数据
                    byte possibleSid = rawFrame.Length > 3 ? rawFrame[3] : (byte)0;
                    if ((possibleSid >= 0x40 && possibleSid <= 0x7F) || possibleSid == 0x7F)
                    {
                        _log?.Debug($"[ISO-TP] 0x{pci:X2} FF SID 启发式通过 sid=0x{possibleSid:X2}");
                        return await ReceiveEcuFfResponse(rawFrame, totalLenEcuFf, cfTimeoutMs, ct);
                    }
                    else
                    {
                        _log?.Warn($"[ISO-TP] 0x{pci:X2} FF SID 启发式失败 possibleSid=0x{possibleSid:X2}, 回退标准解包");
                    }
                }
                else
                {
                    _log?.Warn($"[ISO-TP] 0x{pci:X2} FF totalLen 异常: {totalLenEcuFf}, 尝试其他解包");
                }
            }

            // ── CAN FD Single Frame ──
            // PCI byte = 数据长度 (1..62)。
            //   冲突: 0x10-0x1F 同时可以是 SF (16-31字节) 和 FF (总长度 0x000-0xFFF)。
            //   解决: 若 FF 总长有效且需要更多帧 → FF；否则 → SF。
            if (isFd && pci >= 1 && pci <= UdsTiming.CanFdSingleFrameMaxData)
            {
                _log?.Debug($"[ISO-TP] CAN FD SF: pci=0x{pci:X2} dataLen={pci} frameLen={rawFrame.Length}");

                // ★ 后备用 ECU FF 检测 — pci=0x30/0x00 在此区间内 (0..62)，
                //    若前方独立检测未命中，再试一次
                if ((pci == 0x30 || pci == 0x00) && rawFrame.Length >= 4)
                {
                    int retryTotalLen = (rawFrame[1] << 8) | rawFrame[2];
                    if (retryTotalLen > 0 && retryTotalLen <= UdsTiming.MaxPduSize)
                    {
                        byte possibleSid = rawFrame.Length > 3 ? rawFrame[3] : (byte)0;
                        if ((possibleSid >= 0x40 && possibleSid <= 0x7F) || possibleSid == 0x7F)
                        {
                            _log?.Debug($"[ISO-TP] 0x{pci:X2} FF 后备检测命中 totalLen={retryTotalLen} sid=0x{possibleSid:X2}");
                            return await ReceiveEcuFfResponse(rawFrame, retryTotalLen, cfTimeoutMs, ct);
                        }
                    }
                }

                if ((pci >> 4) == (int)IsoTpPciType.FirstFrame)
                {
                    // 尝试 FF 解释: 总长度 = (PCI低4位 << 8) | 字节1
                    int ffTotalLen = ((pci & 0x0F) << 8) | (rawFrame.Length > 1 ? rawFrame[1] : 0);
                    if (ffTotalLen > 0 && ffTotalLen <= UdsTiming.MaxPduSize
                        && ffTotalLen > rawFrame.Length - 2) // 需更多 CF 帧 → 真正的 FF
                        return await ReceiveMultiFrameResponse(rawFrame, cfTimeoutMs, ct);
                    // 否则 FF 总长不合理 → 作为 CAN FD SF 处理，继续往下
                }

                int extractLen = Math.Min(pci, rawFrame.Length - 1);
                var udsData = new byte[extractLen];
                Array.Copy(rawFrame, 1, udsData, 0, extractLen);
                return udsData;
            }

            // ── 经典 CAN / CAN FD 多帧分派 ──
            int type = pci >> 4;

            if (type == (int)IsoTpPciType.SingleFrame) // 经典 CAN SF
                return UnpackSingleFrame(rawFrame);

            if (type == (int)IsoTpPciType.FirstFrame) // FF — 多帧响应
                return await ReceiveMultiFrameResponse(rawFrame, cfTimeoutMs, ct);

            if (type == (int)IsoTpPciType.FlowControl) // FC — 流控帧（可能 ECU 同时发送 FC+数据，或 CAN FD 混帧）
            {
                // 尝试从 FC 帧后提取 UDS 数据: PCI(1) + BS(1) + STmin(1) → 跳过 3 字节
                if (rawFrame.Length > 3)
                {
                    byte possibleSid = rawFrame[3];
                    // 如果字节 3 是有效的 Positive Response SID (0x40-0x7F)，尝试作为 UDS 数据
                    if (possibleSid >= 0x40 && possibleSid <= 0x7F)
                    {
                        var udsData = new byte[rawFrame.Length - 3];
                        Array.Copy(rawFrame, 3, udsData, 0, udsData.Length);
                        return udsData;
                    }
                }
                // 纯 FC 帧 — 忽略它，尝试再接收一帧作为实际响应
                try
                {
                    var nextFrame = await _adapter.ReceiveAsync(_rxId, cfTimeoutMs, ct);
                    return await UnpackIsoTpResponse(nextFrame, cfTimeoutMs, ct);
                }
                catch (TimeoutException)
                {
                    throw new UdsTransportException("收到 FC 帧后等待数据帧超时");
                }
            }

            // CF 等非预期帧
            return rawFrame;
        }

        /// <summary>
        /// 处理 ECU 非标准 FF 多帧响应（前缀 0x30 或 0x00）。
        /// 格式: PCI[0]=prefix(FF+隐式CTS), [1]=总长高字节, [2]=总长低字节, [3..]=UDS数据
        /// prefix 同时表示隐式 CTS — ECU 自动发送 CF 而不等待 FC，tester 不发送 FC。
        /// </summary>
        private async Task<byte[]> ReceiveEcuFfResponse(byte[] firstFrame, int totalLen, int cfTimeoutMs, CancellationToken ct)
        {
            if (totalLen <= 0 || totalLen > UdsTiming.MaxPduSize)
                throw new UdsTransportException($"ECU FF 长度异常: {totalLen}");

            byte pci = firstFrame[0];
            var result = new byte[totalLen];
            int firstDataLen = Math.Min(firstFrame.Length - 3, totalLen); // 数据从 offset 3 开始
            Array.Copy(firstFrame, 3, result, 0, firstDataLen);
            int offset = firstDataLen;

            _log?.Debug($"[ISO-TP] ECU 0x{pci:X2}FF 首帧提取: firstDataLen={firstDataLen} totalLen={totalLen} offset={offset}");

            // 若首帧含全部 UDS 数据 → 直接返回（常见于 0x27 01 Seed ≤ 45 字节场景）
            if (offset >= totalLen)
            {
                _log?.Debug($"[ISO-TP] ECU 0x{pci:X2}FF 单帧完整: result[0]=0x{result[0]:X2} result[1]=0x{result[1]:X2}");
                return result;
            }

            // 隐式 CTS: ECU 会自动发送 CF，预注册接收器后直接等待
            Task<byte[]> nextCfTask = _adapter.ReceiveAsync(_rxId, cfTimeoutMs, ct);

            int seqNum = 1;
            while (offset < totalLen)
            {
                ct.ThrowIfCancellationRequested();
                var cf = await nextCfTask;

                int cfDataLen = Math.Min(cf.Length - 1, totalLen - offset);
                if (offset + cfDataLen < totalLen)
                    nextCfTask = _adapter.ReceiveAsync(_rxId, cfTimeoutMs, ct);

                int cfType = cf[0] >> 4;
                int cfSeq = cf[0] & 0x0F;
                if (cfType != (int)IsoTpPciType.ConsecutiveFrame || cfSeq != (seqNum % 16))
                    throw new UdsTransportException(
                        $"CF 序列错误: 期望 type=2 seq={seqNum % 16}, 收到 type={cfType} seq={cfSeq}");

                Array.Copy(cf, 1, result, offset, cfDataLen);
                offset += cfDataLen;
                seqNum++;
            }

            return result;
        }

        /// <summary>
        /// 接收 ISO-TP 多帧响应: FF + 发送 FC(CTS) + 逐帧接收 CF 并拼接。
        /// 支持经典 CAN (8 字节帧) 和 CAN FD (12~64 字节帧)。
        /// </summary>
        private async Task<byte[]> ReceiveMultiFrameResponse(byte[] firstFrame, int cfTimeoutMs, CancellationToken ct)
        {
            // 提取总长度: PCI[0]:0x1X 低4位为长度高4位, PCI[1]:长度低8位
            int totalLen = ((firstFrame[0] & 0x0F) << 8) | firstFrame[1];
            if (totalLen <= 0 || totalLen > UdsTiming.MaxPduSize)
                throw new UdsTransportException($"ISO-TP 多帧响应长度异常: {totalLen}");

            var result = new byte[totalLen];
            int offset = 0;

            // ★ 首帧可用数据 = 帧总长 - 2 字节 PCI
            //   经典 CAN: 8-2=6 字节; CAN FD: 12~64-2=10~62 字节
            int firstDataLen = Math.Min(firstFrame.Length - 2, totalLen);
            Array.Copy(firstFrame, 2, result, 0, firstDataLen);
            offset += firstDataLen;

            // ★ 先预注册 CF 接收器，再发送 FC，消除竞态窗口。
            //    ECU 收到 FC 后会立即发送 CF，如果 receiver 尚未注册，
            //    CanControllerAdapter._pendingQueues 中无等待者，CF 将被静默丢弃。
            var fc = new byte[] { 0x30, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };
            Task<byte[]> nextCfTask = _adapter.ReceiveAsync(_rxId, cfTimeoutMs, ct);
            await _adapter.SendAsync(_txId, fc, false, ct);

            int seqNum = 1;
            while (offset < totalLen)
            {
                ct.ThrowIfCancellationRequested();
                var cf = await nextCfTask;

                // 在处理当前 CF 前，预注册下一个 CF 接收器，保持流水线
                int cfDataLen = Math.Min(cf.Length - 1, totalLen - offset);
                if (offset + cfDataLen < totalLen)
                    nextCfTask = _adapter.ReceiveAsync(_rxId, cfTimeoutMs, ct);

                int cfType = cf[0] >> 4;
                int cfSeq = cf[0] & 0x0F;
                if (cfType != (int)IsoTpPciType.ConsecutiveFrame || cfSeq != (seqNum % 16))
                    throw new UdsTransportException(
                        $"CF 序列错误: 期望 type=2 seq={seqNum % 16}, 收到 type={cfType} seq={cfSeq}");

                Array.Copy(cf, 1, result, offset, cfDataLen);
                offset += cfDataLen;
                seqNum++;
            }

            return result;
        }
    }

    public class UdsTransportException : Exception
    {
        public UdsTransportException(string message) : base(message) { }
        public UdsTransportException(string message, Exception inner) : base(message, inner) { }
    }
}
