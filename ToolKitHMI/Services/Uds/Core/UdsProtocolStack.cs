using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services.Uds;
using ToolKitHMI.Services.Uds.Adapter;
using ToolKitHMI.Services.Uds.Builder;
using ToolKitHMI.Services.Uds.Command;
using ToolKitHMI.Services.Uds.Events;
using ToolKitHMI.Services.Uds.Factory;
using ToolKitHMI.Services.Uds.Interfaces;
using ToolKitHMI.Services.Uds.Pipeline;
using ToolKitHMI.Services.Uds.Services;

namespace ToolKitHMI.Services.Uds.Core
{
    /// <summary>
    /// <b>UDS 协议栈完整实现 — 集成 12 种设计模式</b>
    /// 
    /// 架构层次（自顶向下）:
    /// ┌─────────────────────────────────────────────────────────┐
    /// │  ViewModel (LinToolViewModel)                          │
    /// │  ├── IUdsCommand / IUdsCommandHistory (命令模式)        │
    /// └──────────────────────────────┬──────────────────────────┘
    ///                                ↓
    /// ┌─────────────────────────────────────────────────────────┐
    /// │  UdsProtocolStack (本类) — 单例/门面                    │
    /// │  ├── UdsRequestPipeline         (责任链模式)            │
    /// │  ├── UdsSessionStateMachine     (状态模式)              │
    /// │  ├── IUdsServiceFactory         (工厂模式)              │
    /// │  ├── ICanControllerAdapter      (适配器模式)            │
    /// │  ├── IsoTpFrameBuilder          (建造者模式)            │
    /// │  └── EventAggregator              (观察者模式)            │
    /// └──────────────────────────────┬──────────────────────────┘
    ///                                ↓
    /// ┌─────────────────────────────────────────────────────────┐
    /// │  Services 层 (策略模式 — 按 SID 分发)                    │
    /// │  └── UdsServiceHandlerBase (模板方法骨架)               │
    /// │       ├── SessionControlHandler       (SID 0x10)        │
    /// │       ├── ReadDataByIdentifierHandler (SID 0x22)        │
    /// │       ├── WriteDataByIdentifierHandler(SID 0x2E)        │
    /// │       └── ... (共 13 个)                                │
    /// └─────────────────────────────────────────────────────────┘
    /// </summary>
    public class UdsProtocolStack : IUdsProtocolStack
    {
        private readonly ICanControllerAdapter _canAdapter;
        private readonly UdsTransportLayer _transport;
        private readonly UdsSessionStateMachine _sessionState;
        private readonly IUdsServiceFactory _serviceFactory;
        private readonly UdsRequestPipeline _pipeline;
        private readonly IsoTpFrameBuilder _frameBuilder;
        private readonly IUdsCommandHistory _commandHistory;
        private CancellationTokenSource? _testerPresentCts;
        private CancellationTokenSource? _linkedCts;
        private readonly Action<SessionType, bool, byte> _onStateChanged;
        private readonly object _testerPresentLock = new(); // 修复 P2：TesterPresent 状态同步
        private bool _disposed;

        // ============================================================
        //   属性
        // ============================================================

        public UdsSessionInfo SessionInfo => _sessionState.Snapshot;
        public bool IsOpen { get; private set; }
        public bool IsFunctionalAddressing { get; set; }

        /// <summary>修复 P2：线程安全读取 TesterPresent 运行状态</summary>
        public bool IsTesterPresentRunning
        {
            get
            {
                lock (_testerPresentLock)
                    return _testerPresentCts != null && !_testerPresentCts.IsCancellationRequested;
            }
        }

        public event EventHandler<UdsLogEntry>? DiagnosticEvent;
        public event EventHandler<UdsSessionInfo>? SessionChanged;
        public event EventHandler<UdsStackError>? StackError;

        // ============================================================
        //   构造函数 — 依赖注入所有模式组件
        // ============================================================

