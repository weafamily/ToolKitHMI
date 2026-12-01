using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Navigation.Regions;
using Allinone.Globals;
using Allinone.Models;
using Allinone.Services;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Observer;
using Allinone.Services.Logging.Abstractions;
using Allinone.Models.Analog;

namespace Allinone.ViewModels
{
    /// <summary>
    /// 实时模拟量数据页面 ViewModel。
    /// 每次导航到 AnalogDataView 时创建新实例（Transient），离开时销毁。
    ///
    /// 工作流程：
    ///   1. OnNavigatedTo 时经 IJsonConfigLoader 加载内嵌资源 Files.analog.json（默认来源），
    ///      按 FrameIndex 建立 CanId → 信号解析映射表；页面右键菜单可手动选择外部 JSON 文件重载
    ///   2. 配置加载完成后通过 ObserverExtensions.CreateMessageObserver 创建匿名观察者，
    ///      注册到 ICanServiceManager
    ///   3. 收到匹配 CanId 的 Rx 报文后，按 ByteIdx 读取 AD 原始值（0-255）
    ///   4. 收到报文 → IsRunning=true（点亮图标），更新 AdValue
    ///   5. OnNavigatedFrom 时取消在途配置加载 + 取消注册观察者 + 熄灭所有信号卡片
    ///   6. Destroy 时释放资源（兜底）
    ///
    /// 异步守卫（AGENTS §3.4 / §11.3）：配置加载受 <see cref="_loadCts"/> 与
    /// <see cref="_activationScope"/> 双重约束——导航离开/销毁即取消在途加载，
    /// 加载续体随即以取消结束，不写已失活页面状态、不注册观察者。
    /// </summary>
    public class AnalogDataViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime
    {
        private readonly ILogService _log;
        private readonly ICanServiceManager _canManager;
        private readonly IJsonConfigLoader _configLoader;

        /// <summary>内嵌配置资源逻辑名（随产物分发的默认配置）</summary>
        private const string EmbeddedConfigResource = "Files.analog.json";

        private AnalogFrameConfig? _frameConfig;

        /// <summary>CAN 驱动匿名观察者（标准模式）</summary>
        private ICanMessageObserver? _canObserver;

        private void LogDebug(string message) => _log.Debug(message);
        private void LogInfo(string message) => _log.Info(message);
        private void LogWarn(string message) => _log.Warn(message);
        private void LogError(string message) => _log.Error(message);
        private void LogError(Exception ex, string message) => _log.Error(ex, message);

        /// <summary>
        /// CanId → 信号解析映射表。
        /// Key = CAN ID (uint)，Value = 该帧中各信号的 (卡片索引, 字节偏移) 列表。
        /// </summary>
        private Dictionary<uint, List<AnalogParseInfo>>? _signalMap;

        /// <summary>模拟量信号数据集合（内部列表，不直接绑定到 UI）</summary>
        public ObservableCollection<AnalogDataCardModel> Cards { get; } = new();

        /// <summary>右键菜单命令：选择外部 JSON 配置文件并重载（默认来源仍为内嵌资源）</summary>
        public DelegateCommand LoadExternalConfigCommand { get; }

        /// <summary>DataGrid 绑定的过滤视图（支持按 EnumId 模糊搜索）</summary>
        public ICollectionView CardsView => _cardsView ??= CollectionViewSource.GetDefaultView(Cards);

        private ICollectionView? _cardsView;

