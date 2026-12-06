using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Navigation.Regions;
using Allinone.Globals;
using Allinone.Models;
using Allinone.Models.Uds;
using Allinone.Services;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Common;
using Allinone.Services.Uds.Core;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Confirmation;
using Allinone.Services.Uds.Presentation;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.ViewModels
{
    /// <summary>
    /// LIN / UDS 诊断工具页面 ViewModel。
    /// 集成 CAN 总线管理、UDS 诊断服务调度、JSON 配置加载。
    /// 
    /// 修复 P0：补齐事件订阅、数据传递、TesterPresent 调用、CAN 通道管理。
    /// </summary>
    public class UdsToolViewModel : BindableBase, INavigationAware, IDestructible, ICanMessageObserver, IRegionMemberLifetime
    {
        private readonly ILogService _log;
        private readonly ICanServiceManager _canManager;
        private readonly IUdsConfigService _configService;
        private readonly IUdsCanIdConfigProvider _canIdConfigProvider;
        private readonly IUdsStandardServiceConfigProvider _standardServiceConfigProvider;
        private readonly IUdsProtocolStack _udsStack;
        private readonly IUdsDestructiveActionConfirmation _confirmation;

        /// <summary>销毁标志（0=存活, 1=已销毁），Destroy 经 Interlocked 置位。
        /// 连接联动（AsyncOnCanConnectionChanged → AsyncTryOpenUdsStack）为 fire-and-forget，
        /// 续体跨越 await 后据此守卫，防止销毁后写 VM 状态 / 泄漏已打开的传输层（AGENTS 11.3）。</summary>
        private int _destroyed;

        /// <summary>Destroy 里启动的 Task.Run 关栈任务引用持有，防止 GC 提前回收导致异步回调中断。</summary>
        private Task? _destroyCloseUdsStackTask;

        private void LogDebug(string message) => _log.Debug(message);
        private void LogInfo(string message) => _log.Info(message);
        private void LogWarn(string message) => _log.Warn(message);
        private void LogError(string message) => _log.Error(message);
        private void LogError(Exception ex, string message) => _log.Error(ex, message);

        /// <summary>CAN ID 批量更新标志：为 true 时 UpdateStackAddressesIfOpen 跳过（避免中间态热更新），
        /// 同时也被 SelectedCanIdSet setter 用于跳过非批量分支（快速路径赋值），
        /// 由调用方在批量结束后手动触发一次 UpdateStackAddressesIfOpen。</summary>
        private bool _isBatchUpdatingCanIds;

        /// <summary>S3 修复：服务切换标志。为 true 时 OnSubFunctionChanged 和 CustomDid setter 跳过 DataPayload 清空，
        /// 由 OnServiceChanged 末尾统一清空一次，避免 3 次冗余清空。</summary>
        private bool _isServiceChanging;

        /// <summary>U-10 修复：从配置文件读取的 S3 会话超时时间（秒），ISO 14229-1 默认 5 秒。
        /// 在 LoadConfiguration 中赋值，AsyncTryOpenUdsStack 中应用到底层协议栈。</summary>
        private int _configuredS3TimeoutSeconds = 5;
        private bool _configuredFdFrame = true;
        private bool _configuredFdBrs = true;

        #region 构造函数

        public UdsToolViewModel(ILogService log, ICanServiceManager canManager,
            IUdsProtocolStack udsStack, IUdsConfigService configService,
            IUdsCanIdConfigProvider canIdConfigProvider,
            IUdsStandardServiceConfigProvider standardServiceConfigProvider,
            IUdsDestructiveActionConfirmation? confirmation = null)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _canManager = canManager ?? throw new ArgumentNullException(nameof(canManager));
            _udsStack = udsStack ?? throw new ArgumentNullException(nameof(udsStack));
            _configService = configService ?? throw new ArgumentNullException(nameof(configService));
            _canIdConfigProvider = canIdConfigProvider ?? throw new ArgumentNullException(nameof(canIdConfigProvider));
            _standardServiceConfigProvider = standardServiceConfigProvider
                ?? throw new ArgumentNullException(nameof(standardServiceConfigProvider));
            // UI 层确认实现；测试可注入替身，未注入时使用 WPF 模态窗口（无 Application 时安全返回 false）
            _confirmation = confirmation ?? new WpfUdsDestructiveActionConfirmation();

            // 注册为 CAN 消息观察者，通道连接/断开时自动刷新状态
            _canManager.AttachObserver(this);

            // 内置寻址预设来自 内嵌资源（udsCanIdPresets 配置节，经 IUdsCanIdConfigProvider
            // 读取，真实加载无硬编码兜底；配置节缺失/全部非法时为空集合——
            // SelectedCanIdSet 保持 null：不执行安全算法联动、不加载嵌入式出厂配置）
            foreach (var preset in _canIdConfigProvider.GetBuiltInPresets())
                CanIdSets.Add(preset);

            // 标准诊断服务目录来自 内嵌资源（udsStandardServices 配置节，经
            // IUdsStandardServiceConfigProvider 读取，真实加载无硬编码兜底）；
            // 0x3E 诊断在线（TesterPresent）为独立开关控制，不在此目录。
            // JSON 配置文件不承载服务目录（服务状态段已删除，目录仅此一处）。
            // 配置节缺失/全部非法时为空集合：SelectedService 保持 null
            // （发送命令 CanExecute 已有 null 防护）
            ServiceDescriptors = new ObservableCollection<UdsServiceDescriptor>();
            foreach (var descriptor in _standardServiceConfigProvider.GetStandardServices())
                ServiceDescriptors.Add(descriptor);

            InitializeCommands();
            SubscribeToEvents();
            InitializeStatusMaskOptions();

            // 默认选中第一个 CAN ID 配置（批量保护：构造期不触发预设嵌入式配置联动加载，
            // 出厂默认配置由 OnNavigatedTo 首次进入时统一加载）。
            // 内嵌资源 未配置预设时 CanIdSets 为空：跳过赋值，SelectedCanIdSet
            // 保持 null —— 不触发安全算法联动（LinkedOemType 判定在 null guard 之后）
            if (CanIdSets.Count > 0)
            {
                _isBatchUpdatingCanIds = true;
                try { SelectedCanIdSet = CanIdSets[0]; }
                finally { _isBatchUpdatingCanIds = false; }
            }

            // 默认选中第一个诊断服务（0x10 诊断会话控制）
            SelectedService = ServiceDescriptors.FirstOrDefault();

            // 注：CAN 状态刷新（RefreshCanStatus）不放在构造函数——构造期 UI 绑定未就绪，
            // 且 IsCanConnected setter 触发的协议栈联动为 fire-and-forget，续体无守卫；
            // 已移至 OnNavigatedTo（每次导航进入时刷新，命令此时已初始化完毕）
            // 未加载配置前也填充默认模板中的命令序列选项
            PopulateCmdCommandOptions();

            LogDebug($"[{nameof(UdsToolViewModel)}] 构造函数");
        }

        private void InitializeCommands()
        {
            // H-2：所有异步命令体统一经 AsyncCommandGuard 收敛——Prism DelegateCommand 只接受
            // Action（async lambda 实为 async void），命令体内任何未捕获异常（含信号量在
            // Destroy 后 WaitAsync 抛出的 ObjectDisposedException）都会逃逸到 UI 线程同步上下文
            // （表现为全局异常处理器的崩溃/告警弹窗）。守卫把该契约收敛到唯一入口（AGENTS §14.3）。
            SendUdsCommand = new DelegateCommand(
                async () => await AsyncCommandGuard.AsyncRun(AsyncSendUdsRequest, OnCommandFailure),
                () => !IsSending && !IsBatchSending && IsCanConnected && _selectedService != null && IsUdsStackOpen)
                .ObservesProperty(() => IsSending)
                .ObservesProperty(() => IsBatchSending)
                .ObservesProperty(() => IsCanConnected)
                .ObservesProperty(() => IsUdsStackOpen) // P1-25：栈打开状态变化时刷新使能
                .ObservesProperty(() => SelectedService);
            LoadConfigCommand = new DelegateCommand(
                async () => await AsyncCommandGuard.AsyncRun(AsyncLoadConfiguration, OnCommandFailure),
                () => _configService != null);
            ExportConfigCommand = new DelegateCommand(
                async () => await AsyncCommandGuard.AsyncRun(AsyncExportConfig, OnCommandFailure));
            // 清空日志同步作废两阶段关联表——残留 Pending 行的补全事件将按新行追加
            ClearLogCommand = new DelegateCommand(() =>
            {
                DiagnosticLog.Clear();
                _pendingEntries.Clear();
                _completedPendingIds.Clear();
                _diagnosticLogSequence = 0;
            });
            CommitCustomDidCommand = new DelegateCommand(CommitCustomDid);
            BatchSendDidsCommand = new DelegateCommand(
                async () => await AsyncCommandGuard.AsyncRun(
                    async () =>
                    {
                        // 批量执行中再次点击 → 取消当前批量任务
                        if (IsBatchSending)
                        {
                            CancelBatchIfRunning();
                            return;
                        }
                        await AsyncBatchSendDids();
                    },
                    OnCommandFailure),
                () => !IsSending && IsCanConnected && _selectedService != null
                      && _selectedService.NeedsDataIdentifier && DidPresetOptions.Count > 0
                      && IsUdsStackOpen) // P1-25：栈打开状态可观察
                .ObservesProperty(() => IsSending)
                .ObservesProperty(() => IsBatchSending)
                .ObservesProperty(() => IsCanConnected)
                .ObservesProperty(() => IsUdsStackOpen) // P1-25：栈打开状态变化时刷新使能
                .ObservesProperty(() => SelectedService);

            ExecuteCmdCommand = new DelegateCommand(
                async () => await AsyncCommandGuard.AsyncRun(AsyncExecuteCmdCommand, OnCommandFailure),
                () => !IsSending && !IsBatchSending && IsCanConnected
                      && SelectedCmdCommand != null && IsUdsStackOpen) // P1-25：栈打开状态可观察
                .ObservesProperty(() => IsSending)
                .ObservesProperty(() => IsBatchSending)
                .ObservesProperty(() => IsCanConnected)
                .ObservesProperty(() => IsUdsStackOpen) // P1-25：栈打开状态变化时刷新使能
                .ObservesProperty(() => SelectedCmdCommand);
        }

        /// <summary>
        /// H-2：异步命令体的统一兜底处理（由 <see cref="AsyncCommandGuard"/> 在命令体抛异常时回调）。
        /// 这里只处理"逃出命令体自身 try-catch 的漏网异常"，命令体内部的业务错误仍由各自
        /// 的 catch 分支细化处理（错误行/提示语义不受影响）。
        /// </summary>
        /// <param name="ex">逃逸的异常</param>
        private void OnCommandFailure(Exception ex)
        {
            // 释放竞态：Destroy 已释放 _sendLock/_configLock，此时点击按钮的 WaitAsync 抛
            // ObjectDisposedException——用户退出期间的点击不是业务故障，降级为 Debug
            //（AGENTS §5.2.1-1 释放路径容忍），不弹窗、不写错误行
            if (ex is ObjectDisposedException)
            {
                LogDebug($"[{nameof(UdsToolViewModel)}] 命令在页面销毁后触发，已忽略");
                return;
            }

            LogError(ex, $"[{nameof(UdsToolViewModel)}] 命令执行异常（已由命令守卫兜底，未逃逸到 UI 线程）");
        }

        /// <summary>
        /// 修复 P0：订阅协议栈事件，实时获取诊断日志、会话状态变更、错误事件。
        /// </summary>
        private void SubscribeToEvents()
        {
            if (_udsStack == null) return;

            _udsStack.DiagnosticEvent += OnDiagnosticEvent;
            _udsStack.SessionChanged += OnSessionChanged;
            _udsStack.StackError += OnStackError;
        }

        private void OnDiagnosticEvent(object? sender, UdsLogEntry entry)
        {
            UiDispatcher.TryBeginInvoke(() =>
                AddDiagnosticLog(entry));
        }

        private void OnSessionChanged(object? sender, UdsSessionInfo info)
        {
            LogInfo($"[UDS] 会话变更: {info.CurrentSession} 安全等级={info.SecurityLevelDisplay}");
            UiDispatcher.TryBeginInvoke(() =>
                SessionInfo = info);
        }

        private void OnStackError(object? sender, UdsStackError error)
        {
            if (error.Exception != null)
                LogError(error.Exception, $"[UDS Stack Error] {error.Message}");
            else
                LogError($"[UDS Stack Error] {error.Message}");

            // 通道生命周期事件（断开/BUS-OFF）不是诊断执行结果——仅记录文件日志，
            // 不写入诊断日志 DataGrid（正常断开流程不应被误报为错误行）
            if (error.Kind == UdsErrorKind.ChannelError) return;

            UiDispatcher.TryBeginInvoke(() =>
                AddDiagnosticLog(BuildErrorLogEntry(
                    "Stack",          // 协议栈级错误与任何服务无关，不再借用当前选中服务的 SID
                    UdsResponseStatus.Error,
                    error.Message,
                    timestamp: error.Timestamp,
                    direction: "—")));
        }

        #endregion

        #region CAN 总线状态（从 Services/Can 驱动读取，自动更新）

        private CanHardwareType _canDriverType;
        public CanHardwareType CanDriverType
        {
            get => _canDriverType;
            set
            {
                if (SetProperty(ref _canDriverType, value))
                    RaisePropertyChanged(nameof(CanStatusDisplay));
            }
        }

        /// <summary>CAN 服务是否可用</summary>
        public bool IsCanAvailable => _canManager.IsAvailable;

        private string _connectedChannelName = "—";
        public string ConnectedChannelName
        {
            get => _connectedChannelName;
            set
            {
                if (SetProperty(ref _connectedChannelName, value))
                    RaisePropertyChanged(nameof(CanStatusDisplay));
            }
        }

        private bool _isCanConnected;
        public bool IsCanConnected
        {
            get => _isCanConnected;
            set
            {
                if (SetProperty(ref _isCanConnected, value))
                {
                    RaisePropertyChanged(nameof(CanStatusDisplay));
                    _ = AsyncOnCanConnectionChanged(value);
                }
            }
        }

        // P1-25：协议栈打开状态的可观察镜像（_udsStack.IsOpen 是非通知属性，
        // 命令使能谓词直接读它会导致"OpenAsync 成功后按钮状态陈旧"；
        // 本属性由连接/断开流程维护，命令通过 ObservesProperty 声明式依赖）
        private bool _isUdsStackOpen;
        public bool IsUdsStackOpen
        {
            get => _isUdsStackOpen;
            private set
            {
                if (SetProperty(ref _isUdsStackOpen, value))
                {
                    LogDebug($"[{nameof(UdsToolViewModel)}] IsUdsStackOpen -> {value}");
                }
            }
        }

        /// <summary>
        /// CAN 连接状态变化时自动联动 UDS 协议栈：
        ///   连接 (true)  → 自动 OpenAsync (使用当前 UI 的 RequestCanId/ResponseCanId)
        ///   断开 (false) → 自动 CloseAsync 释放资源，并停止 Tester Present
        /// </summary>
        private async Task AsyncOnCanConnectionChanged(bool connected)
        {
            if (_udsStack == null) return;
            if (Volatile.Read(ref _destroyed) != 0) return; // 销毁守卫：VM 已销毁，不再触碰协议栈/VM 状态

            try
            {
                if (connected)
                {
                    if (_udsStack.IsOpen)
                    {
                        // P1-25：已打开路径也同步镜像——幂等保护（不重复 OpenAsync）的同时
                        // 保证 IsUdsStackOpen 与真实状态一致（命令使能随属性通知刷新）
                        IsUdsStackOpen = true;
                        return;
                    }
                    if (!await AsyncTryOpenUdsStack())
                    {
                        LogWarn("[UDS] CAN 已连接但协议栈自动打开失败");
                    }
                }
                else
                {
                    // P1-2：CAN 断开即取消在途请求（重建令牌，重连后可继续使用）
                    _requestScope.Reset();
                    CancelBatchIfRunning(); // CAN 断开时取消批量任务
                    if (_udsStack.IsOpen)
                    {
                        await _udsStack.AsyncClose();
                        IsTesterPresentRunning = false;
                        // 口径 B：断链后清空待补勾标志，重连时按最新页面激活状态重新决策
                        _pendingAutoTesterPresent = false;
                        LogInfo("[UDS] CAN 断开，协议栈已自动关闭");
                    }
                    // P1-25：断开后栈状态同步（命令使能随 IsUdsStackOpen 通知刷新）
                    IsUdsStackOpen = false;
                }
            }
            catch (Exception ex)
            {
                LogError(ex, "[UDS] CAN 连接状态变化时处理异常");
            }
            finally
            {
                if (SendUdsCommand != null)
                {
                    ((DelegateCommand)SendUdsCommand).RaiseCanExecuteChanged();
                }
            }
        }

        /// <summary>
        /// 使用当前 UI 的 RequestCanId/ResponseCanId 打开 UDS 协议栈。
        /// </summary>
        private async Task<bool> AsyncTryOpenUdsStack()
        {
            // P1-25：每次尝试打开前复位栈状态（失败路径不再遗漏——所有 return false 均保持 false）
            IsUdsStackOpen = false;

            // 校验 CAN ID 有效性（0 值表示输入非法，如空字符串或无效十六进制）
            if (!IsValidCanId(RequestCanId) || !IsValidCanId(ResponseCanId) || !IsValidCanId(FunctionCanId))
            {
                LogWarn($"[UDS] CAN ID 无效，无法打开协议栈 — TX={RequestCanId} RX={ResponseCanId} FN={FunctionCanId}");
                return false;
            }

            var txId = ParseHexToUInt(RequestCanId);
            var rxId = ParseHexToUInt(ResponseCanId);
            var funcId = ParseHexToUInt(FunctionCanId);
            var channel = _canManager.GetConnectedChannel();
            if (channel < 0)
            {
                LogWarn("[UDS] 无法获取已连接的 CAN 通道");
                return false;
            }

            // 阶段 4：只听模式禁止主动诊断（0x3E/所有请求都无法发送），不打开协议栈。
            if (_canManager.IsListenOnly(channel))
            {
                LogWarn("[UDS] 当前通道为只听模式(ListenOnly)，无法进行主动诊断；请断开后以普通模式重连");
                IsTesterPresentRunning = false;
                return false;
            }

            var opened = await _udsStack.AsyncOpen(channel, txId, rxId,
                useCanFd: _configuredFdFrame, bitRateSwitch: _configuredFdBrs, functionCanId: funcId);
            // P1-25：打开结果同步到可观察属性（OpenAsync 成功是 CanExecute 缺失的刷新时点）
            IsUdsStackOpen = opened;
            if (opened)
            {
                // 销毁竞态守卫：OpenAsync 在途期间 VM 被销毁（Destroy 快照 IsOpen=false 漏关）→
                // 回滚关闭刚打开的传输层，避免泄漏；后续 S3/日志等状态不再写入
                if (Volatile.Read(ref _destroyed) != 0)
                {
                    try { await _udsStack.AsyncClose(); }
                    catch (Exception ex) { LogError(ex, "[UDS] 销毁竞态回滚关闭协议栈失败"); }
                    IsUdsStackOpen = false;
                    return false;
                }

                // U-10 修复：OpenAsync 成功后应用配置的 S3 超时时间（默认 5s，可由配置覆盖）
                try
                {
                    _udsStack.SetS3Timeout(TimeSpan.FromSeconds(_configuredS3TimeoutSeconds));
                }
                catch (Exception ex)
                {
                    LogWarn($"[UDS] 设置 S3 超时失败（{_configuredS3TimeoutSeconds}s），使用协议栈默认值: {ex.Message}");
                }

                LogInfo($"[UDS] 协议栈已自动打开 TX=0x{txId:X} RX=0x{rxId:X} Func=0x{funcId:X} S3={_configuredS3TimeoutSeconds}s");

                // 栈成功打开 → 自动勾选「诊断在线」：走属性 setter 复用启停/回退/销毁守卫
                // 机制（单一入口），启动 TesterPresent 维持总线会话；
                // 断开连接时 AsyncOnCanConnectionChanged 自动取消勾选（成对生命周期）。
                // 仅当页面处于激活态时立即勾选；页面失活（用户在其它视图）时暂缓到
                // OnNavigatedTo，避免在用户看不见的页面后台悄悄开启 0x3E 周期发送。
                if (_isUdsViewActive)
                {
                    IsTesterPresentRunning = true;
                }
                else
                {
                    _pendingAutoTesterPresent = true;
                    LogInfo("[UDS] 协议栈已自动打开（页面未激活），诊断在线将在进入诊断页后自动勾选");
                }
            }
            return opened;
        }

        /// <summary>
        /// 刷新 CAN 状态（驱动类型、通道、连接状态），通知 UI 更新。
        /// 由 CAN 观察者回调自动调用，也可手动触发。
        /// 安全性：状态经 <see cref="Abstractions.ICanServiceManager.GetConnectionSnapshot"/> 快照获取，
        /// 驱动不可用/查询失败时返回安全默认值，本方法保证不抛异常。
        /// </summary>
        public void RefreshCanStatus()
        {
            var snapshot = _canManager.GetConnectionSnapshot();
            CanDriverType = snapshot.DriverType;
            IsCanConnected = snapshot.IsConnected;
            ConnectedChannelName = snapshot.IsConnected ? snapshot.ChannelName : "—";

            RaisePropertyChanged(nameof(IsCanAvailable));
        }

        /// <summary>
        /// CAN 驱动状态显示文本：
        ///   未连接: 未连接
        ///   已连接: CanDriverType-ConnectedChannelName (如 Kvaser-CH0)
        /// </summary>
        public string CanStatusDisplay => IsCanConnected
            ? $"{CanDriverType}-{ConnectedChannelName}"
            : "未连接";

        #endregion

        #region ICanMessageObserver 实现

        string ICanMessageObserver.ObserverId => nameof(UdsToolViewModel);

        void ICanMessageObserver.OnMessageReceived(object sender, CanMessage message)
        {
            // 不处理 CAN 报文，仅关注通道状态变化
        }

        void ICanMessageObserver.OnChannelStatusChanged(object sender, ChannelStatusInfo status)
        {
            // 通道状态变化时立即刷新
            UiDispatcher.TryBeginInvoke(() => RefreshCanStatus(), System.Windows.Threading.DispatcherPriority.Normal);
        }

        #endregion

        #region UDS 服务选择

        private UdsServiceDescriptor? _selectedService;
        public UdsServiceDescriptor? SelectedService
        {
            get => _selectedService;
            set
            {
                if (_selectedService != value)
                {
                    if (SetProperty(ref _selectedService, value))
                    {
                        OnServiceChanged();
                    }
                }
            }
        }
        public ObservableCollection<UdsServiceDescriptor> ServiceDescriptors { get; }

        /// <summary>
        /// 当前是否选中 0x23（按地址读内存）。控制内存地址/长度输入区的可见性，
        /// 并用于隐藏 0x23 不适用的子功能、DID 下拉框。
        /// </summary>
        public bool IsMemoryReadService => _selectedService?.Sid == 0x23;

        /// <summary>
        /// DataPayload 输入框水印：按当前服务/子功能提示需要输入的可变信息（方案 A——
        /// 0x19 等"结构占位"不再预填到框内，框留空由本水印引导用户输入）。
        /// 框非空时由 <see cref="MaterialMultiLineHexStyle"/> 模板自动隐藏。
        /// </summary>
        public string DataPayloadWatermark => _selectedService?.Sid switch
        {
            0x10 => "$10 诊断会话控制：无需输入数据（仅子功能）",
            0x11 => "$11 ECU 复位：无需输入数据（仅子功能）",
            0x27 => "$27 安全访问：密钥自动计算，无需输入",
            0x22 => "$22 按标识符读取：无需输入数据（仅 DID）",
            0x85 => "$85 DTC 设置控制：无需输入数据（仅子功能）",
            0x14 => "$14 清除诊断：DTC 组通过下拉选择，无需输入数据",
            0x19 => SelectedSubFunction?.Value switch
            {
                0x01 or 0x02 => "$19 状态掩码由上方多选下拉生成",
                0x03 => "$19 DTC 3 字节",
                0x04 or 0x06 => "$19 DTC 3 字节 + 记录号 1 字节",
                0x0A => "$19 0A子功能无需参数",
                _ => "$19 输入可变参数",
            },
            0x2E => "$2E 写入数据 (HEX, 空格分隔)",
            0x2F => SelectedSubFunction?.Value switch
            {
                0x00 => "$2F 归还控制权给 ECU：无需控制状态",
                0x01 => "$2F 重置默认值：可选控制状态 (HEX)",
                0x02 => "$2F 冻结当前状态：可选控制状态 (HEX)",
                0x03 => "$2F 短期调整：可选控制状态 (HEX)",
                _ => "$2F 控制状态 (HEX)",
            },
            0x31 => SelectedSubFunction?.Value switch
            {
                0x01 => "$31 启动例程：可选例程参数 (HEX)",
                0x02 => "$31 停止例程：可选参数 (HEX)",
                0x03 => "$31 请求例程结果：可选例程参数 (HEX)",
                _ => "$31 例程参数 RoutineControlOptionRecord (HEX)",
            },
            // 0x28 通讯控制：DataPayload 框承载 communicationType（bit0 应用报文/bit1 网络管理报文，
            // bit4-7 子网号）；子功能 0x04/0x05 为增强寻址，另需 2 字节子网标识。
            0x28 => SelectedSubFunction?.Value is 0x04 or 0x05
                ? "$28 增强寻址：communicationType + 2 字节子网标识 (共 3 字节 HEX)"
                : "$28 communicationType 1 字节(1=Normal, 2=Network, 3=Both，bit4-7=子网号)",
            0x34 => "$34 请求下载：dataFormatIdentifier + ALFID + 内存地址 + 内存大小 (HEX)",
            0x35 => "$35 请求上传：dataFormatIdentifier + ALFID + 内存地址 + 内存大小 (HEX)",
            0x36 => "$36 数据传输：块序号 BSC 1 字节 + 数据 (HEX，上传时仅 BSC)",
            0x37 => "$37 请求传输退出：可选 transferRequestParameterRecord (HEX)",
            0x87 => "$87 链路控制：可选 linkControlRecord (HEX)",
            0x23 => "$23 请使用上方“内存地址/长度”输入区，无需在此输入",
            _ => string.Empty
        };

        /// <summary>
        /// DataPayload 输入框是否可编辑。仅当当前服务/子功能确实需要可变载荷输入时为 true；
        /// 无需载荷的服务（0x10/0x11/0x22/0x27/0x85、0x14 的 DTC 组走下拉、0x19 的 0x0A、0x2F 的归还控制权 0x00）
        /// 返回 false，UI 禁用输入——避免用户误输入被静默忽略，或（0x2F/0x31 非控制类子功能）
        /// 被错误追加到报文尾部导致 NRC。0x2F 的 0x01/0x02 与 0x31 的 0x02/0x03 参数可选，故保留输入并提示"可选"。
        /// </summary>
        public bool IsDataPayloadEnabled => _selectedService?.Sid switch
        {
            0x10 or 0x11 or 0x22 or 0x27 or 0x85 or 0x14 or 0x23 => false,
            0x19 => SelectedSubFunction?.Value is not (0x01 or 0x02 or 0x0A),
            0x2F => SelectedSubFunction?.Value != (byte)InputOutputControlType.ReturnControlToEcu,
            0x31 => true, // 0x31 所有子功能均允许（0x02 停止/0x03 请求结果为可选参数，保留输入）
            _ => true, // 0x2E 写入数据 / 0x28 通讯类型 / 0x23 地址大小 均允许
        };


        #endregion

        #region 子功能 / DID / 安全算法（根据 SID 动态切换）

        private EnumOption? _selectedSubFunction;
        public EnumOption? SelectedSubFunction
        {
            get => _selectedSubFunction;
            set
            {
                if (SetProperty(ref _selectedSubFunction, value))
                {
                    OnSubFunctionChanged();
                }
            }
        }
        public ObservableCollection<EnumOption> SubFunctionOptions { get; } = new();

        private UdsDidDefinition? _selectedDidPreset;
        /// <summary>
        /// 当前选中的 DID 预设。
        /// 设置非空值时：通过 <see cref="_isDidInternalUpdate"/> 内部清空 CustomDid/CustomDidInput，
        /// 避免 CustomDid setter 再次清空 DataPayload（防双清）。设为 null 时不触发任何副作用。
        /// </summary>
        public UdsDidDefinition? SelectedDidPreset
        {
            get => _selectedDidPreset;
            set
            {
                if (SetProperty(ref _selectedDidPreset, value))
                {
                    if (value != null)
                    {
                        // 内部链路联动清空自定义 DID（不触发双清 DataPayload）
                        _isDidInternalUpdate = true;
                        CustomDid = string.Empty;
                        CustomDidInput = string.Empty;
                        _isDidInternalUpdate = false;

                        // S3 修复：服务切换期间跳过 DataPayload 清空，由 OnServiceChanged 末尾统一清空
                        if (!_isServiceChanging)
                        {
                            // 如果有默认值且是有效的十六进制则加载，否则清空
                            // （OOP 封装：默认值适用规则由服务自描述 ShouldApplyDefaultValue 统一收敛，消除 4 处重复）
                            bool shouldApplyDefault = _selectedService?.ShouldApplyDefaultValue(SelectedSubFunction?.Value) ?? false;
                            DataPayload = shouldApplyDefault && !string.IsNullOrEmpty(value.DefaultValue) && HexDisplayToBytes(value.DefaultValue).Length > 0
                                ? value.DefaultValue
                                : string.Empty;
                        }
                    }
                    UpdateRequestPreview();
                }
            }
        }
        public ObservableCollection<UdsDidDefinition> DidPresetOptions { get; } = new();

        /// <summary>
        /// 命令序列预设下拉选项（来自配置文件 CmdPresets，格式 $Cmd:...）。
        /// </summary>
        public ObservableCollection<UdsCmdPreset> CmdCommandOptions { get; } = new();

        private UdsCmdPreset? _selectedCmdCommand;
        public UdsCmdPreset? SelectedCmdCommand
        {
            get => _selectedCmdCommand;
            set => SetProperty(ref _selectedCmdCommand, value);
        }

        /// <summary>
        /// 防止 SelectedDidPreset ↔ CustomDid 相互通知导致的无限递归/双清 DataPayload。
        /// true 时 CustomDid setter 仅更新值并跳过联动 SelectedDidPreset；
        /// true 时 SelectedDidPreset setter 仅更新值并跳过联动 CustomDid。
        /// </summary>
        private bool _isDidInternalUpdate;

        /// <summary>
        /// 自定义 DID 输入框的原始文本（每次按键实时更新），回车后提交到 CustomDid
        /// </summary>
        private string _customDidInput = string.Empty;
        public string CustomDidInput
        {
            get => _customDidInput;
            set => SetProperty(ref _customDidInput, value);
        }

        private string _customDid = string.Empty;
        public string CustomDid
        {
            get => _customDid;
            set
            {
                // 内部更新时跳过 SetProperty 的联动逻辑，只更新值
                if (_isDidInternalUpdate)
                {
                    _customDid = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(DidDisplayText));
                    return;
                }
                if (SetProperty(ref _customDid, value))
                {
                    RaisePropertyChanged(nameof(DidDisplayText));
                    // 用户手动输入自定义 DID 时，清除预设选择并启用自定义模式
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        _isDidInternalUpdate = true;
                        SelectedDidPreset = null;
                        _isDidInternalUpdate = false;
                    }
                    // S3 修复：服务切换期间跳过 DataPayload 清空，由 OnServiceChanged 末尾统一清空。
                    // 非服务切换期间清空 DataPayload：DID 变更意味着目标已变，旧数据负载已无效。
                    // 注意：DataPayload setter 不清空 CustomDid 是有意设计 — 数据负载变化不影响 DID 目标。
                    if (!_isServiceChanging)
                    {
                        DataPayload = string.Empty;
                    }
                    UpdateRequestPreview();
                }
            }
        }

        /// <summary>
        /// ComboBox 显示文本：优先显示自定义输入，为空时显示选中预设的 DisplayName
        /// </summary>
        public string DidDisplayText
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(CustomDid))
                    return CustomDid;
                if (SelectedDidPreset != null)
                    return SelectedDidPreset.DisplayWithDid;
                return string.Empty;
            }
        }

        private bool _isDidDropDownOpen;
        public bool IsDidDropDownOpen
        {
            get => _isDidDropDownOpen;
            set => SetProperty(ref _isDidDropDownOpen, value);
        }

        /// <summary>将十六进制字符串解析为 uint（用于 CAN ID 解析）</summary>
        private static uint ParseHexToUInt(string? hex) => UdsMessageFormatter.ParseHexToUInt(hex);

        /// <summary>
        /// 0x23：解析并校验 UI 输入的地址/长度，生成 Handler 契约所需的两组字节数组。
        /// 契约（见 <see cref="Allinone.Services.Uds.Services.ReadMemoryAddressHandler.BuildRequest"/>）：
        ///   DataIdentifier = MemoryAddress 字节数组；DataPayload = MemorySize 字节数组。
        /// 地址固定 4 字节（本工程可读区间 0xFB000000~0xFEFFFFFF），长度按值自动取 1/2 字节：
        ///   长度 ≤ 0xFF → 1 字节（ALFID 0x14）；否则 2 字节（ALFID 0x24）。
        /// </summary>
        private bool TryBuildMemoryReadParameters(out byte[] addressBytes, out byte[] sizeBytes, out string error)
        {
            addressBytes = Array.Empty<byte>();
            sizeBytes = Array.Empty<byte>();
            error = string.Empty;

            if (!TryParseMemoryAddress(_memoryAddressText, out uint address))
            {
                error = "地址格式无效（HEX，1~8 位）";
                return false;
            }

            if (!TryParseMemorySize(_memorySizeText, out uint size))
            {
                error = "长度格式无效（DEC 或 0xHEX）";
                return false;
            }

            if (size == 0)
            {
                error = "长度必须大于 0";
                return false;
            }

            // ECU 侧 Dcm_ReadMemory 回调单次上限 2048 字节，超出会以 NRC 0x10 失败
            if (size > 2048)
            {
                error = "单次读取长度不能超过 2048 字节";
                return false;
            }

            // 结束地址 = Address + Length - 1，必须落在 32 位地址空间内（无回绕）
            if ((ulong)address + size - 1u > uint.MaxValue)
            {
                error = "地址 + 长度超出 32 位地址空间";
                return false;
            }

            addressBytes = new[]
            {
                (byte)(address >> 24),
                (byte)(address >> 16),
                (byte)(address >> 8),
                (byte)address
            };
            sizeBytes = size <= 0xFF
                ? new[] { (byte)size }
                : new[] { (byte)(size >> 8), (byte)size };

            return true;
        }

        /// <summary>解析内存地址：允许 "0x" 前缀与空格，1~8 位 HEX，0 视为格式合法。</summary>
        private static bool TryParseMemoryAddress(string? text, out uint address)
        {
            address = 0;
            if (string.IsNullOrWhiteSpace(text))
                return false;

            var clean = text.Replace("0x", string.Empty).Replace("0X", string.Empty)
                            .Replace(" ", string.Empty).Trim();
            if (clean.Length == 0 || clean.Length > 8)
                return false;

            return uint.TryParse(clean, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out address);
        }

        /// <summary>解析内存长度：默认十进制，支持 "0x" 前缀表示十六进制。</summary>
        private static bool TryParseMemorySize(string? text, out uint size)
        {
            size = 0;
            if (string.IsNullOrWhiteSpace(text))
                return false;

            var trimmed = text.Trim();
            if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                return uint.TryParse(trimmed.Substring(2), NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture, out size);
            }

            return uint.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out size);
        }

        /// <summary>
        /// 构造错误日志行的方向文本：请求→响应 CAN ID 对（如 "7E4→7EC"）。
        /// 与协议栈正常日志行格式一致（正常行带 dlc 后缀，方向列 CanIdDisplay 剥离后同为 "7E4→7EC"），
        /// 错误行无帧长度信息故不带 dlc。CAN ID 输入非法时显示 "0→0"。
        /// </summary>
        private string BuildErrorDirection() =>
            $"{ParseHexToUInt(RequestCanId):X}→{ParseHexToUInt(ResponseCanId):X}";

        /// <summary>
        /// 构造错误/失败类诊断日志条目——VM 内 7 处手工构造的统一入口（11.5 重复代码治理）。
        /// 公共部分固定填充：Timestamp（默认当前时刻）、Direction（默认 <see cref="BuildErrorDirection"/>，
        /// 可用 direction 参数覆盖；与总线无关的协议栈级错误传 "—"）、
        /// IsPositive=false（错误/失败行一律显示 Negative）；差异部分经参数注入：
        ///   • Service：错误上下文的服务标识（选中服务 SID / 失败命令首字节 SID / "CmdSequence" /
        ///     协议栈级错误的 "Stack"）
        ///   • Status：错误状态（Exception/Validation/CanNotConnected/Error）
        ///   • StatusDetail / RequestData：按调用场景可选
        /// </summary>
        private UdsLogEntry BuildErrorLogEntry(
            string service,
            UdsResponseStatus status,
            string statusDetail = "",
            string requestData = "",
            DateTime? timestamp = null,
            string? direction = null) => new()
        {
            Timestamp = (timestamp ?? DateTime.Now).ToString("HH:mm:ss.fff"),
            Direction = direction ?? BuildErrorDirection(),
            Service = service,
            RequestData = requestData,
            StatusDetail = statusDetail,
            Status = status,
            IsPositive = false
        };

        /// <summary>
        /// 校验 CAN ID 是否合法：
        /// 1. 必须以 0x/0X 前缀开头（与项目配置/UI 显示格式一致）
        /// 2. 有效十六进制且值 > 0
        /// 3. 值 ≤ 0x1FFFFFFF（29 位扩展帧上限）
        /// </summary>
        private static bool IsValidCanId(string? hex)
        {
            if (string.IsNullOrWhiteSpace(hex))
                return false;
            if (!hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return false;
            var val = ParseHexToUInt(hex);
            return val > 0 && val <= 0x1FFFFFFF;
        }

        private CanIdSet? _selectedCanIdSet;
        public CanIdSet? SelectedCanIdSet
        {
            get => _selectedCanIdSet;
            set
            {
                if (!SetProperty(ref _selectedCanIdSet, value)) return;

                // C3 修复：value 为 null 时（如 CanIdSets 清空或超过上限），
                // CAN ID 属性保持当前值不变，记录 Warn 提示 UI 与实际状态可能不一致。
                // 内嵌资源 未配置预设时构造期不赋值（字段初始即 null，不触发本分支）；
                // 即便运行期被设为 null：安全算法联动与嵌入式配置加载均在下方，null 提前返回不执行
                if (value == null)
                {
                    LogWarn("[UDS] SelectedCanIdSet 被设为 null，CAN ID 属性保持当前值不变");
                    return;
                }

                // 单向联动安全算法：预设 name 为 OemType 同名字符串（内嵌资源
                // udsCanIdPresets 约定）时同步选中同名算法；空/非 OemType 名字不联动。
                // 单向：算法手动变更不反向影响寻址配置。LoadConfiguration 场景下
                // 本联动先执行，随后配置文件显式指定的 SecurityAlgorithm 覆盖（配置优先）。
                if (value.LinkedOemType is { } oem)
                    SelectedSecurityAlgorithm = oem;

                // C5 修复：_isBatchUpdatingCanIds 在 C1 修复后仅用于 LoadConfiguration 期间
                // 防止本 setter 走非批量分支（避免在此期间触发热更新），由 LoadConfiguration
                // finally 统一调用 UpdateStackAddressesIfOpen。
                // 非批量模式下（用户从 ComboBox 切换预设），本 setter 负责批量赋值三个
                // CAN ID 后统一触发热更新。
                if (_isBatchUpdatingCanIds)
                {
                    RequestCanId = value.RequestCanId;
                    ResponseCanId = value.ResponseCanId;
                    FunctionCanId = value.FunctionCanId;
                }
                else
                {
                    _isBatchUpdatingCanIds = true;
                    try
                    {
                        RequestCanId = value.RequestCanId;
                        ResponseCanId = value.ResponseCanId;
                        FunctionCanId = value.FunctionCanId;
                    }
                    finally
                    {
                        _isBatchUpdatingCanIds = false;
                        UpdateStackAddressesIfOpen();
                    }

                    // 预设嵌入式配置联动加载（内嵌资源 embeddedConfig 关联）：用户主动
                    // 切换预设时加载对应的整套配置（DID 预设/命令序列/超时参数等）。
                    // 批量分支（LoadConfiguration/SyncSelectedCanIdSet 恢复期）不触发——
                    // 外部配置加载结果不被预设配置覆盖。fire-and-forget：内部异常全覆盖。
                    if (!string.IsNullOrEmpty(value.EmbeddedConfigResource))
                        _ = AsyncLoadPresetEmbeddedConfig(value);
                }
            }
        }

        /// <summary>寻址配置预设集合：初始项来自 内嵌资源（构造时经 IUdsCanIdConfigProvider 填充，
        /// 真实加载无硬编码兜底——配置节缺失/空/全部非法时为空集合，SelectedCanIdSet 保持 null，
        /// 不执行安全算法联动与嵌入式配置加载）；运行期可由 SyncSelectedCanIdSet 动态追加（上限 MaxCanIdSetPresets）。
        /// 预设 name 为 OemType 同名字符串时，切换预设单向联动安全算法（见 SelectedCanIdSet setter）。</summary>
        public ObservableCollection<CanIdSet> CanIdSets { get; } = new();

        // ────────────────────────────────────────────────────────────
        // CAN ID 属性 setter 设计说明（C1 修复）:
        //   单独修改某一个 CAN ID（如仅 RequestCanId）不会立即触发热更新，
        //   避免协议栈在 txId 新 / rxId 旧 的不一致中间地址组合下工作。
        //
        //   地址热更新统一由以下入口触发:
        //   ① SelectedCanIdSet setter（非批量分支）— 用户从 ComboBox 切换预设
        //   ② LoadConfiguration finally — 配置加载完成后统一触发
        //   ③ UpdateStackAddressesIfOpen() — 供需要单独修改后手动调用的入口
        //
        //   _isBatchUpdatingCanIds 仍保留，用于在这些入口内部批量赋值三个属性时
        //   跳过重复触发热更新。
        // ────────────────────────────────────────────────────────────

        private string _requestCanId = string.Empty;
        public string RequestCanId
        {
            get => _requestCanId;
            set => SetProperty(ref _requestCanId, value);
        }

        private string _responseCanId = string.Empty;
        public string ResponseCanId
        {
            get => _responseCanId;
            set => SetProperty(ref _responseCanId, value);
        }

        private string _functionCanId = "0x7DF";
        public string FunctionCanId
        {
            get => _functionCanId;
            set => SetProperty(ref _functionCanId, value);
        }

        /// <summary>
        /// 协议栈已打开时，CAN ID 修改后热更新协议栈内部地址，使新 ID 即时生效。
        /// 不重置会话、不中断 TesterPresent、不重注册 CAN 观察者。
        /// 协议栈未打开时不执行任何操作（等待 CAN 连接时通过 OpenAsync 使用新 ID）。
        /// </summary>
        private void UpdateStackAddressesIfOpen()
        {
            // 批量更新期间跳过，由调用方在批量结束后手动触发一次
            if (_isBatchUpdatingCanIds) return;
            if (_udsStack?.IsOpen != true) return;

            var txId = ParseHexToUInt(RequestCanId);
            var rxId = ParseHexToUInt(ResponseCanId);
            var funcId = ParseHexToUInt(FunctionCanId);

            // C4 修复：CAN ID 有效性校验，解析失败（返回 0）时跳过更新并记录 Warn
            if (txId == 0 || rxId == 0 || funcId == 0)
            {
                LogWarn($"[UDS] CAN ID 无效，跳过热更新 — TX={RequestCanId} RX={ResponseCanId} FN={FunctionCanId}");
                return;
            }

            try
            {
                _udsStack.UpdateAddresses(txId, rxId, funcId);
            }
            catch (Exception ex)
            {
                LogError(ex, "[UDS] 热更新 CAN ID 失败");
            }
        }

        private string _dataPayload = string.Empty;
        /// <summary>
        /// 净载荷数据（十六进制字符串）。由可编辑 TextBox 直接绑定。
        /// 变化时刷新前缀预览，以处理 0x14/0x19 服务在 payload 为空时自动补默认字节（FF FF FF / 00）的前缀逻辑。
        /// </summary>
        public string DataPayload
        {
            get => _dataPayload;
            set
            {
                if (SetProperty(ref _dataPayload, value))
                {
                    UpdateRequestPreview();
                    // 负载变化（含清空）影响光标字节位/指示文本，派生属性联动通知
                    RaisePropertyChanged(nameof(CaretBytePosition));
                    RaisePropertyChanged(nameof(CaretIndicatorText));
                }
            }
        }

        #region 0x19 状态掩码多选（8 位，勾选合成 1 字节）

        /// <summary>默认状态掩码：0x00，即下拉复选框默认一个也不选中，由用户按需勾选。</summary>
        private const byte DefaultStatusMask = 0x00;

        /// <summary>0x19 状态掩码各 bit 的可选项（8 项，默认全选）。</summary>
        public ObservableCollection<DtcStatusBitOption> StatusMaskOptions { get; } = new();

        /// <summary>仅 0x19 且子功能为 0x01/0x02（ByStatusMask）时显示状态掩码多选下拉。</summary>
        public bool IsStatusMaskSelectorVisible =>
            _selectedService?.Sid == 0x19 && SelectedSubFunction?.Value is 0x01 or 0x02;

        /// <summary>当前勾选位合成的 1 字节状态掩码。</summary>
        public byte StatusMaskByte
        {
            get
            {
                byte mask = 0;
                foreach (var option in StatusMaskOptions)
                {
                    if (option.IsChecked)
                        mask |= option.Value;
                }
                return mask;
            }
        }

        /// <summary>下拉按钮显示文本：十六进制掩码 + 已选位数。</summary>
        public string StatusMaskDisplay =>
            $"0x{StatusMaskByte:X2} ({StatusMaskOptions.Count(o => o.IsChecked)}/8)";

        private void InitializeStatusMaskOptions()
        {
            (DtcStatusBit Bit, string Name)[] bits =
            {
                (DtcStatusBit.TestFailed, "0x01 - 当前测试失败 (testFailed)"),
                (DtcStatusBit.TestFailedThisOperationCycle, "0x02 - 本循环测试失败 (testFailedThisOperationCycle)"),
                (DtcStatusBit.PendingDtc, "0x04 - 待定DTC (pendingDTC)"),
                (DtcStatusBit.ConfirmedDtc, "0x08 - 已确认DTC (confirmedDTC)"),
                (DtcStatusBit.TestNotCompletedSinceLastClear, "0x10 - 清码后未完成测试 (testNotCompletedSinceLastClear)"),
                (DtcStatusBit.TestFailedSinceLastClear, "0x20 - 清码后测试失败 (testFailedSinceLastClear)"),
                (DtcStatusBit.TestNotCompletedThisOperationCycle, "0x40 - 本循环未完成测试 (testNotCompletedThisOperationCycle)"),
                (DtcStatusBit.WarningIndicatorRequested, "0x80 - 请求点亮故障灯 (warningIndicatorRequested)"),
            };

            bool allChecked = DefaultStatusMask == 0xFF;
            foreach (var (bit, name) in bits)
            {
                var option = new DtcStatusBitOption((byte)bit, name, allChecked);
                option.PropertyChanged += OnStatusMaskOptionChanged;
                StatusMaskOptions.Add(option);
            }
        }

        private void OnStatusMaskOptionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(DtcStatusBitOption.IsChecked)) return;

            RaisePropertyChanged(nameof(StatusMaskByte));
            RaisePropertyChanged(nameof(StatusMaskDisplay));

            // 0x19 01/02 的实际发送字节来自下拉：单一数据源，避免与手输框双源漂移
            if (IsStatusMaskSelectorVisible)
                DataPayload = StatusMaskByte.ToString("X2");
        }

        /// <summary>把当前勾选结果写入 DataPayload（进入 0x19 01/02 时调用）。</summary>
        private void SyncStatusMaskToPayload()
        {
            if (IsStatusMaskSelectorVisible)
                DataPayload = StatusMaskByte.ToString("X2");
        }

        #endregion

        private string _memoryAddressText = "FB000000";

        /// <summary>
        /// 0x23 读取内存的起始地址（HEX，最多 8 位）。修改后立即刷新 ALFID/报文预览。
        /// </summary>
        public string MemoryAddressText
        {
            get => _memoryAddressText;
            set
            {
                if (SetProperty(ref _memoryAddressText, value))
                {
                    RaisePropertyChanged(nameof(MemoryRequestPreview));
                    UpdateRequestPreview();
                }
            }
        }

        private string _memorySizeText = "16";
        /// <summary>
        /// 0x23 读取长度（DEC 或 0xHEX，1~2048）。修改后立即刷新 ALFID/报文预览。
        /// </summary>
        public string MemorySizeText
        {
            get => _memorySizeText;
            set
            {
                if (SetProperty(ref _memorySizeText, value))
                {
                    RaisePropertyChanged(nameof(MemoryRequestPreview));
                    UpdateRequestPreview();
                }
            }
        }

        /// <summary>
        /// 0x23 专用预览：自动推导的 ALFID 与完整请求报文（如 "ALFID=0x14  23 14 FB 00 00 00 10"）。
        /// 参数非法时返回具体校验原因，便于 UI 直接提示。
        /// </summary>
        public string MemoryRequestPreview
        {
            get
            {
                if (!TryBuildMemoryReadParameters(out byte[] addressBytes, out byte[] sizeBytes, out string error))
                    return $"参数无效：{error}";

                byte alfid = (byte)((sizeBytes.Length << 4) | addressBytes.Length);
                var request = new byte[2 + addressBytes.Length + sizeBytes.Length];
                request[0] = 0x23;
                request[1] = alfid;
                Array.Copy(addressBytes, 0, request, 2, addressBytes.Length);
                Array.Copy(sizeBytes, 0, request, 2 + addressBytes.Length, sizeBytes.Length);

                return $"ALFID=0x{alfid:X2}  {UdsMessageFormatter.BytesToHex(request)}";
            }
        }

        /// <summary>
        /// UDS 请求固定前缀预览（SID + 子功能 + DID，由 ComboBox 选择决定，只读不可编辑）。
        /// </summary>
        private string _udsRequestPrefix = string.Empty;
        public string UdsRequestPrefix
        {
            get => _udsRequestPrefix;
            private set => SetProperty(ref _udsRequestPrefix, value);
        }

        private int _caretIndex;
        public int CaretIndex
        {
            get => _caretIndex;
            set
            {
                if (SetProperty(ref _caretIndex, value))
                {
                    RaisePropertyChanged(nameof(CaretBytePosition));
                    RaisePropertyChanged(nameof(CaretIndicatorText));
                }
            }
        }

        public string CaretBytePosition
        {
            get
            {
                if (string.IsNullOrEmpty(_dataPayload) || _caretIndex < 0)
                    return string.Empty;
                
                int safeCaretIndex = Math.Min(_caretIndex, _dataPayload.Length);
                string textBeforeCaret = _dataPayload.Substring(0, safeCaretIndex);
                int bytePos = textBeforeCaret.Count(c => c == ' ');
                return bytePos.ToString();
            }
        }

        /// <summary>
        /// 光标字节位指示文本（含 "@" 前缀）：负载非空且已定位时光标处显示 "@N"，
        /// 否则返回空串（空负载时连 "@" 也不显示，避免无意义符号）。与 <see cref="CaretBytePosition"/> 同源。
        /// </summary>
        public string CaretIndicatorText
        {
            get
            {
                var pos = CaretBytePosition;
                return string.IsNullOrEmpty(pos) ? string.Empty : "@" + pos;
            }
        }

        private OemType _selectedSecurityAlgorithm = OemType.B70KSVIU;
        public OemType SelectedSecurityAlgorithm
        {
            get => _selectedSecurityAlgorithm;
            set => SetProperty(ref _selectedSecurityAlgorithm, value);
        }
        /// <summary>安全算法可选项：直接来自 OemType 枚举全部成员（按声明顺序）——
        /// 新增枚举成员自动出现在下拉框，无需在此同步维护。
        /// 注意：枚举新增成员后需在 SecurityAlgorithmFactory 注册对应算法实现，
        /// 否则选中该项时工厂按未注册回退 B70KSVDC（P1-19 Warn 告警）</summary>
        public IReadOnlyList<OemType> SecurityAlgorithmOptions { get; } = Enum.GetValues<OemType>().ToArray();

        #endregion

        // ════════════════════════════════════════════════════════════════
        //   设备在线（TesterPresent, SID 0x3E）
        //
        //   功能概述：
        //     通过功能寻址 (默认 0x7DF) 周期性发送 0x3E 0x80（抑制正响应），
        //     维持总线上所有 ECU 的会话在线，防止 S3Server 超时导致自动回退
        //     Default Session。
        //
        //   完整数据流：
        //     ① 栈成功打开（AsyncTryOpenUdsStack）→ 自动置 true（自动勾选启动）
        //     ② CheckBox (TwoWay) → IsTesterPresentRunning.setter
        //       → AsyncHandleTesterPresentChange(bool)
        //         ├─ 协议栈未打开 → 启动方向 Warn + 回退；停止方向静默回退（幂等）
        //         ├─ shouldRun=true  → AsyncStartTesterPresent(3s)
        //         │    → AsyncStopTesterPresent (清理旧循环)
        //         │    → new CTS → Task.Run(TesterPresentLoopAsync)
        //         │         while: AsyncSendFramesWithoutWait(0x7DF, [3E 80])
        //         │                → Touch 会话心跳 → Delay(3s)
        //         └─ shouldRun=false → AsyncStopTesterPresent
        //              → Cancel CTS → 循环捕获 OCE 退出
        //
        //   覆盖场景：
        //     [S0] 栈成功打开 — 页面激活时自动置 true（自动勾选启动）；
        //          页面失活时置 _pendingAutoTesterPresent，进入页面后补勾
        //     [S1] 用户手动启停 — CheckBox TwoWay 自动同步 + 失败回退
        //     [S2] CAN 断开 — CloseAsync 内部停止 TP + VM 复位 CheckBox（自动取消勾选）
        //     [S3] 协议栈未打开时启动 — Warn + Rollback 回退；停止方向静默回退
        //     [S4] TP 启停异常 — catch → Rollback 回退到协议栈真实状态
        //     [S5] VM 销毁 (Destroy) — 同步停止 TP 循环
        //     [S6] CloseAsync 内部 — AsyncStopTesterPresent 作为关闭流程首步
        //     [S7] 功能寻址隔离 — 使用 _functionalCanId 发送，不注册接收器，
        //          不干扰用户诊断命令的 _rxId 响应队列
        // ════════════════════════════════════════════════════════════════

        private bool _isTesterPresentRunning;

        /// <summary>当前 UDS 页面是否为激活视图（由 INavigationAware 维护）。</summary>
        private bool _isUdsViewActive;

        /// <summary>
        /// 页面未激活期间协议栈被自动打开 → 暂缓自动勾选「诊断在线」，
        /// 待再次进入页面（OnNavigatedTo）时补勾并启动 TesterPresent。
        /// </summary>
        private bool _pendingAutoTesterPresent;

        /// <summary>
        /// TwoWay 绑定到 CheckBox.IsChecked。用户点击 CheckBox 时 WPF 自动写入此属性，
        /// setter 触发异步启停 TesterPresent 循环；操作失败时自动回退状态。
        /// </summary>
        public bool IsTesterPresentRunning
        {
            get => _isTesterPresentRunning;
            set
            {
                if (!SetProperty(ref _isTesterPresentRunning, value)) return;
                _ = AsyncHandleTesterPresentChange(value);
            }
        }

        // P1-4：诊断日志有界化——BatchObservableCollection（批量通知 + 跨线程安全调度）
        // + 上限裁剪（RemoveRangeBatch 逐条移除头部，H-1：增量通知替代 Reset，避免 DataGrid 全量重建）
        public const int MaxDiagnosticLogEntries = 2000;

        public BatchObservableCollection<UdsLogEntry> DiagnosticLog { get; } = new();

        /// <summary>日志卡片序号计数器（从 1 开始递增，清空日志时归零）</summary>
        private int _diagnosticLogSequence;

        // 两阶段发布关联表：PendingId → 已上屏的 Pending 行（等待最终结果补全）。
        // 仅 UI 线程访问（AddDiagnosticLog 由 UiDispatcher 调度），无需加锁；
        // Pending 行被上限裁剪淘汰时由完成路径兜底移除，不泄漏。
        private readonly Dictionary<long, UdsLogEntry> _pendingEntries = new();

        // 已完结 PendingId 的历史窗口（仅 UI 线程访问）：完成事件幂等防护。
        // 同一 PendingId 的第二次完成事件（取消竞态/重复回调）会因原 Pending 行已移除
        // 而走"按新行追加"分支，导致同一请求出现两条终态行——命中窗口直接丢弃。
        private readonly Queue<long> _completedPendingIds = new();
        private const int CompletedPendingIdHistory = 256;

        /// <summary>
        /// P1-4：诊断日志统一添加入口——逐行实时写入（用户要求逐行通知 UI）：
        /// 每条日志立即 Add 到 DiagnosticLog（单条 Add 通知，DataGrid 增量追加），
        /// 超上限时裁剪最旧条目（内存有界；H-1：头部裁剪同样为增量 Remove 通知，
        /// 不触发 Reset——饱和后每行都要裁剪，逐行 Reset 会导致 DataGrid 全量重建卡顿）。
        /// 两阶段发布：阶段一（Pending，发送即上屏）登记关联表；阶段 1.5（收到 0x78）
        /// 按同一 PendingId 原位刷新帧日志，使中间响应即时可见；阶段二（最终结果）
        /// 按 PendingId 原行补全（保持行位置/滚动位置，仅刷新该行属性），
        /// Pending 行已被裁剪淘汰时回退为新行追加。
        /// UI 响应优化依赖：滚动节流 + 智能滚动（DataGridAutoScrollBehavior）、
        /// CanIdDisplay 物化（UdsLogEntry）、固定行高 + 省略号（UdsToolView.xaml）。
        /// 线程安全：BatchObservableCollection 的修改操作自动调度到 UI 线程。
        /// </summary>
        private void AddDiagnosticLog(UdsLogEntry entry)
        {
            if (entry == null) return;

            // 名称目录按当前配置注入：日志行读取描述时冻结快照，
            // 之后重载配置不会改写已显示的历史记录
            entry.NameCatalog = _configService.ParameterNames;

            // 两阶段发布：阶段二（最终结果）按 PendingId 原行补全
            if (entry.PendingId != 0 && entry.Status != UdsResponseStatus.Pending)
            {
                if (_pendingEntries.TryGetValue(entry.PendingId, out var pending)
                    && DiagnosticLog.Contains(pending))
                {
                    _pendingEntries.Remove(entry.PendingId);
                    RememberCompletedPendingId(entry.PendingId);
                    MergePendingEntry(pending, entry);
                    return;
                }
                // Pending 行已被裁剪淘汰/日志已清空——移除悬挂关联后按新行追加；
                // 但若该 PendingId 已完成过，则属于重复完成事件，直接丢弃（幂等）
                _pendingEntries.Remove(entry.PendingId);
                if (_completedPendingIds.Contains(entry.PendingId))
                    return;
                RememberCompletedPendingId(entry.PendingId);
            }
            else if (entry.PendingId != 0)
            {
                // 阶段 1.5（NRC 0x78 中间响应进度）：原行原地刷新，保持行位置，不新增重复行
                if (_pendingEntries.TryGetValue(entry.PendingId, out var pending)
                    && DiagnosticLog.Contains(pending))
                {
                    MergePendingEntry(pending, entry);
                    return;
                }
                _pendingEntries[entry.PendingId] = entry;
            }

            // 入列前分配卡片序号（从 1 开始）；清空日志后重新计数
            entry.Sequence = ++_diagnosticLogSequence;

            DiagnosticLog.Add(entry);
            int overflow = DiagnosticLog.Count - MaxDiagnosticLogEntries;
            if (overflow > 0)
            {
                DiagnosticLog.RemoveRangeBatch(overflow);
            }
        }

        /// <summary>
        /// 记录已完结的 PendingId（有界窗口，超出容量淘汰最旧）。
        /// 仅 UI 线程访问；用于识别并丢弃同一 PendingId 的重复完成事件。
        /// </summary>
        private void RememberCompletedPendingId(long pendingId)
        {
            _completedPendingIds.Enqueue(pendingId);
            while (_completedPendingIds.Count > CompletedPendingIdHistory)
                _completedPendingIds.Dequeue();
        }

        /// <summary>
        /// 将事件属性就地合并到既有 Pending 行（行位置不变，仅刷新该行）。
        /// 两处复用：阶段 1.5（0x78 中间响应进度，状态仍为 Pending）
        /// 与阶段 2（最终结果补全，状态切换为终态）。
        /// UdsLogEntry 为 BindableBase，属性逐个触发 PropertyChanged，DataGrid 仅刷新该行。
        /// </summary>
        private static void MergePendingEntry(UdsLogEntry pending, UdsLogEntry update)
        {
            pending.Timestamp = update.Timestamp;
            pending.Direction = update.Direction; // 同步刷新 CanIdDisplay 物化缓存
            pending.Service = update.Service;
            pending.RequestData = update.RequestData; // 补实测帧渲染（含超时重发帧）
            pending.ResponseData = update.ResponseData;
            pending.ResponsePayload = update.ResponsePayload;
            pending.Status = update.Status; // 触发 StatusDisplay 重算（Pending 进度 / Pending → 终态）
            pending.NrcCode = update.NrcCode;
            pending.StatusDetail = update.StatusDetail;
            pending.IsPositive = update.IsPositive;
            pending.FrameLogs = update.FrameLogs;
        }

        /// <summary>左侧 UDS 诊断配置面板是否可见（默认展开，工具栏复选框切换显隐）</summary>
        private bool _isUdsConfigPanelVisible = true;
        public bool IsUdsConfigPanelVisible
        {
            get => _isUdsConfigPanelVisible;
            set => SetProperty(ref _isUdsConfigPanelVisible, value);
        }

        /// <summary>是否启用诊断回读（0x2E写DID成功后自动执行0x22读DID）</summary>
        private bool _isAutoReadbackEnabled;
        public bool IsAutoReadbackEnabled
        {
            get => _isAutoReadbackEnabled;
            set => SetProperty(ref _isAutoReadbackEnabled, value);
        }

        /// <summary>当前选中的诊断日志条目（绑定到 ListBox.SelectedItem；仅用于选中态，无详情联动）</summary>
        private UdsLogEntry? _selectedLogEntry;
        public UdsLogEntry? SelectedLogEntry
        {
            get => _selectedLogEntry;
            set => SetProperty(ref _selectedLogEntry, value);
        }

        /// <summary>
        /// 将日志显示的 HEX 字符串（含空格、换行）解析为字节数组。
        /// </summary>
        private static byte[] HexDisplayToBytes(string hexDisplay) => UdsMessageFormatter.HexDisplayToBytes(hexDisplay);

        private UdsSessionInfo _sessionInfo = new() { CurrentSession = null };
        public UdsSessionInfo SessionInfo
        {
            get => _sessionInfo;
            set => SetProperty(ref _sessionInfo, value);
        }

        #region 面板折叠

        private bool _isServicePanelExpanded = true;
        public bool IsServicePanelExpanded
        {
            get => _isServicePanelExpanded;
            set => SetProperty(ref _isServicePanelExpanded, value);
        }

        private bool _isLogPanelExpanded = true;
        public bool IsLogPanelExpanded
        {
            get => _isLogPanelExpanded;
            set => SetProperty(ref _isLogPanelExpanded, value);
        }

        #endregion

        #region 命令属性

        public ICommand SendUdsCommand { get; private set; } = default!;
        public ICommand LoadConfigCommand { get; private set; } = default!;

        /// <summary>P1-5：导出配置（原"保存配置"→"模板导出"，避免误导为保存当前配置）。
        /// 导出源随「寻址配置」当前选中项变化：选中项关联的嵌入式预设配置可用时导出该出厂配置，
        /// 否则导出标准模板；无 CanExecute → 恒可执行</summary>
        public ICommand ExportConfigCommand { get; private set; } = default!;

        public ICommand ClearLogCommand { get; private set; } = default!;
        public ICommand CommitCustomDidCommand { get; private set; } = default!;
        public ICommand BatchSendDidsCommand { get; private set; } = default!;
        public ICommand ExecuteCmdCommand { get; private set; } = default!;

        /// <summary>发送中标志，用于防止 SendUdsCommand 重入</summary>
        private bool _isSending;
        public bool IsSending
        {
            get => _isSending;
            set
            {
                if (SetProperty(ref _isSending, value))
                {
                    if (SendUdsCommand != null)
                    {
                        ((DelegateCommand)SendUdsCommand).RaiseCanExecuteChanged();
                    }
                }
            }
        }

        /// <summary>批量执行标志，为 true 时遍历所有 DID 预设自动发送请求</summary>
        private bool _isBatchSending;
        public bool IsBatchSending
        {
            get => _isBatchSending;
            set
            {
                if (SetProperty(ref _isBatchSending, value))
                {
                    RaisePropertyChanged(nameof(BatchSendButtonText));
                    if (BatchSendDidsCommand != null)
                        ((DelegateCommand)BatchSendDidsCommand).RaiseCanExecuteChanged();
                    if (SendUdsCommand != null)
                        ((DelegateCommand)SendUdsCommand).RaiseCanExecuteChanged();
                }
            }
        }

        private string _batchProgressText = "0 / 0 / 0";
        /// <summary>批量执行进度文本（如 "0 / 15 / 15"，即失败 / 成功 / 总数）</summary>
        public string BatchProgressText
        {
            get => _batchProgressText;
            set => SetProperty(ref _batchProgressText, value);
        }

        private int _batchProgressValue;
        /// <summary>批量执行已处理数量（含成功/失败/跳过），绑定进度条 Value</summary>
        public int BatchProgressValue
        {
            get => _batchProgressValue;
            set => SetProperty(ref _batchProgressValue, value);
        }

        private int _batchProgressMaximum = 1;
        /// <summary>批量执行总数量，绑定进度条 Maximum（空闲时为 1，避免进度条 indeterminate 动画）</summary>
        public int BatchProgressMaximum
        {
            get => _batchProgressMaximum;
            set => SetProperty(ref _batchProgressMaximum, value);
        }

        private int _batchFailedCount;
        /// <summary>批量执行失败次数（进度文字失败部分，红色显示）</summary>
        public int BatchFailedCount
        {
            get => _batchFailedCount;
            set => SetProperty(ref _batchFailedCount, value);
        }

        private int _batchSucceededCount;
        /// <summary>批量执行成功次数（进度文字成功部分，绿色显示）</summary>
        public int BatchSucceededCount
        {
            get => _batchSucceededCount;
            set => SetProperty(ref _batchSucceededCount, value);
        }

        private int _batchTotalCount;
        /// <summary>批量执行总个数（进度文字总数部分，白色显示）</summary>
        public int BatchTotalCount
        {
            get => _batchTotalCount;
            set => SetProperty(ref _batchTotalCount, value);
        }

        /// <summary>批量按钮显示文字（批量执行 / 停止执行）</summary>
        public string BatchSendButtonText => IsBatchSending ? "停止执行" : "批量执行";

        #endregion

        #region 服务切换逻辑

        private void OnServiceChanged()
        {
            if (_selectedService == null) return;

            // 服务切换时取消正在执行的批量任务，并标记取消后由批量循环 finally 将进度归零
            CancelBatchIfRunning(resetProgress: true);

            // S3 修复：服务切换期间设置标志，阻止 OnSubFunctionChanged 和 CustomDid setter
            // 的 DataPayload 清空副作用，由本方法末尾统一清空一次，避免 3 次冗余清空
            _isServiceChanging = true;
            try
            {
                PopulateSubFunctionOptions(_selectedService.Sid);

                if (_selectedService.NeedsDataIdentifier)
                {
                    PopulateDidPresets(_selectedService.Sid);
                }
                else
                {
                    // 非 DID 服务（非 22/2E/2F/31）：清空 DID 列表和选中项
                    DidPresetOptions.Clear();
                    SelectedDidPreset = null;
                }

                // 切换服务时清空自定义 DID 输入
                CustomDidInput = string.Empty;
                CustomDid = string.Empty;
            }
            finally
            {
                _isServiceChanging = false;
            }

            // 如果有默认选中的 DID 预设且包含有效默认值，则加载；否则清空
            // （OOP 封装：默认值适用规则由服务自描述统一收敛，消除 4 处 SID 类型分支）
            bool shouldApplyDefault = _selectedService?.ShouldApplyDefaultValue(SelectedSubFunction?.Value) ?? false;

            if (shouldApplyDefault && SelectedDidPreset != null &&
                !string.IsNullOrEmpty(SelectedDidPreset.DefaultValue) &&
                HexDisplayToBytes(SelectedDidPreset.DefaultValue).Length > 0)
            {
                DataPayload = SelectedDidPreset.DefaultValue;
            }
            else
            {
                DataPayload = string.Empty;
            }

            // 安全访问服务 (0x27) 不需要 DataPayload，确保清空
            if (_selectedService?.Sid == 0x27)
            {
                DataPayload = string.Empty;
            }

            // 0x28 通讯控制：默认预填 communicationType=01（普通通信报文）；
            // 子功能 0x04/0x05（增强寻址）另需 2 字节子网标识，预填 00 00。
            if (_selectedService?.Sid == 0x28)
            {
                DataPayload = SelectedSubFunction?.Value is 0x04 or 0x05 ? "010000" : "01";
            }

            // 0x19 01/02：状态掩码由多选下拉合成后写入 payload（单一数据源）
            SyncStatusMaskToPayload();

            // 0x23 ReadMemoryByAddress：切换到该服务时确保地址/长度具有可用默认值
            if (_selectedService?.Sid == 0x23)
            {
                if (string.IsNullOrWhiteSpace(MemoryAddressText)) MemoryAddressText = "FB000000";
                if (string.IsNullOrWhiteSpace(MemorySizeText)) MemorySizeText = "16";
            }

            UpdateRequestPreview();

            RaisePropertyChanged(nameof(DataPayloadWatermark));
            RaisePropertyChanged(nameof(IsDataPayloadEnabled));
            RaisePropertyChanged(nameof(IsMemoryReadService));
            RaisePropertyChanged(nameof(MemoryRequestPreview));
            RaisePropertyChanged(nameof(IsStatusMaskSelectorVisible));

            // 服务切换后重置批量进度显示为空闲状态（0 / 当前 DID 预设总数）
            ResetBatchProgressDisplay();
        }

        private void OnSubFunctionChanged()
        {
            // S2 修复：无论子功能是否为 null 都刷新预览，避免 0x22 等无子功能服务预览不更新
            // S3 修复：服务切换期间跳过 DataPayload 清空，由 OnServiceChanged 末尾统一清空
            if (_selectedSubFunction != null && !_isServiceChanging)
            {
                // 0x14 DTC 组下拉：选中项经 SelectedSubFunction.Payload 直接驱动请求，
                // 不写入 DataPayload 框（用户手动输入才进 DataPayload 框作为覆盖）
                if (_selectedService?.Sid == 0x14)
                {
                    UpdateRequestPreview();
                    return;
                }

                // 方案 A：0x19 等"结构占位"不再预填到 DataPayload，框留空由
                // DataPayloadWatermark 水印引导用户输入（撤销此前 0x19 预填占位行为）。
                // 用户单独切换子功能时清空 payload（用户需重新输入），再刷新预览避免旧数据残留。
                DataPayload = string.Empty;

                // 应用 DID 预设的默认值（OOP 封装：服务自描述统一收敛默认值规则）
                bool shouldApplyDefault = _selectedService?.ShouldApplyDefaultValue(_selectedSubFunction?.Value) ?? false;

                if (shouldApplyDefault &&
                    SelectedDidPreset != null &&
                    !string.IsNullOrEmpty(SelectedDidPreset.DefaultValue) &&
                    HexDisplayToBytes(SelectedDidPreset.DefaultValue).Length > 0)
                {
                    DataPayload = SelectedDidPreset.DefaultValue;
                }

                // 0x28 通讯控制：子功能切换后重新填充默认值（增强寻址需 3 字节），
                // 保证框内值与实际发送字节一致（非写死）。
                if (_selectedService?.Sid == 0x28)
                {
                    DataPayload = SelectedSubFunction?.Value is 0x04 or 0x05 ? "010000" : "01";
                }
            }

            // 0x19 01/02：子功能切换后按当前勾选位重新合成掩码（含服务切换路径）
            SyncStatusMaskToPayload();
            RaisePropertyChanged(nameof(DataPayloadWatermark));
            RaisePropertyChanged(nameof(IsDataPayloadEnabled));
            RaisePropertyChanged(nameof(IsStatusMaskSelectorVisible));
            UpdateRequestPreview();
        }

        /// <summary>
        /// 构建 UDS 请求前缀：SID [SubFunction] [DID_HIGH DID_LOW]
        ///   注：0x2F 格式为 SID [DID] [SF]
        ///   - 6 个仅含子功能的服务 (0x10/0x11/0x27/0x19/0x28/0x85)
        ///   - 2 个仅含 DID 的服务(0x22 / 0x2E)
        ///   - 1 个 SubFunc+DID 顺序服务(0x31)
        ///   - 1 个 DID+SubFunc 逆序服务(0x2F 特殊分支)
        ///   - 0x14: SID + GroupOfDTC（默认 FFFFFF 清除所有 DTC 组，GroupOfDTC 恒取自下拉选中的 DTC 组，忽略 DataPayload 框）
        ///   - 0x23: SID + ALFID + MemoryAddress + MemorySize（地址/长度来自 0x23 专用输入区）
        /// </summary>
        private string BuildUdsRequestPrefix()
        {
            if (_selectedService == null) { return string.Empty; }

            var parts = new List<string> { _selectedService.Sid.ToString("X2") };

            // 0x14: SID + GroupOfDTC（默认 FFFFFF 清除所有 DTC 组）
            if (_selectedService.Sid == 0x14)
            {
                // 0x14 的 GroupOfDTC 恒取自下拉选中的 DTC 组（SelectedSubFunction.Payload），
                // DataPayload 框完全无效（追加到 DTC 组之后会导致 ECU 否定响应 NRC），故忽略该框。
                var group = _selectedSubFunction?.Payload ?? new byte[] { 0xFF, 0xFF, 0xFF };
                if (group.Length == 3)
                {
                    parts.Add(group[0].ToString("X2"));
                    parts.Add(group[1].ToString("X2"));
                    parts.Add(group[2].ToString("X2"));
                }
                return string.Join(" ", parts);
            }

            // 0x23: SID + ALFID + MemoryAddress + MemorySize（地址/长度来自专用输入区）
            if (_selectedService.Sid == 0x23)
            {
                if (TryBuildMemoryReadParameters(out byte[] addressBytes, out byte[] sizeBytes, out _))
                {
                    byte alfid = (byte)((sizeBytes.Length << 4) | addressBytes.Length);
                    parts.Add(alfid.ToString("X2"));
                    foreach (byte b in addressBytes)
                        parts.Add(b.ToString("X2"));
                    foreach (byte b in sizeBytes)
                        parts.Add(b.ToString("X2"));
                }
                else
                {
                    parts.Add("参数无效");
                }
                return string.Join(" ", parts);
            }

            // 0x19: 读取 DTC 信息。前缀只展示结构（SID + 子功能），
            // 状态掩码由 DataPayload 框承载（0x01/0x02 需要，默认 0x00），不进入前缀显示，
            // 与实际报文的可变数据保持分离（前缀=结构，Payload 框=可变数据）。
            if (_selectedService.Sid == 0x19)
            {
                if (SelectedSubFunction != null)
                {
                    parts.Add(SelectedSubFunction.Value.ToString("X2"));
                }
                return string.Join(" ", parts);
            }

            if (_selectedService.Sid == 0x2F)
            {
                AppendDidPart(parts);
                if (SelectedSubFunction != null)
                {
                    parts.Add(SelectedSubFunction.Value.ToString("X2"));
                }
            }
            else
            {
                if (SelectedSubFunction != null)
                {
                    parts.Add(SelectedSubFunction.Value.ToString("X2"));
                }

                if (_selectedService.NeedsDataIdentifier)
                {
                    AppendDidPart(parts);
                }
            }

            return string.Join(" ", parts);
        }

        /// <summary>拼接 DataIdentifier 标识符（2 字节，高位在前）。DID 未解析时添加 "00 00" 占位。</summary>
        private void AppendDidPart(List<string> parts)
        {
            ushort didValue = ResolveDidValue() ?? 0;
            parts.Add(((byte)(didValue >> 8)).ToString("X2"));
            parts.Add(((byte)(didValue & 0xFF)).ToString("X2"));
        }

        /// <summary>
        /// 统一的 DID 解析逻辑：
        ///   1. 有自定义输入且能解析 → 用自定义值
        ///   2. 有预设选中 → 用预设值
        ///   3. 都没有 → 返回 null
        /// 调用方需自行处理 null（如跳过前缀拼接或阻止发送）。
        /// </summary>
        private ushort? ResolveDidValue()
        {
            if (!string.IsNullOrWhiteSpace(CustomDid))
            {
                var hex = CustomDid.Replace("0x", "").Replace("0X", "");
                if (ushort.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var customVal))
                    return customVal;
                // 自定义 DID 格式无效，fall through 到预设
            }
            if (SelectedDidPreset != null)
                return SelectedDidPreset.DataIdentifier;
            return null;
        }

        /// <summary>
        /// 更新固定前缀预览（SID + 子功能 + DID）。净载荷 DataPayload 由独立可编辑框直接呈现，不在此拼接。
        /// </summary>
        private void UpdateRequestPreview()
        {
            UdsRequestPrefix = BuildUdsRequestPrefix();
        }

        private void PopulateSubFunctionOptions(byte sid)
        {
            SubFunctionOptions.Clear();
            var options = sid switch
            {
                0x10 => Enum.GetValues<SessionType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = SessionTypeName(e) }).ToArray(),
                0x11 => Enum.GetValues<EcuResetType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = EcuResetTypeName(e) }).ToArray(),
                0x14 => Enum.GetValues<DtcGroupClearType>()
                    .Select(e => new EnumOption
                    {
                        Value = 0,
                        Name = DtcGroupClearTypeName(e),
                        DisplayName = DtcGroupClearTypeDisplayName(e),
                        Payload = GetDtcGroupBytes(e)
                    }).ToArray(),
                0x19 => Enum.GetValues<DtcReportType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = DtcReportTypeName(e) }).ToArray(),
                0x28 => Enum.GetValues<CommunicationControlType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = CommunicationControlTypeName(e) }).ToArray(),
                0x31 => Enum.GetValues<RoutineControlType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = RoutineControlTypeName(e) }).ToArray(),
                0x85 => Enum.GetValues<DtcControlType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = DtcControlTypeName(e) }).ToArray(),
                0x2F => Enum.GetValues<InputOutputControlType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = InputOutputControlTypeName(e) }).ToArray(),
                0x87 => Enum.GetValues<LinkControlType>()
                    .Select(e => new EnumOption { Value = (byte)e, Name = LinkControlTypeName(e) }).ToArray(),
                // 0x27 安全访问：仅展示 RequestSeed 等级（奇数 0x01/0x03/0x05），隐藏 SendKey 等级（偶数 0x02/0x04/0x06）。
                // 原因：AsyncSendUdsRequestCore 中 0x27 走 AsyncRequestSecurityAccess 自动 Seed→Key 全流程，
                // 用户只需选择起始安全等级，协议栈内部自动完成 SendKey（密钥计算+发送），无需用户干预。
                // 若暴露 SendKey 子功能会导致用户误选后请求语义错乱（ECU 期望先收 Seed 请求）。
                // 参考：ISO 14229-1 §11.4，SecurityAccessLevelType 枚举定义见 UdsEnums.cs。
                0x27 => new[]
                {
                    new EnumOption { Value = (byte)SecurityAccessLevelType.RequestSeedLevel1, Name = "安全访问等级$1" },
                    new EnumOption { Value = (byte)SecurityAccessLevelType.RequestSeedLevel3, Name = "安全访问等级$3" },
                    new EnumOption { Value = (byte)SecurityAccessLevelType.RequestSeedLevel5, Name = "安全访问等级$5" },
                    new EnumOption { Value = (byte)SecurityAccessLevelType.RequestSeedLevel17, Name = "安全访问等级$11" },
                    new EnumOption { Value = (byte)SecurityAccessLevelType.RequestSeedLevel97, Name = "安全访问等级$61" },
                },
                _ => Array.Empty<EnumOption>()
            };

            foreach (var opt in options)
                SubFunctionOptions.Add(opt);

            // 默认子功能选择：0x10 → 扩展会话(0x03)，0x19 → 报告支持的DTC(0x0A)，
            // 0x2F → 短期调整(0x03)，0x14 → 所有 DTC 组(0xFFFFFF)，其他服务 → 首个选项
            if (sid == 0x10)
                SelectedSubFunction = SubFunctionOptions.FirstOrDefault(o => o.Value == (byte)SessionType.Extended);
            else if (sid == 0x19)
                SelectedSubFunction = SubFunctionOptions.FirstOrDefault(o => o.Value == (byte)DtcReportType.ReportSupportedDtc);
            else if (sid == 0x2F)
                SelectedSubFunction = SubFunctionOptions.FirstOrDefault(o => o.Value == (byte)InputOutputControlType.ShortTermAdjustment);
            else if (sid == 0x14)
                SelectedSubFunction = SubFunctionOptions.FirstOrDefault(o => o.Payload != null && o.Payload.SequenceEqual(new byte[] { 0xFF, 0xFF, 0xFF }));
            else
                SelectedSubFunction = SubFunctionOptions.FirstOrDefault();
        }

        private static string SessionTypeName(SessionType t) => t switch
        {
            SessionType.Default => "默认会话",
            SessionType.Programming => "编程会话",
            SessionType.Extended => "扩展会话",
            SessionType.SafetySystem => "安全会话",
            _ => t.ToString()
        };

        /// <summary>
        /// 0x11 子功能展示名：直接取自 <see cref="UdsServiceRegistry"/>，
        /// 与诊断日志第二列使用同一份文案，避免两处文案漂移。
        /// </summary>
        private static string EcuResetTypeName(EcuResetType t)
        {
            if (UdsServiceRegistry.Find(0x11) is { } info
                && info.SubFunctions.TryGetValue((byte)t, out var name))
                return name;
            return t.ToString();
        }

        /// <summary>
        /// 0x19 子功能展示名：直接取自 <see cref="UdsServiceRegistry"/>，
        /// 与诊断日志第二列使用同一份文案，避免两处文案漂移。
        /// </summary>
        private static string DtcReportTypeName(DtcReportType t)
        {
            if (UdsServiceRegistry.Find(0x19) is { } info
                && info.SubFunctions.TryGetValue((byte)t, out var name))
                return name;
            return t.ToString();
        }

        private static string CommunicationControlTypeName(CommunicationControlType t) => t switch
        {
            CommunicationControlType.EnableRxAndTx => "使能收发",
            CommunicationControlType.EnableRxAndDisableTx => "使能收/禁止发",
            CommunicationControlType.DisableRxAndEnableTx => "禁止收/使能发",
            CommunicationControlType.DisableRxAndTx => "禁止收发",
            CommunicationControlType.EnableRxAndDisableTxWithEnhancedAddressInformation =>
                "增强寻址：使能收/禁止发",
            CommunicationControlType.EnableRxAndTxWithEnhancedAddressInformation =>
                "增强寻址：使能收发",
            _ => t.ToString()
        };

        private static string LinkControlTypeName(LinkControlType t) => t switch
        {
            LinkControlType.VerifyModeTransitionWithFixedParameter => "固定参数验证模式切换",
            LinkControlType.VerifyModeTransitionWithSpecificParameter => "特定参数验证模式切换",
            LinkControlType.TransitionMode => "切换模式",
            _ => t.ToString()
        };

        private static string RoutineControlTypeName(RoutineControlType t) => t switch
        {
            RoutineControlType.StartRoutine => "启动例程",
            RoutineControlType.StopRoutine => "停止例程",
            RoutineControlType.RequestRoutineResults => "请求例程结果",
            _ => t.ToString()
        };

        private static string DtcControlTypeName(DtcControlType t) => t switch
        {
            DtcControlType.EnableDtcSetting => "打开DTC设置",
            DtcControlType.DisableDtcSetting => "关闭DTC设置",
            _ => t.ToString()
        };

        private static string InputOutputControlTypeName(InputOutputControlType t) => t switch
        {
            InputOutputControlType.ReturnControlToEcu => "归还控制权给ECU",
            InputOutputControlType.ResetToDefault => "重置默认值",
            InputOutputControlType.FreezeCurrentState => "冻结当前状态",
            InputOutputControlType.ShortTermAdjustment => "短期调整",
            _ => t.ToString()
        };

        private static string DtcGroupClearTypeName(DtcGroupClearType t) => t switch
        {
            DtcGroupClearType.AllDTCs => "所有DTC组",
            _ => t.ToString()
        };

        private static string DtcGroupClearTypeDisplayName(DtcGroupClearType t)
        {
            var bytes = GetDtcGroupBytes(t);
            var hex = string.Concat(bytes.Select(b => b.ToString("X2")));
            return $"0x{hex} - {DtcGroupClearTypeName(t)}";
        }

        private static byte[] GetDtcGroupBytes(DtcGroupClearType t)
        {
            var v = (uint)t;
            return new[] { (byte)(v >> 16), (byte)(v >> 8), (byte)v };
        }

        #endregion

        /// <summary>
        /// 提交自定义 DID 输入框的文本到 CustomDid 属性。
        /// 由 ComboBox 下拉弹层中自定义 DID 输入框的回车键触发。
        /// 提交后 DidDisplayText 同步更新，ComboBox 显示区即时显示自定义 DID。
        /// </summary>
        private void CommitCustomDid()
        {
            var input = CustomDidInput?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(input))
            {
                // 空输入清空自定义 DID，回到预设选择模式
                CustomDid = string.Empty;
            }
            else
            {
                // 规范化十六进制格式（去除 0x 前缀后重新拼接，确保显示一致）
                var hex = input.Replace("0x", "").Replace("0X", "");
                if (hex.Length == 3) hex = "0" + hex; // 补齐为 4 位
                CustomDid = hex.Length > 0 ? $"0x{hex.ToUpper()}" : string.Empty;
            }

            // 提交后关闭下拉弹层
            IsDidDropDownOpen = false;
        }

        private void PopulateDidPresets(byte sid)
        {
            DidPresetOptions.Clear();
            var presets = _configService.GetPresetsForService(sid);

            foreach (var p in presets)
            {
                var di = p.DataIdentifier;
                var hex = di.DataIdentifier.Replace("0x", "").Replace("0X", "");
                var did = new UdsDidDefinition
                {
                    DidDescription = di.DidDescription,
                    IsDefault = p.IsDefault,
                    // M-1 修正：配置侧 DefaultValue 允许按 UDS 报文惯例书写 "0x1F 0x2E"（合法预期输入），
                    // 但净荷框只接受纯 hex 字符——带前缀会被 HexByteInputBehavior 逐字符过滤而字节错位
                    // （0x1F → 01 F）。故在载入 UI 前统一归一化为「无前缀、大写两位、空格分隔」，
                    // 使显示格式与用户手输一致；批量发送同源取值，因此同样受益。
                    DefaultValue = p is UdsWriteParameterPresetJson writePreset
                        ? HexPayload.Normalize(writePreset.DefaultValue)
                        : string.Empty
                };

                if (ushort.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var didVal))
                {
                    did.DataIdentifier = didVal;
                }
                else
                {
                    LogWarn($"[UDS] 服务 0x{sid:X2} 的预设 DID '{di.DataIdentifier}' 解析失败，DataIdentifier 保持 0");
                }

                DidPresetOptions.Add(did);
            }

            SelectedDidPreset = DidPresetOptions.FirstOrDefault(p => p.IsDefault)
                                ?? DidPresetOptions.FirstOrDefault();

            // P2-7：ObservableCollection.Count 变化不会通过 ObservesProperty 触发 INotifyPropertyChanged，
            // 手动刷新批量 DID 按钮使能状态。
            if (BatchSendDidsCommand is DelegateCommand bdCmd)
                bdCmd.RaiseCanExecuteChanged();
        }

        #region UDS 发送

        /// <summary>
        /// 修复 P0：完整传递诊断请求参数（DID、数据负载、功能寻址）。
        /// </summary>
        // P2-19：保护范围注释——手动发送 / 批量 DID / 命令序列三者互斥
        //（WaitAsync(0) 非阻塞尝试——被占用即放弃，避免死等）
        private readonly SemaphoreSlim _sendLock = new(1, 1);

        // P1-5：配置文件操作互斥锁——Load 与导出配置串行化，防止交错写回/读取
        private readonly SemaphoreSlim _configLock = new(1, 1);

        // 配置对话框起始目录（UI 状态）：加载/导出成功后记录文件所在目录，
        // 作为后续文件对话框的 InitialDirectory；初始为空（对话框回退到系统
        // 记住的上次位置）。服务层不持有路径状态，由 VM 自行维护。
        private string _lastConfigDirectory = string.Empty;

        private CancellationTokenSource? _batchCts;

        // 服务切换取消批量任务后，由批量循环 finally 将进度显示归零（区别于直取消"停在中断处"）。
        private bool _resetProgressOnBatchCancel;

        // P1-2 修复：页面级请求取消作用域——页面生命周期（导航/销毁/CAN 断开）即取消作用域，
        // 所有 UDS 请求链路显式传递，使在途请求可被真正中断。
        // H-3 修复：以 PageRequestScope 取代可空 CTS 字段——原先销毁时置 null 会让
        // RequestToken 取值抛 NullReferenceException（取消点在判断取消之前先解引用），
        // 使"用户退出"被误报为命令执行异常。作用域作废后令牌恒为"已取消"，取消点无需判空。
        private readonly PageRequestScope _requestScope = new();

        /// <summary>页面级请求取消令牌（取消点：导航离开 / 销毁 / CAN 断开）。</summary>
        private CancellationToken RequestToken => _requestScope.Token;

        private async Task AsyncSendUdsRequest()
        {
            if (!await _sendLock.WaitAsync(0)) { return; } // 非阻塞异步等待
            try
            {
                if (_selectedService == null) { return; }
                if (_udsStack == null)
                {
                    LogWarn("[UDS] 协议栈未初始化，无法发送请求");
                    return;
                }

                IsSending = true;

                await AsyncSendUdsRequestCore();

                // P1-3：纵深防御——跨越 await 后如恰好 Destroy，不再写状态
                if (Volatile.Read(ref _destroyed) != 0) return;
            }
            catch (OperationCanceledException)
            {
                // P1-2：取消是用户/生命周期行为，不是故障——记录 Info 而非 Error
                LogInfo("[UDS] 发送诊断请求已取消");
            }
            catch (Exception ex)
            {
                LogError(ex, "[UDS] 发送诊断请求异常");
                AddDiagnosticLog(BuildErrorLogEntry(
                    $"0x{_selectedService?.Sid ?? 0:X2}",
                    UdsResponseStatus.Exception,
                    ex.Message));
            }
            finally
            {
                IsSending = false;
                _sendLock.Release();
            }
        }

        /// <summary>
        /// 发送诊断请求核心逻辑（由 AsyncSendUdsRequest 包装防重入后调用）。
        /// 从 UI 属性中提取参数后委托给 <see cref="AsyncExecuteSingleUdsRequest"/>。
        /// </summary>
        private async Task AsyncSendUdsRequestCore()
        {
            if (_udsStack == null) { return; }
            var svc = _selectedService;
            if (svc == null) { return; }
            // 捕获 SID 到非可空局部，避免后续使用 svc.Sid 触发可空性告警
            byte sid = svc.Sid;

            // P1-25：与命令使能状态一致（协议栈未打开 → 说明 CAN 未连接或自动打开失败）
            if (!IsUdsStackOpen)
            {
                LogWarn("[UDS] 协议栈未打开，请先连接 CAN 总线");
                AddDiagnosticLog(BuildErrorLogEntry(
                    $"0x{svc.Sid:X2}",
                    UdsResponseStatus.CanNotConnected));
                return;
            }

            // 获取子功能值。0x14 下拉项为 DTC 组（Payload），不作为 UDS 子功能发送。
            byte? subFunction = (SelectedSubFunction != null && svc.Sid != 0x14)
                ? (byte)SelectedSubFunction.Value : null;

            // 构建 DID 数据标识符（统一逻辑：CustomDid 优先，解析失败回退预设）
            byte[]? didBytes = null;
            if (svc !=null && svc.NeedsDataIdentifier)
            {
                ushort? didValue = ResolveDidValue();
                if (!didValue.HasValue)
                {
                    LogWarn($"[UDS] 0x{svc.Sid:X2} 需要 DataIdentifier，但未选择 DID 预设且未自定义输入有效 DID，请求已取消");
                    AddDiagnosticLog(BuildErrorLogEntry(
                        $"0x{svc.Sid:X2}",
                        UdsResponseStatus.Validation,
                        "DID标识符未指定",
                        UdsMessageFormatter.BuildIsoTpMessageHex(new[] { svc.Sid }, _configuredFdFrame)));
                    return;
                }

                // DID=0x0000 为 ISO 14229-1 保留值，视为无效 DID（区别于"未指定"）
                if (didValue.Value == 0)
                {
                    LogWarn($"[UDS] 0x{svc.Sid:X2} 的 DID=0x0000 无效，请求已取消");
                    AddDiagnosticLog(BuildErrorLogEntry(
                        $"0x{svc.Sid:X2}",
                        UdsResponseStatus.Validation,
                        "DID=0x0000为保留值，校验无效",
                        UdsMessageFormatter.BuildIsoTpMessageHex(new byte[] { svc.Sid, 0x00, 0x00 }, _configuredFdFrame)));
                    return;
                }

                didBytes = new[] { (byte)(didValue.Value >> 8), (byte)(didValue.Value & 0xFF) };
            }

            // 构建数据负载
            byte[]? payload = null;
            if (sid == 0x23)
            {
                // 0x23 ReadMemoryByAddress：参数来自专用输入区，
                // 按 Handler 契约装配 —— DataIdentifier = MemoryAddress，DataPayload = MemorySize。
                if (!TryBuildMemoryReadParameters(out byte[] addressBytes, out byte[] sizeBytes, out string memoryError))
                {
                    LogWarn($"[UDS] 0x23 参数无效，请求已阻断: {memoryError}");
                    AddDiagnosticLog(BuildErrorLogEntry(
                        $"0x{sid:X2}",
                        UdsResponseStatus.Validation,
                        memoryError));
                    return;
                }
                didBytes = addressBytes;
                payload = sizeBytes;
            }
            else if (sid == 0x14)
            {
                // 0x14 ClearDiagnosticInformation：GroupOfDTC 恒取自下拉选中的 DTC 组（SelectedSubFunction.Payload）。
                // DTC 组已通过下拉选择，DataPayload 框对 0x14 无效（已禁用且忽略），仅发送 DTC 组，
                // 避免追加额外字节导致 ECU 否定响应 NRC（与 BuildUdsRequestPrefix 前缀注释保持一致）。
                if (SelectedSubFunction?.Payload is not { Length: 3 })
                {
                    LogWarn("[UDS] 0x14 未选择 3 字节 DTC 组，请求已阻断（不会默认清除全部 DTC）");
                    AddDiagnosticLog(BuildErrorLogEntry(
                        "0x14",
                        UdsResponseStatus.Validation,
                        "未选择 3 字节 DTC 组，已阻断；不会默认清除全部 DTC"));
                    return;
                }

                payload = SelectedSubFunction!.Payload;
            }
            else if (!string.IsNullOrWhiteSpace(DataPayload))
            {
                // M-1：严格解析——非法 HEX token 不再静默置 0x00 后照发，改为阻断请求并在诊断日志显式提示。
                // 注：配置侧 "0x1F" 形式属合法预期输入，已在 PopulateDidPresets 载入时经 HexPayload.Normalize
                // 归一化为无前缀形式，不会走到本分支；此处只拦真正畸形的 token。
                var parsedPayload = HexPayload.Parse(DataPayload);
                if (!parsedPayload.IsValid)
                {
                    LogWarn($"[UDS] 净载荷含非法 HEX token，请求已阻断: {string.Join(", ", parsedPayload.InvalidTokens)}");
                    AddDiagnosticLog(BuildErrorLogEntry(
                        $"0x{sid:X2}",
                        UdsResponseStatus.Validation,
                        $"净载荷含非法 HEX：{string.Join("、", parsedPayload.InvalidTokens)}"));
                    return;
                }
                payload = parsedPayload.Bytes.ToArray();
            }
            else if (SelectedSubFunction?.Payload != null)
            {
                // 其他服务（如带 DataIdentifier 的子功能）的 Payload 兜底
                payload = SelectedSubFunction.Payload;
            }

            // 安全访问 (0x27) 特殊处理：自动完成 请求种子 → 计算密钥 → 发送密钥 全流程
            if (svc != null && svc.Sid == 0x27 && subFunction.HasValue)
            {
                DataPayload = string.Empty;
                var level = (SecurityAccessLevelType)subFunction.Value;
                var oem = SelectedSecurityAlgorithm;
                await _udsStack.AsyncRequestSecurityAccess(level, oem, RequestToken);
                return;
            }

            await AsyncExecuteSingleUdsRequest(svc!.Sid, subFunction, didBytes, payload, RequestToken);
        }

        /// <summary>
        /// 破坏性服务统一确认网关。非破坏性服务直接放行；
        /// 破坏性服务必须由用户勾选风险后才能继续（批量场景可传入条数整体确认一次）。
        /// </summary>
        private bool ConfirmDestructiveAction(byte sid, byte? subFunction, byte[]? identifier, byte[]? payload, int? batchItemCount = null)
        {
            if (!UdsDestructiveActionPolicy.RequiresConfirmation(sid))
                return true;

            var action = UdsDestructiveActionPolicy.Describe(sid, subFunction, identifier, payload, batchItemCount);
            bool confirmed = _confirmation.Confirm(action);
            if (!confirmed)
            {
                LogWarn($"[UDS] 用户取消破坏性操作: {action.ServiceName} 请求={action.RequestPreview}");
                AddDiagnosticLog(BuildErrorLogEntry(
                    $"0x{sid:X2}",
                    UdsResponseStatus.Validation,
                    "用户取消破坏性操作"));
            }

            return confirmed;
        }

        /// <summary>
        /// 执行单个 UDS 请求（参数化入口，供 UI 手动发送和批量自动执行共用）。
        /// </summary>
        /// <param name="sid">服务 ID</param>
        /// <param name="subFunction">子功能（可为 null）</param>
        /// <param name="didBytes">2 字节 DID（可为 null）</param>
        /// <param name="payload">数据负载（可为 null）</param>
        /// <param name="ct">取消令牌（P1-2：调用方传入页面级/批量级令牌，使在途请求可被中断）</param>
        /// <param name="skipConfirmation">批量场景已在循环外整体确认时置 true，避免逐条弹窗</param>
        /// <returns>true 表示收到正响应（Success），false 表示 NRC 否定响应 / 校验失败 / 传输失败或协议栈不可用。</returns>
        private async Task<bool> AsyncExecuteSingleUdsRequest(byte sid, byte? subFunction, byte[]? didBytes, byte[]? payload, CancellationToken ct = default, bool skipConfirmation = false)
        {
            if (_udsStack == null) return false;

            if (!skipConfirmation && !ConfirmDestructiveAction(sid, subFunction, didBytes, payload))
                return false;

            var execResult = await _udsStack.AsyncExecute(sid, subFunction, dataIdentifier: didBytes, dataPayload: payload, ct: ct);

            // 如果启用了诊断回读且当前服务是 0x2E 写 DID 且执行成功，则自动执行 0x22 读 DID
            if (IsAutoReadbackEnabled && sid == 0x2E && execResult != null && execResult.Success && didBytes != null)
            {
                await Task.Delay(100, ct);
                await _udsStack.AsyncExecute(0x22, null, dataIdentifier: didBytes, dataPayload: null, ct: ct);
            }

            return execResult?.Success == true;
        }

        /// <summary>
        /// 执行当前选中的命令序列（$Cmd: 预设）。逐条使用原始请求通道发送，
        /// 每条命令的 expectedSid 取命令首字节，由协议栈自动发布诊断事件记录到日志。
        /// </summary>
        private async Task AsyncExecuteCmdCommand()
        {
            if (!await _sendLock.WaitAsync(0)) { return; }
            // 异常路径的请求上下文：记录当前执行到的命令（try 内局部变量对 catch 不可见，提升到方法体）
            byte[]? currentCmd = null;
            try
            {
                if (_udsStack == null)
                {
                    LogWarn("[UDS] 协议栈未初始化，无法执行命令序列");
                    return;
                }
                // P1-25：与命令使能状态一致（IsUdsStackOpen 由连接流程同步）
                if (!IsUdsStackOpen)
                {
                    LogWarn("[UDS] 协议栈未打开，请先连接 CAN 总线");
                    return;
                }

                var preset = SelectedCmdCommand;
                if (preset == null || preset.Commands.Count == 0)
                {
                    LogWarn("[UDS] 未选择命令序列或命令序列为空");
                    return;
                }

                LogInfo($"[UDS] 开始执行命令序列: {preset.DisplayName}（共 {preset.Commands.Count} 条）");

                IsSending = true;
                int cmdIndex = 0;
                bool aborted = false;
                foreach (var cmd in preset.Commands)
                {
                    cmdIndex++;
                    currentCmd = cmd;
                    // P1-2：页面级令牌贯穿命令序列——导航离开/销毁/CAN 断开时中断整条序列
                    RequestToken.ThrowIfCancellationRequested();

                    if (cmd.Length == 0) continue;

                    UdsServiceResult? result;

                    // 会话控制 (0x10)：走 AsyncChangeSession 更新会话状态机，
                    // 避免后续安全访问等服务的 Phase 2 因状态未同步而重复切换会话。
                    if (cmd[0] == 0x10 && cmd.Length >= 2)
                    {
                        result = await _udsStack.AsyncChangeSession((SessionType)cmd[1], RequestToken);
                    }
                    // ECU 复位 (0x11)：走 ExecuteAsync 更新状态机（复位后回 Default + 未解锁），
                    // 并自动等待 P3 服务器恢复时间，避免与后续命令状态不同步。
                    else if (cmd[0] == 0x11 && cmd.Length >= 2)
                    {
                        if (!ConfirmDestructiveAction(0x11, cmd[1], null, null))
                        {
                            aborted = true;
                            break;
                        }

                        result = await _udsStack.AsyncExecute(0x11, subFunction: cmd[1], ct: RequestToken);
                    }
                    // 安全访问 (0x27)：走完整流程（请求种子 → 计算密钥 → 发送密钥），
                    // 例如 2701 会自动续发 2702 发送密钥，而非仅发送一条原始请求。
                    else if (cmd[0] == 0x27 && cmd.Length >= 2)
                    {
                        result = await _udsStack.AsyncRequestSecurityAccess(
                            (SecurityAccessLevelType)cmd[1], SelectedSecurityAlgorithm, RequestToken);
                    }
                    // 其余服务：首字节即 SID，正响应 SID = SID | 0x40
                    else
                    {
                        if (!ConfirmDestructiveAction(cmd[0], null, null, cmd.Length > 1 ? cmd[1..] : null))
                        {
                            aborted = true;
                            break;
                        }

                        result = await _udsStack.AsyncExecuteRaw(cmd, cmd[0], RequestToken);
                    }

                    // P1-25：单条命令失败即中止整条序列——在错误状态（如安全未解锁）下
                    // 继续执行后续命令会造成连锁失败/误导性结果。
                    // 诊断日志不重复添加合成行：协议栈对该失败已发布 DiagnosticEvent
                    // （含真实方向/服务 SID/请求列实测帧），重复行会让用户误以为发送了两次；
                    // 序列中止上下文（第 N 条失败）仅记文件日志
                    if (result == null || !result.Success)
                    {
                        var reason = result?.ErrorMessage ?? "无返回结果";
                        LogWarn($"[UDS] 命令序列第 {cmdIndex}/{preset.Commands.Count} 条失败（{reason}），序列中止");
                        aborted = true;
                        break;
                    }
                }

                if (aborted)
                {
                    LogWarn($"[UDS] 命令序列未完成: {preset.DisplayName}（失败中止，第 {cmdIndex} 条）");
                }
                else
                {
                    LogInfo($"[UDS] 命令序列执行完成: {preset.DisplayName}（{preset.Commands.Count} 条）");
                }
            }
            catch (OperationCanceledException)
            {
                // P1-2：取消是用户/生命周期行为，不是故障——记录 Info 而非 Error
                LogInfo("[UDS] 命令序列已取消");
            }
            catch (Exception ex)
            {
                LogError(ex, "[UDS] 执行命令序列异常");
                // 用异常发生时正在执行的命令的真实 SID 与请求→响应 CAN ID 对标识
                //（序列启动前异常无命令上下文时回退 "CmdSequence"）
                AddDiagnosticLog(BuildErrorLogEntry(
                    currentCmd is { Length: > 0 } ? $"0x{currentCmd[0]:X2}" : "CmdSequence",
                    UdsResponseStatus.Exception,
                    ex.Message,
                    currentCmd is { Length: > 0 } ? UdsMessageFormatter.BytesToHex(currentCmd) : string.Empty));
            }
            finally
            {
                IsSending = false;
                _sendLock.Release();
            }
        }

        /// <summary>
        /// 从当前配置的 CmdPresets 解析并填充命令序列下拉选项。
        /// </summary>
        private void PopulateCmdCommandOptions()
        {
            CmdCommandOptions.Clear();
            SelectedCmdCommand = null;

            foreach (var raw in _configService.GetCmdPresets())
            {
                var preset = UdsCmdPreset.TryParse(raw);
                if (preset != null)
                    CmdCommandOptions.Add(preset);
            }

            SelectedCmdCommand = CmdCommandOptions.FirstOrDefault();
        }

        /// <summary>
        /// 异步处理 CheckBox TwoWay 绑定触发的 TesterPresent 启停。
        /// 用户点击开关 → WPF 自动写入 IsTesterPresentRunning → setter 调用此方法。
        /// 操作失败或协议栈未打开时自动回退 CheckBox 状态。
        /// </summary>
        private async Task AsyncHandleTesterPresentChange(bool shouldRun)
        {
            // P1-3：纵深防御——Destroy 后不再启停 TesterPresent，避免与 Task.Run 关栈流程竞态
            if (Volatile.Read(ref _destroyed) != 0) return;
            try
            {
                if (_udsStack?.IsOpen != true)
                {
                    // 仅「启动」被拒需要提示；「停止」时栈已关闭意味着 CloseAsync 已停 TP
                    // （幂等），静默回退即可——断开连接流程的自动取消勾选不应产生误导性 Warn
                    if (shouldRun)
                        LogWarn("[UDS] 协议栈未打开，请先连接 CAN 总线");
                    RollbackTesterPresentState();
                    return;
                }

                if (shouldRun)
                {
                    // 阶段 4：纵深防御——即使栈已打开，只听模式也不得启动 0x3E 周期发送。
                    var channel = _canManager.GetConnectedChannel();
                    if (channel >= 0 && _canManager.IsListenOnly(channel))
                    {
                        LogWarn("[UDS] 当前通道为只听模式(ListenOnly)，无法发送 TesterPresent");
                        RollbackTesterPresentState();
                        return;
                    }

                    await _udsStack.AsyncStartTesterPresent(UdsTiming.DefaultTesterPresentInterval);
                    LogInfo("[UDS] Tester Present 已启动（周期 3s）");
                }
                else
                {
                    await _udsStack.AsyncStopTesterPresent();
                    LogInfo("[UDS] Tester Present 已停止");
                }
            }
            catch (Exception ex)
            {
                LogError(ex, $"[UDS] TesterPresent {(shouldRun ? "启动" : "停止")}失败");
                RollbackTesterPresentState();
            }
        }

        /// <summary>回退 IsTesterPresentRunning 到真实状态（协议栈 CTS 状态）</summary>
        private void RollbackTesterPresentState()
        {
            var actual = _udsStack?.IsTesterPresentRunning ?? false;
            _isTesterPresentRunning = actual;
            RaisePropertyChanged(nameof(IsTesterPresentRunning));
        }

        #endregion

        #region 批量执行 DID

        /// <summary>
        /// 按顺序遍历所有 DID 预设，自动发送 UDS 请求。
        /// 适用于 0x22（读取）/ 0x2E（写入）/ 0x2F（I/O 控制）/ 0x31（例程控制）。
        /// 写入类服务（0x2E/0x2F/0x31）使用预设的 DefaultValue 作为数据负载；
        /// 读取类服务（0x22）不发送数据负载。
        /// </summary>
        private async Task AsyncBatchSendDids()
        {
            if (_selectedService == null || !_selectedService.NeedsDataIdentifier) return;
            if (DidPresetOptions.Count == 0) return;

            // 持有 _sendLock（超时0=非阻塞尝试）确保串行执行，与 UI 手动发送互斥
            // 若锁已被持有（如正在手动发送），则直接放弃，避免死等
            if (!await _sendLock.WaitAsync(0)) { return; }
            try
            {
                if (_udsStack?.IsOpen != true)
                {
                    LogWarn("[UDS] 协议栈未打开，无法开始批量执行");
                    return;
                }

                var sid = _selectedService.Sid;
                byte? subFunction = SelectedSubFunction != null ? (byte)SelectedSubFunction.Value : null;

                // 破坏性服务批量执行：循环外整体确认一次，循环内不再逐条弹窗
                if (UdsDestructiveActionPolicy.RequiresConfirmation(sid)
                    && !ConfirmDestructiveAction(sid, subFunction, null, null, DidPresetOptions.Count))
                {
                    LogWarn("[UDS] 批量执行已取消（用户未确认破坏性操作）");
                    return;
                }

                // M-1：批量预检——写入类服务的预设默认值必须全部为合法 HEX，否则整体阻断。
                // 目的：既避免"非法 token 静默置 0x00 后写入 ECU"，也避免"部分 DID 已写入后才失败"的不一致中间态。
                if (_selectedService.NeedsDataPayload && _selectedService.ShouldApplyDefaultValue(subFunction))
                {
                    foreach (var preset in DidPresetOptions)
                    {
                        if (string.IsNullOrEmpty(preset.DefaultValue)) continue;
                        var check = HexPayload.Parse(preset.DefaultValue);
                        if (check.IsValid) continue;

                        LogWarn($"[UDS] 批量执行已阻断 — DID=0x{preset.DataIdentifier:X4} 预设默认值含非法 HEX: {string.Join(", ", check.InvalidTokens)}");

                        return;
                    }
                }

                _batchCts = new CancellationTokenSource();
                var ct = _batchCts.Token;
                IsBatchSending = true;
                BatchProgressMaximum = DidPresetOptions.Count;
                BatchProgressValue = 0;
                BatchFailedCount = 0;
                BatchSucceededCount = 0;
                BatchTotalCount = DidPresetOptions.Count;
                BatchProgressText = $"0 / 0 / {DidPresetOptions.Count}";

                var presets = DidPresetOptions.ToList(); // 执行前快照，防止执行期间用户切换服务导致列表变更
                int succeeded = 0;    // AsyncExecuteSingleUdsRequest 未抛异常
                int failed = 0;       // AsyncExecuteSingleUdsRequest 抛出了非取消异常
                int skipped = 0;      // DataIdentifier == 0 的无效预设
                int total = presets.Count;

                LogInfo($"[UDS] 批量执行开始 — 服务=0x{sid:X2} 共 {total} 个 DID");

                // 日志逐行实时写入（用户要求逐行通知 UI）；UI 响应优化依赖
                // 滚动节流 + 智能滚动（DataGridAutoScrollBehavior）与 CanIdDisplay 物化、固定行高。
                for (int i = 0; i < total; i++)
                {
                    ct.ThrowIfCancellationRequested();

                    // P1-3：纵深防御——Destroy 后不再继续循环与写状态
                    if (Volatile.Read(ref _destroyed) != 0) break;

                    if (_udsStack?.IsOpen != true)
                    {
                        LogWarn("[UDS] 批量执行中止 — 协议栈已关闭");
                        break;
                    }

                    var preset = presets[i];
                    if (preset.DataIdentifier == 0)
                    {
                        LogWarn($"[UDS] 批量跳过无效 DID — #{i + 1} '{preset.DidDescription}' DataIdentifier=0");
                        skipped++;
                        BatchProgressValue = succeeded + failed + skipped;
                        BatchFailedCount = failed;
                        BatchSucceededCount = succeeded;
                        BatchTotalCount = total;
                        BatchProgressText = BuildBatchProgressText(total, succeeded, failed);
                        continue;
                    }

                    // 构建 DID 字节
                    var didBytes = new[] { (byte)(preset.DataIdentifier >> 8), (byte)(preset.DataIdentifier & 0xFF) };

                    // 构建数据负载（写入类服务使用 DefaultValue，读取类为 null）
                    // 0x2F 仅子功能 0x03(短期调整) 需要控制状态数据；0x31 仅子功能 0x01(启动例程) 需要选项记录。
                    // 其余子功能（如 0x2F 归还控制权 0x00）不附加数据负载，保持净荷仅 SID+DID+子功能。
                    byte[]? payload = null;
                    // OOP 封装：发送净荷默认值 = NeedsDataPayload ∧ ShouldApplyDefaultValue
                    bool shouldAttachPayload = _selectedService?.NeedsDataPayload == true
                                            && _selectedService.ShouldApplyDefaultValue(subFunction);
                    if (shouldAttachPayload && !string.IsNullOrEmpty(preset.DefaultValue))
                    {
                        // M-1：合法性已由循环前的批量预检保证（非法默认值整体阻断，不再静默置 0x00）
                        payload = HexPayload.Parse(preset.DefaultValue).Bytes.ToArray();
                    }

                    // 临时更新 UI 选中项（通过字段直写避免触发副作用的 setter），
                    // 并同步数据预览（DataPayload + 固定前缀）随 DID 变化。
                    _isDidInternalUpdate = true;
                    _selectedDidPreset = preset;
                    RaisePropertyChanged(nameof(SelectedDidPreset));
                    _isDidInternalUpdate = false;

                    DataPayload = shouldAttachPayload && !string.IsNullOrEmpty(preset.DefaultValue)
                        ? preset.DefaultValue
                        : string.Empty;
                    UpdateRequestPreview();

                    var swPerDid = Stopwatch.StartNew();
                    bool ok;
                    try
                    {
                        // 以返回值（UdsServiceResult.Success）为准判断成功/失败，
                        // NRC 否定响应不抛异常，而是通过 Success=false 表示。
                        // P1-2：批量级令牌贯穿单条请求（页面级取消经 CancelBatchIfRunning 级联）
                        ok = await AsyncExecuteSingleUdsRequest(sid, subFunction, didBytes, payload, ct, skipConfirmation: true);

                        // 取消竞态修正：请求在传输等待中被停止中断（协议栈返回
                        // Success=false）且令牌已取消时，该条不计入 failed——
                        // 被取消≠诊断失败；已成功完成的请求仍正常计数
                        if (!ok && ct.IsCancellationRequested)
                            throw new OperationCanceledException(ct);

                        // P1-3：纵深防御——跨越 await 后如恰好 Destroy，立刻跳出不再写状态
                        if (Volatile.Read(ref _destroyed) != 0) break;
                    }
                    catch (OperationCanceledException)
                    {
                        // 用户主动停止 → 向上传播，触发 finally 清理
                        throw;
                    }
                    catch (Exception ex)
                    {
                        // 单个 DID 抛出异常不中断流程，记录错误后继续下一个
                        LogError(ex, $"[UDS] 批量执行 #{i + 1} DID=0x{preset.DataIdentifier:X4} 异常，继续下一个");
                        ok = false;
                    }
                    swPerDid.Stop();

                    if (ok)
                    {
                        succeeded++;
                    }
                    else
                    {
                        // 含 NRC 否定响应 / 校验失败 / 传输失败等业务失败
                        failed++;
                    }

                    // 记录单个 DID 耗时，耗时 > P2(50ms) 通常意味着超时重发或 NRC 0x78 等待
                    LogInfo($"[UDS] 批量 #{i + 1}/{total} DID=0x{preset.DataIdentifier:X4} {(ok ? "成功" : "失败")} 耗时={swPerDid.ElapsedMilliseconds}ms");

                    BatchProgressValue = succeeded + failed + skipped;
                    BatchFailedCount = failed;
                    BatchSucceededCount = succeeded;
                    BatchTotalCount = total;
                    BatchProgressText = BuildBatchProgressText(total, succeeded, failed);

                    // 请求间短暂延迟，避免总线拥塞
                    if (i < total - 1)
                    {
                        try { await Task.Delay(50, ct); } catch (OperationCanceledException) { throw; }
                    }
                }

                LogInfo($"[UDS] 批量执行完成 — √{succeeded} ✗{failed} ⊘{skipped} / {total}");
            }
            catch (OperationCanceledException)
            {
                LogInfo("[UDS] 批量执行已取消");
            }
            catch (Exception ex)
            {
                LogError(ex, "[UDS] 批量执行异常");
            }
            finally
            {
                // 无论正常结束、用户取消还是异常崩溃，统一清理状态。
                // P1-3：纵深防御——已 Destroy 时不再更新 UI（防止跨线程写已回收绑定）
                if (Volatile.Read(ref _destroyed) == 0)
                {
                    IsBatchSending = false;
                }
                // 服务切换取消：循环 line 2085 写回的中断进度会盖过 OnServiceChanged 的复位，
                // 故在此（finally，晚于该写回）再次归零；空闲切换由 OnServiceChanged 已处理。
                if (_resetProgressOnBatchCancel)
                {
                    ResetBatchProgressDisplay();
                    _resetProgressOnBatchCancel = false;
                }
                // 进度条与文字保持当前值（完成时 100%，取消时停在中断处），
                // 仅在切换服务时由 OnServiceChanged 调用 ResetBatchProgressDisplay 归零。
                try { _batchCts?.Dispose(); } catch (ObjectDisposedException) { } catch (Exception ex) { LogError(ex, "[UDS] Batch finally _batchCts Dispose 异常"); }
                _batchCts = null;
                try { _sendLock?.Release(); } catch (ObjectDisposedException) { } catch (SemaphoreFullException) { } catch (Exception ex) { LogError(ex, "[UDS] Batch finally _sendLock Release 异常"); }
            }
        }

        /// <summary>取消正在执行的批量任务（服务切换 / CAN 断开 / 销毁时调用）</summary>
        /// <param name="resetProgress">true 时（服务切换）标记循环 finally 将进度显示归零；false（直取消/CAN 断开/销毁）停在中断处。</param>
        private void CancelBatchIfRunning(bool resetProgress = false)
        {
            if (_batchCts != null && !_batchCts.IsCancellationRequested)
            {
                _resetProgressOnBatchCancel = resetProgress;
                // CTS 触发点容忍（AGENTS §5.2.1-2）：CTS 可能已被并发释放（finally 与取消并发）；
                // AggregateException 为已注册回调抛出的异常，已由回调方自身观察（§5.2.1-1）
                try { _batchCts.Cancel(); }
                catch (ObjectDisposedException) { }
                catch (AggregateException) { }
            }
        }

        /// <summary>重置批量执行进度显示为空闲状态：进度归零，文本显示「失败 0 / 成功 0 / 当前 DID 预设总数」。</summary>
        private void ResetBatchProgressDisplay()
        {
            BatchProgressValue = 0;
            BatchProgressMaximum = Math.Max(1, DidPresetOptions.Count);
            BatchFailedCount = 0;
            BatchSucceededCount = 0;
            BatchTotalCount = DidPresetOptions.Count;
            BatchProgressText = $"0 / 0 / {DidPresetOptions.Count}";
        }

        /// <summary>构建批量执行进度文本，呈现为「失败次数 / 成功次数 / 总个数」。</summary>
        private static string BuildBatchProgressText(int total, int succeeded, int failed)
        {
            return $"{failed} / {succeeded} / {total}";
        }

        #endregion

        #region JSON 配置

        /// <summary>
        /// 弹出文件选择对话框，从用户指定的 JSON 配置文件加载完整配置并恢复 UI 状态：
        ///   ① CAN ID（批量更新，协议栈打开时仅热更新一次）
        ///   ② SelectedService 重置为目录第一项（服务目录固定来自 内嵌资源，
        ///      JSON 不承载服务配置；子功能/DID/净荷按默认链填充）
        ///   ③ S3 超时 / FD 标志 / 安全算法 / 命令序列预设
        /// 用户取消选择则不做任何操作。
        /// </summary>
        private async Task AsyncLoadConfiguration()
        {
            var dlg = new OpenFileDialog
            {
                Filter = "JSON 配置文件 (*.json)|*.json|所有文件 (*.*)|*.*",
                Title = "选择 UDS 配置文件",
                Multiselect = false,
                InitialDirectory = _lastConfigDirectory
            };

            if (dlg.ShowDialog() != true)
                return;  // 用户取消

            var filePath = dlg.FileName;

            // P1-5：配置文件操作串行化（与导出配置互斥，防止交错读写）
            await _configLock.WaitAsync();
            try
            {
                // 先尝试加载 JSON 文件，成功后再设置批量更新标志并恢复 UI
                // （避免加载失败后 finally 执行无意义的 UpdateStackAddressesIfOpen）
                if (!await _configService.AsyncLoadConfig(filePath))
                {
                    LogWarn($"[UDS] 配置文件加载失败（JSON 格式错误、文件不存在或诊断 CanId 与内置预设均不匹配）— 文件={filePath}");
                    return;
                }

                // 记录本次加载目录，作为后续配置对话框起始目录（UI 状态归 VM）
                _lastConfigDirectory = System.IO.Path.GetDirectoryName(filePath) ?? string.Empty;

                RestoreUiFromCurrentConfig($"file:{filePath}");
            }
            finally
            {
                // P1-5：释放配置文件互斥锁（含异常路径）
                _configLock.Release();
            }
        }

        /// <summary>
        /// 加载寻址预设关联的嵌入式配置并恢复 UI（内嵌资源 udsCanIdPresets 的
        /// embeddedConfig 关联）。供两处调用：① OnNavigatedTo 首次进入加载出厂默认；
        /// ② SelectedCanIdSet setter 用户主动切换预设时联动加载。
        /// fire-and-forget 调用（内部异常全覆盖，不向 UI 线程抛出）。
        /// </summary>
        /// <param name="preset">含 EmbeddedConfigResource 的寻址预设</param>
        private async Task AsyncLoadPresetEmbeddedConfig(CanIdSet preset)
        {
            // 跨越 await 的续体守卫：销毁后不再写 VM 状态
            if (Volatile.Read(ref _destroyed) != 0)
                return;

            try
            {
                // P1-5：与外部配置加载/导出配置串行化，防止交错
                await _configLock.WaitAsync();
                try
                {
                    if (!await _configService.AsyncLoadEmbeddedConfig(preset.EmbeddedConfigResource))
                    {
                        LogWarn($"[UDS] 预设嵌入式配置加载失败（资源缺失、JSON 错误或 CanId 门禁拒绝）— 预设={preset.Name} 资源={preset.EmbeddedConfigResource}");
                        return;
                    }

                    RestoreUiFromCurrentConfig($"embedded:{preset.EmbeddedConfigResource}");
                }
                finally
                {
                    _configLock.Release();
                }
            }
            catch (Exception ex)
            {
                LogError(ex, $"[UDS] 加载预设嵌入式配置异常 — 预设={preset.Name}");
            }
        }

        /// <summary>
        /// 从 <see cref="_configService"/> 当前配置恢复全部 UI 状态（外部文件/嵌入式资源
        /// 加载成功后的公共恢复路径）：① CAN ID + SelectedCanIdSet 同步 → ② 安全算法 →
        /// ③ S3/Fd 缓存 → ④ 服务状态重置（目录第一项） → ⑤ 命令序列选项 → ⑥ 日志。
        /// 批量保护内执行（RestoreUi 内的 SyncSelectedCanIdSet 不触发嵌入式联动加载，
        /// 防止加载→联动→再加载的循环）。
        /// </summary>
        /// <param name="sourceDescription">来源描述（file:路径 / embedded:资源名，用于日志）</param>
        private void RestoreUiFromCurrentConfig(string sourceDescription)
        {
            _isBatchUpdatingCanIds = true;
            try
            {
                // ① 恢复 CAN ID（批量：setter 更新 UI 但跳过 UpdateStackAddressesIfOpen）
                // 非法 CAN ID 不加载到 UI，保留当前值并告警
                var conn = _configService.CurrentConfig.Connection;
                if (IsValidCanId(conn.RequestCanId))
                    RequestCanId = conn.RequestCanId;
                else
                    LogWarn($"[UDS] 配置中的 RequestCanId='{conn.RequestCanId}' 非法，保留当前值 '{RequestCanId}'");
                if (IsValidCanId(conn.ResponseCanId))
                    ResponseCanId = conn.ResponseCanId;
                else
                    LogWarn($"[UDS] 配置中的 ResponseCanId='{conn.ResponseCanId}' 非法，保留当前值 '{ResponseCanId}'");
                if (IsValidCanId(conn.FunctionCanId))
                    FunctionCanId = conn.FunctionCanId;
                else
                    LogWarn($"[UDS] 配置中的 FunctionCanId='{conn.FunctionCanId}' 非法，保留当前值 '{FunctionCanId}'");

                // 同步 SelectedCanIdSet：使用实际赋值后的值（可能包含保留的旧值）
                SyncSelectedCanIdSet(RequestCanId, ResponseCanId, FunctionCanId);

                // ② 恢复安全算法（配置显式指定时覆盖预设联动值，配置优先）。
                // ignoreCase：兼容 OemType.Avatr → AVATR 重命名前旧配置文件中的 "Avatr" 写法
                if (!string.IsNullOrWhiteSpace(conn.SecurityAlgorithm)
                    && Enum.TryParse<OemType>(conn.SecurityAlgorithm, ignoreCase: true, out var oem))
                    SelectedSecurityAlgorithm = oem;

                // ③ U-10 修复：读取 S3 会话超时时间（仅在配置显式指定且 > 0 时覆盖默认 5s）
                // 实际应用到协议栈在 AsyncTryOpenUdsStack 中完成
                if (conn.SessionTimeoutSeconds > 0)
                    _configuredS3TimeoutSeconds = conn.SessionTimeoutSeconds;
                else
                    _configuredS3TimeoutSeconds = 5;

                _configuredFdFrame = conn.FdFrame;
                _configuredFdBrs = conn.FdBrs;

                // ④ 重置服务状态（SelectedService → 目录第一项，SubFunction/DID/净荷按默认链）
                RestoreServiceStateFromConfig();

                // ⑤ 恢复命令序列下拉选项（CmdPresets → CmdCommandOptions）
                PopulateCmdCommandOptions();

                // ⑥ 日志输出（文件日志）
                LogInfo($"[UDS] 配置加载成功并恢复 UI — 来源={sourceDescription} TX={RequestCanId} RX={ResponseCanId} FN={FunctionCanId} 算法={SelectedSecurityAlgorithm} 服务=0x{_selectedService?.Sid:X2}");
            }
            catch (Exception ex)
            {
                LogError(ex, $"[UDS] 配置恢复 UI 状态时发生异常 — 来源={sourceDescription}");
            }
            finally
            {
                _isBatchUpdatingCanIds = false;
                // 批量结束后一次性热更新协议栈 CAN ID
                UpdateStackAddressesIfOpen();
            }
        }

        /// <summary>
        /// 重置服务相关 UI 状态（SelectedService / SubFunction / DID / DataPayload）。
        /// 服务目录固定来自 内嵌资源（udsStandardServices 配置节），JSON 配置不含
        /// 服务状态段——配置加载后始终默认选中服务列表第一项（与构造函数初始选中
        /// 行为一致），SubFunction / DID / DataPayload 由该服务默认链填充：
        /// OnServiceChanged → PopulateDidPresets → 自动选中默认 DID → 默认净荷。
        /// </summary>
        private void RestoreServiceStateFromConfig()
        {
            var descriptor = ServiceDescriptors.FirstOrDefault();
            if (descriptor == null)
            {
                if (_selectedService?.NeedsDataIdentifier == true)
                    PopulateDidPresets(_selectedService.Sid);
                LogWarn("[UDS] 服务列表为空，跳过服务恢复");
                return;
            }

            // 选中第一项服务：触发 OnServiceChanged → PopulateDidPresets →
            // 自动选中默认 DID → 清空 CustomDid/DataPayload → 应用预设默认净荷
            SelectedService = descriptor;

            UpdateRequestPreview();
        }

        /// <summary>
        /// 同步 SelectedCanIdSet：在 CanIdSets 预设列表中查找与给定 CAN ID 匹配的项并选中；
        /// 未匹配则动态添加新项并选中。确保 ComboBox 显示与当前 CAN ID 一致。
        /// </summary>
        private const int MaxCanIdSetPresets = 20;

        private void SyncSelectedCanIdSet(string txId, string rxId, string funcId)
        {
            var match = CanIdSets.FirstOrDefault(c =>
                c.RequestCanId == txId && c.ResponseCanId == rxId && c.FunctionCanId == funcId);

            if (match != null)
            {
                SelectedCanIdSet = match;
                return;
            }

            // C2 修复：超过预设上限时不再添加新项，仅记录 Warn。
            // 不设置 SelectedCanIdSet = null：CAN ID 属性已持有有效值，
            // 设为 null 会导致 ComboBox 显示空白，与实际通信状态不一致。
            if (CanIdSets.Count >= MaxCanIdSetPresets)
            {
                LogWarn($"[UDS] CanIdSets 预设已达上限({MaxCanIdSetPresets})，未添加新项 — TX={txId} RX={rxId} FN={funcId}，当前 CAN ID 仍有效");
                return;
            }

            // 配置中的 CAN ID 不在预设列表中，动态添加新项
            var newItem = new CanIdSet
            {
                RequestCanId = txId,
                ResponseCanId = rxId,
                FunctionCanId = funcId
            };
            CanIdSets.Add(newItem);
            SelectedCanIdSet = newItem;
        }

        /// <summary>
        /// P1-5：导出配置（原"保存配置"→"模板导出"）。
        /// 导出源随「寻址配置」当前选中项变化：选中项声明了关联的嵌入式预设配置
        /// （内嵌资源 udsCanIdPresets 的 embeddedConfig）且该资源当前可用时，导出该预设的
        /// 出厂配置；否则导出标准模板。标题与默认文件名同源（预设可用时
        /// <c>Uds_Config_{预设名}.json</c>，否则 <c>Uds_Config_Template.json</c>），
        /// 避免出现"文件名带预设名而内容实为标准模板"。
        /// 导出是只读操作：<b>不合并当前 UI 修改、不影响当前内存配置</b>
        /// （已加载/编辑的配置不会被覆盖）；与加载互斥（_configLock 串行化）。
        /// 预设资源不可用而回退标准模板时仅记日志（服务层 Warn），不额外弹窗提示。
        /// </summary>
        private async Task AsyncExportConfig()
        {
            const string templateFileName = "Uds_Config_Template.json";

            var preset = SelectedCanIdSet;
            // 预设可用性由服务层判定（资源存在且可解析）；不可用或选中项无关联资源 → 导出标准模板
            var exportPreset = !string.IsNullOrWhiteSpace(preset?.EmbeddedConfigResource) &&
                               _configService.IsPresetConfigAvailable(preset.EmbeddedConfigResource)
                ? preset
                : null;

            var dlg = new SaveFileDialog
            {
                Filter = "JSON 配置文件 (*.json)|*.json|所有文件 (*.*)|*.*",
                Title = exportPreset != null ? $"导出预设配置 — {exportPreset.Name}" : "导出 UDS 配置模板",
                FileName = exportPreset != null ? $"Uds_Config_{exportPreset.Name}.json" : templateFileName,
                InitialDirectory = _lastConfigDirectory
            };

            if (dlg.ShowDialog() != true)
                return;  // 用户取消

            await AsyncExportConfigCore(exportPreset?.EmbeddedConfigResource, dlg.FileName);
        }

        /// <summary>
        /// P1-5：导出配置核心逻辑（无对话框，可单测）。
        /// 持 _configLock 与加载互斥；调用服务层 AsyncExportConfig（不触碰内存配置）。
        /// </summary>
        /// <param name="presetResourceName">预设嵌入式配置资源名；null/空白表示导出标准模板</param>
        /// <param name="filePath">导出目标完整路径</param>
        /// <returns>导出成功返回 true；失败返回 false</returns>
        private async Task<bool> AsyncExportConfigCore(string? presetResourceName, string filePath)
        {
            await _configLock.WaitAsync();
            try
            {
                var success = await _configService.AsyncExportConfig(presetResourceName, filePath);
                if (success)
                {
                    // 记录导出目录，作为后续配置对话框起始目录（UI 状态归 VM）
                    _lastConfigDirectory = System.IO.Path.GetDirectoryName(filePath) ?? string.Empty;
                    LogInfo($"[UDS] 配置导出成功 — 文件={filePath}");
                }
                else
                    LogWarn($"[UDS] 配置导出失败 — 文件={filePath}");
                return success;
            }
            finally
            {
                _configLock.Release();
            }
        }

        #endregion

        #region INavigationAware

        /// <summary>出厂默认嵌入式配置是否已加载（幂等标志：OnNavigatedTo 仅首次触发）</summary>
        private bool _defaultConfigLoaded;

        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            LogInfo($"[{nameof(UdsToolViewModel)}] 页面激活");

            // 先置激活标志：其后由 RefreshCanStatus 触发的栈打开会立即勾选「诊断在线」
            _isUdsViewActive = true;

            // 口径 B：页面失活期间栈已被自动打开 → 进入页面时补勾「诊断在线」
            // （放在 RefreshCanStatus 之前，避免快照刷新后栈刚打开、pending 已被清空）
            if (_pendingAutoTesterPresent)
            {
                _pendingAutoTesterPresent = false;
                if (_udsStack?.IsOpen == true && !_isTesterPresentRunning)
                    IsTesterPresentRunning = true;
            }

            // 每次导航进入刷新 CAN 状态（快照 → 展示属性 → IsCanConnected setter 联动协议栈打开）：
            // - 首次进入：此处是协议栈自动打开的触发点（原在构造函数，构造期 UI 未就绪且续体无守卫）
            // - 再次进入：兜底纠正离开期间可能漏通知的陈旧状态（观察者回调之外的第二道防线）
            RefreshCanStatus();

            // 首次进入：加载出厂默认嵌入式配置（内嵌资源 第一个含 embeddedConfig 的
            // 预设关联）；无关联预设时保持模板默认。KeepAlive=true 页面仅加载一次，
            // 不覆盖用户此后手动加载的外部配置
            if (!_defaultConfigLoaded)
            {
                _defaultConfigLoaded = true;
                var preset = CanIdSets.FirstOrDefault(p => !string.IsNullOrEmpty(p.EmbeddedConfigResource));
                if (preset != null)
                    _ = AsyncLoadPresetEmbeddedConfig(preset);
                else
                    LogDebug("[UDS] 无预设关联嵌入式出厂配置，保持模板默认");
            }
        }

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;

        /// <summary>IRegionMemberLifetime：页面是否持久化缓存</summary>
        public bool KeepAlive => true;

        public void OnNavigatedFrom(NavigationContext navigationContext)
        {
            // 口径 B 只延迟「自动勾选」的时机：离开页面不停止已开启的 TesterPresent
            _isUdsViewActive = false;

            // P1-2：导航离开即取消在途请求（并重建令牌，页面 KeepAlive 常驻，下次进入需可用令牌）
            _requestScope.Reset();
            CancelBatchIfRunning();

            LogInfo($"[{nameof(UdsToolViewModel)}] 页面失活");
        }

        #endregion

        #region IDestructible

        public void Destroy()
        {
            // P1-1：销毁顺序严格按 AGENTS §4.1 执行：
            //   1. 置销毁标志 _destroyed（所有异步续体的纵深防御第一关）
            //   2. 取消 CTS（批量 → 请求级级联），并等待锁持有者退出
            //   3. 退订观察者 / 协议栈事件（防止后续事件写已销毁 VM）
            //   4. TP 字段直写 + 协议栈异步关闭（持有 Task 引用避免 GC 提前回收）
            //   5. 最后 Dispose 信号量 / 其他 IDisposable 字段（且容忍 ODE/SFE）

            // 1. 先置销毁标志：在途 fire-and-forget 连动续体跨越 await 后据此中止或回滚
            Interlocked.Exchange(ref _destroyed, 1);

            LogWarn($"[{nameof(UdsToolViewModel)}] Destroy — ViewModel 被销毁");

            // 2. 取消 CTS：先批量再页面级，保证所有在途请求的 ct 触发；
            //    H-3：_requestScope.Dispose 一次性作废请求作用域（不再新建令牌），
            //    作废后 RequestToken 仍返回"已取消"令牌，在途续体的取消点不会因字段悬空抛异常
            CancelBatchIfRunning();
            _requestScope.Dispose();

            // 3. 等待 _sendLock 在途持有者（SendUdsRequest / BatchSendDids / ExecuteCmd）退出，
            //    避免它们在后续 Dispose 锁后仍执行 Release() 导致 SFE/ODE；超时 2s 即放弃（硬容错）
            try
            {
                if (_sendLock != null && _sendLock.CurrentCount == 0)
                {
                    using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    _sendLock.Wait(waitCts.Token);
                }
            }
            catch (OperationCanceledException) { /* 超时放弃即可 */ }
            catch (Exception ex) { LogError(ex, "[UDS] Destroy 等待 _sendLock 持有者退出异常"); }

            // 4. 注销 CAN 观察者 + 协议栈事件（先退订，防止后续事件回调写已销毁 VM）
            try { _canManager.DetachObserver(this); }
            catch (Exception ex) { LogError(ex, "[UDS] 注销 CAN 观察者失败"); }

            if (_udsStack != null)
            {
                try
                {
                    _udsStack.DiagnosticEvent -= OnDiagnosticEvent;
                    _udsStack.SessionChanged -= OnSessionChanged;
                    _udsStack.StackError -= OnStackError;
                }
                catch (Exception ex)
                {
                    LogError(ex, "[UDS] Destroy 时退订协议栈事件失败");
                }
            }

            // 5. TesterPresent 字段直写避免触发 setter → AsyncHandleTesterPresentChange（已被 Destroy）；
            //    异步停止 TP + 关闭协议栈，把 Task 引用保存到 _destroyCloseUdsStackTask 防止 GC 提前回收
            if (_udsStack != null)
            {
                var stack = _udsStack;
                var needStopTester = _isTesterPresentRunning;   // 字段直读，避免走属性 getter
                var needClose = stack.IsOpen;
                // 字段直写：不触发 setter（防止 setter 内逻辑与关栈竞态）
                _isTesterPresentRunning = false;
                _isUdsViewActive = false;
                _pendingAutoTesterPresent = false;
                // 允许事件回调的 TP 启动续体立即看到标志位变化
                RaisePropertyChanged(nameof(IsTesterPresentRunning));

                _destroyCloseUdsStackTask = Task.Run(async () =>
                {
                    try
                    {
                        if (needStopTester)
                            await stack.AsyncStopTesterPresent();
                    }
                    catch (Exception ex)
                    {
                        // 日志兜底（AGENTS §5.2.1-4）：故障源即日志通道自身，无日志可写；
                        // 此处为销毁路径，日志失败不得阻断关栈
                        try { LogError(ex, "[UDS] Destroy 时停止 TesterPresent 失败"); } catch (Exception) { }
                    }

                    try
                    {
                        if (needClose)
                            await stack.AsyncClose();
                    }
                    catch (Exception ex)
                    {
                        // 日志兜底（AGENTS §5.2.1-4）：故障源即日志通道自身，无日志可写
                        try { LogError(ex, "[UDS] Destroy 时关闭协议栈失败"); } catch (Exception) { }
                    }
                });
            }

            // 6. Dispose IDisposable 字段；容忍 ObjectDisposedException / SemaphoreFullException
            try { _batchCts?.Dispose(); } catch (ObjectDisposedException) { } catch (Exception ex) { LogError(ex, "[UDS] Destroy _batchCts Dispose 异常"); }
            try { _sendLock?.Dispose(); } catch (ObjectDisposedException) { } catch (SemaphoreFullException) { } catch (Exception ex) { LogError(ex, "[UDS] Destroy _sendLock Dispose 异常"); }
            try { _configLock?.Dispose(); } catch (ObjectDisposedException) { } catch (SemaphoreFullException) { } catch (Exception ex) { LogError(ex, "[UDS] Destroy _configLock Dispose 异常"); }
        }

        #endregion
    }
}
