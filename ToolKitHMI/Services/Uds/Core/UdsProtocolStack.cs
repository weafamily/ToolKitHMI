using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services;
using ToolKitHMI.Services.Uds;
using ToolKitHMI.Services.Uds.Adapter;
using ToolKitHMI.Services.Uds.Command;
using ToolKitHMI.Services.Uds.Common;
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
        private readonly IUdsCommandHistory _commandHistory;
        private readonly SecurityAlgorithmManager _securityManager;
        private CancellationTokenSource? _testerPresentCts;
        private CancellationTokenSource? _linkedCts;
        private readonly Action<SessionType, bool, byte> _onStateChanged;
        private Action<string, Exception?>? _onAdapterError; // 修复 P1-13：存储错误事件处理委托以便 Dispose 时取消订阅
        private readonly object _testerPresentLock = new(); // 修复 P2：TesterPresent 状态同步
        private bool _disposed;
        private uint _functionalCanId = 0x7DF; // 功能寻址 CAN ID（默认 0x7DF，可由 OpenAsync 配置）
        private UdsConnectionConfig? _connectionConfig;

        /// <summary>修复 P1-4：并发请求串行化锁，确保同一时刻仅一个 ExecuteAsync 占用传输层</summary>
        private readonly SemaphoreSlim _executionLock = new(1, 1);

        /// <summary>修复 P1-5：NRC 0x78 (ResponsePending) 最大重试次数，防止 ECU 持续 0x78 导致永久挂起</summary>
        private const int MaxPendingRetries = 5;

        // ============================================================
        //   属性
        // ============================================================

        public UdsSessionInfo SessionInfo =>
            IsOpen ? _sessionState.Snapshot : new UdsSessionInfo { CurrentSession = null };
        public bool IsOpen { get; private set; }

        public void SetS3Timeout(TimeSpan timeout)
        {
            ThrowIfDisposed();
            _sessionState.SetS3Timeout(timeout);
        }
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
            _commandHistory = commandHistory ?? new UdsCommandHistory();
            _securityManager = securityManager ?? new SecurityAlgorithmManager(new SecurityAlgorithmFactory());

            _onStateChanged = (_, _, _) => SessionChanged?.Invoke(this, SessionInfo);
            _sessionState.StateChanged += _onStateChanged;

            // 修复 P1-13：订阅 CAN 适配器错误事件，将通道断开/BUS-OFF 传递到上层 StackError
            _onAdapterError = (msg, ex) => OnStackError(msg, ex);
            _canAdapter.ErrorOccurred += _onAdapterError;

            Debug.WriteLine("[UDS Stack] 协议栈已初始化 (集成 12 种设计模式)");
        }

        // ============================================================
        //   生命周期
        // ============================================================

        public async Task<bool> OpenAsync(int channelIndex, uint txId, uint rxId,
            bool useCanFd = false, bool bitRateSwitch = false,
            uint functionCanId = 0x7DF, CancellationToken ct = default)
        {
            var config = new UdsConnectionConfig
            {
                RequestCanId = $"0x{txId:X}",
                ResponseCanId = $"0x{rxId:X}",
                FunctionCanId = $"0x{functionCanId:X}",
                FdFrame = useCanFd,
                FdBrs = bitRateSwitch
            };
            return await OpenAsync(channelIndex, config, ct);
        }

        public Task<bool> OpenAsync(int channelIndex, UdsConnectionConfig config, CancellationToken ct = default)
        {
            ThrowIfDisposed();

            if (config == null)
                throw new ArgumentNullException(nameof(config));

            uint txId = ParseCanId(config.RequestCanId);
            uint rxId = ParseCanId(config.ResponseCanId);
            uint functionCanId = ParseCanId(config.FunctionCanId);

            // 修复 P3：验证 CAN ID 范围
            if (txId > 0x1FFFFFFF || rxId > 0x1FFFFFFF)
                throw new ArgumentException($"CAN ID 超出有效范围 (29位): TX=0x{txId:X} RX=0x{rxId:X}");
            if (functionCanId > 0x1FFFFFFF)
                throw new ArgumentException($"功能寻址 CAN ID 超出有效范围 (29位): 0x{functionCanId:X}");
            if (channelIndex < 0)
                throw new ArgumentException($"通道索引无效: {channelIndex}");

            try
            {
                _connectionConfig = config;
                _canAdapter.Open(channelIndex, txId, rxId, config.FdFrame, config.FdBrs);
                _transport.Open(channelIndex, txId, rxId, config.FdFrame, config.FdBrs);
                _functionalCanId = functionCanId;
                IsOpen = true;
                _sessionState.Reset();
                _sessionState.SetEcuAddress($"0x{txId:X}");
                SessionChanged?.Invoke(this, SessionInfo);
                Debug.WriteLine($"[UDS Stack] 已打开 Ch={channelIndex} TX=0x{txId:X} RX=0x{rxId:X} Func=0x{functionCanId:X}" +
                                 (config.FdFrame ? $" FD BRS={config.FdBrs}" : ""));
                return Task.FromResult(true);
            }
            catch (Exception ex)
            {
                OnStackError("协议栈打开失败", ex);
                return Task.FromResult(false);
            }
        }

        private static uint ParseCanId(string? canId)
        {
            if (string.IsNullOrWhiteSpace(canId))
                return 0x7DF;
            if (canId.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                canId = canId[2..];
            if (uint.TryParse(canId, System.Globalization.NumberStyles.HexNumber, null, out uint result))
                return result;
            return 0x7DF;
        }

        public async Task CloseAsync(CancellationToken ct = default)
        {
            await StopTesterPresentAsync();
            _canAdapter.Close();
            _transport.Close();
            IsOpen = false;
            _sessionState.Reset();
            // Reset 触发 StateChanged → SessionChanged，此时 IsOpen=false，SessionInfo 返回"未激活"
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
            _functionalCanId = functionCanId;
            _sessionState.SetEcuAddress($"0x{txId:X}");
            SessionChanged?.Invoke(this, SessionInfo);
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

            // Step 2: 提取种子
            var seed = ExtractSeed(seedResult.ResponseData);
            
            // ISO 14229-1 标准行为：空种子或全0种子说明ECU已经解锁了安全等级
            // 此时直接标记为已认证状态，不再发送 27 02 请求
            if (seed.Length == 0 || IsAllZero(seed))
            {
                byte authLevel = requestSeedLevel switch
                {
                    SecurityAccessLevelType.RequestSeedLevel1 => 1,
                    SecurityAccessLevelType.RequestSeedLevel3 => 3,
                    SecurityAccessLevelType.RequestSeedLevel5 => 5,
                    _ => 1
                };
                _sessionState.SetAuthenticated(authLevel);
                return UdsServiceResult.SuccessResult(0x27,
                    $"安全等级 {authLevel} 已解锁（收到全0种子，跳过密钥验证）",
                    BitConverter.ToString(seed).Replace("-", " "));
            }

            // Step 3: 计算密钥
            var key = _securityManager.CalculateKey(seed, requestSeedLevel, oem);

            // Step 4: 发送密钥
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
                byte authLevel = requestSeedLevel switch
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

        /// <summary>
        /// 缺陷 B 修复：NRC 0x7F（serviceNotSupportedInActiveSession）时的会话 + 安全恢复。
        /// 当本地会话状态机与 ECU 真实会话脱节（ECU 因 S3 超时回退 Default，本地仍显示 Extended）时，
        /// 重建目标会话并恢复安全等级，使重试的原请求能在正确会话下执行。
        /// 调用前提：调用方必须已释放 _executionLock（本方法内部递归调用会自行获取/释放锁）。
        /// </summary>
        /// <param name="session">需重建的目标会话（来自 GetRequiredSession）</param>
        /// <param name="previousSecurityLevel">脱节前本地记录的安全等级（1/3/5，0 表示未解锁）</param>
        /// <param name="ct">取消令牌</param>
        private async Task<bool> RecoverSessionAsync(SessionType session, byte previousSecurityLevel, CancellationToken ct)
        {
            // 1. 重建会话（ExecuteAsync(0x10) 成功后 Phase 5.1 会 TransitionTo）
            var sessionResult = await ExecuteAsync(0x10, subFunction: (byte)session, ct: ct, suppressDiagnosticEvent: false);
            if (!sessionResult.Success)
            {
                _log?.Warn($"[UDS] NRC 0x7F 会话恢复失败：无法切换到 {session}（0x{(byte)session:X2}）");
                return false;
            }

            // 2. 会话切换后 ECU 安全状态必然重置，强制同步本地状态。
            //    注意：TransitionTo 对"相同会话"是 no-op（不清安全），故需显式 LockSecurity。
            _sessionState.LockSecurity();

            // 3. 若此前已解锁某安全等级，重建安全访问（Level 1/3/5）
            if (previousSecurityLevel > 0)
            {
                var level = previousSecurityLevel switch
                {
                    1 => SecurityAccessLevelType.RequestSeedLevel1,
                    3 => SecurityAccessLevelType.RequestSeedLevel3,
                    5 => SecurityAccessLevelType.RequestSeedLevel5,
                    _ => SecurityAccessLevelType.RequestSeedLevel1
                };

                var oem = ResolveCurrentOem();
                var securityResult = await RequestSecurityAccessAsync(level, oem, ct);
                if (!securityResult.Success)
                {
                    _log?.Warn($"[UDS] NRC 0x7F 会话恢复后安全等级 {previousSecurityLevel} 重建失败");
                    return false;
                }
            }

            _log?.Info($"[UDS] NRC 0x7F 会话恢复成功：已重建 {session} + 安全等级 {previousSecurityLevel}");
            return true;
        }

        /// <summary>从连接配置解析当前 OEM 安全算法类型（无法解析时回退 B70KSVIU）。</summary>
        private OemType ResolveCurrentOem()
        {
            if (!string.IsNullOrWhiteSpace(_connectionConfig?.SecurityAlgorithm)
                && Enum.TryParse<OemType>(_connectionConfig.SecurityAlgorithm, out var oem))
                return oem;
            return OemType.B70KSVIU;
        }

        // ============================================================
        //   诊断服务执行（核心路径 — 整合 5 个设计模式）
        // ============================================================

        /// <summary>
        /// 执行 UDS 诊断服务请求（6 阶段流水线）。
        /// </summary>
        /// <param name="sid">服务 ID</param>
        /// <param name="subFunction">子功能码</param>
        /// <param name="dataIdentifier">数据标识符 (DID)</param>
        /// <param name="dataPayload">数据负载</param>
        /// <param name="ct">取消令牌</param>
        /// <param name="suppressDiagnosticEvent">
        /// 是否抑制诊断日志事件：
        ///   false（默认）— 正常记录请求/响应到诊断日志；
        ///   true — 不记录（用于内部自动操作，如 Phase 2 自动会话切换）。
        /// </param>
        public async Task<UdsServiceResult> ExecuteAsync(
            byte sid, byte? subFunction = null, byte[]? dataIdentifier = null,
            byte[]? dataPayload = null, CancellationToken ct = default,
            bool suppressDiagnosticEvent = false)
        {
            ThrowIfNotOpen();

            // 修复 P1-4：串行化锁，确保并发请求排队执行，避免争抢 _pendingQueues 响应队列
            await _executionLock.WaitAsync(ct);
            // P1 修复：lockHeld 标志跟踪锁持有状态，防止 Phase 2 递归调用后
            //   WaitAsync 失败时外层 finally 误调 Release 导致 SemaphoreFullException
            bool lockHeld = true;
            var sw = Stopwatch.StartNew();
            UdsServiceResult result;
            string serviceName = $"0x{sid:X2}";

            try
            {
                // -----------------------------------------------
                // Phase 0: 构建上下文
                // -----------------------------------------------
                // 检查服务是否在配置中启用
                if (!_connectionConfig?.IsServiceEnabled(sid) ?? false)
                {
                    result = new UdsServiceResult
                    {
                        Success = false, Sid = sid,
                        ValidationError = $"服务 0x{sid:X2} 未在配置中启用",
                        ElapsedMs = sw.ElapsedMilliseconds
                    };
                    if (!suppressDiagnosticEvent) OnDiagnosticEvent(result, serviceName);
                    return result;
                }

                var context = new UdsServiceContext
                {
                    Sid = sid,
                    SubFunctionId = subFunction,
                    DataIdentifier = dataIdentifier,
                    DataPayload = dataPayload,
                    SuppressPositiveResponse = IsFunctionalAddressing
                        && sid != 0x3E
                        && !(sid == 0x27 && subFunction.HasValue && subFunction.Value % 2 == 1),
                    CurrentSession = _sessionState.CurrentSession,
                    IsAuthenticated = _sessionState.IsAuthenticated,
                    TimeoutMs = sid switch
                    {
                        0x11 => _connectionConfig?.P2StarTimeoutMs ?? UdsTiming.ExtendedP2Ms,
                        0x3E => _connectionConfig?.P2StarTimeoutMs ?? UdsTiming.TesterPresentP2Ms,
                        _    => _connectionConfig?.P2TimeoutMs ?? UdsTiming.DefaultP2Ms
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
                        RequestData = TryBuildRequestForDisplay(sid, context),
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
                    // 释放锁以允许递归调用 ExecuteAsync（避免自死锁），调用后重新获取
                    _executionLock.Release();
                    lockHeld = false;

                    UdsServiceResult sessionResult;
                    try
                    {
                        sessionResult = await ExecuteAsync(0x10, subFunction: (byte)requiredSession.Value,
                            ct: ct, suppressDiagnosticEvent: false);
                    }
                    finally
                    {
                        // 无论会话切换成功还是失败，都尝试重新获取锁
                        // 注意：如果 ct 已取消，WaitAsync 会抛 OperationCanceledException，
                        // 此时 lockHeld 保持 false，外层 finally 不会重复释放
                        try
                        {
                            await _executionLock.WaitAsync(ct);
                            lockHeld = true;
                        }
                        catch (OperationCanceledException)
                        {
                            // 重新获取锁被取消，lockHeld 保持 false
                            // 让异常继续向上传播，通知调用方请求已取消
                            throw;
                        }
                    }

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
                }
                // 注意: ExecuteAsync(0x10) 的 Phase 5.1 已调用 TransitionTo，无需重复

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

                _log?.Debug($"[UDS] 0x{sid:X2} 请求构建完成: {BitConverter.ToString(requestData).Replace("-", " ")} len={requestData.Length}");
                _log?.Debug($"[UDS] context: SubFunctionId={context.SubFunctionId} DataPayloadLen={context.DataPayload?.Length} SuppressPositiveResponse={context.SuppressPositiveResponse}");

                // -----------------------------------------------
                // Phase 4: ISO-TP 帧传输
                //   P0 修复：当 SuppressPositiveResponse=true 时，ECU 不会回复正响应，
                //   使用无等待发送（功能寻址广播），避免 SendAndWaitAsync 必然超时。
                //   支持 NRC 0x78 (ResponsePending) 循环等待（仅 SPR=false 时）：
                //   - 首次请求使用标准 P2 超时
                //   - 收到 0x78 后切换到 P2* (ExtendedP2Ms) 继续等待最终响应
                //   - 只对最终响应触发一次 DiagnosticEvent
                // -----------------------------------------------

                // P0 修复：SPR 分支 — 发送后不等待响应
                if (context.SuppressPositiveResponse)
                {
                    await _transport.SendFramesWithoutWaitAsync(_functionalCanId, requestData, ct);
                    result = UdsServiceResult.SuccessResult(sid, "已发送（抑制正响应）",
                        BitConverter.ToString(requestData).Replace("-", " "));
                    result.RequestData = requestData;
                    result.ElapsedMs = sw.ElapsedMilliseconds;
                    _sessionState.Touch();
                    if (!suppressDiagnosticEvent) OnDiagnosticEvent(result, serviceName);
                    return result;
                }

                // Phase 4+5 重试循环（缺陷 B 修复：NRC 0x7F 会话漂移时自动重建会话+安全后重试一次）
                bool sessionRecoveryAttempted = false;
                while (true)
                {
                    byte[] responseData;
                    IReadOnlyList<IsoTpFrameLog> allFrameLogs = Array.Empty<IsoTpFrameLog>();
                    int currentTimeout = context.TimeoutMs;
                    bool isFirstResponse = true;
                    int pendingRetryCount = 0;
                    try
                    {
                        while (true)
                        {
                            ct.ThrowIfCancellationRequested();

                            _sessionState.Touch();

                            IsoTpTransactionResult txResult = isFirstResponse
                                ? await _transport.SendAndWaitAsync(requestData, currentTimeout, ct)
                                : await _transport.ReceiveNextResponseAsync(currentTimeout, ct);

                            if (txResult.FrameLogs != null && txResult.FrameLogs.Count > 0)
                            {
                                var logs = new List<IsoTpFrameLog>(allFrameLogs);
                                logs.AddRange(txResult.FrameLogs);
                                allFrameLogs = logs.AsReadOnly();
                            }

                            responseData = txResult.ResponseData;

                            _log?.Debug($"[UDS] 收到响应 len={responseData.Length}"
                                + (responseData.Length > 0 ? $" sid=0x{responseData[0]:X2}" : string.Empty));

                            bool isNegativeResponse = responseData.Length >= 3 && responseData[0] == 0x7F && responseData[1] == sid;
                            bool isResponsePending = isNegativeResponse && responseData[2] == 0x78;

                            if (isResponsePending)
                            {
                                if (++pendingRetryCount > MaxPendingRetries)
                                {
                                    throw new TimeoutException(
                                        $"NRC 0x78 (ResponsePending) 重试次数超过上限 ({MaxPendingRetries})，SID=0x{sid:X2}");
                                }
                                _log?.Debug($"[UDS] 收到 NRC 0x78 (ResponsePending) [{pendingRetryCount}/{MaxPendingRetries}]，切换 P2* 超时继续等待");
                                currentTimeout = _connectionConfig?.P2StarTimeoutMs ?? UdsTiming.ExtendedP2Ms;
                                isFirstResponse = false;
                                continue;
                            }

                            break;
                        }
                    }
                    catch (TimeoutException ex)
                    {
                        result = new UdsServiceResult
                        {
                            Success = false, Sid = sid,
                            RequestData = requestData,
                            TransportError = ex.Message,
                            ElapsedMs = sw.ElapsedMilliseconds,
                            FrameLogs = allFrameLogs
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
                    result.FrameLogs = allFrameLogs;
                    _log?.Debug($"[UDS] ParseResponse: Success={result.Success} Sid=0x{result.Sid:X2}" +
                        (result.NrcCode.HasValue ? $" NRC=0x{result.NrcCode:X2}" : ""));

                    // -----------------------------------------------
                    // Phase 5.0: NRC 0x7F 会话漂移恢复（缺陷 B 修复）
                    //   本地状态机与 ECU 真实会话脱节（ECU 因 S3 超时回退 Default，本地仍显示 Extended），
                    //   重建目标会话 + 安全等级后重试一次原请求。
                    // -----------------------------------------------
                    if (result.NrcCode.HasValue && result.NrcCode.Value == 0x7F
                        && requiredSession.HasValue && !sessionRecoveryAttempted)
                    {
                        sessionRecoveryAttempted = true;
                        byte previousSecurityLevel = _sessionState.SecurityLevel;

                        // 释放锁以允许递归调用（与 Phase 2 相同模式），恢复完成后重新获取
                        _executionLock.Release();
                        lockHeld = false;

                        bool recovered;
                        try
                        {
                            recovered = await RecoverSessionAsync(requiredSession.Value, previousSecurityLevel, ct);
                        }
                        finally
                        {
                            try
                            {
                                await _executionLock.WaitAsync(ct);
                                lockHeld = true;
                            }
                            catch (OperationCanceledException)
                            {
                                // 重新获取锁被取消，lockHeld 保持 false，异常向上传播
                                throw;
                            }
                        }

                        if (recovered)
                            continue;  // 重试原请求
                        // 恢复失败：保留原 0x7F 结果，跳出循环返回
                    }

                    break;
                }

                // -----------------------------------------------
                // Phase 5.1: 特殊 SID 状态同步
                //   0x10 正响应 → 更新会话状态
                //   0x11 正响应 → ECU 复位后回到 Default + Locked
                // -----------------------------------------------
                if (result.Success && sid == 0x10 && subFunction.HasValue)
                {
                    _sessionState.TransitionTo((SessionType)subFunction.Value);
                }
                else if (result.Success && sid == 0x11)
                {
                    // ECU 复位后回到 Default + 未解锁，但不影响 CAN 连接（地址不变）
                    _sessionState.LockSecurity();
                    _sessionState.TransitionTo(SessionType.Default);

                    // 根据 ISO 14229-1，ECU 复位后需要等待 P3 服务器恢复时间
                    // 硬复位(0x01)/KeyOffOn(0x02) 需要较长时间，软复位(0x03)相对较短
                    int resetDelayMs = subFunction.HasValue && subFunction.Value == 0x03
                        ? UdsTiming.SoftResetDelayMs
                        : UdsTiming.HardResetDelayMs;
                    await Task.Delay(resetDelayMs, ct);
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
            finally
            {
                // P1 修复：仅在持有锁时释放，防止 Phase 2 WaitAsync 失败后误调 Release
                if (lockHeld)
                    _executionLock.Release();
            }
        }

        public async Task<UdsServiceResult> ExecuteRawAsync(
            byte[] requestData, byte expectedSid, CancellationToken ct = default)
        {
            ThrowIfNotOpen();

            await _executionLock.WaitAsync(ct);
            bool lockHeld = true;
            var sw = Stopwatch.StartNew();

            try
            {
                var txResult = await _transport.SendAndWaitAsync(
                    requestData, UdsTiming.ExtendedP2Ms, ct);
                var responseData = txResult.ResponseData;

                var result = new UdsServiceResult
                {
                    Success = responseData.Length > 0 && responseData[0] == (expectedSid | 0x40),
                    Sid = expectedSid,
                    RequestData = requestData,
                    ResponseData = responseData,
                    ElapsedMs = sw.ElapsedMilliseconds,
                    FrameLogs = txResult.FrameLogs
                };

                if (!result.Success && responseData.Length >= 3 && responseData[0] == 0x7F)
                    result.NrcCode = responseData[2];

                _sessionState.Touch();
                OnDiagnosticEvent(result, $"0x{expectedSid:X2}");
                return result;
            }
            catch (Exception ex)
            {
                var result = new UdsServiceResult
                {
                    Success = false, Sid = expectedSid,
                    RequestData = requestData,
                    TransportError = ex.Message,
                    ElapsedMs = sw.ElapsedMilliseconds
                };
                OnDiagnosticEvent(result, $"0x{expectedSid:X2}");
                return result;
            }
            finally
            {
                // 仅在持有锁时释放，防止 WaitAsync 取消后误释放
                if (lockHeld)
                    _executionLock.Release();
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

            // M-4 修复：使用 ContinueWith 观察 Task 异常，避免 UnobservedTaskException
            var task = Task.Run(() => TesterPresentLoopAsync(interval, _linkedCts.Token), _linkedCts.Token);
            _ = task.ContinueWith(t =>
            {
                if (t.IsFaulted)
                    _log?.Error(t.Exception, "[UDS] TesterPresent 循环异常退出");
            }, TaskContinuationOptions.OnlyOnFaulted);
        }

        public Task StopTesterPresentAsync()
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
            return Task.CompletedTask;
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
                    // M-4 修复：使用 ILogService.Error 替代 Debug.WriteLine，确保异常被记录
                    _log?.Error(ex, "[UDS] TesterPresent 异常");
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
            // 正响应: 67 [level] [seed...], 负响应: 7F 27 [NRC]
            // 当ECU已解锁安全等级时，返回全0种子，响应可能只有2字节 (67 01)
            if (responseData == null || responseData.Length < 2) return Array.Empty<byte>();
            if (responseData[0] != (0x27 | 0x40)) return Array.Empty<byte>();
            
            // 提取种子部分（从第3字节开始，可能为空）
            if (responseData.Length > 2)
            {
                int seedLen = responseData.Length - 2;
                byte[] seed = new byte[seedLen];
                Array.Copy(responseData, 2, seed, 0, seedLen);
                return seed;
            }
            
            // 响应只有2字节 (67 01)，返回空种子（表示ECU已解锁）
            return Array.Empty<byte>();
        }

        private static bool IsAllZero(byte[] data)
        {
            if (data == null) return true;
            foreach (byte b in data)
            {
                if (b != 0) return false;
            }
            return true;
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

                // 响应列: 基于实际帧日志显示，包含PCI信息，8字节一行，0xCC 填充
                var respHex = FormatResponseDisplay(result.ResponseData, result.FrameLogs);

                // DLC 计算 — 返回 CAN 帧的有效数据字节数（不含填充字节）
                //   请求帧: 根据净荷长度判断帧格式
                //     ≤7B:   经典 CAN SF,    DLC = PCI(1) + 净荷
                //     8-62B: CAN FD SF escape, DLC = escape(1) + len(1) + 净荷
                //     >62B:  CAN FD 多帧,     DLC = 64 (首帧)
                //   响应帧: 根据响应净荷长度独立判断（ECU 可用 CAN FD 响应经典 CAN 请求）
                //     ≤7B:   SF (经典 CAN 或 CAN FD), DLC = PCI(1) + 净荷
                //     8-62B: CAN FD SF escape, DLC = escape(1) + len(1) + 净荷
                //     >62B:  CAN FD FF,       DLC = 64 (首帧)
                int reqDlc = CalculateRequestDlc(result.RequestData);
                int respDlc = CalculateResponseDlc(result.ResponseData);
                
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

                var respPayloadHex = result.ResponseData.Length > 0
                    ? BitConverter.ToString(result.ResponseData).Replace("-", " ")
                    : string.Empty;

                // ★ 合并为单行：请求 + 响应在同一行显示
                DiagnosticEvent?.Invoke(this, new UdsLogEntry
                {
                    Timestamp = now,
                    Direction = $"{txId:X}(dlc={reqDlc})→{rxId:X}(dlc={respDlc})",
                    Service = sid,
                    RequestData = reqHex,
                    ResponseData = respHex,
                    ResponsePayload = respPayloadHex,
                    Status = rxStatus,
                    NrcCode = nrcCode,
                    StatusDetail = statusDetail,
                    IsPositive = result.Success,
                    FrameLogs = result.FrameLogs
                });
            }
            catch { /* 事件处理异常不应中断主流程 */ }
        }

        /// <summary>
        /// 计算请求 CAN 帧的 DLC（帧有效数据字节数，不含填充）。
        ///
        ///   净荷 ≤ 7B:   经典 CAN SF,      DLC = PCI(1) + 净荷
        ///   净荷 8-62B:  CAN FD SF escape, DLC = escape(1) + len(1) + 净荷
        ///   净荷 > 62B:  CAN FD 多帧,      DLC = 64 (首帧)
        /// </summary>
        private int CalculateRequestDlc(byte[] requestData)
        {
            if (requestData == null || requestData.Length == 0)
                return 0;

            bool useCanFd = _connectionConfig?.FdFrame ?? true;
            int sfMax = useCanFd ? UdsTiming.CanFdSingleFrameMaxData : UdsTiming.SingleFrameMaxData;
            int pciOverhead = useCanFd ? 2 : 1;

            if (requestData.Length <= sfMax)
                return requestData.Length + pciOverhead;
            return useCanFd ? UdsTiming.CanFdFrameSize : 8;
        }

        private int CalculateResponseDlc(byte[] responseData)
        {
            if (responseData == null || responseData.Length == 0)
                return 0;

            bool useCanFd = _connectionConfig?.FdFrame ?? true;
            int sfMax = useCanFd ? UdsTiming.CanFdSingleFrameMaxData : UdsTiming.SingleFrameMaxData;
            int pciOverhead = useCanFd ? 2 : 1;

            if (responseData.Length <= sfMax)
                return responseData.Length + pciOverhead;
            return useCanFd ? UdsTiming.CanFdFrameSize : 8;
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
            return UdsMessageFormatter.FormatIsoTpFrames(data, 0xAA, true, true);
        }

        /// <summary>
        /// 责任链拦截（如安全校验失败）时，尝试构建请求净荷用于诊断日志显示。
        /// 构建失败不影响拦截结果（返回空数组，请求列显示为空）。
        /// </summary>
        private byte[] TryBuildRequestForDisplay(byte sid, UdsServiceContext context)
        {
            try
            {
                if (_serviceFactory.IsSupported(sid))
                    return _serviceFactory.Create(sid).BuildRequest(context);
            }
            catch (Exception ex)
            {
                _log?.Debug($"[UDS] 责任链拦截时构建请求净荷失败，SID=0x{sid:X2}，异常: {ex.Message}");
            }
            return Array.Empty<byte>();
        }

        /// <summary>
        /// 格式化响应数据为显示字符串，每行恰好 8 字节，不足用 0xCC 填充。
        /// 
        /// 基于实际帧日志显示，包含真实的PCI信息。
        /// 
        /// 单帧（≤7字节）→ [SF PCI] [data…] [CC 填充到8字节]，共 1 行
        ///   例: [50 03 00 32 01 F4](6B) → "06 50 03 00 32 01 F4 CC"
        /// 多帧（>7字节）→ 按实际帧序列显示，每行8字节，包含PCI信息
        ///   例: FF帧 "11 3F 59 0A 09 91 1A 11"
        ///       CF帧 "21 00 90 80 16 00 90 80"
        /// </summary>
        private static string FormatResponseDisplay(byte[] data, IReadOnlyList<IsoTpFrameLog>? frameLogs)
        {
            if (data == null || data.Length == 0)
                return string.Empty;

            if (frameLogs != null && frameLogs.Count > 0)
            {
                var sb = new System.Text.StringBuilder();
                bool firstLine = true;
                foreach (var frameLog in frameLogs)
                {
                    if (frameLog.Direction != IsoTpFrameDirection.Receive)
                        continue;

                    if (frameLog.Kind == IsoTpFrameKind.FlowControl)
                        continue;

                    if (!firstLine)
                        sb.AppendLine();
                    firstLine = false;

                    var rawData = frameLog.RawData;
                    int actualLen = UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(frameLog.Kind, rawData);

                    for (int i = 0; i < actualLen; i++)
                    {
                        if (i > 0)
                            sb.Append(' ');
                        sb.Append($"{rawData[i]:X2}");
                    }

                    int remaining = actualLen % 8;
                    if (remaining > 0)
                    {
                        for (int i = 0; i < 8 - remaining; i++)
                        {
                            sb.Append(" CC");
                        }
                    }
                }
                return sb.ToString();
            }

            return UdsMessageFormatter.FormatIsoTpFrames(data, 0xCC, true, true);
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
            if (ex != null)
                _log?.Error(ex, $"[UDS Stack] {message}");
            else
                _log?.Error($"[UDS Stack] {message}");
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

                // 修复 P1-13：取消订阅 CAN 适配器错误事件，防止内存泄漏
                _canAdapter.ErrorOccurred -= _onAdapterError;
                _onAdapterError = null;

                // 释放会话状态机（包含后台 S3 超时检查定时器）
                _sessionState.Dispose();

                // 修复 P1-4：释放串行化锁
                _executionLock.Dispose();

                // 修复 P2：释放 CAN 适配器（实现了 IDisposable）
                (_canAdapter as IDisposable)?.Dispose();

                Debug.WriteLine("[UDS Stack] 已释放");
            }
        }
    }
}