        public UdsProtocolStack(
            ICanControllerAdapter canAdapter,
            IUdsServiceFactory? serviceFactory = null,
            IUdsCommandHistory? commandHistory = null)
        {
            _canAdapter = canAdapter ?? throw new ArgumentNullException(nameof(canAdapter));
            _transport = new UdsTransportLayer(canAdapter);
            _sessionState = new UdsSessionStateMachine();
            _serviceFactory = serviceFactory ?? new UdsServiceFactory();
            _pipeline = new UdsRequestPipeline();
            _frameBuilder = new IsoTpFrameBuilder();
            _commandHistory = commandHistory ?? new UdsCommandHistory();

            _onStateChanged = (_, _, _) => SessionChanged?.Invoke(this, SessionInfo);
            _sessionState.StateChanged += _onStateChanged;

            Debug.WriteLine("[UDS Stack] 协议栈已初始化 (集成 12 种设计模式)");
        }

        // ============================================================
        //   生命周期
        // ============================================================

        public async Task<bool> OpenAsync(int channelIndex, uint txId, uint rxId, CancellationToken ct = default)
        {
            ThrowIfDisposed();

            // 修复 P3：验证 CAN ID 范围
            if (txId > 0x1FFFFFFF || rxId > 0x1FFFFFFF)
                throw new ArgumentException($"CAN ID 超出有效范围 (29位): TX=0x{txId:X} RX=0x{rxId:X}");
            if (channelIndex < 0)
                throw new ArgumentException($"通道索引无效: {channelIndex}");

            try
            {
                _canAdapter.Open(channelIndex, txId, rxId);
                _transport.Open(channelIndex, txId, rxId);
                _frameBuilder.SetTargetAddress(txId, rxId);
                IsOpen = true;
                _sessionState.Reset();
                _sessionState.SetEcuAddress($"0x{txId:X}");
                SessionChanged?.Invoke(this, SessionInfo);
                Debug.WriteLine($"[UDS Stack] 已打开 Ch={channelIndex} TX=0x{txId:X} RX=0x{rxId:X}");
                return true;
            }
            catch (Exception ex)
            {
                OnStackError("协议栈打开失败", ex);
                return false;
            }
        }

        public async Task CloseAsync(CancellationToken ct = default)
        {
            await StopTesterPresentAsync();
            _canAdapter.Close();
            _transport.Close();
            _sessionState.Reset();
            IsOpen = false;
            SessionChanged?.Invoke(this, SessionInfo);
            Debug.WriteLine("[UDS Stack] 已关闭");
        }

        // ============================================================
        //   会话管理
        // ============================================================

        public async Task<UdsServiceResult> ChangeSessionAsync(SessionType session, CancellationToken ct = default)
        {
            ThrowIfNotOpen();
            var result = await ExecuteAsync(0x10, subFunction: (byte)session, ct: ct);
            if (result.Success)
                _sessionState.TransitionTo(session);
            return result;
        }

        public async Task<UdsServiceResult> RequestSecurityAccessAsync(
            SecurityAccessLevelType level, OemType oem, CancellationToken ct = default)
        {
            ThrowIfNotOpen();

            var requestSeedLevel = level switch
            {
                SecurityAccessLevelType.RequestSeedLevel1 => SecurityAccessLevelType.RequestSeedLevel1,
                SecurityAccessLevelType.RequestSeedLevel3 => SecurityAccessLevelType.RequestSeedLevel3,
                SecurityAccessLevelType.RequestSeedLevel5 => SecurityAccessLevelType.RequestSeedLevel5,
                _ => SecurityAccessLevelType.RequestSeedLevel1
            };

            // Step 1: 请求种子
            var seedResult = await ExecuteAsync(0x27, subFunction: (byte)requestSeedLevel, ct: ct);
            if (!seedResult.Success)
            {
                _sessionState.LockSecurity();
                return seedResult;
            }

            // Step 2: 提取种子并计算密钥
            var seed = ExtractSeed(seedResult.ResponseData);
            if (seed.Length == 0)
            {
                _sessionState.LockSecurity();
                return new UdsServiceResult
                {
                    Success = false, Sid = 0x27, NrcCode = 0x35,
                    ValidationError = "ECU 未返回种子数据"
                };
            }

            var key = ComputeKey(seed, oem);

            // Step 3: 发送密钥
            var sendKeyLevel = level switch
            {
                SecurityAccessLevelType.RequestSeedLevel1 => SecurityAccessLevelType.SendKeyLevel1,
                SecurityAccessLevelType.RequestSeedLevel3 => SecurityAccessLevelType.SendKeyLevel3,
                SecurityAccessLevelType.RequestSeedLevel5 => SecurityAccessLevelType.SendKeyLevel5,
                _ => SecurityAccessLevelType.SendKeyLevel1
            };

            var sendKeyResult = await ExecuteAsync(0x27, subFunction: (byte)sendKeyLevel,
                dataPayload: key, ct: ct);

            if (sendKeyResult.Success)
            {
                byte authLevel = level switch
                {
                    SecurityAccessLevelType.RequestSeedLevel1 => 1,
                    SecurityAccessLevelType.RequestSeedLevel3 => 3,
                    SecurityAccessLevelType.RequestSeedLevel5 => 5,
                    _ => 1
                };
                _sessionState.SetAuthenticated(authLevel);
            }
            else _sessionState.LockSecurity();

            return sendKeyResult;
        }

