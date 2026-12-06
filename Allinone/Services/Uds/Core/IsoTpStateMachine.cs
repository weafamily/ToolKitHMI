using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Common;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Uds.Core
{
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
        private int ConfigN_AsMs => _connectionConfig.N_AsTimeoutMs > 0
            ? _connectionConfig.N_AsTimeoutMs
            : UdsTiming.N_AsMs;
        private int ConfigN_ArMs => _connectionConfig.N_ArTimeoutMs > 0
            ? _connectionConfig.N_ArTimeoutMs
            : UdsTiming.N_ArMs;
        private int ConfigMaxFCWaitFrames => _connectionConfig.MaxFCWaitFrames >= 0
            ? _connectionConfig.MaxFCWaitFrames
            : UdsTiming.MaxFCWaitFrames;

        /// <summary>
        /// 扩展寻址地址字节；Normal 模式返回 null（帧内不加 N_TA）。
        /// </summary>
        private byte? AddressExtension =>
            _connectionConfig.IsExtendedAddressing ? (byte)_connectionConfig.AddressExtension : null;

        /// <summary>
        /// 连续帧等待窗口 — ISO 15765-2 的 N_Cr（相邻 CF 之间的接收超时），
        /// 每收到一帧 CF 后重新起算（每次 AsyncReceive 单独计时）。
        /// 配置为 0/负数时回退到调用方超时，兼容未配置 N_Cr 的旧连接配置。
        /// </summary>
        private int ConsecutiveFrameTimeoutMs(int fallbackMs) =>
            ConfigN_CrMs > 0 ? ConfigN_CrMs : fallbackMs;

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
            // P2-2：按方向校验 SID——发送帧是请求 SID(0x00-0x3F)，接收帧是响应 SID(0x40-0x7F)
            var sidScope = direction == IsoTpFrameDirection.Send
                ? IsoTpFrameParser.SidScope.Request
                : IsoTpFrameParser.SidScope.Response;
            var frame = IsoTpFrameParser.Parse(rawData, FdFrame, sidScope, AddressExtension);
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
        public async Task AsyncSend(byte[] data, CancellationToken ct)
        {
            int sfMax = IsoTpFrameEncoder.GetSingleFrameMaxData(FdFrame, AddressExtension.HasValue);

            if (data.Length <= sfMax)
                await AsyncSendSingleFrame(data, ct);
            else
                await AsyncSendMultiFrame(data, ct);
        }

        // ── 发送: 单帧 ──

        private async Task AsyncSendSingleFrame(byte[] data, CancellationToken ct)
        {
            var (frame, isCanFd) = IsoTpFrameEncoder.EncodeSingleFrame(data, FdFrame, AddressExtension);
            Transition(IsoTpState.SendSF_WaitResponse);
            await AsyncSendFrameWithConfirmation(frame, isCanFd, ConfigN_AsMs, ct);
            LogFrame(IsoTpFrameDirection.Send, _txId, frame);
            Transition(IsoTpState.Idle);
        }

        /// <summary>
        /// 发送一帧并施加 ISO 15765-2 的发送确认超时（N_As / N_Ar）。
        ///
        /// N_As 是发送方（SF/FF/CF）等待「帧发送确认」的上限，N_Ar 是接收方发送 FC 时的
        /// 对应上限；二者均为超时上限，而非发送后的固定延时。适配器
        /// <see cref="ICanControllerAdapter.AsyncSend"/> 内部等待驱动总线 ACK（WaitForAck），
        /// 本方法用 N_As/N_Ar 窗口约束该等待，超时即判定传输失败并中止本次事务。
        /// 驱动不支持总线 ACK 时仅返回「已入队」语义，无法进一步收紧，保持降级行为。
        /// </summary>
        private async Task AsyncSendFrameWithConfirmation(
            byte[] frame, bool isCanFd, int confirmationTimeoutMs, CancellationToken ct)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(confirmationTimeoutMs);
            try
            {
                await _adapter.AsyncSend(
                    _txId, frame, IsExtendedId(_txId), isCanFd, isCanFd && FdBrs, timeoutCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new UdsTransportException(
                    $"发送确认超时（N_As/N_Ar {confirmationTimeoutMs}ms）：帧未在窗口内完成发送确认");
            }
        }

        // ── 发送: 多帧 (FF → WaitFC → CF) ──

        private async Task AsyncSendMultiFrame(byte[] data, CancellationToken ct)
        {
            // 经典 CAN 的 FF_DL 只有 12 位（4095）；CAN FD 可用 32 位转义首帧承载更大 PDU
            int maxPduSize = UdsTiming.GetMaxPduSize(FdFrame);
            if (data.Length > maxPduSize)
                throw new UdsTransportException($"PDU 长度 {data.Length} 超过上限 {maxPduSize}");

            int totalLen = data.Length;
            bool extended = AddressExtension.HasValue;
            int ffMaxData = IsoTpFrameEncoder.GetFirstFrameMaxData(FdFrame, totalLen, extended);
            int cfMaxData = IsoTpFrameEncoder.GetConsecutiveFrameMaxData(FdFrame, extended);

            // ── FF ──
            var (ffFrame, ffIsCanFd) = IsoTpFrameEncoder.EncodeFirstFrame(data, totalLen, FdFrame, AddressExtension);
            int firstDataLen = Math.Min(data.Length, ffMaxData);
            Transition(IsoTpState.SendFF_WaitFC);
            await AsyncSendFrameWithConfirmation(ffFrame, ffIsCanFd, ConfigN_AsMs, ct);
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
                    await AsyncSendFrameWithConfirmation(ffFrame, ffIsCanFd, ConfigN_AsMs, ct);
                    LogFrame(IsoTpFrameDirection.Send, _txId, ffFrame);
                }

                try
                {
                    var fc = await AsyncReceiveFlowControl(ConfigN_BsMs, ct);
                    // ISO 15765-2 流控帧语义：BlockSize=0 表示「后续连续帧不再需要流控」，
                    // 必须按无限块处理；不得回退为本地配置的块大小（否则会额外等待 FC）。
                    blockSize = fc.BlockSize;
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
                        data, offset, cfLen, seqNum, FdFrame, AddressExtension);
                    await AsyncSendFrameWithConfirmation(cfFrame, cfIsCanFd, ConfigN_AsMs, ct);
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
                            var nextFc = await AsyncReceiveFlowControl(ConfigN_BsMs, ct);
                            if (nextFc.FlowStatus != FlowStatus.ContinueToSend)
                                throw new UdsTransportException($"流控错误: {nextFc.FlowStatus}");
                            // ISO 15765-2：接收方可在每个 FC 中重新指定 BS/STmin，
                            // 发送方必须采用最近一次 FC 的值（0 分别表示无限块/无间隔）。
                            blockSize = nextFc.BlockSize;
                            stMinDelayMs = ParseStMin(nextFc.STmin);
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
        public async Task<byte[]> AsyncReceive(int timeoutMs, CancellationToken ct)
        {
            Transition(IsoTpState.Recv_WaitFrame);

            var rawFrame = await _adapter.AsyncReceive(_rxId, timeoutMs, ct);
            return await AsyncProcessResponse(rawFrame, timeoutMs, ct);
        }

        /// <summary>
        /// 处理已接收的原始帧 — 解析后若为 FF 多帧响应则继续接收后续 CF。
        /// 用于 AsyncSendAndWait 中避免双重接收 bug。
        /// </summary>
        public async Task<byte[]> AsyncProcessResponse(byte[] rawFrame, int timeoutMs, CancellationToken ct)
        {
            LogFrame(IsoTpFrameDirection.Receive, _rxId, rawFrame);
            var frame = IsoTpFrameParser.Parse(rawFrame, FdFrame, IsoTpFrameParser.SidScope.Response, AddressExtension);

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
                return await AsyncReceiveMultiFrame(frame, timeoutMs, ct);
            }

            // FC → 等待下一帧（ECU 先发 FC 的情况）
            if (frame.Kind == IsoTpFrameKind.FlowControl)
            {
                _log?.Debug("[STM] 收到 FC 帧，等待数据帧");
                var nextRaw = await _adapter.AsyncReceive(_rxId, ConsecutiveFrameTimeoutMs(timeoutMs), ct);
                LogFrame(IsoTpFrameDirection.Receive, _rxId, nextRaw);
                var nextFrame = IsoTpFrameParser.Parse(nextRaw, FdFrame, IsoTpFrameParser.SidScope.Response, AddressExtension);

                if (nextFrame.IsSingleFrame)
                {
                    Transition(IsoTpState.Done);
                    Transition(IsoTpState.Idle);
                    return nextFrame.Data;
                }
                if (nextFrame.IsFirstFrame)
                    return await AsyncReceiveMultiFrame(nextFrame, timeoutMs, ct);

                throw new UdsTransportException($"FC 后收到非预期帧: {nextFrame.Kind}");
            }

            // P1-11 ④：非预期帧抛传输异常（由传输层重试逻辑处理），
            // 不得把原始帧当最终响应返回——避免总线杂帧/孤立 CF 被解析为假响应
            _log?.Warn($"[STM] 非预期帧: {frame.Kind} pci=0x{frame.Pci:X2}");
            Transition(IsoTpState.Idle);
            throw new UdsTransportException($"收到非预期帧: {frame.Kind} pci=0x{frame.Pci:X2}");
        }

        /// <summary>
        /// 发送 FC.OVFLW（溢出）流控帧，通知发送方本端无法接收该长度。
        /// 发送失败只记录日志，不覆盖原始的“长度超限”异常；取消异常按原样上抛。
        /// </summary>
        private async Task AsyncSendOverflowFlowControl(CancellationToken ct)
        {
            try
            {
                var (fcFrame, fcIsCanFd) = IsoTpFrameEncoder.EncodeFlowControl(
                    FlowStatus.Overflow, blockSize: 0, stMin: 0, FdFrame, AddressExtension);
                Transition(IsoTpState.RecvFF_SendFC);
                await AsyncSendFrameWithConfirmation(fcFrame, fcIsCanFd, ConfigN_ArMs, ct);
                LogFrame(IsoTpFrameDirection.Send, _txId, fcFrame);
                _log?.Info($"[STM] 多帧响应超限，已发送 FC.OVFLW (PCI=0x{fcFrame[AddressExtension.HasValue ? 1 : 0]:X2})");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log?.Warn($"[STM] FC.OVFLW 发送失败: {ex.Message}");
            }
            finally
            {
                Transition(IsoTpState.Idle);
            }
        }

        // ── 接收: 多帧 (FF → SendFC → RecvCF) ──

        private async Task<byte[]> AsyncReceiveMultiFrame(IsoTpFrame ff, int cfTimeoutMs, CancellationToken ct)
        {
            // CF 间等待使用 ISO 15765-2 N_Cr（而非整个响应的 P2* 超时）：
            // 每帧接收都重新开一个 N_Cr 窗口，ECU 单帧拖过 N_Cr 即判定传输中断。
            int nCrTimeoutMs = ConsecutiveFrameTimeoutMs(cfTimeoutMs);
            int totalLen = ff.TotalLen;
            if (totalLen <= 0)
                throw new UdsTransportException($"多帧响应长度异常: {totalLen}");

            int maxPduSize = UdsTiming.GetMaxPduSize(FdFrame);
            if (totalLen > maxPduSize)
            {
                // ISO 15765-2：接收方缓冲不足时必须先回 FC.OVFLW，再终止本次接收，
                // 避免发送方继续等待 FC 直至 N_Bs 超时。
                await AsyncSendOverflowFlowControl(ct);
                throw new UdsTransportException(
                    $"多帧响应长度 {totalLen} 超出接收上限 {maxPduSize}，已发送 FC.OVFLW");
            }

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

            // 标准 CF 数据从 byte1 开始；扩展寻址时首字节为 N_TA，数据从 byte2 开始
            int cfDataOffset = AddressExtension.HasValue ? 2 : 1;

            // ★ 先注册 CF 接收等待者（不启动超时计时），再发送 FC：
            //   既消除「FC 上总线后 ECU 立即回 CF」时等待者尚未入队的竞态，
            //   又保证 N_Cr（相邻 CF 接收超时）自 FC 发送完成之后起算。
            ICanReceiveHandle? nextCfHandle = null;
            try
            {
                nextCfHandle = _adapter.BeginReceive(_rxId, ct);

                Transition(IsoTpState.RecvFF_SendFC);
                // BlockSize 与 STmin 均使用配置值（BlockSize 默认 0=不限制，STmin 默认 10ms），
                // 与标准数据流一致，避免 ECU 以最快速度连续回传 CF 帧
                var (fcFrame, fcIsCanFd) = IsoTpFrameEncoder.EncodeFlowControl(
                    FlowStatus.ContinueToSend, (byte)ConfigBlockSize, (byte)ConfigSTminMs, FdFrame, AddressExtension);
                await AsyncSendFrameWithConfirmation(fcFrame, fcIsCanFd, ConfigN_ArMs, ct);
                LogFrame(IsoTpFrameDirection.Send, _txId, fcFrame);

                // FC 已发送完成，N_Cr 从此处起算
                Task<byte[]> nextCfTask = nextCfHandle.AsyncWait(nCrTimeoutMs, ct);

                // ── 接收 CF ──
                Transition(IsoTpState.RecvCF);
                int seqNum = 1;
                int blockSize = ConfigBlockSize;
                int receivedInBlock = 0;

                while (offset < totalLen)
                {
                    ct.ThrowIfCancellationRequested();
                    var cfRaw = await nextCfTask;

                    if (cfRaw == null || cfRaw.Length < 1)
                        throw new UdsTransportException("收到空 CF 帧");

                    LogFrame(IsoTpFrameDirection.Receive, _rxId, cfRaw);
                    var cf = IsoTpFrameParser.Parse(cfRaw, FdFrame, IsoTpFrameParser.SidScope.Response, AddressExtension);

                    // ISO 15765-2：CF 必须帧类型正确且序号严格递增，否则必须中止本次传输。
                    // 迟到的 FC/FF 若被当作 CF 复制，会静默污染最终响应。
                    if (cf.Kind != IsoTpFrameKind.ConsecutiveFrame)
                        throw new UdsTransportException(
                            $"期望 CF 帧，收到 {cf.Kind} (PCI=0x{cf.Pci:X2})");

                    int expectedSeq = seqNum & 0x0F;
                    if (cf.SequenceNumber != expectedSeq)
                        throw new UdsTransportException(
                            $"CF 序列号错误: 期望 {expectedSeq}, 收到 {cf.SequenceNumber} (offset={offset}/{totalLen})");

                    // 标准 CF 数据从 byte1 开始
                    int available = cfRaw.Length - cfDataOffset;
                    if (available <= 0)
                        throw new UdsTransportException("CF 帧没有有效数据");

                    int dataLen = Math.Min(available, totalLen - offset);
                    Array.Copy(cfRaw, cfDataOffset, result, offset, dataLen);
                    offset += dataLen;
                    seqNum++;
                    receivedInBlock++;

                    if (offset >= totalLen)
                        break;

                    // 先注册下一帧等待者（不启动计时）：块边界需先发 FC，
                    // N_Cr 同样自 FC 发送完成后起算；普通推进则立即进入等待。
                    nextCfHandle.Dispose();
                    nextCfHandle = _adapter.BeginReceive(_rxId, ct);

                    if (blockSize > 0 && receivedInBlock >= blockSize)
                    {
                        receivedInBlock = 0;
                        var (blockFcFrame, blockFcIsCanFd) = IsoTpFrameEncoder.EncodeFlowControl(
                            FlowStatus.ContinueToSend, (byte)blockSize, (byte)ConfigSTminMs, FdFrame, AddressExtension);
                        await AsyncSendFrameWithConfirmation(blockFcFrame, blockFcIsCanFd, ConfigN_ArMs, ct);
                        LogFrame(IsoTpFrameDirection.Send, _txId, blockFcFrame);
                    }

                    nextCfTask = nextCfHandle.AsyncWait(nCrTimeoutMs, ct);
                }
            }
            catch
            {
                // 中止/超时/序号错误时清掉已预注册的接收器，避免它吞掉下一次请求的响应。
                _adapter.ClearPendingReceivers(_rxId);
                Transition(IsoTpState.Idle);
                throw;
            }
            finally
            {
                nextCfHandle?.Dispose();
            }

            Transition(IsoTpState.Done);
            Transition(IsoTpState.Idle);
            return result;
        }

        // ── 工具方法 ──

        /// <summary>
        /// 等待一个有效的 FC 帧。FC.WAIT 是 ISO 15765-2 的正常流控，
        /// 每个 WAIT 重新开启一个 N_Bs 等待窗口；超过 WFTmax 才判定失败。
        /// 超时（TimeoutException）由调用方决定是否重发 FF/重试。
        /// </summary>
        private async Task<IsoTpFrame> AsyncReceiveFlowControl(int timeoutMs, CancellationToken ct)
        {
            int waitFrames = 0;
            while (true)
            {
                // FC 等待超时后，已取消的接收器会残留在队列中；下一次 FC 到达时会被
                // 当作「迟到帧」丢弃。每次（重）等待前主动清理，保证重试能收到新的 FC。
                // 本方法仅用于多帧请求发送阶段，此时没有需要保留的响应等待者（0x31/0x36 多帧请求）。
                _adapter.ClearPendingReceivers(_rxId);
                var fcRaw = await _adapter.AsyncReceive(_rxId, timeoutMs, ct);
                LogFrame(IsoTpFrameDirection.Receive, _rxId, fcRaw);
                var fc = IsoTpFrameParser.Parse(fcRaw, FdFrame, IsoTpFrameParser.SidScope.Response, AddressExtension);

                if (fc.Kind != IsoTpFrameKind.FlowControl)
                    throw new UdsTransportException($"期望 FC 帧，收到 {fc.Kind}");

                switch (fc.FlowStatus)
                {
                    case FlowStatus.ContinueToSend:
                        return fc;

                    case FlowStatus.Wait:
                        if (++waitFrames > ConfigMaxFCWaitFrames)
                            throw new UdsTransportException(
                                $"ECU 连续返回 FC.WAIT，超过 WFTmax={ConfigMaxFCWaitFrames}");
                        _log?.Debug($"[STM] 收到 FC.WAIT ({waitFrames}/{ConfigMaxFCWaitFrames})，继续等待 N_Bs");
                        continue;

                    case FlowStatus.Overflow:
                        throw new UdsTransportException("ECU 流控溢出 (FC.OVFLW)");

                    default:
                        throw new UdsTransportException($"未知流控状态: {fc.FlowStatus}");
                }
            }
        }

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
