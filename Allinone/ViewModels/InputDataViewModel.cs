using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
using Allinone.Models.Input;

namespace Allinone.ViewModels
{
    /// <summary>
    /// 实时输入数据页面 ViewModel。
    /// 每次导航到 InputDataView 时创建新实例（Transient），离开时销毁。
    ///
    /// 工作流程：
    ///   1. OnNavigatedTo 时经 IJsonConfigLoader 加载内嵌资源 Files.input.json（默认来源），
    ///      按 FrameIndex 建立 CanId → 信号解析映射表；页面右键菜单可手动选择外部 JSON 文件重载
    ///   2. 配置加载完成后通过 ObserverExtensions.CreateMessageObserver 创建匿名观察者，
    ///      注册到 ICanServiceManager
    ///   3. 收到匹配 CanId 的 Rx 报文后，按 ByteIdx/BitOffset 解析各位状态
    ///   4. 位=1 点亮卡片状态图标，位=0 熄灭
    ///   5. OnNavigatedFrom 时取消在途配置加载 + 取消注册观察者 + 熄灭所有信号卡片
    ///   6. Destroy 时释放资源（兜底）
    ///
    /// 异步守卫（AGENTS §3.4 / §11.3）：配置加载受 <see cref="_loadCts"/> 与
    /// <see cref="_activationScope"/> 双重约束——导航离开/销毁即取消在途加载，
    /// 加载续体随即以取消结束，不写已失活页面状态、不注册观察者。
    /// </summary>
    public class InputDataViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime
    {
        private readonly ILogService _log;
        private readonly ICanServiceManager _canManager;
        private readonly IJsonConfigLoader _configLoader;

        /// <summary>内嵌配置资源逻辑名（随产物分发的默认配置）</summary>
        private const string EmbeddedConfigResource = "Files.input.json";

        /// <summary>
        /// CAN 驱动匿名观察者（标准模式，参照 CAN_ARCHITECTURE_ANALYSIS.md §10.2）。
        /// </summary>
        private ICanMessageObserver? _canObserver;

        private void LogDebug(string message) => _log.Debug(message);
        private void LogInfo(string message) => _log.Info(message);
        private void LogWarn(string message) => _log.Warn(message);
        private void LogError(string message) => _log.Error(message);
        private void LogError(Exception ex, string message) => _log.Error(ex, message);

        /// <summary>
        /// CanId → 该帧的解析状态（信号元信息 + 预分配位状态缓冲）。
        /// 随每次配置加载整体重建：重新导航后旧缓冲不再被引用，在途的陈旧刷新读不到旧数据而自然丢弃。
        /// </summary>
        private Dictionary<uint, FrameParseState>? _signalMap;

        /// <summary>
        /// UI 刷新是否已在 Dispatcher 队列中等待（0=无，1=有）。
        /// 接收线程经 <see cref="RequestFlush"/> 抢占置位，UI 线程在 <see cref="FlushPendingStates"/> 起始复位，
        /// 使同一 Dispatcher 周期内到达的多帧合并为一次刷新（AGENTS §3.3）。
        /// </summary>
        private int _flushScheduled;

        /// <summary>瀑布流卡片集合（DataTemplate 中 WrapPanel 自适应列数）</summary>
        public ObservableCollection<InputDataCardModel> Cards { get; } = new();

        private int _totalCardCount;
        private int _litCardCount;

        /// <summary>卡片总数（配置加载/重载后回填；供视图右下角悬浮统计徽标显示）</summary>
        public int TotalCardCount
        {
            get => _totalCardCount;
            private set => SetProperty(ref _totalCardCount, value);
        }

        /// <summary>
        /// 当前点亮的卡片数（位=1 的卡片；供视图右下角悬浮统计徽标显示）。
        /// 由 <see cref="SetCardRunning"/> 与 <see cref="ClearAllRunning"/> 增量维护，
        /// 不在刷新时为统计而全量扫描卡片集合（AGENTS §9.1）。
        /// </summary>
        public int LitCardCount
        {
            get => _litCardCount;
            private set => SetProperty(ref _litCardCount, value);
        }

