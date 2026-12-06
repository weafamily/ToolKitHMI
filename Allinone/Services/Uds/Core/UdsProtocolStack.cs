using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Globals;
using Allinone.Models.Uds;
using Allinone.Services;
using Allinone.Services.Can.Common;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Adapter;
using Allinone.Services.Uds.Common;
using Allinone.Services.Uds.Factory;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Pipeline;
using Allinone.Services.Uds.Security;
using Allinone.Services.Uds.Services;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Uds.Core
{
    /// <summary>
    /// <b>UDS 协议栈完整实现</b>
    ///
    /// 架构层次（自顶向下）:
    /// ┌─────────────────────────────────────────────────────────┐
    /// │  ViewModel (UdsToolViewModel) — IUdsProtocolStack 调用方 │
    /// └──────────────────────────────┬──────────────────────────┘
    ///                                ↓
    /// ┌─────────────────────────────────────────────────────────┐
    /// │  UdsProtocolStack (本类) — 单例/门面                    │
    /// │  ├── UdsRequestPipeline         (责任链模式)            │
    /// │  ├── UdsSessionStateMachine     (状态机/枚举驱动)        │
    /// │  ├── IUdsServiceFactory         (工厂模式)              │
    /// │  ├── ICanControllerAdapter      (适配器模式)            │
    /// │  └── DiagnosticEvent / SessionChanged / StackError      │
    /// │      (EventHandler 委托回调 = 观察者模式，未用 Prism EA) │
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
        private readonly SecurityAlgorithmManager _securityManager;

        // P1-13 修复：TesterPresent 循环生命周期由 PeriodicLoopRunner（P0-2 组件）封装——
        // 状态内聚（timer/cts/task 私有受 _gate 保护）、Stop 取消并等待循环退出（3s 超时兜底）、
        // Start 幂等停旧（根治启停竞态与 Dispose 后循环仍调已关闭传输层的问题）。
        private PeriodicLoopRunner? _testerPresentRunner;
        private CancellationTokenRegistration _testerPresentExternalCtReg; // 外部 ct 联动停止的注册句柄
        private readonly Action<SessionType, bool, byte> _onStateChanged;
        private Action<string, Exception?, UdsErrorKind>? _onAdapterError; // 修复 P1-13：存储错误事件处理委托以便 Dispose 时取消订阅
        private readonly object _testerPresentLock = new(); // 修复 P2：TesterPresent 状态同步（runner 字段快照读写）
        private int _disposed; // P0-4 修复：0=未释放, 1=已释放（Interlocked 原子，Dispose 幂等）
        private uint _functionalCanId = 0x7DF; // 功能寻址 CAN ID（默认 0x7DF，可由 AsyncOpen 配置）
        private UdsConnectionConfig? _connectionConfig;

        // P1-12 ①：会话变更"门内只记录、放门后发布"——
        // "是否有请求在途"由本字段（当前请求的作用域收集器）判定，与执行流无关：
        // 执行门内任何执行流（请求流自身、S3 定时器回退、硬件回调）触发的会话变更都记入该收集器，
        // 请求退出时统一在放门后发布 → SessionChanged 订阅者绝不在持门期间被调用
        // （防同步重入自死锁 + 异常污染请求结果 + 慢订阅者拉长持门）；无请求在途则立即发布。
        // 旧实现用 AsyncLocal 执行流局部标记判定：门内派生执行流上的会话变更会写入派生流自己的槽
        // 而永不发布（事件静默丢失），或继承到已清空的标记而误判"门外"在持门期间立即发布。
        // 唯一在途性由执行门保证（同一时刻至多一个请求持有 _executionLock）；
        // 字段读写跨执行流可见，故用 Volatile。
        private SessionChangeCollector? _activeSessionChangeCollector;

        // P1-12 ③ + 0x78 优化：0x78 等待策略（ISO 14229-2 标准语义）——
        // ECU 连发 0x78 每次重启 P2* 窗口继续等待（不重发请求）；
        // 次数/总时长护栏由每请求独立的 ResponsePendingBudget 承担（策略保持不可变可共享），
        // 仅当 P2* 窗口内 ECU 无任何响应（含 0x78）→ 传输层窗口超时结束本次请求；
        // AsyncOpen 时由 UdsConnectionConfig.P2StarTimeoutMs 构建窗口初值，
        // 收到 0x50 正响应后按 ECU 广播的 P2*ServerMax 重建（ISO 14229-2 客户端义务）；
        // 读写均发生在执行门内（Phase 5.1 写 / 0x78 循环读，同门串行），引用赋值原子
        private ResponsePendingRetryPolicy _retryPolicy = ResponsePendingRetryPolicy.Default;

        // P2_client（ms）：首个响应等待窗口。ISO 14229-2 要求先按 P2 等待首个响应，
        // ECU 发送 0x78 后才切换到 P2*；收到 0x50 后按 ECU 广播的 P2ServerMax + 余量更新。
        // 读点在 Phase 0（门内），写点在 Phase 5.1（门内）与 AsyncOpen，使用 Volatile 保证可见性。
        private int _p2ClientMs = UdsTiming.DefaultP2Ms;

        // 两阶段发布：Pending 行关联 ID 序列（单调递增）。长耗时 0x78 等待期间 UI 无法
        // 及时看到请求——请求发送即发布 Pending 行（阶段一），最终结果携带同一 ID 原行
        // 补全（阶段二）。Interlocked 递增保证并发安全（多请求串行执行时也保持唯一）。
        private long _pendingSeq;

        /// <summary>
        /// 修复 P1-4：并发请求串行化锁，确保同一时刻仅一个 AsyncExecute 占用传输层。
        /// P0-4 修复：改为 AsyncExecutionGate（RAII 作用域句柄 + 关闭前排空 + Release 幂等），
        /// 根除"Dispose 与在途请求并发时 finally 抛 ObjectDisposedException"缺陷。
        /// </summary>
        private readonly AsyncExecutionGate _executionLock = new();

        // 2c：0x27 Seed→Key 原子事务——外层事务（AsyncRequestSecurityAccess）取得执行门后，
        // 其内部嵌套调用的 AsyncExecute 复用同一执行权（不再排队造成自死锁），
        // 并共用外层的会话变更收集器（放门后统一发布）。AsyncLocal 仅用于"同一执行流"判定：
        // 并发请求/定时器属于不同执行流，不继承该标记，仍需正常排队。
        private readonly AsyncLocal<bool> _executionGateHeld = new();
        private readonly AsyncLocal<SessionChangeCollector?> _ambientSessionChanges = new();

        /// <summary>安全访问 Seed→Key 握手进行中（TesterPresent 本拍跳过，避免插入两步之间）。</summary>
        private volatile bool _securityHandshakeInProgress;

        // P1-12 ③：NRC 0x78 重试护栏由 ResponsePendingRetryPolicy（配置）+ ResponsePendingBudget（每请求状态）承载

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

        /// <summary>P1-13：线程安全读取 TesterPresent 运行状态（由 runner 状态推导，无独立 CTS 字段）</summary>
        public bool IsTesterPresentRunning
        {
            get
            {
                lock (_testerPresentLock)
                    return _testerPresentRunner?.IsRunning ?? false;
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
            SecurityAlgorithmManager? securityManager = null)
        {
            _canAdapter = canAdapter ?? throw new ArgumentNullException(nameof(canAdapter));
            _log = log;
            _transport = new UdsTransportLayer(canAdapter, log);
            _sessionState = new UdsSessionStateMachine();
            _serviceFactory = serviceFactory ?? new UdsServiceFactory();
            _pipeline = new UdsRequestPipeline(log);
            _securityManager = securityManager ?? new SecurityAlgorithmManager(new SecurityAlgorithmFactory(_log));

            _onStateChanged = (_, _, _) => OnSessionStateChanged();
            _sessionState.StateChanged += _onStateChanged;

            // 修复 P1-13：订阅 CAN 适配器错误事件，将通道断开/BUS-OFF 传递到上层 StackError；
            // kind 沿链路传递（ChannelError=总线生命周期 / DiagnosticError=诊断执行相关）。
            // 传输层发送失败（DiagnosticError）只记文件日志、不发布 StackError：
            // 发起方（AsyncExecute/TesterPresent tick）已各自产出结果——前者由 catch 发布带
            // 真实 SID 与实测帧的 DiagnosticEvent（唯一诊断行），后者仅需文件日志；
            // 若此处再发布 StackError，呈现层会按"当前选中服务"追加一条无请求数据的空错误行。
            _onAdapterError = (msg, ex, kind) =>
            {
                if (kind == UdsErrorKind.DiagnosticError)
                {
                    if (ex != null) _log?.Error(ex, msg);
                    else _log?.Error(msg);
                    return;
                }
                OnStackError(msg, ex, kind);
            };
            _canAdapter.ErrorOccurred += _onAdapterError;

            _log?.Info("[UDS Stack] 协议栈已初始化");
        }

        // ============================================================
        //   生命周期
        // ============================================================

        public async Task<bool> AsyncOpen(int channelIndex, uint txId, uint rxId,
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
            return await AsyncOpen(channelIndex, config, ct);
        }

        public Task<bool> AsyncOpen(int channelIndex, UdsConnectionConfig config, CancellationToken ct = default)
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
                // 寻址模式与时序参数非法时拒绝打开（配置错误不静默降级）
                config.Validate();
                _connectionConfig = config;
                // 0x78 优化：等待窗口由连接配置构建——P2* 初值取 P2StarTimeoutMs（非法值 ≤0 回退默认）；
                // 收到 0x50 正响应后按 ECU 广播的 P2*ServerMax 重建（见 Phase 5.1）
                int p2StarMs = config.P2StarTimeoutMs > 0 ? config.P2StarTimeoutMs : UdsTiming.ExtendedP2Ms;
                // P2_client 初值取连接配置（ISO 14229-2：首个响应先按 P2 等待，收到 0x78 才切 P2*）
                Volatile.Write(ref _p2ClientMs,
                    config.P2TimeoutMs > 0 ? config.P2TimeoutMs : UdsTiming.DefaultP2Ms);
                // 0x78 护栏取 UdsTiming 默认值（0 = 不限制）：ISO 14229-2 下客户端只以 P2* 窗口内无响应终止等待
                _retryPolicy = ResponsePendingRetryPolicy.Create(p2StarMs);
                _canAdapter.Open(channelIndex, txId, rxId, config.FdFrame, config.FdBrs);
                // 传递完整连接配置：N_Bs/N_Cr/STmin/BS/扩展寻址/N_As/N_Ar/WFTmax 均需到达 ISO-TP 状态机
                _transport.Open(channelIndex, txId, rxId, config);
                _functionalCanId = functionCanId;
                IsOpen = true;
                _sessionState.Reset();
                _sessionState.SetEcuAddress($"0x{txId:X}");
                PublishSessionChanged(_sessionState.Snapshot); // P1-12 ①：订阅者异常隔离
                _log?.Info($"[UDS Stack] 已打开 Ch={channelIndex} TX=0x{txId:X} RX=0x{rxId:X} Func=0x{functionCanId:X}" +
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

        public async Task AsyncClose(CancellationToken ct = default)
        {
            ThrowIfDisposed();
            await AsyncStopTesterPresent();
            _canAdapter.Close();
            _transport.Close();
            IsOpen = false;
            _sessionState.Reset();
            // Reset 触发 StateChanged → 锁外即时发布（无执行锁），IsOpen=false 时 SessionInfo 返回"未激活"
            _log?.Info("[UDS Stack] 已关闭");
        }

        /// <summary>
        /// 热更新协议栈 CAN ID（物理寻址收发 + 功能寻址）。
        /// 仅更新内部 ID 字段，不重置会话、不中断 TesterPresent、不重注册 CAN 观察者。
        /// 下一帧发送/接收自动使用新 ID。用于运行时修改 RequestCanId/ResponseCanId/FunctionCanId。
        /// </summary>
        /// <remarks>未打开时不执行任何操作（等待 AsyncOpen 时使用新 ID）。</remarks>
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
            PublishSessionChanged(_sessionState.Snapshot); // P1-12 ①：订阅者异常隔离
            _log?.Info($"[UDS Stack] 地址已热更新 TX=0x{txId:X} RX=0x{rxId:X} Func=0x{functionCanId:X}");
        }

        // ============================================================
        //   会话管理
        // ============================================================

        public async Task<UdsServiceResult> AsyncChangeSession(SessionType session, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            ThrowIfNotOpen();
            var result = await AsyncExecute(0x10, subFunction: (byte)session, ct: ct);
            if (result.Success)
                _sessionState.TransitionTo(session);
            return result;
        }

        public async Task<UdsServiceResult> AsyncRequestSecurityAccess(
            SecurityAccessLevelType level, OemType oem, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            ThrowIfNotOpen();

            // 2c：Seed→Key 必须是一个原子事务——原实现两步各自调用 AsyncExecute，
            // 中间释放执行门，任何并发请求（或 TesterPresent）都可能插入 27 01 与 27 02 之间，
            // 打断 ECU 安全握手甚至触发防暴力破解锁定。
            // 此处一次性取得执行门，握手期间嵌套的 AsyncExecute 复用执行权（见 _executionGateHeld），
            // 放门后再统一发布会话变更。
            AsyncExecutionGate.GateHandle gate;
            try
            {
                gate = await _executionLock.AsyncAcquire(ct);
            }
            catch (OperationCanceledException)
            {
                return new UdsServiceResult
                {
                    Success = false,
                    Sid = 0x27,
                    TransportError = "请求排队等待执行时被取消",
                    ElapsedMs = 0
                };
            }

            var sessionChanges = new SessionChangeCollector(PublishSessionChanged);
            bool previousHeld = _executionGateHeld.Value;
            SessionChangeCollector? previousCollector = _ambientSessionChanges.Value;
            _executionGateHeld.Value = true;
            _ambientSessionChanges.Value = sessionChanges;
            Volatile.Write(ref _activeSessionChangeCollector, sessionChanges);
            _securityHandshakeInProgress = true;
            try
            {
                return await AsyncRequestSecurityAccessCore(level, oem, ct);
            }
            finally
            {
                _securityHandshakeInProgress = false;
                Volatile.Write(ref _activeSessionChangeCollector, null);
                _executionGateHeld.Value = previousHeld;
                _ambientSessionChanges.Value = previousCollector;
                gate.Dispose();
                sessionChanges.Flush();
            }
        }

        /// <summary>
        /// 0x27 握手主体（Seed → 计算 Key → SendKey）。
        /// 必须由 <see cref="AsyncRequestSecurityAccess"/> 在持有执行门的事务内调用。
        /// </summary>
        private async Task<UdsServiceResult> AsyncRequestSecurityAccessCore(
            SecurityAccessLevelType level, OemType oem, CancellationToken ct)
        {
            // 按 ISO 14229-1 归一化：RequestSeed = 奇数、SendKey = 偶数 (= RequestSeed + 1)。
            // 任意安全等级（含 0x11 / 0x61 等扩展等级）均按奇偶性推导，避免硬编码导致
            // 未知等级被原 switch 的 `_ => RequestSeedLevel1` 分支静默降级为 0x01。
            var rawLevel = (byte)level;
            var requestSeedLevel = (SecurityAccessLevelType)(rawLevel % 2 == 0 ? rawLevel - 1 : rawLevel);

            // 安全访问 (0x27) 需要 Extended 会话。Phase 2 自动切换已取消，
            // 但 0x27 的 Seed→Key 多步握手必须在同一会话内连续完成，故在此单独保证切换到 Extended。
            //var sessionResult = await AsyncExecute(0x10, subFunction: (byte)SessionType.Extended, ct: ct);
            //if (!sessionResult.Success)
            //{
            //    _sessionState.LockSecurity();
            //    return sessionResult;
            //}

            // Step 1: 请求种子
            // 安全访问握手的第一步 —— 禁止传输层重发：重复 0x27 RequestSeed 会干扰 ECU
            // 安全状态机、可能触发防篡改锁定。一次失败即放弃，不再重试同一个 RequestSeed。
            var seedResult = await AsyncExecute(0x27, subFunction: (byte)requestSeedLevel,
                dataIdentifier: null, dataPayload: null, ct: ct,
                suppressDiagnosticEvent: false);
            if (!seedResult.Success)
            {
                // 失败一次即放弃，并恢复 ECU 安全状态机：重新发送 0x10 会话控制
                // （ISO 14229-1：会话切换会重置安全访问状态，清除半开的 Seed 握手），
                // 避免残留状态污染后续诊断通信。
                _sessionState.LockSecurity();
                await AsyncRestoreEcuSecurityState(ct);
                return seedResult;
            }

            // Step 2: 提取种子
            // P2-10：ExtractSeed 校验响应 level 与请求一致——
            // null = 响应异常（SID/level 不匹配或格式无效）；空数组 = ECU 已解锁（2 字节 67 level）
            var seed = ExtractSeed(seedResult.ResponseData, (byte)requestSeedLevel);
            if (seed == null)
            {
                _sessionState.LockSecurity();
                return new UdsServiceResult
                {
                    Success = false,
                    Sid = 0x27,
                    ValidationError = "安全访问响应异常：种子响应 level 与请求不匹配或响应格式无效",
                    ElapsedMs = 0
                };
            }

            // ISO 14229-1 标准行为：空种子或全0种子说明ECU已经解锁了安全等级
            // 此时直接标记为已认证状态，不再发送 27 02 请求
            if (seed.Length == 0 || IsAllZero(seed))
            {
                byte authLevel = (byte)requestSeedLevel;
                _sessionState.SetAuthenticated(authLevel);
                return UdsServiceResult.SuccessResult(0x27,
                    $"安全等级 {authLevel} 已解锁（收到全0种子，跳过密钥验证）",
                    BitConverter.ToString(seed).Replace("-", " "));
            }

            // Step 3: 计算密钥
            // P1-12 ②：算法异常不再逃逸——SecurityAlgorithmManager 在适配边界将其转换为
            // SecurityKeyResult 业务结果；失败路径必须先锁定安全状态（状态一致）再返回结果。
            var keyResult = _securityManager.CalculateKey(seed, requestSeedLevel, oem);
            if (!keyResult.Success)
            {
                _sessionState.LockSecurity();
                return new UdsServiceResult
                {
                    Success = false,
                    Sid = 0x27,
                    ValidationError = $"安全密钥计算失败: {keyResult.ErrorMessage}",
                    ElapsedMs = 0
                };
            }
            var key = keyResult.Key!;

            // Step 4: 发送密钥
            // SendKey = RequestSeed + 1（ISO 14229-1：偶数子功能），对任意等级通用。
            var sendKeyLevel = (SecurityAccessLevelType)((byte)requestSeedLevel + 1);

            var sendKeyResult = await AsyncExecute(0x27, subFunction: (byte)sendKeyLevel,
                dataPayload: key, ct: ct);

            if (sendKeyResult.Success)
            {
                byte authLevel = (byte)requestSeedLevel;
                _sessionState.SetAuthenticated(authLevel);
            }
            else _sessionState.LockSecurity();

            return sendKeyResult;
        }

        /// <summary>
        /// 安全访问失败后恢复 ECU 安全状态机。
        /// 重新发送一次 0x10 会话控制（使用当前会话类型）。依据 ISO 14229-1，
        /// 会话切换会重置 ECU 的安全访问状态（清除半开的 Seed 握手 / 待校验 Key），
        /// 使 ECU 回到干净的未解锁状态，避免残留握手状态污染后续诊断通信。
        /// 该操作尽力而为：失败（含超时/取消）不冒泡、不阻断本次失败的返回结果。
        /// </summary>
        private async Task AsyncRestoreEcuSecurityState(CancellationToken ct)
        {
            try
            {
                var current = _sessionState.CurrentSession;
                var restore = await AsyncExecute(0x10, subFunction: (byte)current,
                    dataIdentifier: null, dataPayload: null, ct: ct,
                    suppressDiagnosticEvent: true);
                if (restore.Success)
                    _log?.Info($"[UDS] 安全访问失败后已恢复 ECU 会话状态 0x{(byte)current:X2}");
                else
                    _log?.Warn($"[UDS] 安全访问失败后恢复 ECU 会话失败: " +
                               $"{restore.TransportError ?? restore.ValidationError}");
            }
            catch (OperationCanceledException) { /* 取消不冒泡 */ }
            catch (Exception ex)
            {
                _log?.Warn($"[UDS] 安全访问失败后恢复 ECU 会话异常: {ex.Message}");
            }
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
        ///   true — 不记录（用于内部自动操作）。
        /// </param>
        /// <summary>执行一条 UDS 诊断服务（完整参数形式；响应超时不重发请求）。</summary>
        public async Task<UdsServiceResult> AsyncExecute(
            byte sid, byte? subFunction = null, byte[]? dataIdentifier = null,
            byte[]? dataPayload = null, CancellationToken ct = default,
            bool suppressDiagnosticEvent = false)
        {
            ThrowIfDisposed();
            ThrowIfNotOpen();

            // 修复 P1-4：串行化锁，确保并发请求排队执行，避免争抢 _pendingQueues 响应队列
            // P0-4 修复：RAII 作用域句柄——using 作用域结束（含异常路径）自动释放执行权，
            // 不再需要 finally Release；锁关闭后 Release 幂等，调用方永不收到 ObjectDisposedException。
            // P1-12 ①：显式 try/finally——finally 中先释放执行权、再发布延迟的会话变更，
            // 保证 SessionChanged 订阅者绝不在持锁时被调用（防同步重入自死锁 + 异常污染请求结果）。
            // P2-18：排队阶段取消（AsyncAcquire 抛 OCE）与传输阶段取消语义统一——
            // UDS 层约定返回结果对象而非裸抛（原排队取消 OCE 裸抛，同方法两种语义）
            // 2c：若当前执行流已持有执行门（0x27 Seed→Key 事务内的嵌套调用），
            // 直接复用执行权，不再排队（否则同一事务内自锁死）。
            bool ownsGate = !_executionGateHeld.Value;
            AsyncExecutionGate.GateHandle? gate = null;
            if (ownsGate)
            {
                try
                {
                    gate = await _executionLock.AsyncAcquire(ct);
                }
                catch (OperationCanceledException)
                {
                    return new UdsServiceResult
                    {
                        Success = false,
                        Sid = sid,
                        TransportError = "请求排队等待执行时被取消",
                        ElapsedMs = 0
                    };
                }
            }
            var sw = Stopwatch.StartNew();
            UdsServiceResult result;
            string serviceName = $"0x{sid:X2}";

            // 两阶段发布关联 ID 与请求字节——提升到外层 try 之外：外层 catch（取消/异常）
            // 补全 Pending 行时需引用；发送前保持 0/空（发送前失败为单阶段事件）
            long pendingId = 0;
            byte[] requestData = Array.Empty<byte>();

            // P1-12 ①：本次请求的作用域收集器——门内累积会话变更，放门后统一发布。
            // 2c：嵌套调用共用外层事务的收集器（由外层在放门后统一发布），避免持门发布。
            var sessionChanges = _ambientSessionChanges.Value ?? new SessionChangeCollector(PublishSessionChanged);

            try
            {
                // P1-12 ①：登记为"在途请求"——此后任何执行流触发的会话变更都记入本收集器；
                // 与 finally 的摘除严格成对，任何路径（含异常）都不会把"在途"身份残留给后续请求
                Volatile.Write(ref _activeSessionChangeCollector, sessionChanges);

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
                    // ISO 14229-2：所有服务（含 0x11/0x3E）首个响应均先按 P2_client 等待；
                    // ECU 发送 0x78 后由 0x78 循环切换到 P2*，不得用 P2* 或专用超时替代首窗口。
                    TimeoutMs = Volatile.Read(ref _p2ClientMs)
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

                // Phase 3.1: 请求 schema 校验 — 按 ISO 14229-1 服务请求格式拒绝非法参数，
                // 避免缺省/多余字节被静默发送（如 0x14 误清全部 DTC、0x28 缺省禁发）。
                var requestValidationError = handler.ValidateRequest(context);
                if (requestValidationError != null)
                {
                    result = new UdsServiceResult
                    {
                        Success = false, Sid = sid,
                        ValidationError = requestValidationError,
                        ElapsedMs = sw.ElapsedMilliseconds
                    };
                    if (!suppressDiagnosticEvent) OnDiagnosticEvent(result, serviceName);
                    return result;
                }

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
                //   使用无等待发送（功能寻址广播），避免 AsyncSendAndWait 必然超时。
                //   支持 NRC 0x78 (ResponsePending) 循环等待（仅 SPR=false 时）：
                //   - 首次请求使用标准 P2 超时
                //   - 收到 0x78 后切换到 P2* (ExtendedP2Ms) 继续等待最终响应
                //   - 两阶段发布：发送即上屏 Pending 行，最终响应携带同一 PendingId 补全
                // -----------------------------------------------

                // P0 修复：SPR 分支 — 发送后不等待响应
                if (context.SuppressPositiveResponse)
                {
                    await _transport.AsyncSendFramesWithoutWait(_functionalCanId, requestData, ct);
                    result = UdsServiceResult.SuccessResult(sid, "已发送（抑制正响应）",
                        BitConverter.ToString(requestData).Replace("-", " "));
                    result.RequestData = requestData;
                    result.ElapsedMs = sw.ElapsedMilliseconds;
                    _sessionState.Touch();
                    if (!suppressDiagnosticEvent) OnDiagnosticEvent(result, serviceName);
                    return result;
                }

                byte[] responseData;
                // 帧日志单列表累积：每轮仅追加实测帧，避免旧实现"每轮 new List 全量复制"
                // 在 0x78 长等待下的 O(n²) 复制与峰值内存放大；本列表为请求私有，
                // 循环退出后不再改写，直接交由结果对象持有
                var allFrameLogs = new List<IsoTpFrameLog>();
                int currentTimeout = context.TimeoutMs;
                bool isFirstResponse = true;
                // 每请求独立的 0x78 等待预算（次数 + 总时长双护栏）：策略保持不可变配置，
                // 消费状态不跨请求共享
                var pendingBudget = _retryPolicy.Begin();

                // 两阶段发布（阶段 1/2）：请求即将进入传输（含 0x78 长等待）——
                // 先发布 Pending 行使请求列即时上屏，最终结果携带同一 PendingId 原行补全。
                // SPR 分支发送即返回、suppress 路径不出诊断行，均无需两阶段。
                pendingId = !suppressDiagnosticEvent
                    ? PublishPendingRequest(sid, requestData)
                    : 0;

                _log?.Info($"[UDS] SID=0x{sid:X2} 开始传输，首次响应超时={currentTimeout}ms");
                try
                {
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();

                        _sessionState.Touch();

                        IsoTpTransactionResult txResult = isFirstResponse
                            ? await _transport.AsyncSendAndWait(requestData, currentTimeout, ct, allowRetry: false)
                            : await _transport.AsyncReceiveNextResponse(currentTimeout, ct);

                        if (txResult.FrameLogs != null && txResult.FrameLogs.Count > 0)
                            allFrameLogs.AddRange(txResult.FrameLogs);

                        responseData = txResult.ResponseData;

                        _log?.Debug($"[UDS] 收到响应 len={responseData.Length}"
                            + (responseData.Length > 0 ? $" sid=0x{responseData[0]:X2}" : string.Empty));

                        bool isNegativeResponse = responseData.Length >= 3 && responseData[0] == 0x7F && responseData[1] == sid;
                        bool isResponsePending = isNegativeResponse && responseData[2] == 0x78;

                        if (isResponsePending)
                        {
                            // ISO 14229-2 标准语义（策略 + 每请求预算）：
                            // 每次收到 0x78（含 ECU 连发）重启 P2* 计时器继续等待、不重发请求；
                            // 预算越界（次数或总时长，见 ResponsePendingBudget）→ 以明确原因的
                            // 失败结果结束本次请求，不再等待（防异常 ECU 无限占用执行门）。
                            // 窗口内无响应 → 传输层窗口超时；全程可取消——循环顶 ct.ThrowIfCancellationRequested。
                            if (!pendingBudget.TryConsume(out int windowMs, out string? exhaustedReason))
                            {
                                _log?.Warn($"[UDS] SID=0x{sid:X2} NRC 0x78 等待超出护栏：{exhaustedReason}");
                                result = new UdsServiceResult
                                {
                                    Success = false, Sid = sid,
                                    RequestData = requestData,
                                    TransportError = exhaustedReason,
                                    ElapsedMs = sw.ElapsedMilliseconds,
                                    FrameLogs = allFrameLogs
                                };
                                if (!suppressDiagnosticEvent) OnDiagnosticEvent(result, serviceName, pendingId);
                                return result;
                            }

                            currentTimeout = windowMs;
                            _log?.Info($"[UDS] SID=0x{sid:X2} 收到 NRC 0x78 ResponsePending（第 {pendingBudget.ConsumedCount} 次），重启 P2*={currentTimeout}ms 继续等待");
                            // 阶段 1.5：0x78 即时上屏——按同一 PendingId 原位刷新，
                            // 无须等到最终响应才一次性显示全部中间帧
                            PublishPendingProgress(sid, requestData, allFrameLogs.ToArray(), pendingId);
                            isFirstResponse = false;
                            continue;
                        }

                        break;
                    }
                }
                catch (TimeoutException ex)
                {
                    _log?.Warn($"[UDS] SID=0x{sid:X2} 传输超时: {ex.Message} (耗时 {sw.ElapsedMilliseconds}ms)");
                    // 超时异常携带实测帧日志（含传输层重发的请求帧）→ 显示层以实测帧
                    // 渲染请求列；无实测帧时回退累计帧或空（0x78 窗口超时亦走此路径）
                    var timeoutFrameLogs = (ex as UdsTransportTimeoutException)?.FrameLogs
                        ?? allFrameLogs;
                    result = new UdsServiceResult
                    {
                        Success = false, Sid = sid,
                        RequestData = requestData,
                        TransportError = ex.Message,
                        ElapsedMs = sw.ElapsedMilliseconds,
                        FrameLogs = timeoutFrameLogs
                    };
                    if (!suppressDiagnosticEvent) OnDiagnosticEvent(result, serviceName, pendingId);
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
                // Phase 5.1: 特殊 SID 状态同步
                //   0x10 正响应 → 更新会话状态
                //   0x11 正响应 → ECU 复位后回到 Default + Locked
                // -----------------------------------------------
                if (result.Success && sid == 0x10 && subFunction.HasValue)
                {
                    var targetSession = (SessionType)subFunction.Value;
                    // ISO 14229-1：ECU 对每个 0x10 正响应都会重置安全访问，即使目标会话与当前相同。
                    // 同会话时 TransitionTo 会提前返回（不发事件、不清安全状态），因此需显式锁定，
                    // 否则界面「安全等级」镜像会残留上一次的解锁等级（ECU 实际已锁定）。
                    if (_sessionState.CurrentSession == targetSession)
                        _sessionState.LockSecurity();
                    else
                        _sessionState.TransitionTo(targetSession);

                    // 0x78 优化（策略1）：采用 ECU 在 0x50 正响应中广播的 P2*ServerMax（ISO 14229-2）
                    ApplyAdvertisedTimingFromSessionControl(responseData);
                }
                else if (result.Success && sid == 0x11)
                {
                    // ECU 复位后回到 Default + 未解锁，但不影响 CAN 连接（地址不变）
                    _sessionState.LockSecurity();
                    _sessionState.TransitionTo(SessionType.Default);
                }

                // -----------------------------------------------
                // Phase 6: 观察者模式 — 发布事件 + 记录日志
                // 必须在复位等待延迟之前发布：ECU 已回正响应，诊断行应即时上屏，
                // 不应被下方 P3 复位延迟阻塞（延迟仅用于串行化后续请求）。
                // -----------------------------------------------
                if (!suppressDiagnosticEvent) OnDiagnosticEvent(result, serviceName, pendingId);

                // 0x11 复位后等待 P3 服务器恢复时间（ISO 14229-1）：
                // 硬复位(0x01)/KeyOffOn(0x02) 需要较长时间，软复位(0x03)相对较短。
                // 仅占用执行锁串行化后续诊断请求，待 ECU 恢复后再放行；
                // 不再阻塞上面已发布的诊断日志。
                if (result.Success && sid == 0x11)
                {
                    int resetDelayMs = subFunction.HasValue && subFunction.Value == 0x03
                        ? UdsTiming.SoftResetDelayMs
                        : UdsTiming.HardResetDelayMs;
                    try
                    {
                        await Task.Delay(resetDelayMs, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        // 终态行已发布：取消只终止 P3 等待，不得再进入外层取消分支补发
                        // "请求执行被取消"——否则同一请求出现"正响应 + 取消"两条矛盾行。
                        _log?.Info($"[UDS] SID=0x11 复位等待期间被取消，已发布的正响应结果保持不变");
                    }
                }

                return result;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // 传输阶段取消（用户停止批量/断开/销毁）：预期控制流而非服务异常——
                // 遵循 P2-18 约定返回结果对象而非裸抛（与排队阶段取消语义一致），
                // 不触发 OnStackError（取消不是诊断结果，避免错误面板误报）。
                // 两阶段补全例外：已上屏的 Pending 行必须给出终态，否则悬挂的
                // "等待响应"会误导用户；未发布阶段一（发送前取消/抑制）则维持无事件。
                _log?.Info($"[UDS] SID=0x{sid:X2} 执行被取消（耗时 {sw.ElapsedMilliseconds}ms）");
                if (!suppressDiagnosticEvent && pendingId != 0)
                {
                    OnDiagnosticEvent(new UdsServiceResult
                    {
                        Success = false,
                        Sid = sid,
                        RequestData = requestData,
                        TransportError = "请求执行被取消",
                        ElapsedMs = sw.ElapsedMilliseconds
                    }, serviceName, pendingId);
                }
                return new UdsServiceResult
                {
                    Success = false,
                    Sid = sid,
                    TransportError = "请求执行被取消",
                    ElapsedMs = sw.ElapsedMilliseconds
                };
            }
            catch (Exception ex)
            {
                // 异常只记文件日志：诊断日志行由下方 OnDiagnosticEvent 统一发布
                //（带真实 SID/请求帧），此处再走 OnStackError 会产生一条重复的空错误行。
                _log?.Error(ex, $"[UDS] 服务执行异常 SID=0x{sid:X2}");
                result = new UdsServiceResult
                {
                    Success = false, Sid = sid,
                    TransportError = ex.Message,
                    ElapsedMs = sw.ElapsedMilliseconds
                };
                if (!suppressDiagnosticEvent) OnDiagnosticEvent(result, serviceName, pendingId);
                return result;
            }
            finally
            {
                // P1-12 ①：先摘除在途登记（此后其它执行流触发的会话变更恢复为立即发布，
                // 不会被记入已发布的收集器而丢失），再释放执行权（幂等；订阅者绝不在持门期间
                // 被调用），最后发布本请求在门内累积的会话变更。
                // 订阅者异常由 PublishSessionChanged 隔离，不影响本请求的结果与释放。
                // 2c：嵌套调用（ownsGate=false）不得释放/清空外层事务的执行权与收集器。
                if (ownsGate)
                {
                    Volatile.Write(ref _activeSessionChangeCollector, null);
                    gate!.Dispose();
                    sessionChanges.Flush();
                }
            }
        }

        /// <summary>
        /// 0x78 优化（策略1）：0x10 正响应后采用 ECU 广播的时序参数（ISO 14229-1 §9.3.1.2）——
        /// P2_client = P2ServerMax + 客户端余量；P2* 窗口 = P2*ServerMax。
        /// 仅在执行门内（Phase 5.1）调用，与后续请求的读取点同门串行，写入使用 Volatile。
        /// </summary>
        private void ApplyAdvertisedTimingFromSessionControl(byte[] responseData)
        {
            if (!SessionControlHandler.TryExtractTimingParameters(responseData, out int p2Ms, out int p2StarMs))
                return; // 响应缺时序参数（截断帧/非标准 ECU）→ 保持当前策略

            int marginMs = _connectionConfig?.P2ClientMarginMs ?? UdsTiming.P2ClientMarginMs;
            int effectiveP2Ms = Volatile.Read(ref _p2ClientMs);
            if (p2Ms > 0)
            {
                effectiveP2Ms = p2Ms + marginMs;
                Volatile.Write(ref _p2ClientMs, effectiveP2Ms);
            }
            else
            {
                _log?.Warn($"[UDS] ECU 广播的 P2ServerMax 无效（{p2Ms}ms），" +
                           $"保持当前 P2_client（{effectiveP2Ms}ms）");
            }

            if (p2StarMs > 0)
                _retryPolicy = ResponsePendingRetryPolicy.Create(p2StarMs);
            else
            {
                _log?.Warn($"[UDS] ECU 广播的 P2*ServerMax 无效（{p2StarMs}ms），" +
                           $"保持当前 0x78 等待策略（{_retryPolicy.WindowTimeoutMs}ms）");
            }

            _log?.Info($"[UDS] 采用 ECU 广播时序: P2={p2Ms}ms → P2_client={effectiveP2Ms}ms（余量 {marginMs}ms）, " +
                       $"P2*={p2StarMs}ms → 0x78 等待窗口 = {_retryPolicy.WindowTimeoutMs}ms");
        }

        public async Task<UdsServiceResult> AsyncExecuteRaw(
            byte[] requestData, byte expectedSid, CancellationToken ct = default)
        {
            ThrowIfDisposed();
            ThrowIfNotOpen();

            // P0-4：RAII 作用域句柄自动释放执行权（含异常路径），不再需要 finally
            // P1-12 ①：显式 try/finally——先释放执行权再发布延迟的会话变更（见 AsyncExecute）
            // P2-18：排队取消统一为结果对象（见 AsyncExecute）
            AsyncExecutionGate.GateHandle gate;
            try
            {
                gate = await _executionLock.AsyncAcquire(ct);
            }
            catch (OperationCanceledException)
            {
                return new UdsServiceResult
                {
                    Success = false,
                    Sid = expectedSid,
                    RequestData = requestData,
                    TransportError = "请求排队等待执行时被取消",
                    ElapsedMs = 0
                };
            }
            var sw = Stopwatch.StartNew();

            // 两阶段发布关联 ID——提升到 try 之外：catch（超时/异常）补全 Pending 行时引用
            long pendingId = 0;

            // P1-12 ①：本次请求的作用域收集器——门内累积会话变更，放门后统一发布
            var sessionChanges = new SessionChangeCollector(PublishSessionChanged);

            try
            {
                // P1-12 ①：登记为"在途请求"——与 finally 的摘除严格成对
                Volatile.Write(ref _activeSessionChangeCollector, sessionChanges);

                byte[] responseData;
                // 帧日志单列表累积（与 AsyncExecute 同构，避免每轮全量复制）
                var allFrameLogs = new List<IsoTpFrameLog>();
                // ISO 14229-2：原始命令同样先按 P2_client 等待首个响应，0x78 后切 P2*
                int currentTimeout = Volatile.Read(ref _p2ClientMs);
                bool isFirstResponse = true;
                // 每请求独立的 0x78 等待预算（次数 + 总时长双护栏，与 AsyncExecute 同构）
                var pendingBudget = _retryPolicy.Begin();

                // 两阶段发布（阶段 1/2）：发送即上屏 Pending 行，最终结果携带同一 PendingId 补全
                pendingId = PublishPendingRequest(expectedSid, requestData);

                // 0x78 (ResponsePending) 循环——与 AsyncExecute 同构（ISO 14229-2 语义）：
                // 每次收到 NRC 0x78（含 ECU 连发）不重发请求、重启 P2* 窗口继续等待最终响应；
                // 仅当 P2* 窗口内无任何响应（含 0x78）由传输层超时结束，全程可取消。
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    _sessionState.Touch();

                    IsoTpTransactionResult txResult = isFirstResponse
                        ? await _transport.AsyncSendAndWait(requestData, currentTimeout, ct, allowRetry: false)
                        : await _transport.AsyncReceiveNextResponse(currentTimeout, ct);

                    if (txResult.FrameLogs != null && txResult.FrameLogs.Count > 0)
                        allFrameLogs.AddRange(txResult.FrameLogs);

                    responseData = txResult.ResponseData;

                    bool isNegativeResponse = responseData.Length >= 3
                        && responseData[0] == 0x7F && responseData[1] == expectedSid;
                    bool isResponsePending = isNegativeResponse && responseData[2] == 0x78;

                    if (isResponsePending)
                    {
                        // 预算越界（次数或总时长）→ 以明确原因的失败结果结束，不再等待
                        if (!pendingBudget.TryConsume(out int windowMs, out string? exhaustedReason))
                        {
                            _log?.Warn($"[UDS] Raw SID=0x{expectedSid:X2} NRC 0x78 等待超出护栏：{exhaustedReason}");
                            var budgetResult = new UdsServiceResult
                            {
                                Success = false, Sid = expectedSid,
                                RequestData = requestData,
                                TransportError = exhaustedReason,
                                ElapsedMs = sw.ElapsedMilliseconds,
                                FrameLogs = allFrameLogs
                            };
                            OnDiagnosticEvent(budgetResult, $"0x{expectedSid:X2}", pendingId);
                            return budgetResult;
                        }

                        currentTimeout = windowMs;
                        _log?.Info($"[UDS] Raw SID=0x{expectedSid:X2} 收到 NRC 0x78 ResponsePending " +
                                   $"（第 {pendingBudget.ConsumedCount} 次），重启 P2*={currentTimeout}ms 继续等待");
                        // 阶段 1.5：0x78 即时上屏（与 AsyncExecute 同构）
                        PublishPendingProgress(expectedSid, requestData, allFrameLogs.ToArray(), pendingId);
                        isFirstResponse = false;
                        continue;
                    }

                    break;
                }

                var result = new UdsServiceResult
                {
                    Success = responseData.Length > 0 && responseData[0] == (expectedSid | 0x40),
                    Sid = expectedSid,
                    RequestData = requestData,
                    ResponseData = responseData,
                    ElapsedMs = sw.ElapsedMilliseconds,
                    FrameLogs = allFrameLogs
                };

                if (!result.Success && responseData.Length >= 3 && responseData[0] == 0x7F)
                    result.NrcCode = responseData[2];

                _sessionState.Touch();
                OnDiagnosticEvent(result, $"0x{expectedSid:X2}", pendingId);
                return result;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // 与 AsyncExecute 同构：取消是预期控制流（不触发 StackError），
                // 但已上屏的 Pending 行必须给出终态，否则用户停止批量/断开后
                // 该行永远停留在"等待响应"。
                _log?.Info($"[UDS] Raw SID=0x{expectedSid:X2} 执行被取消（耗时 {sw.ElapsedMilliseconds}ms）");
                var cancelled = new UdsServiceResult
                {
                    Success = false, Sid = expectedSid,
                    RequestData = requestData,
                    TransportError = "请求执行被取消",
                    ElapsedMs = sw.ElapsedMilliseconds
                };
                if (pendingId != 0)
                    OnDiagnosticEvent(cancelled, $"0x{expectedSid:X2}", pendingId);
                return cancelled;
            }
            catch (TimeoutException ex)
            {
                // 传输超时（含 0x78 窗口超时）——使用携带帧日志渲染请求列，无携带时回退空
                var timeoutFrameLogs = (ex as UdsTransportTimeoutException)?.FrameLogs
                    ?? Array.Empty<IsoTpFrameLog>();
                var result = new UdsServiceResult
                {
                    Success = false, Sid = expectedSid,
                    RequestData = requestData,
                    TransportError = ex.Message,
                    ElapsedMs = sw.ElapsedMilliseconds,
                    FrameLogs = timeoutFrameLogs
                };
                OnDiagnosticEvent(result, $"0x{expectedSid:X2}", pendingId);
                return result;
            }
            catch (Exception ex)
            {
                // 传输超时异常携带实测帧日志（含重发的请求帧）→ 显示层以实测帧渲染请求列；
                // 非超时异常（无携带帧）回退空帧日志
                var timeoutFrameLogs = (ex as UdsTransportTimeoutException)?.FrameLogs
                    ?? Array.Empty<IsoTpFrameLog>();
                var result = new UdsServiceResult
                {
                    Success = false, Sid = expectedSid,
                    RequestData = requestData,
                    TransportError = ex.Message,
                    ElapsedMs = sw.ElapsedMilliseconds,
                    FrameLogs = timeoutFrameLogs
                };
                OnDiagnosticEvent(result, $"0x{expectedSid:X2}", pendingId);
                return result;
            }
            finally
            {
                // P1-12 ①：先摘除在途登记（此后其它执行流触发的会话变更恢复为立即发布），
                // 再释放执行权（幂等；订阅者绝不在持门期间被调用），
                // 最后发布本请求在门内累积的会话变更
                Volatile.Write(ref _activeSessionChangeCollector, null);
                gate.Dispose();
                sessionChanges.Flush();
            }
        }

        // ============================================================
        //   Tester Present
        // ============================================================

        public async Task AsyncStartTesterPresent(TimeSpan interval, CancellationToken ct = default)
        {
            ThrowIfNotOpen();

            // P1-13：先等待旧循环退出（根除 Start→Stop→Start 快速切换的瞬时双循环）
            await AsyncStopTesterPresent();

            // 循环动作：功能寻址发送 0x3E 0x80（抑制正响应），不注册接收器，避免竞争 _rxId 队列
            var runner = new PeriodicLoopRunner(
                tickAction: token => AsyncTesterPresentTick(token),
                interval: interval,
                onTickFaulted: ex =>
                {
                    _log?.Error(ex, "[UDS] TesterPresent 异常");
                    // 只听模式属于策略性禁发：立即停止周期任务，避免每 3 秒刷一次错误日志
                    if (ex is CanWriteSuppressedException)
                        _ = AsyncStopTesterPresentAfterFault();
                });

            // 外部 ct 联动停止（保持原 linkedCts 语义）；Stop 时注销
            var externalReg = ct.CanBeCanceled
                ? ct.Register(() => runner.Stop())
                : default;

            lock (_testerPresentLock)
            {
                _testerPresentRunner = runner;
                _testerPresentExternalCtReg = externalReg;
            }

            // 首帧立即发送，避免勾选「诊断在线」后需等待一个完整周期（默认 3s）才刷出第一帧：
            // PeriodicTimer 的首拍在间隔之后，故在启动循环前手动补一次 tick。
            // 单帧失败按 onTickFaulted 同策略隔离（不影响周期循环启动）；外部取消则交由调用方处理。
            try
            {
                await AsyncTesterPresentTick(ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (CanWriteSuppressedException ex)
            {
                // 首帧即被策略性禁发（只听模式）：不启动循环，直接回退
                _log?.Warn($"[UDS] {ex.Message}，TesterPresent 未启动");
                lock (_testerPresentLock)
                {
                    _testerPresentRunner = null;
                    _testerPresentExternalCtReg = default;
                }
                externalReg.Dispose();
                return;
            }
            catch (Exception ex)
            {
                _log?.Error(ex, "[UDS] TesterPresent 异常");
            }

            runner.Start(); // Start 内部幂等停旧 + 循环体持有局部引用，返回后即可安全 Stop
        }

        public async Task AsyncStopTesterPresent()
        {
            PeriodicLoopRunner? runner;            
			CancellationTokenRegistration externalReg;

            lock (_testerPresentLock)
            {
                runner = _testerPresentRunner;
                externalReg = _testerPresentExternalCtReg;
                _testerPresentRunner = null;
                _testerPresentExternalCtReg = default;
            }

            externalReg.Dispose(); // 注销外部 ct 联动（防泄漏）

            if (runner != null)
            {
                // P1-13：取消并等待循环退出（runner.Stop 内部 3s 超时兜底）——
                // 放到线程池执行，不阻塞调用方线程
                await Task.Run(() => runner.Stop());
            }
        }

        /// <summary>
        /// P1-13：TesterPresent 单次 tick——发送 0x3E 0x80（功能寻址，抑制正响应）并刷新会话活动时间。
        /// ISO 14229-1: 0x3E 的 SuppressPositiveResponse 位 (bit 7) 置 1 时 ECU 不回复。
        /// 单次异常由 PeriodicLoopRunner 的 onTickFaulted 隔离（循环继续），取消由 runner 处理。
        /// </summary>
        /// <summary>周期任务内部故障后异步停止：避免在 tick 回调里同步等待自身。</summary>
        private async Task AsyncStopTesterPresentAfterFault()
        {
            try
            {
                await AsyncStopTesterPresent();
            }
            catch (Exception ex)
            {
                _log?.Debug($"[UDS] 故障后停止 TesterPresent 失败: {ex.Message}");
            }
        }

        private async Task AsyncTesterPresentTick(CancellationToken ct)
        {
            // 2c：0x27 Seed→Key 握手期间跳过本拍——避免 0x3E 插入 27 01 与 27 02 之间，
            // 干扰部分 OEM ECU 的安全握手状态机。握手通常远短于 S3（5s）且下一拍 3s 后即到，
            // 跳过一拍不会导致会话掉线；不改为排队等门是为了避免长例程持门时 keepalive 被饿死。
            if (_securityHandshakeInProgress)
            {
                _log?.Debug("[UDS] 安全访问 Seed→Key 握手进行中，跳过本次 TesterPresent");
                return;
            }

            var requestData = new byte[] { 0x3E, 0x80 };
            await _transport.AsyncSendFramesWithoutWait(_functionalCanId, requestData, ct);
            _sessionState.Touch();
        }

        // ============================================================
        //   响应解析 — 安全访问 Seed 提取
        //   (密钥计算已委托给 SecurityAlgorithmManager)
        // ============================================================

        private static byte[]? ExtractSeed(byte[] responseData, byte expectedLevel)
        {
            // 正响应: 67 [level] [seed...], 负响应: 7F 27 [NRC]
            // 当ECU已解锁安全等级时，返回全0种子，响应可能只有2字节 (67 01)
            // P2-10：校验响应 level 与请求一致（ISO 14229-1）——
            // null = 响应异常（SID 非 0x67 / level 不匹配 / 长度不足）；空数组 = ECU 已解锁
            if (responseData == null || responseData.Length < 2) return null;
            if (responseData[0] != (0x27 | 0x40)) return null;
            if (responseData[1] != expectedLevel) return null; // level 不匹配 → 异常（非"已解锁"）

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

        /// <summary>
        /// P1-12 ①：状态机内部事件处理器——门内只记录、放门后发布。
        /// 有请求在途（执行门内）时记入该请求的作用域收集器，延迟到放门后统一发布，
        /// 防止订阅者同步重入自死锁、订阅者异常污染请求结果、以及订阅者慢操作拉长持锁时间；
        /// 无请求在途（S3 定时器回退、连接/断开等）时立即发布，保持会话回退的即时性。
        /// "是否有请求在途"由 <see cref="_activeSessionChangeCollector"/> 判定，与执行流无关——
        /// 门内派生执行流（S3 定时器、硬件回调）上的变更同样被延迟，既不丢失也不提前发布。
        /// </summary>
        private void OnSessionStateChanged()
        {
            var snapshot = _sessionState.Snapshot; // 原子快照（状态机内部 lock 保护）
            var collector = Volatile.Read(ref _activeSessionChangeCollector);
            if (collector != null)
            {
                // 请求在途（执行门内）：记入该请求的作用域，放门后统一发布
                collector.Record(snapshot);
            }
            else
            {
                PublishSessionChanged(snapshot);
            }
        }

        /// <summary>
        /// P1-12 ①：发布会话变更事件——订阅者异常隔离（观察者规范）：
        /// 单个订阅者抛异常不得影响协议栈其他逻辑，记录 Error 日志后继续。
        /// </summary>
        private void PublishSessionChanged(UdsSessionInfo snapshot)
        {
            try
            {
                SessionChanged?.Invoke(this, snapshot);
            }
            catch (Exception ex)
            {
                _log?.Error(ex, "[UDS] SessionChanged 订阅者异常（已隔离，不影响协议栈）");
            }
        }

        /// <summary>
        /// 两阶段发布（阶段 1/2）：请求已构建、即将发送——立即发布 Pending 诊断行，
        /// 请求列先行上屏（响应列留空），使长耗时 0x78 等待期间 UI 即时可见。
        /// 返回关联 ID，供阶段 2（最终结果）携带以完成原行补全；调用方须在
        /// 全部退出路径（最终响应/超时/取消/异常）发布携带同一 ID 的完成事件。
        /// </summary>
        private long PublishPendingRequest(byte sid, byte[] requestData)
        {
            long pendingId = Interlocked.Increment(ref _pendingSeq);
            try
            {
                // 无实测帧日志（尚未发送）——DLC 按编码规则推测，请求列按 ISO-TP 编码
                // 渲染（含 PCI 头，与完成行同构：FormatRequestDisplay 无帧时走
                // BuildIsoTpMessageHex 推测兜底，Pending 行与最终行显示格式一致）
                int reqDlc = CalculateRequestDlc(requestData, null);
                DiagnosticEvent?.Invoke(this, new UdsLogEntry
                {
                    PendingId = pendingId,
                    Timestamp = DateTime.Now.ToString("HH:mm:ss.fff"),
                    Direction = $"{_transport.TxId:X}(dlc={reqDlc})→{_transport.RxId:X}",
                    Service = $"0x{sid:X2}",
                    RequestData = FormatRequestDisplay(requestData, null),
                    ResponseData = string.Empty,
                    ResponsePayload = string.Empty,
                    Status = UdsResponseStatus.Pending,
                    IsPositive = false,
                    FrameLogs = Array.Empty<IsoTpFrameLog>()
                });
                _log?.Debug($"[UDS] SID=0x{sid:X2} 请求已发送（PendingId={pendingId}），等待最终响应");
            }
            catch (Exception ex)
            {
                // P1-23：订阅者异常隔离，不影响主流程（AGENTS 5.2 禁止裸 catch——记录日志可诊断）
                _log?.Error(ex, "[UDS] Pending DiagnosticEvent 订阅者异常（已隔离，不影响协议栈）");
            }
            return pendingId;
        }

        /// <summary>
        /// 两阶段发布（阶段 1.5）：收到 NRC 0x78 中间响应后，以同一 PendingId 原位刷新请求行，
        /// 使每个 0x78 帧即时上屏——避免长等待期间页面无任何响应帧、最终响应到达才一次性显示。
        /// 仅刷新展示属性，状态保持 Pending；终态仍由携带同一 PendingId 的最终结果补全。
        /// </summary>
        private void PublishPendingProgress(byte sid, byte[] requestData, IReadOnlyList<IsoTpFrameLog> frameLogs, long pendingId)
        {
            if (pendingId == 0) return;

            try
            {
                int reqDlc = CalculateRequestDlc(requestData, frameLogs);
                int measuredRespDlc = SumFrameLengths(frameLogs, IsoTpFrameDirection.Receive);
                int respDlc = measuredRespDlc >= 0 ? measuredRespDlc : 0;

                DiagnosticEvent?.Invoke(this, new UdsLogEntry
                {
                    PendingId = pendingId,
                    Timestamp = DateTime.Now.ToString("HH:mm:ss.fff"),
                    Direction = $"{_transport.TxId:X}(dlc={reqDlc})→{_transport.RxId:X}(dlc={respDlc})",
                    Service = $"0x{sid:X2}",
                    RequestData = FormatRequestDisplay(requestData, frameLogs),
                    // 中间响应尚无最终净荷：响应列直接取帧日志交换流（含本次 0x78 帧）
                    ResponseData = UdsMessageFormatter.BuildExchangeStreamHex(frameLogs),
                    ResponsePayload = string.Empty,
                    Status = UdsResponseStatus.Pending,
                    IsPositive = false,
                    FrameLogs = frameLogs
                });
            }
            catch (Exception ex)
            {
                _log?.Error(ex, "[UDS] Pending 进度事件订阅者异常（已隔离，不影响协议栈）");
            }
        }

        private void OnDiagnosticEvent(UdsServiceResult result, string serviceName, long pendingId = 0)
        {
            try
            {
                var now = DateTime.Now.ToString("HH:mm:ss.fff");
                var txId = _transport.TxId;
                var rxId = _transport.RxId;
                var sid = $"0x{result.Sid:X2}";

                // 请求列: 实测帧日志的实际帧字节流（与 FrameLogs 同源，含 PCI/填充）
                var reqHex = FormatRequestDisplay(result.RequestData, result.FrameLogs);

                // 响应列: 帧级完整交换流——最终有效响应段的 RX 帧 + 测试端流控帧（TX 30 xx）
                // 按真实时间顺序串联（含各帧 PCI/物理填充），与标准总线数据流逐帧一致；
                // 长度按显示字节计数（含流控帧），净荷本身另由 ResponsePayload 承载
                var respHex = FormatResponseDisplay(result.ResponseData, result.FrameLogs);

                // DLC 计算 — 实际总线传输字节数（实测帧日志优先，无帧日志按编码规则推测）：
                //   请求方向: 发送帧（SF/FF/CF，不含流控）长度求和（含超时重发）
                //   响应方向: 仅计最后一段帧序（最终有效响应）的接收帧——流控帧为 TX 方向，不计入；
                //             ECU 可用 CAN FD 响应经典 CAN 请求，故按实测帧判定
                int reqDlc = CalculateRequestDlc(result.RequestData, result.FrameLogs);
                int respDlc = CalculateResponseDlc(result.ResponseData, result.FrameLogs);
                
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
                    PendingId = pendingId,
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
            catch (Exception ex)
            {
                // P1-23：事件处理异常不应中断主流程（AGENTS 5.2 禁止裸 catch——记录日志可诊断）
                _log?.Error(ex, "[UDS] DiagnosticEvent 订阅者异常（已隔离，不影响协议栈）");
            }
        }

        /// <summary>
        /// 计算请求方向的 DLC（实际总线传输总字节数）。
        ///
        /// 实测优先：从帧日志取发送方向（不含流控帧）的原始帧长度求和——这是
        /// 真实发送到总线的字节数（CAN FD 单帧含物理层填充到 8 字节、多帧含全部帧）。
        /// 无帧日志（如 TesterPresent 无等待发送路径）时按编码规则推测：
        ///   净荷 ≤ 7B:   经典 SF, DLC = 1 + 净荷；CAN FD 模式帧填充到 8（ISO 15765-2 最小帧长），DLC = 8
        ///   净荷 8-62B:  CAN FD SF escape, DLC = 2 + 净荷，并补齐到合法 CAN FD 数据长度（如 34B → 48）
        ///   净荷 > 上限:  多帧, DLC = 首帧帧长（8/64）
        /// </summary>
        private int CalculateRequestDlc(byte[] requestData, IReadOnlyList<IsoTpFrameLog>? frameLogs)
        {
            if (requestData == null || requestData.Length == 0)
                return 0;

            int measured = SumFrameLengths(frameLogs, IsoTpFrameDirection.Send);
            if (measured >= 0)
                return measured;

            return EstimateDlc(requestData.Length, _connectionConfig?.FdFrame ?? true);
        }

        /// <summary>
        /// 计算响应方向的 DLC：实测 Receive 方向<b>最后一段帧序</b>（最终有效响应）的帧长求和，
        /// 反映 ECU 侧实际传输的帧字节数——0x78 等多响应场景中间响应字节不计入
        /// （响应列已完整展示 0x78 中间响应段，DLC 仍按最终有效响应计量）；
        /// 测试端流控帧（TX 30 xx）属发送方向，不计入响应 DLC（但会出现在响应列交换流中）。
        /// 无帧日志时按编码规则推测兜底。
        /// </summary>
        private int CalculateResponseDlc(byte[] responseData, IReadOnlyList<IsoTpFrameLog>? frameLogs)
        {
            if (responseData == null || responseData.Length == 0)
                return 0;

            int measured = SumFrameLengths(frameLogs, IsoTpFrameDirection.Receive);
            if (measured >= 0)
                return measured;

            return EstimateDlc(responseData.Length, _connectionConfig?.FdFrame ?? true);
        }

        /// <summary>按编码规则推测 DLC（帧日志不可用时的兜底路径）。</summary>
        private static int EstimateDlc(int payloadLength, bool useCanFd)
        {
            if (payloadLength <= UdsTiming.SingleFrameMaxData)
                return useCanFd ? 8 : payloadLength + 1;

            int sfMax = useCanFd ? UdsTiming.CanFdSingleFrameMaxData : UdsTiming.SingleFrameMaxData;
            if (payloadLength <= sfMax)
                return useCanFd
                    ? UdsTiming.GetValidCanFdLength(payloadLength + 2)
                    : payloadLength + 1;

            return useCanFd ? UdsTiming.CanFdFrameSize : 8;
        }

        /// <summary>
        /// 汇总指定方向（不含流控帧）的原始帧字节数；该方向无任何帧时返回 -1 表示不可实测。
        /// 方向差异（与 BuildFrameStreamHex 同构，保证 DLC 与列显示一致）：
        /// - 发送方向：全部发送帧求和（DLC = 总线实际传输总字节数，含超时重发）。
        /// - 接收方向：仅计<b>最后一段帧序</b>（新 SF/FF 重置累加）——0x78 等多响应场景下
        ///   DLC = 最终有效响应的字节数，与响应列显示同源对齐；中间响应（0x78）不计入。
        /// </summary>
        private static int SumFrameLengths(IReadOnlyList<IsoTpFrameLog>? frameLogs, IsoTpFrameDirection direction)
        {
            if (frameLogs == null || frameLogs.Count == 0)
                return -1;

            int total = 0;
            bool any = false;
            bool lastSequenceOnly = direction == IsoTpFrameDirection.Receive;
            foreach (IsoTpFrameLog frame in frameLogs)
            {
                if (frame.Direction != direction || frame.Kind == IsoTpFrameKind.FlowControl)
                    continue;
                // 接收方向：新 SF/FF 开启新一段响应（0x78/首负后正），重置只计最后一段
                if (lastSequenceOnly && frame.Kind != IsoTpFrameKind.ConsecutiveFrame)
                    total = 0;
                total += frame.RawData?.Length ?? 0;
                any = true;
            }
            return any ? total : -1;
        }

        /// <summary>
        /// 格式化请求列显示：实测优先——直接取帧日志中发送方向（跳过流控帧）的实际帧字节流，
        /// 与 FrameLogs 帧级证据、DLC 实测同源（Single Source of Truth），
        /// CAN FD 短帧的 0xAA 物理填充、多帧全部帧序均如实显示。
        /// 无帧日志时（理论不发生于常规路径）按编码规则推测兜底。
        /// </summary>
        private string FormatRequestDisplay(byte[] data, IReadOnlyList<IsoTpFrameLog>? frameLogs)
        {
            string measured = UdsMessageFormatter.BuildFrameStreamHex(frameLogs, IsoTpFrameDirection.Send);
            if (measured.Length > 0)
                return measured;

            return UdsMessageFormatter.BuildIsoTpMessageHex(data, _connectionConfig?.FdFrame ?? true);
        }

        /// <summary>
        /// 格式化响应列显示：帧级完整交换流——全部接收帧（含 0x78 中间响应段）
        /// + 测试端流控帧（TX 30 xx），按帧日志真实时间顺序串联（含 PCI/物理填充），
        /// 与标准总线数据流逐帧一致。无帧日志时按 ISO-TP 编码规则推测兜底。
        /// </summary>
        private static string FormatResponseDisplay(byte[] data, IReadOnlyList<IsoTpFrameLog>? frameLogs)
        {
            if (data == null || data.Length == 0)
                return string.Empty;

            string measured = UdsMessageFormatter.BuildExchangeStreamHex(frameLogs);
            if (measured.Length > 0)
                return measured;

            return UdsMessageFormatter.FormatIsoTpFrames(data, UdsTiming.CanFdPaddingByte, true, true);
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

        private void OnStackError(string message, Exception? ex = null,
            UdsErrorKind kind = UdsErrorKind.DiagnosticError)
        {
            if (ex != null)
                _log?.Error(ex, $"[UDS Stack] {message}");
            else
                _log?.Error($"[UDS Stack] {message}");

            // P1-23：订阅者异常隔离（观察者契约，与 PublishSessionChanged 同模式）——
            // OnStackError 常在协议栈异常处理路径（打开失败/适配器通道错误）内被调用，
            // 订阅者异常逃逸会替换原始异常、破坏错误语义；隔离后记录日志继续。
            try
            {
                StackError?.Invoke(this, new UdsStackError
                {
                    Message = message,
                    Exception = ex,
                    Timestamp = DateTime.Now,
                    Kind = kind
                });
            }
            catch (Exception subscriberEx)
            {
                _log?.Error(subscriberEx, "[UDS] StackError 订阅者异常（已隔离，不影响协议栈）");
            }
        }

        private void ThrowIfNotOpen()
        {
            if (!IsOpen) throw new InvalidOperationException("协议栈未打开");
        }

        private void ThrowIfDisposed()
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(UdsProtocolStack));
        }

        public void Dispose()
        {
            // P0-4 修复：Interlocked 原子置位，Dispose 幂等（重复调用安全）
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            // P1-13：先停止 TesterPresent 循环（取消 + 等待退出，3s 超时兜底）——
            // 循环不得在传输层关闭后继续发送（否则反复 Error 日志）。
            // Dispose 可能在 UI 线程触发，故经 Task.Run 封入线程池 + 超时有界等待，
            // 避免 .GetAwaiter().GetResult() 在 UI 线程造成死锁（AGENTS.md §3.4/§4.1）。
            try { Task.Run(async () => await AsyncStopTesterPresent()).Wait(TimeSpan.FromSeconds(3)); }
            catch (AggregateException) { } // 停止任务内部异常已由任务侧观察，释放路径不外抛（AGENTS §5.2.1-1）

            // 释放传输层
            _transport.Dispose();

            // 退订状态变更事件，防止 Dispose 后意外回调
            _sessionState.StateChanged -= _onStateChanged;

            // 修复 P1-13：取消订阅 CAN 适配器错误事件，防止内存泄漏
            _canAdapter.ErrorOccurred -= _onAdapterError;
            _onAdapterError = null;

            // 释放会话状态机（包含后台 S3 超时检查定时器）
            _sessionState.Dispose();

            // P0-4 修复：释放串行化锁——AsyncExecutionGate.Dispose 内部先等待在途请求排空
            //（2s 超时尽力而为），在途持有者的 Release 在关闭后调用亦幂等，无 finally 异常
            _executionLock.Dispose();

            // 修复 P2：释放 CAN 适配器（实现了 IDisposable）
            (_canAdapter as IDisposable)?.Dispose();

            _log?.Info("[UDS Stack] 已释放");
        }
    }
}