        /// <summary>搜索框文本（按 EnumId 模糊匹配，不区分大小写）</summary>
        private string _searchText = string.Empty;
        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value))
                {
                    _cardsView?.Refresh();
                }
            }
        }

        /// <summary>
        /// 在途配置加载的取消源（P1-2）。
        /// 每次导航进入重建；导航离开/销毁时经 <see cref="CancelPendingLoad"/> 取消并释放，
        /// 使读文件与加载续体立即终止，不写已失活页面的状态（AGENTS §3.4 / §11.3）。
        /// </summary>
        private CancellationTokenSource? _loadCts;

        public AnalogDataViewModel(ILogService log, ICanServiceManager canManager, IJsonConfigLoader configLoader)
        {
            // P2-5：构造函数参数非空校验（AGENTS 2.4）
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _canManager = canManager ?? throw new ArgumentNullException(nameof(canManager));
            _configLoader = configLoader ?? throw new ArgumentNullException(nameof(configLoader));
            LoadExternalConfigCommand = new DelegateCommand(
                async () => await AsyncCommandGuard.RunAsync(LoadExternalConfigAsync, OnCommandFailure));
            LogDebug($"[{nameof(AnalogDataViewModel)}] 构造函数");
            // 配置加载延迟到 OnNavigatedTo（异步读文件，避免阻塞 UI 线程）
        }

        // ── 配置加载 ──

        /// <summary>
        /// 配置加载/重载共享核心：重置卡片、配置与映射表，按来源加载并重建 CanId → 信号解析映射表。
        /// <para>来源由 <paramref name="filePath"/> 决定：null 走内嵌资源（页面默认来源），
        /// 非 null 走右键菜单选定的外部文件（不可用时由加载器回退内嵌资源）。</para>
        /// 页特异性收尾（重建后重设搜索过滤视图）在本核心内完成，保证两条入口行为一致。
        /// </summary>
        /// <param name="cancellationToken">取消令牌；导航离开/销毁或重载被取代时取消（AGENTS §11.3）</param>
        /// <param name="filePath">外部配置文件路径；null 表示使用内嵌资源</param>
        /// <exception cref="OperationCanceledException">调用方已取消加载——向上传播，
        /// 由调用方的异步边界统一处理（AGENTS §3.4）</exception>
        private async Task ReloadCoreAsync(CancellationToken cancellationToken, string? filePath)
        {
            // 每次加载前重置：IsNavigationTarget 恒为 true 时同一实例可被重复导航复用，
            // 若按追加语义写入，Cards 会翻倍且 CardIndex 与 Cards 索引错位
            Cards.Clear();
            _frameConfig = null;
            _signalMap = null;

            try
            {
                // P1-1：读文件与解析整条链路纳入 try——非致命异常在此收敛为"加载失败"，
                // 不使其逃出 async void OnNavigatedTo 落到全局异常处理器
                var result = filePath == null
                    ? await _configLoader.LoadAsync<AnalogFrameConfig>(EmbeddedConfigResource, cancellationToken)
                    : await _configLoader.LoadFromFileAsync<AnalogFrameConfig>(
                        filePath, EmbeddedConfigResource, cancellationToken);
                LogConfigLoadResult(result);

                if (!result.Success || result.Value == null) return;

                // P1-2（AGENTS §11.3）：读文件可能在取消生效前已完成，此处再校验一次，
                // 确保已失活页面不写入任何卡片状态
                cancellationToken.ThrowIfCancellationRequested();

                _frameConfig = result.Value;

                if (_frameConfig.Signals == null || _frameConfig.Signals.Count == 0)
                {
                    LogWarn($"[{nameof(AnalogDataViewModel)}] analog.json 中没有有效信号配置");
                    _frameConfig = null;
                    return;
                }

                if (_frameConfig?.Frames == null || _frameConfig.Frames.Count == 0)
                {
                    LogWarn($"[{nameof(AnalogDataViewModel)}] analog.json 中没有有效的帧配置");
                    _frameConfig = null;
                    return;
                }

                // 建立 FrameIndex → InputFrameInfo 快速查找
                var frameByIndex = _frameConfig.Frames.ToDictionary(f => f.FrameIndex);

                // 构建 CanId → 信号解析映射表
                _signalMap = new Dictionary<uint, List<AnalogParseInfo>>();

                // 按 FrameIndex → ByteIdx 排序，多帧场景下卡片按帧分组
                var sorted = _frameConfig.Signals
                    .OrderBy(s => s.FrameIndex)
                    .ThenBy(s => s.ByteIdx)
                    .ToList();

                // 使用独立计数器，跳过无效信号后保持与 Cards 集合索引对齐
                int cardIndex = 0;
                for (int i = 0; i < sorted.Count; i++)
                {
                    var sig = sorted[i];

                    if (!frameByIndex.TryGetValue(sig.FrameIndex, out var frame))
                    {
                        LogWarn($"[{nameof(AnalogDataViewModel)}] 信号 {sig.EnumId} 的 FrameIndex={sig.FrameIndex} " +
                            $"在 Frames 中未找到，已跳过");
                        continue;
                    }

                    var canId = (uint)frame.CanId;
                    if (!_signalMap.ContainsKey(canId))
                    {
                        _signalMap[canId] = new List<AnalogParseInfo>();
                    }

                    _signalMap[canId].Add(new AnalogParseInfo
                    {
                        CardIndex = cardIndex,
                        ByteIdx = sig.ByteIdx,
                    });

                    Cards.Add(new AnalogDataCardModel
                    {
                        Title = sig.EnumId,
                        AdcType = sig.AdcType,
                        CanInfo = $"0x{frame.CanId:X} Byte{sig.ByteIdx}",
                        Description = sig.Description,
                        AdValue = "--",
                        IsRunning = false,
                    });
                    cardIndex++;
                }

                var canIds = string.Join(", ", _signalMap.Keys.Select(id => $"0x{id:X}"));
                LogInfo($"[{nameof(AnalogDataViewModel)}] 成功加载 {Cards.Count} 张模拟量卡片，" +
                    $"监听 {_signalMap.Count} 个 CAN ID: {canIds}");

                // 设置搜索过滤（置于卡片填充之后：避免过滤视图在批量 Add 期间逐项求值）
                _cardsView = CollectionViewSource.GetDefaultView(Cards);
                _cardsView.Filter = FilterBySearchText;
            }
            catch (OperationCanceledException)
            {
                throw; // 取消必须向上传播，不得降级为加载失败（AGENTS §3.4）
            }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw; // 致命异常不吞，交全局防线（AGENTS §5.2）
                LogError(ex, $"[{nameof(AnalogDataViewModel)}] 加载 analog.json 失败");
                _frameConfig = null;
                _signalMap = null;
            }
        }

        /// <summary>
        /// 以外部配置文件重载模拟量配置（右键菜单选定文件后的入口，公开以便测试直接驱动）。
        /// <para>
        /// 守卫壳与 <see cref="OnNavigatedTo"/> 同构：进入激活会话 → 换新取消源（旧源取消释放）
        /// → 经 <see cref="ReloadCoreAsync"/> 加载 → CAS 收尾；重载期间导航离开/销毁即取消在途加载，
        /// 续体不写已失活页面的状态（含卡片与映射表）（AGENTS §3.4 / §11.3）。
        /// </para>
        /// 文件不可用时由加载器回退内嵌资源；重载后搜索过滤仍生效（由核心重建过滤视图）。
        /// </summary>
        /// <param name="filePath">外部配置文件路径（由文件对话框选定）</param>
        /// <exception cref="ArgumentNullException"><paramref name="filePath"/> 为 null 或空白</exception>
        public async Task ReloadConfigurationAsync(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentNullException(nameof(filePath));

            // P0-12：进入激活会话——重载期间导航离开会使本会话失效
            var session = _activationScope.Enter();

            // P1-2：本次重载的取消源（本地持有，供 finally 精确终结）；
            // 与 NavigationAware 的两条路径共用 _loadCts，故换新源时旧源一并取消释放
            var loadCts = new CancellationTokenSource();
            var previousCts = Interlocked.Exchange(ref _loadCts, loadCts);
            if (previousCts != null)
            {
                try { previousCts.Cancel(); } catch (ObjectDisposedException) { } // CTS 已释放（AGENTS §5.2.1-2）
                previousCts.Dispose();
            }

            try
            {
                await ReloadCoreAsync(loadCts.Token, filePath);
            }
            finally
            {
                // 仅当本次取消源仍是当前源时才终结它——若已被离开/销毁路径取消并释放则跳过；
                // 若已被后续导航/重载取代，则由取代方负责（AGENTS §4.2）
                if (ReferenceEquals(Interlocked.CompareExchange(ref _loadCts, null, loadCts), loadCts))
                {
                    loadCts.Dispose();
                }
            }

            // P0-12：会话失效（重载期间已导航离开/销毁）→ 静默退出，不产生任何后续副作用
            if (!session.IsCurrent) return;

            LogInfo($"[{nameof(AnalogDataViewModel)}] 已按外部配置文件重载配置，共 {Cards.Count} 张卡片");
        }

        /// <summary>
        /// 右键菜单命令体：弹出"选择 JSON 配置文件"对话框，选定后以该文件重载配置。
        /// 用户取消选择则不做任何操作（静默返回，不改变当前卡片）。
        /// </summary>
        private async Task LoadExternalConfigAsync()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "JSON 配置文件 (*.json)|*.json|所有文件 (*.*)|*.*",
                Title = "选择模拟量数据配置文件",
                Multiselect = false,
                CheckFileExists = true,
                InitialDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Files"),
            };

            if (dialog.ShowDialog() != true) return; // 用户取消

            await ReloadConfigurationAsync(dialog.FileName);
        }

        /// <summary>命令体异常兜底（<see cref="AsyncCommandGuard"/>）：仅记日志，不弹窗（AGENTS §14.3）</summary>
        private void OnCommandFailure(Exception ex) =>
            LogError(ex, $"[{nameof(AnalogDataViewModel)}] 加载外部配置文件命令执行失败");

        /// <summary>
        /// 按加载结果分级记录日志：外部文件被拒走 Warn、整体失败走 Error、成功记录来源，
        /// 非 UTF-8 内容额外 Warn 告警（避免中文乱码静默出现）。
        /// </summary>
        /// <param name="result">配置加载结果</param>
        private void LogConfigLoadResult(ConfigLoadResult<AnalogFrameConfig> result)
        {
            if (result.Warning != null)
            {
                LogWarn($"[{nameof(AnalogDataViewModel)}] 外部配置文件不可用，已回退内嵌资源 —— {result.Warning}");
            }

            if (!result.Success)
            {
                LogError($"[{nameof(AnalogDataViewModel)}] 未找到可用的 analog.json 配置 —— {result.Error}");
                return;
            }

            LogInfo($"[{nameof(AnalogDataViewModel)}] 使用配置文件: {result.SourceDisplay}");

            if (result.EncodingWarning != null)
            {
                LogWarn($"[{nameof(AnalogDataViewModel)}] {result.EncodingWarning}");
            }
        }

        /// <summary>P0-12：页面激活会话——防止异步初始化期间导航离开后注册观察者到已销毁 VM</summary>
        private readonly ActivationScope _activationScope = new();

        // ── INavigationAware ──

        /// <summary>
        /// 导航到此页面时：异步加载配置，再创建匿名观察者并注册到 CAN 管理器。
        /// 加载期间导航离开/销毁即经 <see cref="_loadCts"/> 取消，续体不写状态（AGENTS §11.3）。
        /// </summary>
        public async void OnNavigatedTo(NavigationContext navigationContext)
        {
            // P0-12：进入激活会话——await 期间导航离开会使本会话失效，
            // 加载完成后的续体经 IsCurrent 校验，杜绝注册到已销毁 VM
            var session = _activationScope.Enter();

            // P1-2：本次导航的加载取消源（本地持有，供 finally 精确终结）；
            // 同一实例可被重复导航复用，故每次进入换新源，旧源一并取消释放
            var loadCts = new CancellationTokenSource();
            var previousCts = Interlocked.Exchange(ref _loadCts, loadCts);
            if (previousCts != null)
            {
                try { previousCts.Cancel(); } catch (ObjectDisposedException) { } // CTS 已释放（AGENTS §5.2.1-2）
                previousCts.Dispose();
            }

            try
            {
                // 先异步加载内嵌配置（不阻塞 UI 线程），加载完成后再注册观察者
                await ReloadCoreAsync(loadCts.Token, null);
            }
            catch (OperationCanceledException)
            {
                // 导航离开/销毁已取消在途加载：取消是生命周期行为而非故障，
                // 静默退出，不让其落到全局异常处理器（AGENTS §3.4 / §11.3）
                LogInfo($"[{nameof(AnalogDataViewModel)}] 配置加载已取消（页面已失活）");
                return;
            }
            finally
            {
                // 仅当本次取消源仍是当前源时才终结它——若已被离开/销毁路径取消并释放则跳过；
                // 若已被后续导航取代，则由取代方负责（AGENTS §4.2）
                if (ReferenceEquals(Interlocked.CompareExchange(ref _loadCts, null, loadCts), loadCts))
                {
                    loadCts.Dispose();
                }
            }

            // P0-12：会话失效（已导航离开/销毁）→ 静默退出，不注册观察者
            if (!session.IsCurrent) return;

            LogInfo($"[{nameof(AnalogDataViewModel)}] OnNavigatedTo — 页面激活，共 {Cards.Count} 张卡片");

            if (_canObserver != null) return;

            if (!_canManager.IsAvailable)
            {
                LogWarn($"[{nameof(AnalogDataViewModel)}] CAN 管理器不可用，跳过观察者注册");
                return;
            }

            if (_signalMap == null || _signalMap.Count == 0)
            {
                LogWarn($"[{nameof(AnalogDataViewModel)}] 信号映射表为空，跳过观察者注册");
                return;
            }

            try
            {
                _canObserver = ObserverExtensions.CreateMessageObserver(
                    id: $"{nameof(AnalogDataViewModel)}_{Guid.NewGuid():N}",
                    onMessageReceived: HandleMessageReceived,
                    onChannelStatus: HandleChannelStatusChanged);

                _canManager.AttachObserver(_canObserver);

                var canIds = string.Join(", ", _signalMap.Keys.Select(id => $"0x{id:X}"));
                LogInfo($"[{nameof(AnalogDataViewModel)}] 已注册 CAN 报文观察者, " +
                    $"监听 CAN ID = {canIds}");
            }
            catch (Exception ex)
            {
                LogError(ex, $"[{nameof(AnalogDataViewModel)}] 注册 CAN 观察者失败");
                _canObserver = null;
            }
        }

        /// <summary>始终允许导航到此页面</summary>
        public bool IsNavigationTarget(NavigationContext navigationContext) => true;

        /// <summary>IRegionMemberLifetime：页面是否持久化缓存</summary>
        public bool KeepAlive => false;

        /// <summary>导航离开时取消在途配置加载、取消注册观察者，熄灭所有信号卡片</summary>
        public void OnNavigatedFrom(NavigationContext navigationContext)
        {
            // P0-12：离开激活会话，使在途初始化会话失效
            _activationScope.Leave();

            // P1-2：取消在途配置加载，使读文件与加载续体立即终止（AGENTS §3.4 / §11.3）
            CancelPendingLoad();

            LogInfo($"[{nameof(AnalogDataViewModel)}] OnNavigatedFrom — 页面失活, 取消 CAN 订阅");
            DetachObserver();

            foreach (var card in Cards)
            {
                card.IsRunning = false;
            }
        }

        // ── IDestructible ──

        public void Destroy()
        {
            // P0-12：销毁同样使在途初始化会话失效
            _activationScope.Leave();

            // P1-2：销毁兜底——OnNavigatedFrom 未触发时同样取消在途加载（AGENTS §11.3）
            CancelPendingLoad();

            LogWarn($"[{nameof(AnalogDataViewModel)}] Destroy — ViewModel 被销毁");
            DetachObserver();

            foreach (var card in Cards)
            {
                card.IsRunning = false;
            }
        }

        // ── CAN 消息处理 ──

        /// <summary>
        /// 收到 CAN 报文回调。
        /// 1. 过滤非 Rx 报文
        /// 2. 按 CanId 查找信号映射表
        /// 3. 读取每路 ADC 的原始字节值作为 AD 值
        /// 4. 收到数据 → IsRunning=true（点亮图标）
        /// </summary>
        private void HandleMessageReceived(object sender, CanMessage message)
        {
            if (message.Direction != CanDirectionType.Rx) return;

            var map = _signalMap;
            if (map == null) return;
            if (!map.TryGetValue(message.Id, out var signals)) return;

            // 在接收线程上收集 AD 值（int 原始值 + string 显示值）
            var adUpdates = new (int cardIndex, int rawValue, string adValue)[signals.Count];
            for (int i = 0; i < signals.Count; i++)
            {
                var info = signals[i];
                if (message.DataLength > info.ByteIdx)
                {
                    int raw = message.Data.Span[info.ByteIdx];
                    adUpdates[i] = (info.CardIndex, raw, raw.ToString());
                }
                else
                {
                    adUpdates[i] = (info.CardIndex, -1, "--");
                }
            }

            // 切回 UI 线程更新卡片 + 检测位变化触发圆环动画
            // 经 UiDispatcher 统一封送（AGENTS 3.3），优先级与原 Dispatcher.BeginInvoke 默认值一致（Normal）
            UiDispatcher.TryBeginInvoke(() =>
            {
                foreach (var (idx, rawVal, adVal) in adUpdates)
                {
                    if (idx < Cards.Count)
                    {
                        var card = Cards[idx];
                        card.AdValue = adVal;
                        card.IsRunning = true;

                        // 检测 AD 值位变化，触发圆环动画
                        if (rawVal >= 0)
                        {
                            TriggerRingAnimationIfNeeded(card, rawVal);
                        }
                    }
                }
            }, DispatcherPriority.Normal);
        }

        /// <summary>通道连接状态变化回调</summary>
        private void HandleChannelStatusChanged(object sender, ChannelStatusInfo status)
        {
            if (!status.IsConnected)
            {
                LogWarn($"[{nameof(AnalogDataViewModel)}] CAN 通道已断开, 通道 {status.ChannelNumber}, 熄灭所有信号");
                UiDispatcher.TryBeginInvoke(() =>
                {
                    foreach (var card in Cards)
                    {
                        card.AdValue = "--";
                        card.IsRunning = false;
                        card.PreviousAdValue = -1; // 重置，下次收到报文时不触发动画
                        card.RingOpacity = 0;
                    }
                }, DispatcherPriority.Normal);
            }
            else
            {
                var connected = _canManager.GetConnectedChannel();
                LogInfo($"[{nameof(AnalogDataViewModel)}] CAN 通道 {status.ChannelNumber} 已连接, " +
                    $"当前活跃通道: {connected}");
            }
        }

        // ── 私有辅助 ──

        /// <summary>
        /// 取消并释放在途配置加载（导航离开/销毁时调用，幂等）。
        /// 先换出 <see cref="_loadCts"/> 再取消，避免与加载续体的 finally 重复释放。
        /// </summary>
        private void CancelPendingLoad()
        {
            var cts = Interlocked.Exchange(ref _loadCts, null);
            if (cts == null) return;

            try { cts.Cancel(); } catch (ObjectDisposedException) { } // CTS 已被并发释放（AGENTS §5.2.1-2）
            cts.Dispose();
        }

        private void DetachObserver()
        {
            if (_canObserver == null) return;
            try
            {
                _canManager.DetachObserver(_canObserver);
                _canObserver = null;
                LogInfo($"[{nameof(AnalogDataViewModel)}] 已注销 CAN 报文观察者");
            }
            catch (Exception ex)
            {
                LogError(ex, $"[{nameof(AnalogDataViewModel)}] 注销 CAN 观察者失败");
            }
        }

        // ── 圆环动画 ──

        /// <summary>
        /// 百位/十位/个位变化对应的圆环颜色。
        /// 索引 0=百位(红) / 1=十位(橙) / 2=个位(绿)
        /// </summary>
        private static readonly System.Windows.Media.Color[] s_digitColors =
        {
            System.Windows.Media.Color.FromRgb(0xE5, 0x39, 0x35), // 百位=红
            System.Windows.Media.Color.FromRgb(0xFB, 0x8C, 0x00), // 十位=橙
            System.Windows.Media.Color.FromRgb(0x43, 0xA0, 0x47), // 个位=绿
        };

        /// <summary>
        /// 检测 AD 值的百位/十位/个位变化，触发对应颜色的圆环动画。
        /// 优先级：百位 > 十位 > 个位（高优先级的变化决定圆环颜色）。
        /// </summary>
        private void TriggerRingAnimationIfNeeded(AnalogDataCardModel card, int newAdValue)
        {
            if (card.IsRingAnimating) return; // 动画进行中，跳过

            int oldAdValue = card.PreviousAdValue;
            card.PreviousAdValue = newAdValue;

            // 首次收到数据，不触发动画
            if (oldAdValue < 0) return;

            // 值未变化
            if (oldAdValue == newAdValue) return;

            // 拆分各位数字
            int oldH = oldAdValue / 100, oldT = (oldAdValue / 10) % 10, oldU = oldAdValue % 10;
            int newH = newAdValue / 100, newT = (newAdValue / 10) % 10, newU = newAdValue % 10;

            int colorIndex;
            if (newH != oldH) colorIndex = 0;       // 百位变化 → 红
            else if (newT != oldT) colorIndex = 1;  // 十位变化 → 橙
            else if (newU != oldU) colorIndex = 2;  // 个位变化 → 绿
            else return;

            var color = s_digitColors[colorIndex];
            card.RingColor = new SolidColorBrush(color);
            _ = AnimateRingAsync(card);
        }

        /// <summary>
        /// 圆环动画：从空到满绘制一圈，同时淡出消失。
        /// 动画总时长 600ms，分 30 帧逐帧更新。
        /// 调用方为 fire-and-forget（<c>_ = AnimateRingAsync(card)</c>），
        /// 故方法内异常必须自行分级：致命异常向上抛出，其余记录 Debug 后自吞，
        /// 避免应用退出/页面失活时成为 UnobservedTaskException。
        /// </summary>
        private async Task AnimateRingAsync(AnalogDataCardModel card)
        {
            try
            {
                card.IsRingAnimating = true;
                double circumference = AnalogDataCardModel.RingCircumference;

                // 初始状态：不透明 + 空环
                card.RingOpacity = 1.0;
                card.RingDashOffset = circumference;

                const int steps = 30;
                const int durationMs = 600;
                int stepMs = durationMs / steps;

                for (int i = 1; i <= steps; i++)
                {
                    double progress = (double)i / steps;

                    // 圆环从空到满绘制
                    card.RingDashOffset = circumference * (1.0 - progress);

                    // 后半段淡出
                    if (progress > 0.5)
                        card.RingOpacity = 1.0 - ((progress - 0.5) * 2.0);

                    await Task.Delay(stepMs);
                }

                // 动画结束：完全透明
                card.RingOpacity = 0;
                card.IsRingAnimating = false;
            }
            catch (OperationCanceledException) { /* 应用退出或页面失活，正常退出 */ }
            catch (ObjectDisposedException) { /* card 已被清理，正常退出 */ }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw; // 致命异常不吞（AGENTS 5.2）
                LogDebug($"[{nameof(AnalogDataViewModel)}] 圆环动画异常中断: {ex.Message}");
            }
            finally
            {
                // 复位动画标志：IsRingAnimating 为字段，置位不会抛异常，无需再包 try-catch（AGENTS 5.2 禁止裸 catch）
                card.IsRingAnimating = false;
            }
        }

        // ── 搜索过滤 ──

        /// <summary>
        /// 按 EnumId（Title）模糊匹配过滤。
        /// 不区分大小写，空搜索文本时显示全部。
        /// </summary>
        private bool FilterBySearchText(object item)
        {
            if (string.IsNullOrWhiteSpace(SearchText)) return true;
            if (item is not AnalogDataCardModel card) return false;

            return card.Title.Contains(SearchText, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>单个模拟量信号的解析元信息</summary>
        private struct AnalogParseInfo
        {
            public int CardIndex;
            public int ByteIdx;
        }
    }
}
