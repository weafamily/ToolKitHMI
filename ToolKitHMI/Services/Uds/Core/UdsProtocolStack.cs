using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services;
using ToolKitHMI.Services.Uds;
using ToolKitHMI.Services.Uds.Adapter;
using ToolKitHMI.Services.Uds.Builder;
using ToolKitHMI.Services.Uds.Command;
using ToolKitHMI.Services.Uds.Events;
using ToolKitHMI.Services.Uds.Factory;
using ToolKitHMI.Services.Uds.Interfaces;
using ToolKitHMI.Services.Uds.Pipeline;
using ToolKitHMI.Services.Uds.Security;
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
        private readonly ILogService? _log;
        private readonly UdsSessionStateMachine _sessionState;
        private readonly IUdsServiceFactory _serviceFactory;
        private readonly UdsRequestPipeline _pipeline;
        private readonly IsoTpFrameBuilder _frameBuilder;
        private readonly IUdsCommandHistory _commandHistory;
        private readonly SecurityAlgorithmManager _securityManager;
        private CancellationTokenSource? _testerPresentCts;
        private CancellationTokenSource? _linkedCts;
        private readonly Action<SessionType, bool, byte> _onStateChanged;
        private readonly object _testerPresentLock = new(); // 修复 P2：TesterPresent 状态同步
        private bool _disposed;
        private uint _functionalCanId = 0x7DF; // 功能寻址 CAN ID（默认 0x7DF，可由 OpenAsync 配置）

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
            ILogService? log = null,
            IUdsServiceFactory? serviceFactory = null,
            IUdsCommandHistory? commandHistory = null,
            SecurityAlgorithmManager? securityManager = null)
        {
            _canAdapter = canAdapter ?? throw new ArgumentNullException(nameof(canAdapter));
            _log = log;
            _transport = new UdsTransportLayer(canAdapter, log);
            _sessionState = new UdsSessionStateMachine();
            _serviceFactory = serviceFactory ?? new UdsServiceFactory();
            _pipeline = new UdsRequestPipeline();
            _frameBuilder = new IsoTpFrameBuilder();
            _commandHistory = commandHistory ?? new UdsCommandHistory();
            _securityManager = securityManager ?? new SecurityAlgorithmManager(new SecurityAlgorithmFactory());

            _onStateChanged = (_, _, _) => SessionChanged?.Invoke(this, SessionInfo);
            _sessionState.StateChanged += _onStateChanged;

            Debug.WriteLine("[UDS Stack] 协议栈已初始化 (集成 12 种设计模式)");
        }

        // ============================================================
        //   生命周期
        // ============================================================

        public async Task<bool> OpenAsync(int channelIndex, uint txId, uint rxId,
            bool useCanFd = false, bool bitRateSwitch = false,
            uint functionCanId = 0x7DF, CancellationToken ct = default)
        {
            ThrowIfDisposed();

            // 修复 P3：验证 CAN ID 范围
            if (txId > 0x1FFFFFFF || rxId > 0x1FFFFFFF)
                throw new ArgumentException($"CAN ID 超出有效范围 (29位): TX=0x{txId:X} RX=0x{rxId:X}");
            if (functionCanId > 0x1FFFFFFF)
                throw new ArgumentException($"功能寻址 CAN ID 超出有效范围 (29位): 0x{functionCanId:X}");
            if (channelIndex < 0)
                throw new ArgumentException($"通道索引无效: {channelIndex}");

            try
            {
                _canAdapter.Open(channelIndex, txId, rxId, useCanFd, bitRateSwitch);
                _transport.Open(channelIndex, txId, rxId, useCanFd);
                _frameBuilder.SetTargetAddress(txId, rxId);
                _functionalCanId = functionCanId;
                IsOpen = true;
                _sessionState.Reset();
                _sessionState.SetEcuAddress($"0x{txId:X}");
                SessionChanged?.Invoke(this, SessionInfo);
                Debug.WriteLine($"[UDS Stack] 已打开 Ch={channelIndex} TX=0x{txId:X} RX=0x{rxId:X} Func=0x{functionCanId:X}" +
                                 (useCanFd ? $" FD BRS={bitRateSwitch}" : ""));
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

        /// <summary>
        /// 热更新协议栈 CAN ID（物理寻址收发 + 功能寻址）。
        /// 仅更新内部 ID 字段，不重置会话、不中断 TesterPresent、不重注册 CAN 观察者。
        /// 下一帧发送/接收自动使用新 ID。用于运行时修改 RequestCanId/ResponseCanId/FunctionCanId。
        /// </summary>
        /// <remarks>未打开时不执行任何操作（等待 OpenAsync 时使用新 ID）。</remarks>
        public void UpdateAddresses(uint txId, uint rxId, uint functionCanId)
        {
            ThrowIfDisposed();
            if (!IsOpen) return;

            if (txId > 0x1FFFFFFF || rxId > 0x1FFFFFFF || functionCanId > 0x1FFFFFFF)
                throw new ArgumentException(
                    $"CAN ID 超出有效范围 (29位): TX=0x{txId:X} RX=0x{rxId:X} Func=0x{functionCanId:X}");

            _transport.UpdateIds(txId, rxId);
            _frameBuilder.SetTargetAddress(txId, rxId);
            _functionalCanId = functionCanId;
            _sessionState.SetEcuAddress($"0x{txId:X}");
            Debug.WriteLine($"[UDS Stack] 地址已热更新 TX=0x{txId:X} RX=0x{rxId:X} Func=0x{functionCanId:X}");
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

            // 若传入的是 SendKey 级别（偶数），自动转换为对应的 RequestSeed 级别（奇数）
            // ISO 14229-1: RequestSeed = 奇数, SendKey = 偶数 (RequestSeed + 1)
            var requestSeedLevel = level switch
            {
                SecurityAccessLevelType.RequestSeedLevel1 or SecurityAccessLevelType.SendKeyLevel1
                    => SecurityAccessLevelType.RequestSeedLevel1,
                SecurityAccessLevelType.RequestSeedLevel3 or SecurityAccessLevelType.SendKeyLevel3
                    => SecurityAccessLevelType.RequestSeedLevel3,
                SecurityAccessLevelType.RequestSeedLevel5 or SecurityAccessLevelType.SendKeyLevel5
                    => SecurityAccessLevelType.RequestSeedLevel5,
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

            var key = _securityManager.CalculateKey(seed, requestSeedLevel, oem);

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
            byte[]? dataPayload = null, CancellationToken ct = default,
            bool suppressDiagnosticEvent = false)
        {
            ThrowIfNotOpen();
            var sw = Stopwatch.StartNew();
            UdsServiceResult result;
            string serviceName = $"0x{sid:X2}";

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
                    TimeoutMs = sid switch
                    {
                        0x11 => UdsTiming.ExtendedP2Ms,          // ECU Reset
                        0x3E => UdsTiming.TesterPresentP2Ms,     // TesterPresent 保活
                        _    => UdsTiming.DefaultP2Ms            // 标准请求
                    }
                };

                // -----------------------------------------------
                // Phase 1: 责任链预处理 (Chain of Responsibility)
                // -----------------------------------------------
                var pipelineError = _pipeline.Execute(context, _sessionState);
                if (pipelineError != null)
                {
                    result = new UdsServiceResult
                    {
                        Success = false, Sid = sid,
                        ValidationError = pipelineError,
                        ElapsedMs = sw.ElapsedMilliseconds
                    };
                    if (!suppressDiagnosticEvent) OnDiagnosticEvent(result, serviceName);
                    return result;
                }

                // -----------------------------------------------
                // Phase 2: 自动会话切换（如需要）
                // -----------------------------------------------
                var requiredSession = GetRequiredSession(sid);
                if (requiredSession.HasValue && _sessionState.NeedsSessionChange(requiredSession.Value))
                {
                    var sessionResult = await ExecuteAsync(0x10, subFunction: (byte)requiredSession.Value,
                        ct: ct, suppressDiagnosticEvent: true);
                    if (!sessionResult.Success)
                    {
                        result = new UdsServiceResult
                        {
                            Success = false, Sid = sid,
                            ValidationError = $"无法切换到所需会话: {requiredSession.Value}",
                            ElapsedMs = sw.ElapsedMilliseconds
                        };
                        if (!suppressDiagnosticEvent) OnDiagnosticEvent(result, serviceName);
                        return result;
                    }
                    _sessionState.TransitionTo(requiredSession.Value);
                }

                // -----------------------------------------------
                // Phase 3: 策略模式 + 工厂模式 — 创建 Handler 并构建请求
                // -----------------------------------------------
                if (!_serviceFactory.IsSupported(sid))
                {
                    result = new UdsServiceResult
                    {
                        Success = false, Sid = sid,
                        ValidationError = $"不支持的 SID: 0x{sid:X2}",
                        ElapsedMs = sw.ElapsedMilliseconds
                    };
                    if (!suppressDiagnosticEvent) OnDiagnosticEvent(result, serviceName);
                    return result;
                }

                var handler = _serviceFactory.Create(sid);
                serviceName = handler.ServiceName;
                byte[] requestData;

                try { requestData = handler.BuildRequest(context); }
                catch (Exception ex)
                {
                    result = new UdsServiceResult
                    {
                        Success = false, Sid = sid,
                        ValidationError = $"请求构建失败: {ex.Message}",
                        ElapsedMs = sw.ElapsedMilliseconds
                    };
                    if (!suppressDiagnosticEvent) OnDiagnosticEvent(result, serviceName);
                    return result;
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
                    _log?.Debug($"[UDS] SendAndWait 返回 len={responseData.Length} sid=0x{responseData[0]:X2}");
                }
                catch (TimeoutException ex)
                {
                    result = new UdsServiceResult
                    {
                        Success = false, Sid = sid,
                        RequestData = requestData,
                        TransportError = ex.Message,
                        ElapsedMs = sw.ElapsedMilliseconds
                    };
                    if (!suppressDiagnosticEvent) OnDiagnosticEvent(result, serviceName);
                    return result;
                }

                // -----------------------------------------------
                // Phase 5: 策略模式 — 解析响应
                // -----------------------------------------------
                _sessionState.Touch();
                result = handler.ParseResponse(responseData, context);
                result.RequestData = requestData;
                result.ResponseData = responseData;
                result.ElapsedMs = sw.ElapsedMilliseconds;
                _log?.Debug($"[UDS] ParseResponse: Success={result.Success} Sid=0x{result.Sid:X2}" +
                    (result.NrcCode.HasValue ? $" NRC=0x{result.NrcCode:X2}" : ""));

                // -----------------------------------------------
                // Phase 5.1: 会话状态同步 — 0x10 正响应后更新状态机
                //   (UI 直接发起的 0x10 请求经 ExecuteAsync 路径，需在此同步状态)
                // -----------------------------------------------
                if (result.Success && sid == 0x10 && subFunction.HasValue)
                {
                    _sessionState.TransitionTo((SessionType)subFunction.Value);
                }

                // -----------------------------------------------
                // Phase 6: 观察者模式 — 发布事件 + 记录日志
                // -----------------------------------------------
                if (!suppressDiagnosticEvent) OnDiagnosticEvent(result, serviceName);

                return result;
            }
            catch (Exception ex)
            {
                OnStackError($"服务执行异常 SID=0x{sid:X2}", ex);
                result = new UdsServiceResult
                {
                    Success = false, Sid = sid,
                    TransportError = ex.Message,
                    ElapsedMs = sw.ElapsedMilliseconds
                };
                if (!suppressDiagnosticEvent) OnDiagnosticEvent(result, serviceName);
                return result;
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

        /// <summary>
        /// TesterPresent 循环 — 使用功能寻址 (默认 0x7DF，可由 OpenAsync 配置) 发送 0x3E 0x80（抑制正响应），
        /// 避免与用户诊断请求竞争响应接收队列。
        /// ISO 14229-1: 0x3E 的 SuppressPositiveResponse 位 (bit 7) 置 1 时 ECU 不回复。
        /// 功能寻址广播到总线上所有 ECU，维持所有 ECU 的会话在线。
        /// </summary>
        private async Task TesterPresentLoopAsync(TimeSpan interval, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    // 构建功能寻址 TesterPresent 请求: 3E 80 (子功能 0x00 | 0x80 抑制正响应)
                    var requestData = new byte[] { 0x3E, 0x80 };
                    // 使用配置的功能寻址 CAN ID 发送，不注册接收器，避免与诊断请求竞争 _rxId 队列
                    await _transport.SendFramesWithoutWaitAsync(_functionalCanId, requestData, ct);
                    _sessionState.Touch();
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    // 记录异常但不中断循环
                    Debug.WriteLine($"[UDS] TesterPresent 异常: {ex.Message}");
                }

                try { await Task.Delay(interval, ct); }
                catch (OperationCanceledException) { break; }
            }
        }

        // ============================================================
        //   响应解析 — 安全访问 Seed 提取
        //   (密钥计算已委托给 SecurityAlgorithmManager)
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

        // ============================================================
        //   辅助
        // ============================================================

        private static SessionType? GetRequiredSession(byte sid) => sid switch
        {
            // 0x3E (TesterPresent) 已移除 — 在 Default 会话下即可发送，无需 Extended 会话
            0x11 or 0x27 or 0x2E or 0x2F or 0x31 or 0x28 or 0x85 or 0x14 or 0x23 => SessionType.Extended,
            _ => null
        };

        private void OnDiagnosticEvent(UdsServiceResult result, string serviceName)
        {
            try
            {
                var now = DateTime.Now.ToString("HH:mm:ss.fff");
                var txId = _transport.TxId;
                var rxId = _transport.RxId;
                var sid = $"0x{result.Sid:X2}";

                // 请求列: CAN 帧格式，8字节一行，0xAA 填充
                var reqHex = FormatRequestDisplay(result.RequestData);

                // 响应列: 8字节一行，0x00 填充（单帧带 PCI 长度前缀）
                var respHex = FormatResponseDisplay(result.ResponseData);

                // 响应状态
                UdsResponseStatus rxStatus;
                byte? nrcCode = null;
                string statusDetail = string.Empty;
                if (result.Success)
                    rxStatus = UdsResponseStatus.Positive;
                else if (result.NrcCode.HasValue)
                {
                    rxStatus = UdsResponseStatus.Negative;
                    nrcCode = result.NrcCode;
                }
                else if (!string.IsNullOrEmpty(result.TransportError))
                    rxStatus = UdsResponseStatus.Timeout;
                else if (!string.IsNullOrEmpty(result.ValidationError))
                {
                    rxStatus = UdsResponseStatus.Validation;
                    statusDetail = result.ValidationError;
                }
                else
                    rxStatus = UdsResponseStatus.Fail;

                // ★ 合并为单行：请求 + 响应在同一行显示
                DiagnosticEvent?.Invoke(this, new UdsLogEntry
                {
                    Timestamp = now,
                    Direction = $"{txId:X}→{rxId:X}",
                    Service = sid,
                    RequestData = reqHex,
                    ResponseData = respHex,
                    Status = rxStatus,
                    NrcCode = nrcCode,
                    StatusDetail = statusDetail,
                    IsPositive = result.Success
                });
            }
            catch { /* 事件处理异常不应中断主流程 */ }
        }

        /// <summary>
        /// 格式化请求数据为 CAN 帧显示字符串，每行恰好 8 字节。
        /// 
        /// 单帧（≤7字节）→ [SF PCI] [payload…] [AA 填充到8字节]，共 1 行
        ///   例: [10 03](2B) → "02 10 03 AA AA AA AA AA"
        /// 多帧（>7字节）→ [FF PCI: 00 XX] [payload…] [末行AA填满8字节]
        ///   例: [27 02 + 32B key](34B) → 5行，每行严格 8 字节
        /// </summary>
        private static string FormatRequestDisplay(byte[] data)
        {
            return FormatFrameLines(data, 0xAA, true);
        }

        /// <summary>
        /// 格式化响应数据为显示字符串，每行恰好 8 字节，不足用 0x00 填充。
        /// 
        /// 单帧（≤7字节）→ [SF PCI] [data…] [00 填充到8字节]，共 1 行
        ///   例: [50 03 00 32 01 F4](6B) → "06 50 03 00 32 01 F4 00"
        /// 多帧（>7字节）→ [FF PCI: 00 XX] [data…] [末行00填满8字节]
        ///   例: [67 01 + 16B seed](18B) → 3行，首行 "00 12 67 01 00 32 01 F4"
        /// </summary>
        private static string FormatResponseDisplay(byte[] data)
        {
            return FormatFrameLines(data, 0x00, true);
        }

        /// <summary>
        /// 统一 CAN 帧格式化引擎：先构建完整字节序列，再按每行 8 字节切分输出。
        /// 彻底避免字符串拼接的 off-by-one 错误，保证每行严格 8 字节。
        /// </summary>
        /// <param name="data">原始 UDS 净荷数据</param>
        /// <param name="padByte">填充字节（请求=0xAA，响应=0x00）</param>
        /// <param name="includePci">是否包含 ISO-TP PCI 头</param>
        private static string FormatFrameLines(byte[] data, byte padByte, bool includePci)
        {
            if (data == null || data.Length == 0)
                return string.Empty;

            const int LINE_SIZE = 8;

            // ── Step 1: 构建完整字节序列 ──
            var bytes = new System.Collections.Generic.List<byte>(data.Length + 16);

            if (data.Length <= 7 && includePci)
            {
                // 单帧 SF: [PCI(1B)=length] [payload…] [pad → 共 8 字节]
                bytes.Add((byte)data.Length);           // SF PCI = 数据长度
                bytes.AddRange(data);                    // 有效负载
                while (bytes.Count < LINE_SIZE)
                    bytes.Add(padByte);                  // 填充到整 8 字节
            }
            else
            {
                // 多帧 FF: [FF_PCI_H(1B)=00] [FF_PCI_L(1B)=len] [payload…] [末行 pad → 整 8 字节]
                if (includePci)
                {
                    bytes.Add(0x00);                                     // FF PCI 高位固定 0
                    bytes.Add((byte)(data.Length & 0xFF));               // FF PCI 低位 = 数据长度
                }
                bytes.AddRange(data);                                     // UDS 净荷
                // 末行补齐到整 8 字节边界
                while (bytes.Count % LINE_SIZE != 0)
                    bytes.Add(padByte);

                // ★ 多帧请求额外补一整行 AA，与标准数据流显示一致
                //   标准 27 02 请求：5行数据+1行全AA=6行(48B)
                //   响应（padByte=0x00）不补，与标准一致
                if (padByte == 0xAA)
                {
                    for (int i = 0; i < LINE_SIZE; i++)
                        bytes.Add(0xAA);
                }
            }

            // ── Step 2: 按 8 字节一行格式化输出 ──
            var sb = new System.Text.StringBuilder(bytes.Count * 3);
            for (int i = 0; i < bytes.Count; i++)
            {
                if (i > 0)
                {
                    if (i % LINE_SIZE == 0)
                        sb.AppendLine();
                    else
                        sb.Append(' ');
                }
                sb.Append($"{bytes[i]:X2}");
            }
            return sb.ToString();
        }

        /// <summary>
        /// 将 hex 字符串按每行 bytesPerLine 个字节换行。
        /// 例如 "02 3E 00 00 00 00 00 00 03 7F 22" → "02 3E 00 00 00 00 00 00\n03 7F 22"
        /// </summary>
        private static string FormatHexMultiLine(string hex, int bytesPerLine = 8)
        {
            if (string.IsNullOrEmpty(hex)) return string.Empty;
            var parts = hex.Split(' ');
            var sb = new System.Text.StringBuilder(hex.Length + 16);
            for (int i = 0; i < parts.Length; i++)
            {
                if (i > 0)
                    sb.Append(i % bytesPerLine == 0 ? Environment.NewLine : ' ');
                sb.Append(parts[i]);
            }
            return sb.ToString();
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
