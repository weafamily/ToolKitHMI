using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Services;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Common;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Uds.Core
{
    /// <summary>
    /// <b>ISO 15765-2 传输层 (ISO-TP)</b> — 状态机驱动架构。
    ///
    /// 架构分层:
    ///   UdsTransportLayer     — 重试循环 + 公共 API
    ///     ↓ IsoTpStateMachine  — 状态机驱动发送/接收
    ///       ↓ IsoTpFrameParser/Encoder — 帧解析/编码（纯函数）
    ///         ↓ ICanControllerAdapter   — CAN 硬件抽象
    ///
    /// 帧格式由 <see cref="_connectionConfig"/> 中的 FdFrame 标志决定:
    ///   true:  CAN FD 格式（最大 64 字节，SF escape 编码）
    ///   false: 经典 CAN 格式（最大 8 字节）
    /// </summary>
    public class UdsTransportLayer : IDisposable
    {
        private readonly ICanControllerAdapter _adapter;
        private readonly ILogService? _log;
        private int _channel = -1;
        private uint _txId;
        private uint _rxId;
        private UdsConnectionConfig? _connectionConfig;
        private bool _isOpen;
        private bool _disposed;

        public bool IsOpen => _isOpen && !_disposed;
        public uint TxId => _txId;
        public uint RxId => _rxId;
        public bool FdFrame => _connectionConfig?.FdFrame ?? true;
        public bool FdBrs => _connectionConfig?.FdBrs ?? true;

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
            _connectionConfig = new UdsConnectionConfig { FdFrame = useCanFd, FdBrs = true };
            _isOpen = true;
        }

        public void Open(int channel, uint txId, uint rxId, bool fdFrame, bool bitRateSwitch)
        {
            _channel = channel;
            _txId = txId;
            _rxId = rxId;
            _connectionConfig = new UdsConnectionConfig { FdFrame = fdFrame, FdBrs = bitRateSwitch };
            _isOpen = true;
        }

        public void Open(int channel, uint txId, uint rxId, UdsConnectionConfig config)
        {
            _channel = channel;
            _txId = txId;
            _rxId = rxId;
            _connectionConfig = config ?? throw new ArgumentNullException(nameof(config));
            _isOpen = true;
        }

        public void Close()
        {
            _isOpen = false;
            _channel = -1;
        }

        /// <summary>
        /// 热更新收发 CAN ID — 仅更新字段，不重置会话。
        /// </summary>
        public void UpdateIds(uint txId, uint rxId)
        {
            ThrowIfNotOpen();
            _txId = txId;
            _rxId = rxId;
        }

        // ═══════════════════════════════════════════════════════════
        //  公共 API
        // ═══════════════════════════════════════════════════════════

        /// <summary>
        /// 发送 UDS 请求并等待响应 — 包含重试循环。
        /// 单帧请求在发送前预注册接收等待者（消除响应早到丢帧），超时计时统一在发送完成后才开始，
        /// 确保 ECU 有完整的响应时间；多帧请求因 FC 与响应共用 RxId 而不预注册（依赖帧缓存兜底）。
        /// </summary>
        /// <param name="allowRetry">
        /// 是否允许传输层在 P2 超时后重发请求。
        ///   true（默认）— 超时后按 <see cref="UdsTiming.MaxRetries"/> 重发（标准服务适用）；
        ///   false — 仅发送一次，超时即放弃（用于安全访问 RequestSeed 等
        ///           不可重发的握手步骤，避免重复请求干扰 ECU 安全状态机）。
        /// </param>
        public async Task<IsoTpTransactionResult> AsyncSendAndWait(byte[] data, int timeoutMs, CancellationToken ct = default, bool allowRetry = true)
        {
            ThrowIfNotOpen();

            var lastException = (Exception?)null;
            // 实测帧累计（含全部重试的发送帧）：成功路径随结果返回；
            // 超时路径经 UdsTransportTimeoutException 携带抛出——显示层据此以
            // 实测帧渲染请求列（含重发），替代按编码规则合成的推测帧
            var accumulatedLogs = new List<IsoTpFrameLog>();
            int maxRetry = allowRetry ? UdsTiming.MaxRetries : 0;
            for (int retry = 0; retry <= maxRetry; retry++)
            {
                ct.ThrowIfCancellationRequested();
                if (retry > 0)
                {
                    await Task.Delay(UdsTiming.RetryDelayMs, ct);
                    _log?.Warn($"[ISO-TP] 响应超时后重试 retry={retry}/{UdsTiming.MaxRetries}，重新发送请求 (timeoutMs={timeoutMs})");
                }

                _adapter.ClearFrameBuffer(_rxId);
                _adapter.ClearPendingReceivers(_rxId);

                // 本轮发送状态机提到 try 外：响应等待超时时其 FrameLogs（已实测上总线的
                // 请求帧）仍可在 catch 中累计，供异常携带
                var sendStm = CreateStateMachine();

                try
                {
                    int sfMax = IsoTpFrameEncoder.GetSingleFrameMaxData(
                        FdFrame, _connectionConfig?.IsExtendedAddressing ?? false);
                    bool isMultiFrame = data.Length > sfMax;

                    byte[] rawResponse;

                    if (!isMultiFrame)
                    {
                        // 响应早到竞态修复（单帧）：接收等待者必须在请求上总线<b>之前</b>注册。
                        // 原实现为「先发送 → 再注册接收」，发送完成到注册之间即使只有微秒级窗口，
                        // ECU 的亚毫秒级响应也可能落在此窗口内，被 OnMessageReceived
                        // 当作无等待者的帧直接丢弃（也未进帧缓存兜底，因该 CAN ID 尚无队列条目），
                        // 必然耗尽 P2 超时并重发一次。
                        // 注册与计时解耦：BeginReceive 只入队等待者（不起算计时），
                        // AsyncWait 在发送完成后才起算响应超时——ECU 仍获得完整 timeoutMs。
                        using var rxHandle = _adapter.BeginReceive(_rxId, ct);

                        await sendStm.AsyncSend(data, ct);
                        rawResponse = await rxHandle.AsyncWait(timeoutMs, ct);
                    }
                    else
                    {
                        // 多帧请求：ECU 的流控帧（FC）与响应帧共用 _rxId，发送阶段的 FC 等待
                        // 必须独占接收队列首部（状态机内部 AsyncReceive 注册的等待者需先收到 FC），
                        // 故此处不得预注册响应等待者。此路径的响应早到由适配器帧缓存兜底——
                        // FC 等待已建立该 CAN ID 的队列条目，早到帧会被缓存并由下方 AsyncReceive 取回。
                        await sendStm.AsyncSend(data, ct);
                        rawResponse = await _adapter.AsyncReceive(_rxId, timeoutMs, ct);
                    }
                    int pciIndex = (_connectionConfig?.IsExtendedAddressing ?? false) ? 1 : 0;
                    _log?.Debug($"[ISO-TP] 收到原始帧 len={rawResponse.Length}"
                                + (rawResponse.Length > pciIndex ? $" pci=0x{rawResponse[pciIndex]:X2}" : string.Empty)
                                + $" raw[0..19]={BitConverter.ToString(rawResponse, 0, Math.Min(rawResponse.Length, 20)).Replace("-", " ")}"
                                + $"{(rawResponse.Length > 20 ? "..." : "")}");

                    var recvStm = CreateStateMachine();
                    var result = await recvStm.AsyncProcessResponse(rawResponse, timeoutMs, ct);
                    _log?.Debug($"[ISO-TP] 解包完成 len={result.Length}"
                                + (result.Length > 0 ? $" data=0x{result[0]:X2}..." : string.Empty));

                    accumulatedLogs.AddRange(sendStm.FrameLogs);
                    accumulatedLogs.AddRange(recvStm.FrameLogs);

                    return new IsoTpTransactionResult
                    {
                        ResponseData = result,
                        FrameLogs = accumulatedLogs.AsReadOnly()
                    };
                }
                catch (OperationCanceledException) { throw; }
                catch (TimeoutException)
                {
                    _log?.Warn($"[ISO-TP] retry={retry} 响应超时 ({timeoutMs}ms)");
                    // 累计本轮已实测上总线的请求帧（含重发）——超时异常携带实测帧日志
                    accumulatedLogs.AddRange(sendStm.FrameLogs);
                    lastException = new UdsTransportTimeoutException(
                        $"响应超时 ({timeoutMs}ms)", accumulatedLogs.AsReadOnly());
                }
                catch (UdsTransportException ex) { _log?.Warn($"[ISO-TP] 传输异常: {ex.Message}"); lastException = new UdsTransportException("传输错误"); }
                catch (Exception ex) { _log?.Error(ex, "[ISO-TP] 未预期的异常"); lastException = ex; }
            }
            // 超时路径：错误信息注明重发次数（诊断日志 StatusDetail 呈现）；
            // 帧级证据（全部重发帧）经 FrameLogs 携带（不合成进响应列）
            throw lastException switch
            {
                UdsTransportTimeoutException timeoutEx => new UdsTransportTimeoutException(
                    maxRetry == 0
                        ? timeoutEx.Message
                        : $"{timeoutEx.Message}，已重发 {maxRetry} 次仍无响应",
                    timeoutEx.FrameLogs),
                null => new TimeoutException("请求失败（已达最大重试次数）"),
                _ => lastException
            };
        }

        /// <summary>
        /// 仅等待下一帧响应（不发送请求）— 用于 NRC 0x78 后继续等待。
        /// </summary>
        public async Task<IsoTpTransactionResult> AsyncReceiveNextResponse(int timeoutMs, CancellationToken ct = default)
        {
            ThrowIfNotOpen();

            // ★ 0x78 竞态修复：移除入口处的 ClearFrameBuffer——0x78 后 ECU 可能已紧随
            //    发送最终响应帧，该帧可能已缓存到 _frameBuffer，应让 AsyncReceive 先查缓存
            //    拾取它。仅在重试路径（前一 receiver 超时后）清空过期帧，避免污染本次重试。
            var lastException = (Exception?)null;
            for (int retry = 0; retry <= UdsTiming.MaxRetries; retry++)
            {
                ct.ThrowIfCancellationRequested();
                if (retry > 0)
                {
                    await Task.Delay(UdsTiming.RetryDelayMs, ct);
                    // ★ 仅重试时清空：前一 receiver 超时说明等待失败，
                    //    缓存中的帧是迟到帧，应清除避免污染本次重试
                    _adapter.ClearFrameBuffer(_rxId);
                }

                // 清理上次等待超时残留的已取消接收器，避免干扰后续等待
                _adapter.ClearPendingReceivers(_rxId);

                try
                {
                    var stm = CreateStateMachine();
                    var result = await stm.AsyncReceive(timeoutMs, ct);
                    _log?.Debug($"[ISO-TP] 后续响应解包完成 len={result.Length}"
                                + (result.Length > 0 ? $" data=0x{result[0]:X2}..." : string.Empty));
                    return new IsoTpTransactionResult
                    {
                        ResponseData = result,
                        FrameLogs = stm.FrameLogs
                    };
                }
                catch (OperationCanceledException) { throw; }
                catch (TimeoutException)
                {
                    _log?.Warn($"[ISO-TP] 后续响应 retry={retry} 等待超时 ({timeoutMs}ms)");
                    lastException = new TimeoutException($"响应超时 ({timeoutMs}ms)");
                }
                catch (UdsTransportException ex) { _log?.Warn($"[ISO-TP] 传输异常: {ex.Message}"); lastException = new UdsTransportException("传输错误"); }
                catch (Exception ex) { _log?.Error(ex, "[ISO-TP] 未预期的异常"); lastException = ex; }
            }
            throw lastException ?? new TimeoutException("等待后续响应失败（已达最大重试次数）");
        }

        /// <summary>仅发送帧不等待响应 — 用于功能寻址 TesterPresent</summary>
        public async Task AsyncSendFramesWithoutWait(byte[] data, CancellationToken ct)
        {
            ThrowIfNotOpen();
            await AsyncSend(data, ct);
        }

        /// <summary>仅发送帧不等待响应，使用指定 CAN ID（功能寻址）</summary>
        public async Task AsyncSendFramesWithoutWait(uint canId, byte[] data, CancellationToken ct)
        {
            ThrowIfNotOpen();
            byte? addressExtension = (_connectionConfig?.IsExtendedAddressing ?? false)
                ? (byte)_connectionConfig!.AddressExtension
                : null;
            int sfMax = IsoTpFrameEncoder.GetSingleFrameMaxData(FdFrame, addressExtension.HasValue);
            if (data.Length > sfMax)
                throw new InvalidOperationException("功能寻址不支持多帧");

            var (frame, isCanFd) = IsoTpFrameEncoder.EncodeSingleFrame(data, FdFrame, addressExtension);
            bool isExtendedId = canId > 0x7FF;
            // 功能寻址只发不等：不得在发送后插入固定 N_As 睡眠（每次调用白等 25ms）。
            await _adapter.AsyncSend(canId, frame, isExtendedId, isCanFd, isCanFd && FdBrs, ct);
        }

        // ═══════════════════════════════════════════════════════════
        //  内部方法
        // ═══════════════════════════════════════════════════════════

        /// <summary>
        /// 创建状态机时必须把打开的连接配置整体传入——BS/STmin/N_Bs/N_Cr 均由
        /// <see cref="_connectionConfig"/> 决定，若只传 FdFrame 标志会让这些时序参数
        /// 静默回落到默认值（ECU 与配置不一致时表现为 FC/CF 时序异常）。
        /// </summary>
        private IsoTpStateMachine CreateStateMachine() =>
            _connectionConfig != null
                ? new IsoTpStateMachine(_adapter, _connectionConfig, _txId, _rxId, _log)
                : new IsoTpStateMachine(_adapter, FdFrame, FdBrs, _txId, _rxId, _log);

        /// <summary>发送 UDS 数据（通过状态机）</summary>
        private async Task AsyncSend(byte[] data, CancellationToken ct)
        {
            var stm = CreateStateMachine();
            await stm.AsyncSend(data, ct);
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
}