        /// <summary>右键菜单命令：选择外部 JSON 配置文件并重载（默认来源仍为内嵌资源）</summary>
        public DelegateCommand LoadExternalConfigCommand { get; }

        /// <summary>P0-12：页面激活会话——防止异步初始化期间导航离开后注册观察者到已销毁 VM</summary>
        private readonly ActivationScope _activationScope = new();

        /// <summary>
        /// 在途配置加载的取消源（P1-2）。
        /// 每次导航进入重建；导航离开/销毁时经 <see cref="CancelPendingLoad"/> 取消并释放，
        /// 使读文件与加载续体立即终止，不写已失活页面的状态（AGENTS §3.4 / §11.3）。
        /// </summary>
        private CancellationTokenSource? _loadCts;

        public InputDataViewModel(ILogService log, ICanServiceManager canManager, IJsonConfigLoader configLoader)
        {
            // 构造函数参数非空校验（AGENTS 2.4）
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _canManager = canManager ?? throw new ArgumentNullException(nameof(canManager));
            _configLoader = configLoader ?? throw new ArgumentNullException(nameof(configLoader));
            LoadExternalConfigCommand = new DelegateCommand(
                async () => await AsyncCommandGuard.AsyncRun(AsyncLoadExternalConfig, OnCommandFailure));
            LogDebug($"[{nameof(InputDataViewModel)}] 构造函数");
            // 配置加载延迟到 OnNavigatedTo（异步读文件，避免阻塞 UI 线程）
        }

        // ── 配置加载 ──

