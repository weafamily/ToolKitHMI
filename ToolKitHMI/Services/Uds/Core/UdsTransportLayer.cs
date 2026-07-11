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
            _isOpen = true;
        }

        public void Close()
        {
            _isOpen = false;
            _channel = -1;
        }

        /// <summary>
        /// 热更新收发 CAN ID — 仅更新字段，不重置会话、不重注册观察者、不中断进行中的请求。
        /// 下一帧发送/接收自动使用新 ID。用于运行时修改 RequestCanId/ResponseCanId。
        /// </summary>
        public void UpdateIds(uint txId, uint rxId)
        {
            ThrowIfNotOpen();
            _txId = txId;
            _rxId = rxId;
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
                    // ★ 单帧/多帧差异化接收策略:
                    //   单帧: 先注册接收器再发送，消除 N_As 竞态窗口（ECU 响应可能在
                    //         发送完成前到达，预注册避免帧被静默丢弃）。
                    //   多帧: 不能预注册 — SendMultiFrameAsync 内部需要接收 FC 流控帧，
                    //         若预注册响应接收器，FC 帧会被其吞掉，导致 "等待流控帧超时"。
                    //   ★ 阈值必须与 SendFramesAsync 一致 (始终 62)，否则混合模式下
                    //     34B 数据会被误判为多帧，但实际走 CAN FD SF escape 单帧路径。
                    var sfMax = UdsTiming.CanFdSingleFrameMaxData;
                    bool isMultiFrame = data.Length > sfMax;

                    byte[] rawResponse;
                    if (!isMultiFrame)
                    {
                        // 单帧: 预注册接收器，再发送
                        var receiveTask = _adapter.ReceiveAsync(_rxId, timeoutMs, ct);
                        await SendFramesAsync(data, ct);
                        rawResponse = await receiveTask;
                    }
                    else
                    {
                        // 多帧: 先发送（内部处理 FC），再注册接收最终响应
                        await SendFramesAsync(data, ct);
                        rawResponse = await _adapter.ReceiveAsync(_rxId, timeoutMs, ct);
                    }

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

        /// <summary>
        /// 仅等待下一帧响应（不发送请求）。
        /// 用于收到 NRC 0x78 (ResponsePending) 后继续等待最终响应，
        /// 使用 P2* 扩展超时时间。
        /// </summary>
        public async Task<byte[]> ReceiveNextResponseAsync(int timeoutMs, CancellationToken ct = default)
        {
            ThrowIfNotOpen();

            var lastException = (Exception?)null;
            for (int retry = 0; retry <= UdsTiming.MaxRetries; retry++)
            {
                ct.ThrowIfCancellationRequested();
                if (retry > 0) await Task.Delay(UdsTiming.RetryDelayMs, ct);

                try
                {
                    var rawResponse = await _adapter.ReceiveAsync(_rxId, timeoutMs, ct);

                    _log?.Debug($"[ISO-TP] 收到后续响应 len={rawResponse.Length} pci=0x{rawResponse[0]:X2} raw[0..19]={BitConverter.ToString(rawResponse, 0, Math.Min(rawResponse.Length, 20)).Replace("-", " ")}{(rawResponse.Length > 20 ? "..." : "")}");
                    var result = await UnpackIsoTpResponse(rawResponse, timeoutMs, ct);
                    _log?.Debug($"[ISO-TP] 解包完成 len={result.Length} data=0x{result[0]:X2}...");
                    return result;
                }
                catch (OperationCanceledException) { throw; }
                catch (TimeoutException) { lastException = new TimeoutException($"响应超时 ({timeoutMs}ms)"); }
                catch (UdsTransportException ex) { _log?.Warn($"[ISO-TP] 传输异常: {ex.Message}"); lastException = new UdsTransportException("传输错误"); }
                catch (Exception ex) { _log?.Error(ex, "[ISO-TP] 未预期的异常"); lastException = ex; }
            }
            throw lastException ?? new TimeoutException("等待后续响应失败（已达最大重试次数）");
        }

        private async Task SendFramesAsync(byte[] data, CancellationToken ct)
        {
            // ★ 混合模式: 始终使用 CAN FD SF 上限 (62) 作为单帧阈值。
            //   SendSingleFrameAsync 会自动选择经典 CAN (≤7) 或 CAN FD SF escape (8-62)。
            //   仅当数据超过 62 字节时才走多帧路径。
            var sfMax = UdsTiming.CanFdSingleFrameMaxData;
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
            var sfMax = UdsTiming.CanFdSingleFrameMaxData;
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
            // ★ 混合模式编码 (ISO 15765-2:2016):
            //   data ≤ 7:  经典 CAN SF, PCI=0x0L, 填充到 8 字节, isCanFd=false
            //   data 8-62: CAN FD SF escape, [0x00, len, data...], isCanFd=true
            //   注: 帧格式由数据长度自动决策，不依赖全局 CAN FD 标志
            if (data.Length <= UdsTiming.SingleFrameMaxData)
            {
                // 经典 CAN SF
                var frame = new byte[data.Length + 1];
                frame[0] = (byte)(data.Length & 0x0F);
                Array.Copy(data, 0, frame, 1, data.Length);
                await _adapter.SendAsync(canId, frame, false, isCanFd: false, ct);
            }
            else
            {
                // CAN FD SF escape: byte0=0x00, byte1=dataLen, byte2+=data
                var frame = new byte[data.Length + 2];
                frame[0] = 0x00;  // escape byte
                frame[1] = (byte)(data.Length & 0xFF);
                Array.Copy(data, 0, frame, 2, data.Length);
                await _adapter.SendAsync(canId, frame, false, isCanFd: true, ct);
            }
        }

        private async Task SendMultiFrameAsync(byte[] data, CancellationToken ct)
        {
            // 修复 P0：检查 PDU 上限 4095 字节
            if (data.Length > UdsTiming.MaxPduSize)
                throw new UdsTransportException($"PDU 长度 {data.Length} 超过 ISO-TP 上限 {UdsTiming.MaxPduSize}");

            var totalLen = (ushort)data.Length;
            // ★ 多帧路径仅在 data > 62 时触发，始终使用 CAN FD 帧大小
            var frameSize = UdsTiming.CanFdFrameSize;
            var ffMaxData = UdsTiming.CanFdFirstFrameMaxData;
            var cfMaxData = UdsTiming.CanFdConsecutiveFrameMaxData;

            // FF (First Frame) — CAN FD 64 字节帧
            var ff = new byte[frameSize];
            ff[0] = (byte)(0x10 | ((totalLen >> 8) & 0x0F));
            ff[1] = (byte)(totalLen & 0xFF);
            var firstDataLen = Math.Min(data.Length, ffMaxData);
            Array.Copy(data, 0, ff, 2, firstDataLen);
            await _adapter.SendAsync(_txId, ff, false, isCanFd: true, ct);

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

                var cf = new byte[UdsTiming.CanFdFrameSize];
                cf[0] = (byte)(0x20 | (seqNum & 0x0F));
                var cfLen = Math.Min(remaining, cfMaxData);
                Array.Copy(data, offset, cf, 1, cfLen);
                await _adapter.SendAsync(_txId, cf, false, isCanFd: true, ct);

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
        /// ISO-TP 响应解包入口: 区分 SF / FF / FC，多帧自动重组成完整 UDS 净荷。
        /// 支持经典 CAN (≤8 字节帧) 和 CAN FD (12~64 字节帧)。
        ///
        /// ★ 重构: 帧格式判断基于帧长度和 PCI 内容，不依赖全局 _useCanFd 标志。
        ///
        /// CAN FD PCI 编码差异:
        ///   经典 CAN SF:        PCI = 0x0L (L=1-7 低4位), 帧 ≤ 8 字节
        ///   CAN FD SF escape:   [0x00, dataLen(1-62), SID, data...], PCI=0x00 在经典 CAN 中无效
        ///   CAN FD SF:          PCI byte = 数据长度 (1-62), 帧 > 8 字节
        ///   FF:  PCI 高4位=0x1, [PCI, totalLenLo, data...]
        ///   CF:  PCI 高4位=0x2, [PCI, data...]
        ///   FC:  PCI 高4位=0x3, [PCI, BS, STmin, padding...]
        /// </summary>
        private async Task<byte[]> UnpackIsoTpResponse(byte[] rawFrame, int cfTimeoutMs, CancellationToken ct)
        {
            if (rawFrame == null || rawFrame.Length < 2)
                return rawFrame ?? Array.Empty<byte>();

            byte pci = rawFrame[0];
            // ★ 帧格式判断: 基于帧长度，不依赖全局 _useCanFd 标志
            //   rawFrame.Length > 8 → CAN FD 帧; ≤ 8 → 经典 CAN 帧
            bool isCanFdFrame = rawFrame.Length > 8;

            // ★ 增强日志: hex dump 前 20 字节，便于诊断 ECU 实际帧格式
            int dumpLen = Math.Min(rawFrame.Length, 20);
            string dump = BitConverter.ToString(rawFrame, 0, dumpLen).Replace("-", " ");
            _log?.Debug($"[ISO-TP] Unpack pci=0x{pci:X2} len={rawFrame.Length} isCanFdFrame={isCanFdFrame} raw=[{dump}{(rawFrame.Length > 20 ? "..." : "")}]");

            // ── 1. CAN FD SF escape (ISO 15765-2:2016 §8.2.2) ──
            //    PCI=0x00 在经典 CAN 中表示 SF dataLen=0（无效），因此 PCI=0x00 必然是 escape。
            //    格式: [0x00, dataLen(1-62), SID, UDS data...]
            //    ★ 修复 B1: 移除 isFd 条件 — 即使帧恰好 8 字节，PCI=0x00 也应识别为 escape。
            //    必须在 ECU FF 检测之前判断 — 否则 byte1-2 会被错误合并为 totalLen。
            if (pci == 0x00 && rawFrame.Length >= 3)
            {
                int sfDataLen = rawFrame[1];
                if (sfDataLen >= 1 && sfDataLen <= UdsTiming.CanFdSingleFrameMaxData)
                {
                    byte possibleSid = rawFrame[2];
                    // 验证 byte2 是有效 UDS 响应 SID (正响应 0x40-0x7F, 负响应 0x7F)
                    if ((possibleSid >= 0x40 && possibleSid <= 0x7F) || possibleSid == 0x7F)
                    {
                        int extractLen = Math.Min(sfDataLen, rawFrame.Length - 2);
                        var udsData = new byte[extractLen];
                        Array.Copy(rawFrame, 2, udsData, 0, extractLen);
                        if (extractLen < sfDataLen)
                            _log?.Warn($"[ISO-TP] CAN FD SF escape: dataLen={sfDataLen} 但帧仅有 {extractLen} 字节可用（可能适配器截断）");
                        else
                            _log?.Info($"[ISO-TP] CAN FD SF escape: dataLen={sfDataLen} sid=0x{possibleSid:X2} extractLen={extractLen}");
                        return udsData;
                    }
                    _log?.Debug($"[ISO-TP] CAN FD SF escape: byte1={sfDataLen} 有效但 byte2=0x{possibleSid:X2} 非有效 SID，回退");
                }
            }

            // ── 2. ECU 非标准首帧 (0x30 或 0x00 前缀) ──
            //    格式: [prefix, totalLenHi, totalLenLo, UDS data...]
            //    prefix=0x30: 标准 FC PCI 高4位=3 + 隐式 CTS，但 ECU 用作 FF
            //    prefix=0x00: 若 escape 检测未命中（byte1 超范围或 byte2 非有效 SID），尝试作为 FF
            //    独立检测 — 不依赖 isCanFdFrame，防止任何边界条件下被跳过。
            if ((pci == 0x30 || pci == 0x00) && rawFrame.Length >= 4)
            {
                int totalLenEcuFf = (rawFrame[1] << 8) | rawFrame[2];
                _log?.Debug($"[ISO-TP] 检测到 0x{pci:X2} FF: totalLen={totalLenEcuFf} frameLen={rawFrame.Length} isCanFdFrame={isCanFdFrame}");
                if (totalLenEcuFf > 0 && totalLenEcuFf <= UdsTiming.MaxPduSize)
                {
                    // ★ SID 启发式: 若 offset=3 的字节是有效 UDS 响应 SID (正响应 0x40-0x7F, 负响应 0x7F),
                    //    则确认是我们自定义 FF 格式而非随机数据
                    byte possibleSid = rawFrame.Length > 3 ? rawFrame[3] : (byte)0;
                    if ((possibleSid >= 0x40 && possibleSid <= 0x7F) || possibleSid == 0x7F)
                    {
                        _log?.Debug($"[ISO-TP] 0x{pci:X2} FF SID 启发式通过 sid=0x{possibleSid:X2}");
                        return await ReceiveEcuFfResponse(rawFrame, totalLenEcuFf, cfTimeoutMs, ct);
                    }
                    _log?.Warn($"[ISO-TP] 0x{pci:X2} FF SID 启发式失败 possibleSid=0x{possibleSid:X2}, 回退标准解包");
                }
                else
                {
                    _log?.Warn($"[ISO-TP] 0x{pci:X2} FF totalLen 异常: {totalLenEcuFf}, 尝试其他解包");
                }
            }

            // ── 3. CAN FD SF (PCI = 数据长度 1-62，仅 CAN FD 帧) ──
            //    仅当帧长度 > 8 时处理 — 经典 CAN 帧 PCI=1-7 走经典 SF 路径 (section 4)。
            //    冲突: 0x10-0x1F 同时可以是 SF (16-31字节) 和 FF (总长度 0x000-0xFFF)。
            //    解决: 若 FF 总长有效且需要更多帧 → FF；否则 → SF。
            if (isCanFdFrame && pci >= 1 && pci <= UdsTiming.CanFdSingleFrameMaxData)
            {
                _log?.Debug($"[ISO-TP] CAN FD SF: pci=0x{pci:X2} dataLen={pci} frameLen={rawFrame.Length}");

                // FF 解释冲突检测: PCI 高4位=1 → 可能是 FF
                if ((pci >> 4) == (int)IsoTpPciType.FirstFrame)
                {
                    // 尝试 FF 解释: 总长度 = (PCI低4位 << 8) | 字节1
                    int ffTotalLen = ((pci & 0x0F) << 8) | (rawFrame.Length > 1 ? rawFrame[1] : 0);
                    if (ffTotalLen > 0 && ffTotalLen <= UdsTiming.MaxPduSize
                        && ffTotalLen > rawFrame.Length - 2) // 需更多 CF 帧 → 真正的 FF
                        return await ReceiveMultiFrameResponse(rawFrame, cfTimeoutMs, ct);
                    // 否则 FF 总长不合理 → 作为 CAN FD SF 处理，继续往下
                }

                // PCI=0x30 是 FC 帧标识，绝不能作为 CAN FD SF 数据长度。
                // 若 ECU FF 检测 (section 2) 未命中，说明该帧是纯 FC 帧，
                // 应等待下一帧作为实际响应，而非从 offset=1 错误提取。
                if (pci == 0x30)
                {
                    _log?.Warn($"[ISO-TP] PCI=0x30 到达 SF 提取点，作为 FC 帧处理，等待下一帧");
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

                int extractLen = Math.Min(pci, rawFrame.Length - 1);
                var udsData = new byte[extractLen];
                Array.Copy(rawFrame, 1, udsData, 0, extractLen);
                return udsData;
            }

            // ── 4. 经典 CAN SF / FF / FC / CF 分派 ──
            int type = pci >> 4;

            if (type == (int)IsoTpPciType.SingleFrame) // 经典 CAN SF: PCI = 0x0L (L=1-7)
            {
                int dataLen = pci & 0x0F;
                if (dataLen > 0 && dataLen <= UdsTiming.SingleFrameMaxData)
                {
                    int extractLen = Math.Min(dataLen, rawFrame.Length - 1);
                    var udsData = new byte[extractLen];
                    Array.Copy(rawFrame, 1, udsData, 0, extractLen);
                    return udsData;
                }
                _log?.Warn($"[ISO-TP] 经典 CAN SF dataLen={dataLen} 无效 (pci=0x{pci:X2})，返回原始帧");
                return rawFrame;
            }

            if (type == (int)IsoTpPciType.FirstFrame) // FF — 多帧响应
                return await ReceiveMultiFrameResponse(rawFrame, cfTimeoutMs, ct);

            if (type == (int)IsoTpPciType.FlowControl) // FC — 流控帧
            {
                // ★ 修复 B4: FC 帧的 byte3 是 STmin，不是 UDS SID。
                //    不再从 FC 帧提取 UDS 数据 — STmin 值 0x7F 会被误判为负响应 SID。
                //    直接等待下一帧作为实际响应。
                byte flowStatus = (byte)(pci & 0x0F);
                _log?.Debug($"[ISO-TP] 收到 FC 帧 flowStatus=0x{flowStatus:X}，等待数据帧");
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
            _log?.Warn($"[ISO-TP] 非预期帧 type={type} pci=0x{pci:X2}，返回原始帧");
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

            //   首帧可用数据 = 帧总长 - 2 字节 PCI
            //   经典 CAN: 8-2=6 字节; CAN FD: 12~64-2=10~62 字节
            int firstDataLen = Math.Min(firstFrame.Length - 2, totalLen);
            Array.Copy(firstFrame, 2, result, 0, firstDataLen);
            offset += firstDataLen;

            // ★ 先预注册 CF 接收器，再发送 FC，消除竞态窗口。
            //    ECU 收到 FC 后会立即发送 CF，如果 receiver 尚未注册，
            //    CanControllerAdapter._pendingQueues 中无等待者，CF 将被静默丢弃。
            var fc = new byte[] { 0x30, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };
            Task<byte[]> nextCfTask = _adapter.ReceiveAsync(_rxId, cfTimeoutMs, ct);
            await _adapter.SendAsync(_txId, fc, false, isCanFd: false, ct);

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