        // ============================================================
        //   诊断服务执行（核心路径 — 整合 5 个设计模式）
        // ============================================================

        public async Task<UdsServiceResult> ExecuteAsync(
            byte sid, byte? subFunction = null, byte[]? dataIdentifier = null,
            byte[]? dataPayload = null, CancellationToken ct = default)
        {
            ThrowIfNotOpen();
            var sw = Stopwatch.StartNew();

            try
            {
                // -----------------------------------------------
                // Phase 0: 构建上下文
                // -----------------------------------------------
                var context = new UdsServiceContext
                {
                    Sid = sid,
                    SubFunctionId = subFunction,
                    DataIdentifier = dataIdentifier,
                    DataPayload = dataPayload,
                    SuppressPositiveResponse = IsFunctionalAddressing && sid != 0x3E,
                    CurrentSession = _sessionState.CurrentSession,
                    IsAuthenticated = _sessionState.IsAuthenticated,
                    TimeoutMs = sid == 0x11 ? UdsTiming.ExtendedP2Ms : UdsTiming.DefaultP2Ms
                };

                // -----------------------------------------------
                // Phase 1: 责任链预处理 (Chain of Responsibility)
                // -----------------------------------------------
                var pipelineError = _pipeline.Execute(context, _sessionState);
                if (pipelineError != null)
                {
                    return new UdsServiceResult
                    {
                        Success = false, Sid = sid,
                        ValidationError = pipelineError,
                        ElapsedMs = sw.ElapsedMilliseconds
                    };
                }

                // -----------------------------------------------
                // Phase 2: 自动会话切换（如需要）
                // -----------------------------------------------
                var requiredSession = GetRequiredSession(sid);
                if (requiredSession.HasValue && _sessionState.NeedsSessionChange(requiredSession.Value))
                {
                    var sessionResult = await ChangeSessionAsync(requiredSession.Value, ct);
                    if (!sessionResult.Success)
                    {
                        return new UdsServiceResult
                        {
                            Success = false, Sid = sid,
                            ValidationError = $"无法切换到所需会话: {requiredSession.Value}",
                            ElapsedMs = sw.ElapsedMilliseconds
                        };
                    }
                }

                // -----------------------------------------------
                // Phase 3: 策略模式 + 工厂模式 — 创建 Handler 并构建请求
                // -----------------------------------------------
                if (!_serviceFactory.IsSupported(sid))
                {
                    return new UdsServiceResult
                    {
                        Success = false, Sid = sid,
                        ValidationError = $"不支持的 SID: 0x{sid:X2}",
                        ElapsedMs = sw.ElapsedMilliseconds
                    };
                }

                var handler = _serviceFactory.Create(sid);
                byte[] requestData;

                try { requestData = handler.BuildRequest(context); }
                catch (Exception ex)
                {
                    return new UdsServiceResult
                    {
                        Success = false, Sid = sid,
                        ValidationError = $"请求构建失败: {ex.Message}",
                        ElapsedMs = sw.ElapsedMilliseconds
                    };
                }

                // -----------------------------------------------
                // Phase 4: 建造者模式 — ISO-TP 帧构造与传输
                // -----------------------------------------------
                _frameBuilder.SetData(requestData);

                byte[] responseData;
                try
                {
                    responseData = await _transport.SendAndWaitAsync(requestData, context.TimeoutMs, ct);
                    _sessionState.Touch();
                }
                catch (TimeoutException ex)
                {
                    return new UdsServiceResult
                    {
                        Success = false, Sid = sid,
                        RequestData = requestData,
                        TransportError = ex.Message,
                        ElapsedMs = sw.ElapsedMilliseconds
                    };
                }

                // -----------------------------------------------
                // Phase 5: 策略模式 — 解析响应
                // -----------------------------------------------
                _sessionState.Touch();
                var result = handler.ParseResponse(responseData, context);
                result.RequestData = requestData;
                result.ResponseData = responseData;
                result.ElapsedMs = sw.ElapsedMilliseconds;

                // -----------------------------------------------
                // Phase 6: 观察者模式 — 发布事件 + 记录日志
                // -----------------------------------------------
                OnDiagnosticEvent(result, handler.ServiceName);

                return result;
            }
            catch (Exception ex)
            {
                OnStackError($"服务执行异常 SID=0x{sid:X2}", ex);
                return new UdsServiceResult
                {
                    Success = false, Sid = sid,
                    TransportError = ex.Message,
                    ElapsedMs = sw.ElapsedMilliseconds
                };
            }
        }