        /// <summary>
        /// 配置加载/重载共享核心：重置卡片与映射表，按来源加载并重建 CanId → 信号解析映射表。
        /// <para>来源由 <paramref name="filePath"/> 决定：null 走内嵌资源（页面默认来源），
        /// 非 null 走右键菜单选定的外部文件（不可用时由加载器回退内嵌资源）。</para>
        /// <see cref="OnNavigatedTo"/> 与 <see cref="AsyncReloadConfiguration"/> 均只经此核心，
        /// 保证两条入口的重置、加载与重建逻辑完全一致。
        /// </summary>
        /// <param name="cancellationToken">取消令牌；导航离开/销毁或重载被取代时取消（AGENTS §11.3）</param>
        /// <param name="filePath">外部配置文件路径；null 表示使用内嵌资源</param>
        /// <exception cref="OperationCanceledException">调用方已取消加载——向上传播，
        /// 由调用方的异步边界统一处理（AGENTS §3.4）</exception>
        private async Task AsyncReloadCore(CancellationToken cancellationToken, string? filePath)
        {
            // 每次加载前重置：IsNavigationTarget 恒为 true 时同一实例可被重复导航复用，
            // 若按追加语义写入，Cards 会翻倍且 CardIndex 与 Cards 索引错位
            Cards.Clear();
            _signalMap = null;

            // 统计随卡片集合重置：总数在重建完成后回填，点亮数必然归零
            TotalCardCount = 0;
            LitCardCount = 0;

            try
            {
                // P1-1：读文件与解析整条链路纳入 try——非致命异常在此收敛为"加载失败"，
                // 不使其逃出 async void OnNavigatedTo 落到全局异常处理器
                var result = filePath == null
                    ? await _configLoader.AsyncLoad<InputFrameConfig>(EmbeddedConfigResource, cancellationToken)
                    : await _configLoader.AsyncLoadFromFile<InputFrameConfig>(
                        filePath, EmbeddedConfigResource, cancellationToken);
                LogConfigLoadResult(result);

                if (!result.Success || result.Value == null) return;

                // P1-2（AGENTS §11.3）：读文件可能在取消生效前已完成，此处再校验一次，
                // 确保已失活页面不写入任何卡片状态
                cancellationToken.ThrowIfCancellationRequested();

                // 仅本次加载使用：反序列化结果作为局部变量，函数返回后即失去引用，
                // 不在页面存续期持有整份配置（大配置内存不常驻）
                var frameConfig = result.Value;

                if (frameConfig.Signals == null || frameConfig.Signals.Count == 0)
                {
                    LogWarn($"[{nameof(InputDataViewModel)}] input.json 中没有有效信号配置");
                    return;
                }

                if (frameConfig.Frames == null || frameConfig.Frames.Count == 0)
                {
                    LogWarn($"[{nameof(InputDataViewModel)}] input.json 中没有有效的帧配置");
                    return;
                }

                // 建立 FrameIndex → InputFrameInfo 快速查找
                var frameByIndex = frameConfig.Frames.ToDictionary(f => f.FrameIndex);

                // 按 CanId 收集信号解析元信息（先用 List 累积，遍历结束后落成定长数组 + 位状态缓冲）
                var signalsByCanId = new Dictionary<uint, List<SignalParseInfo>>();

                // 按 FrameIndex → ByteIdx → BitOffset 排序，确保多帧场景下卡片按帧分组
                var sorted = frameConfig.Signals
                    .OrderBy(s => s.FrameIndex)
                    .ThenBy(s => s.ByteIdx)
                    .ThenBy(s => s.BitOffset)
                    .ToList();

                // 使用独立计数器，跳过无效信号后保持与 Cards 集合索引对齐
                int cardIndex = 0;
                for (int i = 0; i < sorted.Count; i++)
                {
                    var sig = sorted[i];

                    if (!frameByIndex.TryGetValue(sig.FrameIndex, out var frame))
                    {
                        LogWarn($"[{nameof(InputDataViewModel)}] 信号 {sig.EnumId} 的 FrameIndex={sig.FrameIndex} " +
                            $"在 Frames 中未找到，已跳过");
                        continue;
                    }

                    var canId = (uint)frame.CanId;
                    if (!signalsByCanId.TryGetValue(canId, out var frameSignals))
                    {
                        frameSignals = new List<SignalParseInfo>();
                        signalsByCanId[canId] = frameSignals;
                    }

                    frameSignals.Add(new SignalParseInfo
                    {
                        CardIndex = cardIndex,
                        ByteIdx = sig.ByteIdx,
                        BitOffset = sig.BitOffset,
                    });

                    Cards.Add(new InputDataCardModel
                    {
                        EnumId = sig.EnumId,
                        CanInfo = $"0x{frame.CanId:X} Byte{sig.ByteIdx}.{sig.BitOffset}",
                        Description = sig.Description,
                        IsRunning = false,
                    });
                    cardIndex++;
                }

                // 落成定长数组 + 预分配位状态缓冲，使报文回调路径全程零分配（AGENTS §9.1）
                var signalMap = new Dictionary<uint, FrameParseState>(signalsByCanId.Count);
                foreach (var pair in signalsByCanId)
                {
                    signalMap[pair.Key] = new FrameParseState
                    {
                        Signals = pair.Value.ToArray(),
                        PendingHigh = new bool[pair.Value.Count],
                    };
                }
                _signalMap = signalMap;
                TotalCardCount = Cards.Count;

                var canIds = string.Join(", ", signalMap.Keys.Select(id => $"0x{id:X}"));
                LogInfo($"[{nameof(InputDataViewModel)}] 成功加载 {Cards.Count} 张信号卡片，" +
                    $"监听 {signalMap.Count} 个 CAN ID: {canIds}");
            }
            catch (OperationCanceledException)
            {
                throw; // 取消必须向上传播，不得降级为加载失败（AGENTS §3.4）
            }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw; // 致命异常不吞，交全局防线（AGENTS §5.2）
                LogError(ex, $"[{nameof(InputDataViewModel)}] 加载 input.json 失败");
                _signalMap = null;
            }
        }

        /// <summary>
        /// 以外部配置文件重载信号配置（右键菜单选定文件后的入口，公开以便测试直接驱动）。
        /// <para>
        /// 守卫壳与 <see cref="OnNavigatedTo"/> 同构：进入激活会话 → 换新取消源（旧源取消释放）
        /// → 经 <see cref="AsyncReloadCore"/> 加载 → CAS 收尾；重载期间导航离开/销毁即取消在途加载，
        /// 续体不写已失活页面的状态（AGENTS §3.4 / §11.3）。
        /// </para>
        /// 文件不可用时由加载器回退内嵌资源，语义与默认加载一致。
        /// </summary>
        /// <param name="filePath">外部配置文件路径（由文件对话框选定）</param>
        /// <exception cref="ArgumentNullException"><paramref name="filePath"/> 为 null 或空白</exception>
        public async Task AsyncReloadConfiguration(string filePath)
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
                await AsyncReloadCore(loadCts.Token, filePath);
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

