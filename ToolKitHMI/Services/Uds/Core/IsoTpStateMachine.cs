using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Services.Uds.Core
{
    // ═══════════════════════════════════════════════════════════════
    //  状态定义
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// ISO-TP 传输层状态。
    ///
    /// 状态转换图:
    ///
    ///  发送路径:
    ///    Idle → SendSF ──────────────────────────→ Done
    ///    Idle → SendFF → WaitFC → SendCF ────────→ Done
    ///                              ↑   (blockSize>0 时回到 WaitFC)
    ///
    ///  接收路径:
    ///    Idle → RecvSF ──────────────────────────→ Done
    ///    Idle → RecvFF → SendFC → RecvCF ────────→ Done
    ///                              ↑   (还有数据时继续 RecvCF)
    /// </summary>
    public enum IsoTpState
    {
        /// <summary>空闲，无活动事务</summary>
        Idle,

        // ── 发送状态 ──
        /// <summary>已发送 SF，等待响应</summary>
        SendSF_WaitResponse,
        /// <summary>已发送 FF，等待 ECU 流控帧</summary>
        SendFF_WaitFC,
        /// <summary>正在发送连续帧</summary>
        SendCF,

        // ── 接收状态 ──
        /// <summary>等待 ECU 响应帧</summary>
        Recv_WaitFrame,
        /// <summary>收到 FF，正在发送 FC</summary>
        RecvFF_SendFC,
        /// <summary>已发送 FC，正在接收连续帧</summary>
        RecvCF,

        /// <summary>事务完成</summary>
        Done,
        /// <summary>错误状态</summary>
        Error
    }

    // ═══════════════════════════════════════════════════════════════
    //  状态机
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// ISO-TP 状态机 — 用正式状态机驱动发送/接收事务。
    ///
    /// 设计原则:
    ///   1. 发送和接收分离 — SendTransaction / ReceiveTransaction
    ///   2. 帧格式由 UdsConnectionConfig.FdFrame 标志决定，不再启发式判断
    ///   3. 帧解析委托给 IsoTpFrameParser，编码委托给 IsoTpFrameEncoder
    ///   4. 状态转换通过 Transition 方法集中管理，便于调试和扩展
    /// </summary>
    public class IsoTpStateMachine
    {
        private readonly ICanControllerAdapter _adapter;
        private readonly ILogService? _log;
        private readonly UdsConnectionConfig _connectionConfig;
        private readonly uint _txId;
        private readonly uint _rxId;
        private readonly List<IsoTpFrameLog> _frameLogs = new();

        /// <summary>当前状态</summary>
        public IsoTpState State { get; private set; } = IsoTpState.Idle;

        /// <summary>本次事务的帧日志列表</summary>
        public IReadOnlyList<IsoTpFrameLog> FrameLogs => _frameLogs.AsReadOnly();

        private bool FdFrame => _connectionConfig.FdFrame;
        private bool FdBrs => _connectionConfig.FdBrs;
        private bool IsExtendedId(uint canId) => canId > 0x7FF;
        private int ConfigBlockSize => _connectionConfig.BlockSize;
        private int ConfigSTminMs => _connectionConfig.STminMs;
        private int ConfigN_BsMs => _connectionConfig.N_BsTimeoutMs;
        private int ConfigN_CrMs => _connectionConfig.N_CrTimeoutMs;

        public IsoTpStateMachine(ICanControllerAdapter adapter, bool fdFrame, bool fdBrs,
            uint txId, uint rxId, ILogService? log = null)
            : this(adapter, new UdsConnectionConfig { FdFrame = fdFrame, FdBrs = fdBrs }, txId, rxId, log)
        {
        }

        public IsoTpStateMachine(ICanControllerAdapter adapter, UdsConnectionConfig config,
            uint txId, uint rxId, ILogService? log = null)
        {
            _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
            _connectionConfig = config ?? throw new ArgumentNullException(nameof(config));
            _txId = txId;
            _rxId = rxId;
            _log = log;
        }

        // ── 状态转换 ──

        private void Transition(IsoTpState newState)
        {
            if (State == newState) return;
            _log?.Debug($"[STM] {State} → {newState}");
            State = newState;
        }

        private void LogFrame(IsoTpFrameDirection direction, uint canId, byte[] rawData)
        {
            var frame = IsoTpFrameParser.Parse(rawData, FdFrame);
            _frameLogs.Add(new IsoTpFrameLog
            {
                Direction = direction,
                CanId = canId,
                Kind = frame.Kind,
                Pci = frame.Pci,
                RawData = rawData.ToArray(),
                Timestamp = DateTime.Now.ToString("HH:mm:ss.fff")
            });
            _log?.Debug($"[STM] {direction} 0x{canId:X} [{frame.Kind}] PCI=0x{frame.Pci:X2} len={rawData.Length}");
        }

        // ═══════════════════════════════════════════════════════════
        //  发送事务
        // ═══════════════════════════════════════════════════════════

        /// <summary>
        /// 发送 UDS 请求数据 — 根据数据长度自动选择单帧/多帧路径。
        /// 返回后状态回到 Idle，调用方负责接收响应。
        /// </summary>
        public async Task SendAsync(byte[] data, CancellationToken ct)
        {
            int sfMax = IsoTpFrameEncoder.GetSingleFrameMaxData(FdFrame);

            if (data.Length <= sfMax)
                await SendSingleFrameAsync(data, ct);
            else
                await SendMultiFrameAsync(data, ct);
        }

        // ── 发送: 单帧 ──

        private async Task SendSingleFrameAsync(byte[] data, CancellationToken ct)
        {
            var (frame, isCanFd) = IsoTpFrameEncoder.EncodeSingleFrame(data, FdFrame);
            Transition(IsoTpState.SendSF_WaitResponse);
            await _adapter.SendAsync(_txId, frame, IsExtendedId(_txId), isCanFd, isCanFd && FdBrs, ct);
            LogFrame(IsoTpFrameDirection.Send, _txId, frame);
            await Task.Delay(UdsTiming.N_AsMs, ct);
            Transition(IsoTpState.Idle);
        }

        // ── 发送: 多帧 (FF → WaitFC → CF) ──

        private async Task SendMultiFrameAsync(byte[] data, CancellationToken ct)
        {
            if (data.Length > UdsTiming.MaxPduSize)
                throw new UdsTransportException($"PDU 长度 {data.Length} 超过上限 {UdsTiming.MaxPduSize}");

            int totalLen = data.Length;
            int ffMaxData = IsoTpFrameEncoder.GetFirstFrameMaxData(FdFrame);
            int cfMaxData = IsoTpFrameEncoder.GetConsecutiveFrameMaxData(FdFrame);

            // ── FF ──
            var (ffFrame, ffIsCanFd) = IsoTpFrameEncoder.EncodeFirstFrame(data, totalLen, FdFrame);
            int firstDataLen = Math.Min(data.Length, ffMaxData);
            Transition(IsoTpState.SendFF_WaitFC);
            await _adapter.SendAsync(_txId, ffFrame, IsExtendedId(_txId), ffIsCanFd, ffIsCanFd && FdBrs, ct);
            LogFrame(IsoTpFrameDirection.Send, _txId, ffFrame);

            // ── 等待 FC (带重试) ──
            byte blockSize = (byte)ConfigBlockSize;
            int stMinDelayMs = ConfigSTminMs;

            for (int retry = 0; retry <= UdsTiming.MaxRetries; retry++)
            {
                if (retry > 0)
                {
                    _log?.Warn($"[STM] FC 等待超时，重发 FF (第 {retry}/{UdsTiming.MaxRetries} 次)");
                    await Task.Delay(UdsTiming.RetryDelayMs, ct);
                    await _adapter.SendAsync(_txId, ffFrame, IsExtendedId(_txId), ffIsCanFd, ffIsCanFd && FdBrs, ct);
                    LogFrame(IsoTpFrameDirection.Send, _txId, ffFrame);
                }

                try
                {
                    var fcRaw = await _adapter.ReceiveAsync(_rxId, ConfigN_BsMs, ct);
                    LogFrame(IsoTpFrameDirection.Receive, _rxId, fcRaw);
                    var fc = IsoTpFrameParser.Parse(fcRaw, FdFrame);

                    if (fc.Kind != IsoTpFrameKind.FlowControl)
                        throw new UdsTransportException($"期望 FC 帧，收到 {fc.Kind}");

                    switch (fc.FlowStatus)
                    {
                        case FlowStatus.ContinueToSend: break;
                        case FlowStatus.Wait: throw new UdsTransportException("ECU 请求等待 (FC.WAIT)");
                        case FlowStatus.Overflow: throw new UdsTransportException("ECU 流控溢出 (FC.OVFLW)");
                    }

                    blockSize = fc.BlockSize > 0 ? fc.BlockSize : (byte)ConfigBlockSize;
                    stMinDelayMs = ParseStMin(fc.STmin);
                    break;
                }
                catch (TimeoutException)
                {
                    if (retry == UdsTiming.MaxRetries)
                        throw new UdsTransportException(
                            $"等待 FC 超时（已重试 {UdsTiming.MaxRetries} 次）");
                }
            }

            // ── 发送 CF ──
            Transition(IsoTpState.SendCF);
            int remaining = totalLen - firstDataLen;
            int offset = firstDataLen;
            byte seqNum = 1;
            int blockCount = 0;

            while (remaining > 0)
            {
                ct.ThrowIfCancellationRequested();

                int cfLen = Math.Min(remaining, cfMaxData);
                var (cfFrame, cfIsCanFd) = IsoTpFrameEncoder.EncodeConsecutiveFrame(
                        data, offset, cfLen, seqNum, FdFrame);
                    await _adapter.SendAsync(_txId, cfFrame, IsExtendedId(_txId), cfIsCanFd, cfIsCanFd && FdBrs, ct);
                    LogFrame(IsoTpFrameDirection.Send, _txId, cfFrame);

                seqNum = (byte)((seqNum + 1) & 0x0F);
                offset += cfLen;
                remaining -= cfLen;
                blockCount++;

                if (stMinDelayMs > 0 && remaining > 0)
                    await Task.Delay(stMinDelayMs, ct);

                // 块大小检查
                if (blockSize > 0 && blockCount >= blockSize && remaining > 0)
                {
                    for (int subRetry = 0; subRetry <= UdsTiming.MaxRetries; subRetry++)
                    {
                        if (subRetry > 0)
                            _log?.Warn($"[STM] 后续 FC 等待超时，重试 (第 {subRetry}/{UdsTiming.MaxRetries} 次)");

                        try
                        {
                            var nextFcRaw = await _adapter.ReceiveAsync(_rxId, ConfigN_BsMs, ct);
                            LogFrame(IsoTpFrameDirection.Receive, _rxId, nextFcRaw);
                            var nextFc = IsoTpFrameParser.Parse(nextFcRaw, FdFrame);
                            if (nextFc.Kind != IsoTpFrameKind.FlowControl)
                                throw new UdsTransportException($"期望 FC 帧，收到 {nextFc.Kind}");
                            if (nextFc.FlowStatus != FlowStatus.ContinueToSend)
                                throw new UdsTransportException($"流控错误: {nextFc.FlowStatus}");
                            blockCount = 0;
                            break;
                        }
                        catch (TimeoutException)
                        {
                            if (subRetry == UdsTiming.MaxRetries)
                                throw new UdsTransportException(
                                    $"等待后续 FC 帧超时（已重试 {UdsTiming.MaxRetries} 次）");
                        }
                    }
                }
            }

            Transition(IsoTpState.Idle);
        }

        // ══════════════════════════════════════════════════════════
        //  接收事务
        // ═══════════════════════════════════════════════════════════

        /// <summary>
        /// 接收 ECU 响应 — 等待原始帧后用状态机驱动多帧重组。
        /// </summary>
        public async Task<byte[]> ReceiveAsync(int timeoutMs, CancellationToken ct)
        {
            Transition(IsoTpState.Recv_WaitFrame);

            var rawFrame = await _adapter.ReceiveAsync(_rxId, timeoutMs, ct);
            return await ProcessResponseAsync(rawFrame, timeoutMs, ct);
        }

        /// <summary>
        /// 处理已接收的原始帧 — 解析后若为 FF 多帧响应则继续接收后续 CF。
        /// 用于 SendAndWaitAsync 中避免双重接收 bug。
        /// </summary>
        public async Task<byte[]> ProcessResponseAsync(byte[] rawFrame, int timeoutMs, CancellationToken ct)
        {
            LogFrame(IsoTpFrameDirection.Receive, _rxId, rawFrame);
            var frame = IsoTpFrameParser.Parse(rawFrame, FdFrame);

            _log?.Debug($"[STM] 处理响应帧: {frame.Kind} pci=0x{frame.Pci:X2} dataLen={frame.Data.Length} rawLen={frame.RawLength}");

            // SF → 直接返回
            if (frame.IsSingleFrame)
            {
                Transition(IsoTpState.Done);
                Transition(IsoTpState.Idle);
                return frame.Data;
            }

            // FF → 发送 FC → 接收 CF
            if (frame.IsFirstFrame)
            {
                return await ReceiveMultiFrameAsync(frame, timeoutMs, ct);
            }

            // FC → 等待下一帧（ECU 先发 FC 的情况）
            if (frame.Kind == IsoTpFrameKind.FlowControl)
            {
                _log?.Debug("[STM] 收到 FC 帧，等待数据帧");
                var nextRaw = await _adapter.ReceiveAsync(_rxId, timeoutMs, ct);
                LogFrame(IsoTpFrameDirection.Receive, _rxId, nextRaw);
                var nextFrame = IsoTpFrameParser.Parse(nextRaw, FdFrame);

                if (nextFrame.IsSingleFrame)
                {
                    Transition(IsoTpState.Done);
                    Transition(IsoTpState.Idle);
                    return nextFrame.Data;
                }
                if (nextFrame.IsFirstFrame)
                    return await ReceiveMultiFrameAsync(nextFrame, timeoutMs, ct);

                throw new UdsTransportException($"FC 后收到非预期帧: {nextFrame.Kind}");
            }

            // P1-11 ④：非预期帧抛传输异常（由传输层重试逻辑处理），
            // 不得把原始帧当最终响应返回——避免总线杂帧/孤立 CF 被解析为假响应
            _log?.Warn($"[STM] 非预期帧: {frame.Kind} pci=0x{frame.Pci:X2}");
            Transition(IsoTpState.Idle);
            throw new UdsTransportException($"收到非预期帧: {frame.Kind} pci=0x{frame.Pci:X2}");
        }

        // ── 接收: 多帧 (FF → SendFC → RecvCF) ──

        private async Task<byte[]> ReceiveMultiFrameAsync(IsoTpFrame ff, int cfTimeoutMs, CancellationToken ct)
        {
            int totalLen = ff.TotalLen;
            if (totalLen <= 0 || totalLen > UdsTiming.MaxPduSize)
                throw new UdsTransportException($"多帧响应长度异常: {totalLen}");

            var result = new byte[totalLen];
            int offset = 0;

            // 从 FF 提取首批数据
            int firstDataLen = Math.Min(ff.Data.Length, totalLen);
            Array.Copy(ff.Data, 0, result, 0, firstDataLen);
            offset += firstDataLen;

            if (offset >= totalLen)
            {
                _log?.Debug("[STM] FF 包含全部数据，无需 CF");
                Transition(IsoTpState.Done);
                Transition(IsoTpState.Idle);
                return result;
            }

            // ECU 非标准 FF (prefix=0x30/0x00/0x11): 隐式 CTS，不发送 FC
            bool isEcuFf = ff.Kind == IsoTpFrameKind.EcuFirstFrame;
            // PCI=0x11 的非标准 FF: CF 数据从 byte1 开始（标准格式）
            int cfDataOffset = 1;

            // ★ 先预注册 CF 接收器，再发送 FC，消除竞态窗口
            Task<byte[]> nextCfTask = _adapter.ReceiveAsync(_rxId, cfTimeoutMs, ct);

            if (!isEcuFf)
            {
                Transition(IsoTpState.RecvFF_SendFC);
                // BlockSize 与 STmin 均使用配置值（BlockSize 默认 0=不限制，STmin 默认 10ms），
                // 与标准数据流一致，避免 ECU 以最快速度连续回传 CF 帧
                var (fcFrame, fcIsCanFd) = IsoTpFrameEncoder.EncodeFlowControl(
                    FlowStatus.ContinueToSend, (byte)ConfigBlockSize, (byte)ConfigSTminMs, FdFrame);
                await _adapter.SendAsync(_txId, fcFrame, IsExtendedId(_txId), fcIsCanFd, fcIsCanFd && FdBrs, ct);
                LogFrame(IsoTpFrameDirection.Send, _txId, fcFrame);
            }

            // ── 接收 CF ──
            Transition(IsoTpState.RecvCF);
            int seqNum = 1;

            while (offset < totalLen)
            {
                ct.ThrowIfCancellationRequested();
                var cfRaw = await nextCfTask;

                if (cfRaw == null || cfRaw.Length < 1)
                    throw new UdsTransportException("收到空 CF 帧");

                LogFrame(IsoTpFrameDirection.Receive, _rxId, cfRaw);
                var cf = IsoTpFrameParser.Parse(cfRaw, FdFrame);

                // 标准 CF 数据从 byte1 开始
                int dataLen = Math.Min(cfRaw.Length - cfDataOffset, totalLen - offset);
                if (offset + dataLen < totalLen)
                    nextCfTask = _adapter.ReceiveAsync(_rxId, cfTimeoutMs, ct);

                // 序列号检查（仅警告，不中断）
                int expectedSeq = seqNum % 16;
                int actualSeq = cf.SequenceNumber;
                if (cf.Kind == IsoTpFrameKind.ConsecutiveFrame && actualSeq != expectedSeq)
                    _log?.Warn($"[STM] CF 序列号不匹配: 期望 {expectedSeq}, 收到 {actualSeq}");

                Array.Copy(cfRaw, cfDataOffset, result, offset, dataLen);
                offset += dataLen;
                seqNum++;
            }

            Transition(IsoTpState.Done);
            Transition(IsoTpState.Idle);
            return result;
        }

        // ── 工具方法 ──

        /// <summary>
        /// 解析 ECU 流控帧中的 STmin 字段为连续帧发送间隔（毫秒）。
        /// ISO 15765-2:2016 §9.2.3 STmin 编码规范:
        ///   0x00-0x7F: STmin 单位为 ms（0-127ms），0x00 表示无最小间隔要求
        ///   0x80-0xEF: 保留值
        ///   0xF1-0xF9: STmin 单位为 100μs（0.1-0.9ms）
        ///   0xFA-0xFF: 保留值
        /// 返回值用于 <see cref="Task.Delay(int, CancellationToken)"/>，最小粒度为 1ms，
        /// 因此 100μs 量级的值向上取整为 1ms（保守策略，避免压垮 ECU 接收缓冲）。
        /// </summary>
        private int ParseStMin(byte stMin)
        {
            // 0x00-0x7F: ms 单位，直接使用（0 表示无间隔要求，1-127 表示 1-127ms）
            if (stMin <= 0x7F) return stMin;

            // 0xF1-0xF9: 100μs 单位（0.1-0.9ms），Task.Delay 最小粒度 1ms，向上取整为 1ms
            if (stMin >= 0xF1 && stMin <= 0xF9) return 1;

            // 保留值（0x80-0xEF, 0xFA-0xFF）：回退到配置的默认 STmin
            return ConfigSTminMs;
        }
    }
}
