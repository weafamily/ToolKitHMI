using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Services;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Services.Uds.Core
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
        /// 超时计时在请求发送完成后才开始，确保 ECU 有完整的响应时间。
        /// </summary>
        public async Task<IsoTpTransactionResult> SendAndWaitAsync(byte[] data, int timeoutMs, CancellationToken ct = default)
        {
            ThrowIfNotOpen();

            var lastException = (Exception?)null;
            for (int retry = 0; retry <= UdsTiming.MaxRetries; retry++)
            {
                ct.ThrowIfCancellationRequested();
                if (retry > 0)
                {
                    await Task.Delay(UdsTiming.RetryDelayMs, ct);
                    _log?.Warn($"[ISO-TP] 响应超时后重试 retry={retry}/{UdsTiming.MaxRetries}，重新发送请求 (timeoutMs={timeoutMs})");
                }

                _adapter.ClearFrameBuffer(_rxId);
                _adapter.ClearPendingReceivers(_rxId);

                try
                {
                    int sfMax = IsoTpFrameEncoder.GetSingleFrameMaxData(FdFrame);
                    bool isMultiFrame = data.Length > sfMax;

                    var sendStm = CreateStateMachine();
                    byte[] rawResponse;

                    // 关键修复：超时计时在请求发送完成后才开始
                    // 原实现在接收任务注册时就开始计时，导致发送延迟（N_AsMs=25ms）消耗了响应超时时间
                    // 修复后：发送完成后才开始计时，ECU 有完整的 timeoutMs 时间响应
                    if (!isMultiFrame)
                    {
                        // 单帧：先发送（包含 N_AsMs 延迟），然后等待响应
                        // ECU 响应在发送后才会到达，所以在发送完成后再注册接收任务
                        await sendStm.SendAsync(data, ct);
                        
                        // 发送完成后再开始计时响应超时
                        rawResponse = await _adapter.ReceiveAsync(_rxId, timeoutMs, ct);
                    }
                    else
                    {
                        // 多帧：先发送，再等待响应
                        await sendStm.SendAsync(data, ct);
                        rawResponse = await _adapter.ReceiveAsync(_rxId, timeoutMs, ct);
                    }

                    _log?.Debug($"[ISO-TP] 收到原始帧 len={rawResponse.Length}"
                                + (rawResponse.Length > 0 ? $" pci=0x{rawResponse[0]:X2}" : string.Empty)
                                + $" raw[0..19]={BitConverter.ToString(rawResponse, 0, Math.Min(rawResponse.Length, 20)).Replace("-", " ")}"
                                + $"{(rawResponse.Length > 20 ? "..." : "")}");

                    var recvStm = CreateStateMachine();
                    var result = await recvStm.ProcessResponseAsync(rawResponse, timeoutMs, ct);
                    _log?.Debug($"[ISO-TP] 解包完成 len={result.Length}"
                                + (result.Length > 0 ? $" data=0x{result[0]:X2}..." : string.Empty));

                    var allLogs = new List<IsoTpFrameLog>();
                    allLogs.AddRange(sendStm.FrameLogs);
                    allLogs.AddRange(recvStm.FrameLogs);

                    return new IsoTpTransactionResult
                    {
                        ResponseData = result,
                        FrameLogs = allLogs.AsReadOnly()
                    };
                }
                catch (OperationCanceledException) { throw; }
                catch (TimeoutException)
                {
                    _log?.Warn($"[ISO-TP] retry={retry} 响应超时 ({timeoutMs}ms)");
                    lastException = new TimeoutException($"响应超时 ({timeoutMs}ms)");
                }
                catch (UdsTransportException ex) { _log?.Warn($"[ISO-TP] 传输异常: {ex.Message}"); lastException = new UdsTransportException("传输错误"); }
                catch (Exception ex) { _log?.Error(ex, "[ISO-TP] 未预期的异常"); lastException = ex; }
            }
            throw lastException ?? new TimeoutException("请求失败（已达最大重试次数）");
        }

        /// <summary>
        /// 仅等待下一帧响应（不发送请求）— 用于 NRC 0x78 后继续等待。
        /// </summary>
        public async Task<IsoTpTransactionResult> ReceiveNextResponseAsync(int timeoutMs, CancellationToken ct = default)
        {
            ThrowIfNotOpen();

            // P1-11 ③：等待下一响应前同时清理帧缓存（与 SendAndWaitAsync 发请求前一致）——
            // 上次中断的多帧残留 CF 不得污染 0x78 等待的最终响应
            _adapter.ClearFrameBuffer(_rxId);

            var lastException = (Exception?)null;
            for (int retry = 0; retry <= UdsTiming.MaxRetries; retry++)
            {
                ct.ThrowIfCancellationRequested();
                if (retry > 0) await Task.Delay(UdsTiming.RetryDelayMs, ct);

                // 清理上次等待超时残留的已取消接收器，避免干扰后续等待
                _adapter.ClearPendingReceivers(_rxId);

                try
                {
                    var stm = CreateStateMachine();
                    var result = await stm.ReceiveAsync(timeoutMs, ct);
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
        public async Task SendFramesWithoutWaitAsync(byte[] data, CancellationToken ct)
        {
            ThrowIfNotOpen();
            await SendAsync(data, ct);
        }

        /// <summary>仅发送帧不等待响应，使用指定 CAN ID（功能寻址）</summary>
        public async Task SendFramesWithoutWaitAsync(uint canId, byte[] data, CancellationToken ct)
        {
            ThrowIfNotOpen();
            int sfMax = IsoTpFrameEncoder.GetSingleFrameMaxData(FdFrame);
            if (data.Length > sfMax)
                throw new InvalidOperationException("功能寻址不支持多帧");

            var (frame, isCanFd) = IsoTpFrameEncoder.EncodeSingleFrame(data, FdFrame);
            bool isExtendedId = canId > 0x7FF;
            await _adapter.SendAsync(canId, frame, isExtendedId, isCanFd, isCanFd && FdBrs, ct);
            await Task.Delay(UdsTiming.N_AsMs, ct);
        }

        // ═══════════════════════════════════════════════════════════
        //  内部方法
        // ═══════════════════════════════════════════════════════════

        private IsoTpStateMachine CreateStateMachine() =>
            new IsoTpStateMachine(_adapter, FdFrame, FdBrs, _txId, _rxId, _log);

        /// <summary>发送 UDS 数据（通过状态机）</summary>
        private async Task SendAsync(byte[] data, CancellationToken ct)
        {
            var stm = CreateStateMachine();
            await stm.SendAsync(data, ct);
            await Task.Delay(UdsTiming.N_AsMs, ct);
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

    public class IsoTpTransactionResult
    {
        public byte[] ResponseData { get; init; } = Array.Empty<byte>();
        public IReadOnlyList<IsoTpFrameLog> FrameLogs { get; init; } = Array.Empty<IsoTpFrameLog>();
    }
}