            LogInfo($"[{nameof(InputDataViewModel)}] 已按外部配置文件重载配置，共 {Cards.Count} 张卡片");
        }

        /// <summary>
        /// 右键菜单命令体：弹出"选择 JSON 配置文件"对话框，选定后以该文件重载配置。
        /// 用户取消选择则不做任何操作（静默返回，不改变当前卡片）。
        /// </summary>
        private async Task AsyncLoadExternalConfig()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "JSON 配置文件 (*.json)|*.json|所有文件 (*.*)|*.*",
                Title = "选择输入数据配置文件",
                Multiselect = false,
                CheckFileExists = true,
                InitialDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Files"),
            };

            if (dialog.ShowDialog() != true) return; // 用户取消

            await AsyncReloadConfiguration(dialog.FileName);
        }

        /// <summary>命令体异常兜底（<see cref="AsyncCommandGuard"/>）：仅记日志，不弹窗（AGENTS §14.3）</summary>
        private void OnCommandFailure(Exception ex) =>
            LogError(ex, $"[{nameof(InputDataViewModel)}] 加载外部配置文件命令执行失败");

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
                await AsyncReloadCore(loadCts.Token, null);
            }
            catch (OperationCanceledException)
            {
                // 导航离开/销毁已取消在途加载：取消是生命周期行为而非故障，
                // 静默退出，不让其落到全局异常处理器（AGENTS §3.4 / §11.3）
                LogInfo($"[{nameof(InputDataViewModel)}] 配置加载已取消（页面已失活）");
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

            LogInfo($"[{nameof(InputDataViewModel)}] OnNavigatedTo — 页面激活，共 {Cards.Count} 张卡片");

            if (_canObserver != null) return;

            if (!_canManager.IsAvailable)
            {
                LogWarn($"[{nameof(InputDataViewModel)}] CAN 管理器不可用，跳过观察者注册");
                return;
            }

            if (_signalMap == null || _signalMap.Count == 0)
            {
                LogWarn($"[{nameof(InputDataViewModel)}] 信号映射表为空，跳过观察者注册");
                return;
            }

            try
            {
                // 标准方式：通过 ObserverExtensions.CreateMessageObserver 创建匿名观察者
                _canObserver = ObserverExtensions.CreateMessageObserver(
                    id: $"{nameof(InputDataViewModel)}_{Guid.NewGuid():N}",
                    onMessageReceived: HandleMessageReceived,
                    onChannelStatus: HandleChannelStatusChanged);

                _canManager.AttachObserver(_canObserver);

                var canIds = string.Join(", ", _signalMap.Keys.Select(id => $"0x{id:X}"));
                LogInfo($"[{nameof(InputDataViewModel)}] 已注册 CAN 报文观察者, " +
                    $"监听 CAN ID = {canIds}");
            }
            catch (Exception ex)
            {
                LogError(ex, $"[{nameof(InputDataViewModel)}] 注册 CAN 观察者失败");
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

            LogInfo($"[{nameof(InputDataViewModel)}] OnNavigatedFrom — 页面失活, 取消 CAN 订阅");
            DetachObserver();

            // 置空映射表：使已入队但尚未执行的刷新回调失效，避免其在熄灭卡片后重新点亮
            _signalMap = null;

            ClearAllRunning();
        }

        // ── IDestructible ──

        /// <summary>ViewModel 被销毁时取消注册（兜底安全网）</summary>
        public void Destroy()
        {
            // P0-12：销毁同样使在途初始化会话失效
            _activationScope.Leave();

            // P1-2：销毁兜底——OnNavigatedFrom 未触发时同样取消在途加载（AGENTS §11.3）
            CancelPendingLoad();

            LogWarn($"[{nameof(InputDataViewModel)}] Destroy — ViewModel 被销毁");
            DetachObserver();

            // 置空映射表：同 OnNavigatedFrom，阻断在途刷新回调写已熄灭的卡片
            _signalMap = null;

            ClearAllRunning();
        }

        // ── 卡片点亮统计（视图右下角悬浮统计徽标的数据源） ──

        /// <summary>
        /// IsRunning 的唯一变更入口（新建卡片的初始赋值除外）：仅状态真变化时写卡片并同步点亮计数。
        /// 集中写入口有两个目的：① 计数正确性——同一帧重复上报同一状态不会重复计数；
        /// ② 性能——<see cref="FlushPendingStates"/> 保持 O(变化信号数)，无需为统计全量扫描卡片集合。
        /// </summary>
        private void SetCardRunning(InputDataCardModel card, bool value)
        {
            if (card.IsRunning == value) return;

            card.IsRunning = value;
            LitCardCount += value ? 1 : -1;
        }

        /// <summary>
        /// 熄灭全部卡片（导航离开/销毁/通道断开）：计数器一次性归零。
        /// 此处不复用 <see cref="SetCardRunning"/>——批量清空的增量总和恒为 -LitCardCount，
        /// 逐张计算只是让 O(n) 的遍历再多做一遍无效通知。
        /// </summary>
        private void ClearAllRunning()
        {
            foreach (var card in Cards)
            {
                card.IsRunning = false;
            }

            LitCardCount = 0;
        }

        // ── CAN 消息处理（标准模式回调） ──

        /// <summary>
        /// 收到 CAN 报文回调。
        /// 1. 过滤非 Rx 报文
        /// 2. 按 CanId 查找所属帧的解析状态
        /// 3. 在接收线程完成位运算，写入该帧预分配的位状态缓冲（零堆分配）
        /// 4. 位状态确有变化时请求一次合并的 UI 刷新；
        ///    位=1 → IsRunning=true（点亮），位=0 → IsRunning=false（熄灭）
        /// </summary>
        private void HandleMessageReceived(object sender, CanMessage message)
        {
            if (message.Direction != CanDirectionType.Rx) return;

            var map = _signalMap;
            if (map == null) return;
            if (!map.TryGetValue(message.Id, out var frameState)) return;

            var signals = frameState.Signals;
            var pending = frameState.PendingHigh;
            bool changed = false;
            for (int i = 0; i < signals.Length; i++)
            {
                var info = signals[i];
                bool high = message.DataLength > info.ByteIdx
                    && ((message.Data.Span[info.ByteIdx] >> info.BitOffset) & 0x01) == 1;

                if (pending[i] != high)
                {
                    pending[i] = high;
                    changed = true;
                }
            }

            // 位状态未变化（周期性上报的稳定帧）不产生任何 UI 工作
            if (!changed) return;

            frameState.HasPending = true;
            RequestFlush();
        }

        /// <summary>
        /// 请求一次 UI 刷新。已有待处理刷新时直接返回——把同一 Dispatcher 周期内到达的多帧
        /// 合并为一次刷新，避免每报文一次投递导致 UI 队列积压（AGENTS §3.3 / §9.2）。
        /// </summary>
        private void RequestFlush()
        {
            // 抢占置位：仅第一个报文真正入队，其余合并到同一次刷新
            if (Interlocked.Exchange(ref _flushScheduled, 1) != 0) return;

            // 调度失败（应用已关闭/Dispatcher 已停止）时复位标志，避免后续刷新被永久抑制
            if (!UiDispatcher.TryBeginInvoke(FlushPendingStates, DispatcherPriority.Normal))
            {
                Interlocked.Exchange(ref _flushScheduled, 0);
            }
        }

        /// <summary>
        /// UI 线程刷新：把各帧位状态缓冲中的值应用到对应卡片。
        /// 只遍历有待处理变化的帧（O(变化信号数)）；缓冲随 <see cref="_signalMap"/> 整体重建，
        /// 因此导航离开后被置空的映射表会让在途的陈旧刷新自然失效，不会写错卡片。
        /// </summary>
        private void FlushPendingStates()
        {
            // 先复位标志再处理：处理期间新到的报文会重新入队，刷新不会被丢失
            Interlocked.Exchange(ref _flushScheduled, 0);

            var map = _signalMap;
            if (map == null) return;

            var cards = Cards;
            foreach (var frameState in map.Values)
            {
                if (!frameState.HasPending) continue;
                frameState.HasPending = false;

                var signals = frameState.Signals;
                var pending = frameState.PendingHigh;
                for (int i = 0; i < signals.Length; i++)
                {
                    int cardIndex = signals[i].CardIndex;
                    if (cardIndex < cards.Count)
                    {
                        SetCardRunning(cards[cardIndex], pending[i]);
                    }
                }
            }
        }

        /// <summary>
        /// 通道连接状态变化回调。
        /// 断开时除熄灭卡片外，还必须同步重置各帧的解析基线（见下方注释）——
        /// 该回调与报文回调同处派发线程，故复位写操作不与报文解析交错。
        /// </summary>
        private void HandleChannelStatusChanged(object sender, ChannelStatusInfo status)
        {
            if (!status.IsConnected)
            {
                LogWarn($"[{nameof(InputDataViewModel)}] CAN 通道已断开, 通道 {status.ChannelNumber}, 熄灭所有信号");

                // 断开即重置解析基线：若只熄灭卡片而保留位基线，重连后 ECU 仍上报"断链前为 1"的位时，
                // HandleMessageReceived 会因位未变化走 changed=false 短路，卡片将保持熄灭，
                // 直到该位再次发生 0→1 翻转——视觉状态与真实信号长期不一致
                var map = _signalMap;
                if (map != null)
                {
                    foreach (var frameState in map.Values)
                    {
                        Array.Clear(frameState.PendingHigh, 0, frameState.PendingHigh.Length);
                        frameState.HasPending = false;
                    }
                }

                UiDispatcher.TryBeginInvoke(ClearAllRunning, DispatcherPriority.Normal);
            }
            else
            {
                var connected = _canManager.GetConnectedChannel();
                LogInfo($"[{nameof(InputDataViewModel)}] CAN 通道 {status.ChannelNumber} 已连接, " +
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
                LogInfo($"[{nameof(InputDataViewModel)}] 已注销 CAN 报文观察者");
            }
            catch (Exception ex)
            {
                LogError(ex, $"[{nameof(InputDataViewModel)}] 注销 CAN 观察者失败");
            }
        }

        /// <summary>单个信号的解析元信息</summary>
        private struct SignalParseInfo
        {
            public int CardIndex;
            public int ByteIdx;
            public int BitOffset;
        }

        /// <summary>
        /// 单帧的解析状态：只读信号元信息 + 可复用的位状态缓冲。
        /// 缓冲随映射表整体重建，故报文回调路径写入时零堆分配（AGENTS §9.1）。
        /// </summary>
        private sealed class FrameParseState
        {
            /// <summary>该帧内各信号的解析元信息（加载期构建，之后只读）</summary>
            public SignalParseInfo[] Signals { get; init; } = Array.Empty<SignalParseInfo>();

            /// <summary>
            /// 预分配的位状态缓冲，与 <see cref="Signals"/> 同索引对齐。
            /// 接收线程写入、UI 线程读取：元素为单字节 bool，读写原子，无需加锁。
            /// </summary>
            public bool[] PendingHigh { get; init; } = Array.Empty<bool>();

            /// <summary>是否存在尚未刷到 UI 的位状态变化（接收线程置位，UI 线程清除）</summary>
            public bool HasPending { get; set; }
        }

        /// <summary>
        /// 按加载结果分级记录日志：外部文件被拒走 Warn、整体失败走 Error、成功记录来源，
        /// 非 UTF-8 内容额外 Warn 告警（避免中文乱码静默出现）。
        /// </summary>
        /// <param name="result">配置加载结果</param>
        private void LogConfigLoadResult(ConfigLoadResult<InputFrameConfig> result)
        {
            if (result.Warning != null)
            {
                LogWarn($"[{nameof(InputDataViewModel)}] 外部配置文件不可用，已回退内嵌资源 —— {result.Warning}");
            }

            if (!result.Success)
            {
                LogError($"[{nameof(InputDataViewModel)}] 未找到可用的 input.json 配置 —— {result.Error}");
                return;
            }

            LogInfo($"[{nameof(InputDataViewModel)}] 使用配置文件: {result.SourceDisplay}");

            if (result.EncodingWarning != null)
            {
                LogWarn($"[{nameof(InputDataViewModel)}] {result.EncodingWarning}");
            }
        }
    }
}