        public async Task<UdsServiceResult> ExecuteRawAsync(
            byte[] requestData, byte expectedSid, CancellationToken ct = default)
        {
            ThrowIfNotOpen();
            var sw = Stopwatch.StartNew();

            try
            {
                var responseData = await _transport.SendAndWaitAsync(
                    requestData, UdsTiming.ExtendedP2Ms, ct);

                var result = new UdsServiceResult
                {
                    Success = responseData.Length > 0 && responseData[0] == (expectedSid | 0x40),
                    Sid = expectedSid,
                    RequestData = requestData,
                    ResponseData = responseData,
                    ElapsedMs = sw.ElapsedMilliseconds
                };

                if (!result.Success && responseData.Length >= 3 && responseData[0] == 0x7F)
                    result.NrcCode = responseData[2];

                _sessionState.Touch();
                return result;
            }
            catch (Exception ex)
            {
                return new UdsServiceResult
                {
                    Success = false, Sid = expectedSid,
                    RequestData = requestData,
                    TransportError = ex.Message,
                    ElapsedMs = sw.ElapsedMilliseconds
                };
            }
        }

        // ============================================================
        //   Tester Present
        // ============================================================

        public async Task StartTesterPresentAsync(TimeSpan interval, CancellationToken ct = default)
        {
            ThrowIfNotOpen();
            await StopTesterPresentAsync();

            lock (_testerPresentLock)
            {
                _testerPresentCts = new CancellationTokenSource();
                _linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _testerPresentCts.Token);
            }

            _ = Task.Run(() => TesterPresentLoopAsync(interval, _linkedCts.Token), _linkedCts.Token);
        }

        public async Task StopTesterPresentAsync()
        {
            lock (_testerPresentLock)
            {
                _linkedCts?.Cancel();
                _linkedCts?.Dispose();
                _linkedCts = null;

                if (_testerPresentCts != null)
                {
                    _testerPresentCts.Cancel();
                    _testerPresentCts.Dispose();
                    _testerPresentCts = null;
                }
            }
            await Task.CompletedTask;
        }

        private async Task TesterPresentLoopAsync(TimeSpan interval, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await ExecuteAsync(0x3E, subFunction: 0x00,
                        dataPayload: Array.Empty<byte>(), ct: ct);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    // 修复 P3：记录异常但不中断循环
                    Debug.WriteLine($"[UDS] TesterPresent 异常: {ex.Message}");
                }

                try { await Task.Delay(interval, ct); }
                catch (OperationCanceledException) { break; }
            }
        }

        // ============================================================
        //   密钥计算（占位算法）
        // ============================================================

        private static byte[] ExtractSeed(byte[] responseData)
        {
            if (responseData.Length <= 2) return Array.Empty<byte>();
            // 正响应: 67 [level] [seed...], 负响应: 7F 27 [NRC]
            if (responseData[0] == (0x27 | 0x40) && responseData.Length > 2)
            {
                int seedLen = responseData.Length - 2;
                byte[] seed = new byte[seedLen];
                Array.Copy(responseData, 2, seed, 0, seedLen);
                return seed;
            }
            return Array.Empty<byte>();
        }

        private static byte[] ComputeKey(byte[] seed, OemType oem)
        {
            return oem switch
            {
                OemType.Avatr => ComputeKeyAvatr(seed),
                OemType.Supplier => ComputeKeySupplier(seed),
                _ => ComputeKeyGeneral(seed)
            };
        }

        private static byte[] ComputeKeyAvatr(byte[] seed)
        {
            var key = new byte[seed.Length];
            for (int i = 0; i < seed.Length; i++)
                key[i] = (byte)(((seed[i] ^ 0x5A) + 0x37) & 0xFF);
            return key;
        }

        private static byte[] ComputeKeySupplier(byte[] seed)
        {
            var key = new byte[seed.Length];
            for (int i = 0; i < seed.Length; i++)
                key[i] = (byte)((~seed[i] + 1) & 0xFF);
            return key;
        }

        private static byte[] ComputeKeyGeneral(byte[] seed)
        {
            var key = new byte[seed.Length];
            for (int i = 0; i < seed.Length; i++)
                key[i] = (byte)((seed[i] ^ 0xFF) & 0xFF);
            return key;
        }

        // ============================================================
        //   辅助
        // ============================================================

        private static SessionType? GetRequiredSession(byte sid) => sid switch
        {
            0x11 or 0x27 or 0x2E or 0x2F or 0x31 or 0x28 or 0x85 or 0x14 or 0x23 => SessionType.Extended,
            _ => null
        };

        private void OnDiagnosticEvent(UdsServiceResult result, string serviceName)
        {
            try
            {
                var reqHex = BitConverter.ToString(result.RequestData).Replace("-", " ");
                var respHex = result.ResponseData.Length > 0
                    ? BitConverter.ToString(result.ResponseData).Replace("-", " ") : string.Empty;
                var now = DateTime.Now.ToString("HH:mm:ss.fff");

                // 请求条目
                DiagnosticEvent?.Invoke(this, new UdsLogEntry
                {
                    Timestamp = now,
                    Direction = ">>>",
                    Service = serviceName,
                    Data = reqHex,
                    Status = "请求",
                    IsPositive = false
                });

                // 响应条目
                DiagnosticEvent?.Invoke(this, new UdsLogEntry
                {
                    Timestamp = now,
                    Direction = "<<<",
                    Service = serviceName,
                    Data = respHex,
                    Status = result.Success ? "成功" 
                        : result.NrcCode.HasValue ? $"NRC 0x{result.NrcCode:X2}" : "失败",
                    IsPositive = result.Success
                });
            }
            catch { /* 事件处理异常不应中断主流程 */ }
        }

        private void OnStackError(string message, Exception? ex = null)
        {
            Debug.WriteLine($"[UDS Stack Error] {message}: {ex?.Message}");
            StackError?.Invoke(this, new UdsStackError
            {
                Message = message,
                Exception = ex,
                Timestamp = DateTime.Now
            });
        }

        private void ThrowIfNotOpen()
        {
            if (!IsOpen) throw new InvalidOperationException("协议栈未打开");
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(UdsProtocolStack));
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;

                // 取消并释放 TesterPresent 的关联 CTS
                lock (_testerPresentLock)
                {
                    _linkedCts?.Cancel();
                    _linkedCts?.Dispose();
                    _linkedCts = null;

                    _testerPresentCts?.Cancel();
                    _testerPresentCts?.Dispose();
                    _testerPresentCts = null;
                }

                // 释放传输层
                _transport.Dispose();

                // 退订状态变更事件，防止 Dispose 后意外回调
                _sessionState.StateChanged -= _onStateChanged;

                // 修复 P2：释放 CAN 适配器（实现了 IDisposable）
                (_canAdapter as IDisposable)?.Dispose();

                Debug.WriteLine("[UDS Stack] 已释放");
            }
        }
    }
}
