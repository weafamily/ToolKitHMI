using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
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
using Allinone.Models.Output;

namespace Allinone.ViewModels
{
    /// <summary>
    /// 实时输出数据页面 ViewModel。
    /// 非持久化页面：切换视图时销毁，重新进入时重新加载配置。
    ///
    /// 工作流程：
    ///   1. OnNavigatedTo 时经 IJsonConfigLoader 加载内嵌资源 Files.output.json（默认来源），
    ///      按 FrameIndex 建立 CanId → 信号解析映射表
    ///      （使用监控帧 Frames + 信号的 MonitorByteIdx/MonitorBitOffset）；
    ///      页面右键菜单可手动选择外部 JSON 文件重载
    ///   2. 配置加载完成后注册 CAN 观察者，监听监控帧 CanId
    ///   3. 收到匹配 CanId 的 Rx 报文后，按 MonitorByteIdx/MonitorBitOffset 解析各位状态
    ///   4. 位=1 点亮卡片状态图标，位=0 熄灭
    ///   5. 用户点击卡片 → 切换 IsSelected → 构造测试帧 Tx 报文发送
    ///      DIG: 按位 置1/置0；PWM: 按字节 0xFF/0x00
    ///   6. OnNavigatedFrom 时取消在途配置加载 + 取消注册观察者 + 熄灭所有信号卡片
    ///   7. Destroy 时释放资源（兜底）
    ///
    /// 异步守卫（AGENTS §3.4 / §11.3）：配置加载受 <see cref="_loadCts"/> 与
    /// <see cref="_activationScope"/> 双重约束——导航离开/销毁即取消在途加载，
    /// 加载续体随即以取消结束，不写已失活页面状态（含卡片/测试帧映射表）、不注册观察者。
    /// </summary>
    public class OutputDataViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime
    {
        private readonly ILogService _log;
        private readonly ICanServiceManager _canManager;
        private readonly IJsonConfigLoader _configLoader;

        /// <summary>内嵌配置资源逻辑名（随产物分发的默认配置）</summary>
        private const string EmbeddedConfigResource = "Files.output.json";

        private OutputFrameConfig? _frameConfig;

        /// <summary>CAN 驱动匿名观察者</summary>
        private ICanMessageObserver? _canObserver;

        /// <summary>
        /// 通道已断开标志：通道断开回调在后台线程先置位再排队清空卡片；
        /// 与清空同为 Normal 优先级、但排在清空之后执行的迟到帧回调据此放弃写入，
        /// 避免断连后运行中计数被旧帧重新点亮（断连后不再有新帧自愈）。
        /// </summary>
        private volatile bool _channelDisconnected;

        private void LogDebug(string message) => _log.Debug(message);
        private void LogInfo(string message) => _log.Info(message);
        private void LogWarn(string message) => _log.Warn(message);
        private void LogError(string message) => _log.Error(message);
        private void LogError(Exception ex, string message) => _log.Error(ex, message);

        /// <summary>
        /// P2-11：当前时间戳（微秒，频率无关）。
        /// 原 `Stopwatch.GetTimestamp() / 10` 假定 QPC 频率恒为 10MHz——
        /// 非 10MHz 平台（Stopwatch.Frequency ≠ 10_000_000）时间戳失真；
        /// 按实际频率换算：tick × 1e6 / Frequency = 微秒。
        /// </summary>
        private static long NowTimestampUs() =>
            (long)(Stopwatch.GetTimestamp() * 1_000_000.0 / Stopwatch.Frequency);

        /// <summary>CanId → 信号解析映射表（监控帧）</summary>
        private Dictionary<uint, List<SignalParseInfo>>? _signalMap;

        /// <summary>TestFrameIndex → (CanId, IsCanFd, DataLength) 查找表</summary>
        private Dictionary<int, (uint CanId, bool IsCanFd, int DataLength)>? _testFrameMap;

        /// <summary>
        /// TestCanId → 当前数据缓存。
        /// 同一 CanId 下多个卡片共享一帧数据，点击某卡片只修改其绑定的 Byte/Bit，
        /// 保留其它卡片已设置的位状态，避免相互覆盖。
        /// </summary>
        private readonly Dictionary<uint, byte[]> _testFrameDataMap = new();

        // P1-6 ③：卡片操作代际——连点竞态守卫。
        // 每次点击取新代际；仅"最新代际"的发送失败允许回滚（旧 in-flight 失败不得覆盖新状态）。
        // ConcurrentDictionary：点击（UI 线程写）与回滚判定（后台线程读）并发安全。
        private readonly System.Collections.Concurrent.ConcurrentDictionary<OutputDataCardModel, int> _cardGeneration = new();
        private int _nextGeneration;

        /// <summary>瀑布流卡片集合</summary>
        public ObservableCollection<OutputDataCardModel> Cards { get; } = new();

        private int _totalCardCount;
        private int _runningCardCount;

        /// <summary>卡片总数（配置加载/重载后回填；供视图右下角悬浮统计徽标显示）</summary>
        public int TotalCardCount
        {
            get => _totalCardCount;
            private set => SetProperty(ref _totalCardCount, value);
        }

        /// <summary>
        /// 当前运行中的卡片数（IsRunning=true，即监控帧 Rx 反馈"ECU 输出中"；供视图右下角悬浮统计徽标显示）。
        /// 由 <see cref="SetCardRunning"/> 与 <see cref="ClearAllRunning"/> 增量维护，
        /// 不在刷新时为统计而全量扫描卡片集合（AGENTS §9.1）。
        /// </summary>
        public int RunningCardCount
        {
            get => _runningCardCount;
            private set => SetProperty(ref _runningCardCount, value);
        }

        /// <summary>卡片点击命令（切换 ON/OFF 并发送测试帧）</summary>
        public DelegateCommand<OutputDataCardModel> CardClickCommand { get; }

        /// <summary>右键菜单命令：选择外部 JSON 配置文件并重载（默认来源仍为内嵌资源）</summary>
        public DelegateCommand LoadExternalConfigCommand { get; }

        /// <summary>
        /// 在途配置加载的取消源（P1-2）。
        /// 每次导航进入重建；导航离开/销毁时经 <see cref="CancelPendingLoad"/> 取消并释放，
        /// 使读文件与加载续体立即终止，不写已失活页面的状态（AGENTS §3.4 / §11.3）。
        /// </summary>
        private CancellationTokenSource? _loadCts;

        public OutputDataViewModel(ILogService log, ICanServiceManager canManager, IJsonConfigLoader configLoader)
        {
            // P2-5：构造函数参数非空校验（AGENTS 2.4）
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _canManager = canManager ?? throw new ArgumentNullException(nameof(canManager));
            _configLoader = configLoader ?? throw new ArgumentNullException(nameof(configLoader));
            LogDebug($"[{nameof(OutputDataViewModel)}] 构造函数");
            CardClickCommand = new DelegateCommand<OutputDataCardModel>(ExecuteCardClick);
            LoadExternalConfigCommand = new DelegateCommand(
                async () => await AsyncCommandGuard.RunAsync(LoadExternalConfigAsync, OnCommandFailure));
            // 配置加载延迟到 OnNavigatedTo（异步读文件，避免阻塞 UI 线程）
        }

        // ── 配置加载 ──

        /// <summary>
        /// 配置加载/重载共享核心：重置卡片、配置与两张映射表，按来源加载并重建
        /// 监控帧 CanId → 信号解析映射表与测试帧查找表。
        /// <para>来源由 <paramref name="filePath"/> 决定：null 走内嵌资源（页面默认来源），
        /// 非 null 走右键菜单选定的外部文件（不可用时由加载器回退内嵌资源）。</para>
        /// 页特异性收尾（清空旧输出并以新测试帧映射发送全 0 清空帧）在本核心内完成，
        /// 保证两条入口行为一致。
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

            // 统计随卡片集合重置：总数在重建完成后回填，运行中数必然归零
            TotalCardCount = 0;
            RunningCardCount = 0;

            _frameConfig = null;
            _signalMap = null;
            _testFrameMap = null;
            _testFrameDataMap.Clear();

            try
            {
                // P1-1：读文件与解析整条链路纳入 try——非致命异常在此收敛为"加载失败"，
                // 不使其逃出 async void OnNavigatedTo 落到全局异常处理器
                var result = filePath == null
                    ? await _configLoader.LoadAsync<OutputFrameConfig>(EmbeddedConfigResource, cancellationToken)
                    : await _configLoader.LoadFromFileAsync<OutputFrameConfig>(
                        filePath, EmbeddedConfigResource, cancellationToken);
                LogConfigLoadResult(result);

                if (!result.Success || result.Value == null) return;

                // P1-2（AGENTS §11.3）：读文件可能在取消生效前已完成，此处再校验一次，
                // 确保已失活页面不写入任何卡片/测试帧状态
                cancellationToken.ThrowIfCancellationRequested();

                _frameConfig = result.Value;

                if (_frameConfig.Signals == null || _frameConfig.Signals.Count == 0)
                {
                    LogWarn($"[{nameof(OutputDataViewModel)}] output.json 中没有有效信号配置");
                    _frameConfig = null;
                    return;
                }

                if (_frameConfig?.Frames == null || _frameConfig.Frames.Count == 0)
                {
                    LogWarn($"[{nameof(OutputDataViewModel)}] output.json 中没有有效的监控帧配置");
                    _frameConfig = null;
                    return;
                }

                // 建立 FrameIndex → OutputFrameInfo 快速查找（监控帧）
                var frameByIndex = _frameConfig.Frames.ToDictionary(f => f.FrameIndex);

                // 建立 TestFrameIndex → (CanId, IsCanFd, DataLength) 查找表（测试帧）
                _testFrameMap = new Dictionary<int, (uint, bool, int)>();
                if (_frameConfig.TestFrames != null)
                {
                    foreach (var tf in _frameConfig.TestFrames)
                    {
                        _testFrameMap[tf.TestFrameIndex] = ((uint)tf.CanId, tf.IsCanFd, tf.DataLength);
                    }
                }

                // 构建 CanId → 信号解析映射表（使用 MonitorByteIdx/MonitorBitOffset）
                _signalMap = new Dictionary<uint, List<SignalParseInfo>>();

                // 按 FrameIndex → MonitorByteIdx → MonitorBitOffset 排序
                var sorted = _frameConfig.Signals
                    .OrderBy(s => s.FrameIndex)
                    .ThenBy(s => s.MonitorByteIdx)
                    .ThenBy(s => s.MonitorBitOffset)
                    .ToList();

                // 使用独立计数器，跳过无效信号后保持与 Cards 集合索引对齐
                int cardIndex = 0;
                for (int i = 0; i < sorted.Count; i++)
                {
                    var sig = sorted[i];

                    if (!frameByIndex.TryGetValue(sig.FrameIndex, out var frame))
                    {
                        LogWarn($"[{nameof(OutputDataViewModel)}] 信号 {sig.EnumId} 的 FrameIndex={sig.FrameIndex} " +
                            $"在 Frames 中未找到，已跳过");
                        continue;
                    }

                    var canId = (uint)frame.CanId;
                    if (!_signalMap.ContainsKey(canId))
                    {
                        _signalMap[canId] = new List<SignalParseInfo>();
                    }

                    _signalMap[canId].Add(new SignalParseInfo
                    {
                        CardIndex = cardIndex,
                        ByteIdx = sig.MonitorByteIdx,
                        BitOffset = sig.MonitorBitOffset,
                    });

                    // 查找测试帧信息
                    uint testCanId = 0;
                    bool testIsFd = false;
                    int testDataLen = 64;
                    if (_testFrameMap.TryGetValue(sig.TestFrameIndex, out var tfInfo))
                    {
                        testCanId = tfInfo.CanId;
                        testIsFd = tfInfo.IsCanFd;
                        testDataLen = tfInfo.DataLength > 0 ? tfInfo.DataLength : 64;
                    }

                    // CanInfo 显示测试帧位置信息：0x{CanId} Byte{TestByteIdx}.{TestBitOffset}
                    //   DIG: 0x5F0 Byte3.0   （Byte3 的 bit0）
                    //   DIG: 0x5F0 Byte4.5   （Byte4 的 bit5）
                    //   PWM: 0x5F0 Byte0     （PWM 按字节控制，不显示 bit）
                    string canInfo = sig.IsPwm
                        ? $"0x{testCanId:X} Byte{sig.TestByteIdx}"
                        : $"0x{testCanId:X} Byte{sig.TestByteIdx}.{sig.TestBitOffset}";

                    Cards.Add(new OutputDataCardModel
                    {
                        EnumId = sig.EnumId,
                        CanInfo = canInfo,
                        Description = sig.Description,
                        IsRunning = false,
                        IsSelected = false,
                        TestCanId = testCanId,
                        TestByteIdx = sig.TestByteIdx,
                        TestBitOffset = sig.TestBitOffset,
                        IsPwm = sig.IsPwm,
                        TestDutyByteIdx = sig.TestDutyByteIdx,
                        TestDataLen = testDataLen,
                        IsCanFdFrame = testIsFd,
                    });
                    cardIndex++;
                }

                TotalCardCount = Cards.Count;

                var canIds = string.Join(", ", _signalMap.Keys.Select(id => $"0x{id:X}"));
                LogInfo($"[{nameof(OutputDataViewModel)}] 成功加载 {Cards.Count} 张输出信号卡片，" +
                    $"监听 {_signalMap.Count} 个 CAN ID: {canIds}，" +
                    $"测试帧 {_testFrameMap.Count} 个");
            }
            catch (OperationCanceledException)
            {
                throw; // 取消必须向上传播，不得降级为加载失败（AGENTS §3.4）
            }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw; // 致命异常不吞，交全局防线（AGENTS §5.2）
                LogError(ex, $"[{nameof(OutputDataViewModel)}] 加载 output.json 失败");
                // 建卡循环中途失败会残留部分卡片：一并回滚并归零统计，
                // 避免"界面有卡片、徽标却按 0 张隐藏"的不一致
                Cards.Clear();
                TotalCardCount = 0;
                RunningCardCount = 0;
                _frameConfig = null;
                _signalMap = null;
            }

            // 页特异性收尾：清空旧输出（重置卡片选中态 + 数据缓存，并以**刚重建**的 _testFrameMap
            // 发送全 0 清空帧），避免上一份配置期间已下发的 ECU 输出残留。
            // 置于 try/catch 之后：① 必须晚于 _testFrameMap 重建；② 取消路径已在 catch 中上抛，
            // 页面已失活，不再发送任何报文。
            ClearAllOutputs();
        }

        /// <summary>
        /// 以外部配置文件重载输出配置（右键菜单选定文件后的入口，公开以便测试直接驱动）。
        /// <para>
        /// 守卫壳与 <see cref="OnNavigatedTo"/> 同构：进入激活会话 → 换新取消源（旧源取消释放）
        /// → 经 <see cref="ReloadCoreAsync"/> 加载 → CAS 收尾；重载期间导航离开/销毁即取消在途加载，
        /// 续体不写已失活页面的状态（含卡片与两张映射表）（AGENTS §3.4 / §11.3）。
        /// </para>
        /// 文件不可用时由加载器回退内嵌资源；重载后旧输出被清空并以新测试帧映射发出全 0 清空帧。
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

            LogInfo($"[{nameof(OutputDataViewModel)}] 已按外部配置文件重载配置，共 {Cards.Count} 张卡片");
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
                Title = "选择输出数据配置文件",
                Multiselect = false,
                CheckFileExists = true,
                InitialDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Files"),
            };

            if (dialog.ShowDialog() != true) return; // 用户取消

            await ReloadConfigurationAsync(dialog.FileName);
        }

        /// <summary>命令体异常兜底（<see cref="AsyncCommandGuard"/>）：仅记日志，不弹窗（AGENTS §14.3）</summary>
        private void OnCommandFailure(Exception ex) =>
            LogError(ex, $"[{nameof(OutputDataViewModel)}] 加载外部配置文件命令执行失败");

        /// <summary>
        /// 按加载结果分级记录日志：外部文件被拒走 Warn、整体失败走 Error、成功记录来源，
        /// 非 UTF-8 内容额外 Warn 告警（避免中文乱码静默出现）。
        /// </summary>
        /// <param name="result">配置加载结果</param>
        private void LogConfigLoadResult(ConfigLoadResult<OutputFrameConfig> result)
        {
            if (result.Warning != null)
            {
                LogWarn($"[{nameof(OutputDataViewModel)}] 外部配置文件不可用，已回退内嵌资源 —— {result.Warning}");
            }

            if (!result.Success)
            {
                LogError($"[{nameof(OutputDataViewModel)}] 未找到可用的 output.json 配置 —— {result.Error}");
                return;
            }

            LogInfo($"[{nameof(OutputDataViewModel)}] 使用配置文件: {result.SourceDisplay}");

            if (result.EncodingWarning != null)
            {
                LogWarn($"[{nameof(OutputDataViewModel)}] {result.EncodingWarning}");
            }
        }

        // ── 卡片点击命令 ──

        /// <summary>
        /// 卡片点击：切换 IsSelected → 基于该 CanId 的数据缓存修改当前卡片绑定的 Byte/Bit → 发送。
        /// 同一 CanId 下多个卡片共享一帧数据，互不影响其它卡片的位状态。
        ///   DIG: 按 (TestByteIdx, TestBitOffset) 位置 置1/清0
        ///   PWM: 按 TestByteIdx 字节 0xFF/0x00
        /// </summary>
        /// <summary>
        /// 卡片点击：切换 ON/OFF 并发送测试帧。
        /// P1-6 重构：① 索引守卫前置（失败路径零副作用）→ ② 状态提交后置
        /// （构造失败不产生任何状态变更，无需回滚）→ ③ 代际守卫（连点仅最新操作可回滚）。
        /// </summary>
        private void ExecuteCardClick(OutputDataCardModel? card)
        {
            if (card == null) return;

            // 先检查 CAN 可用性，不可用则不切换状态（避免 UI 与实际发送不一致）
            if (!_canManager.IsAvailable)
            {
                LogWarn($"[{nameof(OutputDataViewModel)}] CAN 管理器不可用，无法发送测试帧");
                return;
            }

            // P1-6 ⑤：GetConnectedChannel 在 IsAvailable 检查后存在竞态窗口
            //（硬件切换/释放时序 → ObjectDisposed/InvalidOperation）——捕获降级为 Warn，不全局弹窗
            int channel;
            try
            {
                channel = _canManager.GetConnectedChannel();
            }
            catch (Exception ex)
            {
                LogWarn($"[{nameof(OutputDataViewModel)}] 获取连接通道失败（硬件状态切换中）: {ex.Message}");
                return;
            }
            if (channel < 0)
            {
                LogWarn($"[{nameof(OutputDataViewModel)}] 无已连接通道，无法发送测试帧");
                return;
            }

            // P1-6 ①④：索引/位偏移守卫（状态翻转之前——失败路径零副作用）
            int dataLen = card.TestDataLen > 0 ? card.TestDataLen : 64;
            if (dataLen > 64) dataLen = 64;
            if (card.TestByteIdx < 0 || card.TestByteIdx >= dataLen)
            {
                LogWarn($"[{nameof(OutputDataViewModel)}] TestByteIdx={card.TestByteIdx} 越界（dataLen={dataLen}），忽略点击 | Signal={card.EnumId}");
                return;
            }
            if (!card.IsPwm && (card.TestBitOffset < 0 || card.TestBitOffset > 7))
            {
                LogWarn($"[{nameof(OutputDataViewModel)}] TestBitOffset={card.TestBitOffset} 非法（DIG 仅支持 0..7），忽略点击 | Signal={card.EnumId}");
                return;
            }
            // SA5290x 内部 PWM H 桥：共用占空比字节也必须在帧内
            bool isDutyHBridge = !card.IsPwm && card.TestDutyByteIdx >= 0;
            if (isDutyHBridge && card.TestDutyByteIdx >= dataLen)
            {
                LogWarn($"[{nameof(OutputDataViewModel)}] TestDutyByteIdx={card.TestDutyByteIdx} 越界（dataLen={dataLen}），忽略点击 | Signal={card.EnumId}");
                return;
            }

            // 获取/初始化该 CanId 的数据缓存（保留同 CanId 其它卡片已设置的位状态）
            if (!_testFrameDataMap.TryGetValue(card.TestCanId, out var cached) || cached.Length != dataLen)
            {
                cached = new byte[dataLen];
                _testFrameDataMap[card.TestCanId] = cached;
            }
            var data = (byte[])cached.Clone();

            // 只修改当前卡片绑定的 Byte/Bit，不影响其它位（仅改局部副本，未提交任何状态）
            bool turnOn = !card.IsSelected; // 目标状态
            byte pwmDuty = 0;               // PWM 提交值（非 PWM 时无用）
            if (card.TestByteIdx < dataLen)
            {
                if (turnOn)
                {
                    if (card.IsPwm)
                    {
                        pwmDuty = (byte)Random.Shared.Next(1, 101);   // PWM: 随机占空比 (0,100]
                        data[card.TestByteIdx] = pwmDuty;
                    }
                    else if (isDutyHBridge)
                    {
                        // SA5290x 内部 PWM H 桥：置本方向位、清同组另一方向位，并写入共用占空比
                        data[card.TestByteIdx] |= (byte)(1 << card.TestBitOffset);
                        data[card.TestByteIdx] &= (byte)~(1 << (card.TestBitOffset ^ 1));
                        pwmDuty = (byte)Random.Shared.Next(1, 101);
                        data[card.TestDutyByteIdx] = pwmDuty;
                    }
                    else
                    {
                        data[card.TestByteIdx] |= (byte)(1 << card.TestBitOffset); // DIG: 按位置 1
                    }
                }
                else
                {
                    if (card.IsPwm)
                    {
                        data[card.TestByteIdx] = 0x00;               // PWM: 关闭输出
                    }
                    else if (isDutyHBridge)
                    {
                        // SA5290x 内部 PWM H 桥：清方向位，同时清零正/反转共用的占空比字节
                        data[card.TestByteIdx] &= (byte)~(1 << card.TestBitOffset);
                        data[card.TestDutyByteIdx] = 0x00;
                    }
                    else
                    {
                        data[card.TestByteIdx] &= (byte)~(1 << card.TestBitOffset); // DIG: 按位清 0
                    }
                }
            }

            // 构造 CAN 报文（失败 → return，无任何状态变更——P1-6 ②）
            CanMessage message;
            try
            {
                message = new CanMessage(
                    timestampUs: NowTimestampUs(), // P2-11：频率无关的微秒时间戳
                    channel: channel,
                    id: card.TestCanId,
                    data: data,
                    direction: CanDirectionType.Tx,
                    frameFormat: card.IsCanFdFrame ? CanFrameFormat.CANFD : CanFrameFormat.CAN,
                    isCanFd: card.IsCanFdFrame,
                    bitRateSwitch: card.IsCanFdFrame);
            }
            catch (Exception ex)
            {
                LogError($"[{nameof(OutputDataViewModel)}] 构造 CAN 报文失败: {ex.Message}");
                return;
            }

            // 统一提交状态（P1-6 ②：翻转 UI + 更新缓存 + PWM 显示 单点提交）
            card.IsSelected = turnOn;
            if (card.IsPwm || isDutyHBridge)
                card.PwmDutyCycle = turnOn ? pwmDuty : 0;
            _testFrameDataMap[card.TestCanId] = data;

            // P1-6 ③：操作代际——连点时仅最新操作允许回滚
            int generation = ++_nextGeneration;
            _cardGeneration[card] = generation;

            // 异步发送
            _ = SendTestFrameAsync(message, card, turnOn, generation);
        }

        private async Task SendTestFrameAsync(CanMessage message, OutputDataCardModel card, bool turnOn, int generation)
        {
            try
            {
                // P1-5：手动测试帧走高优先级，保证点击响应不被周期帧洪峰淘汰
                bool success = await _canManager.SendAsync(message, CanSendOptions.HighPriority);
                if (success)
                {
                    LogInfo($"[{nameof(OutputDataViewModel)}] 测试帧发送成功 | ID=0x{message.Id:X} " +
                        $"Ch={message.Channel} {(card.IsPwm ? "PWM" : "DIG")} " +
                        $"Byte{card.TestByteIdx}.{card.TestBitOffset} = {(turnOn ? "ON" : "OFF")} " +
                        $"Signal={card.EnumId} Data={BitConverter.ToString(message.DataArray)}");
                }
                else
                {
                    LogWarn($"[{nameof(OutputDataViewModel)}] 测试帧发送失败 | Signal={card.EnumId}");
                    RollbackIfCurrent(card, turnOn, generation);
                }
            }
            catch (Exception ex)
            {
                LogError($"[{nameof(OutputDataViewModel)}] 测试帧发送异常: {ex.Message}");
                RollbackIfCurrent(card, turnOn, generation);
            }
        }

        /// <summary>
        /// P1-6 ③：代际守卫回滚——仅最新操作代际允许回滚。
        /// 连点场景：旧 in-flight 发送失败时，其回滚不得覆盖新操作已提交的状态。
        /// </summary>
        private void RollbackIfCurrent(OutputDataCardModel card, bool turnOn, int generation)
        {
            if (_cardGeneration.TryGetValue(card, out var current) && current != generation)
            {
                LogDebug($"[{nameof(OutputDataViewModel)}] 忽略过期操作的回滚（代际 {generation} < 当前 {current}）| Signal={card.EnumId}");
                return;
            }
            RollbackCardState(card, turnOn);
        }

        /// <summary>
        /// 发送失败时回滚 UI 状态 + 缓存中的位状态，保持一致性（UI 更新经 UiDispatcher 封送，AGENTS 3.3）。
        /// </summary>
        private void RollbackCardState(OutputDataCardModel card, bool turnOn)
        {
            UiDispatcher.TryBeginInvoke(() =>
            {
                card.IsSelected = !turnOn;

                // 回滚缓存中该卡片绑定的 Byte/Bit + PWM 占空比显示
                if (_testFrameDataMap.TryGetValue(card.TestCanId, out var cached) &&
                    card.TestByteIdx < cached.Length)
                {
                    if (turnOn)
                    {
                        // 之前尝试 ON，回滚为 OFF
                        if (card.IsPwm || card.TestDutyByteIdx >= 0)
                        {
                            card.PwmDutyCycle = 0;
                            if (card.TestDutyByteIdx >= 0 && card.TestDutyByteIdx < cached.Length)
                                cached[card.TestDutyByteIdx] = 0x00;
                            if (card.IsPwm)
                                cached[card.TestByteIdx] = 0x00;
                            else
                                cached[card.TestByteIdx] &= (byte)~(1 << card.TestBitOffset);
                        }
                        else
                            cached[card.TestByteIdx] &= (byte)~(1 << card.TestBitOffset);
                    }
                    else
                    {
                        // 之前尝试 OFF，回滚为 ON
                        if (card.IsPwm || card.TestDutyByteIdx >= 0)
                        {
                            byte duty = (byte)Random.Shared.Next(1, 101);
                            card.PwmDutyCycle = duty;
                            if (card.TestDutyByteIdx >= 0 && card.TestDutyByteIdx < cached.Length)
                                cached[card.TestDutyByteIdx] = duty;
                            if (card.IsPwm)
                                cached[card.TestByteIdx] = duty;
                            else
                                cached[card.TestByteIdx] |= (byte)(1 << card.TestBitOffset);
                        }
                        else
                            cached[card.TestByteIdx] |= (byte)(1 << card.TestBitOffset);
                    }
                }
            }, DispatcherPriority.Normal);
        }

        // ── INavigationAware ──

        /// <summary>
        /// 导航到此页面时：异步加载配置，清空输出状态并注册观察者。
        /// 加载期间导航离开/销毁即经 <see cref="_loadCts"/> 取消，续体不写状态（AGENTS §11.3）。
        /// </summary>
        public async void OnNavigatedTo(NavigationContext navigationContext)
        {
            // P0-12：进入激活会话——await 期间导航离开会使本会话失效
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
                LogInfo($"[{nameof(OutputDataViewModel)}] 配置加载已取消（页面已失活）");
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

            LogInfo($"[{nameof(OutputDataViewModel)}] OnNavigatedTo — 页面激活，共 {Cards.Count} 张卡片");

            // 注：清空输出已由 ReloadCoreAsync 的页特异性收尾完成（以新测试帧映射发送全 0 清空帧）

            // 注册观察者（仅首次，避免重复注册）
            if (_canObserver == null && _canManager.IsAvailable &&
                _signalMap != null && _signalMap.Count > 0)
            {
                try
                {
                    _canObserver = ObserverExtensions.CreateMessageObserver(
                        id: $"{nameof(OutputDataViewModel)}_{Guid.NewGuid():N}",
                        onMessageReceived: HandleMessageReceived,
                        onChannelStatus: HandleChannelStatusChanged);

                    _canManager.AttachObserver(_canObserver);

                    var canIds = string.Join(", ", _signalMap.Keys.Select(id => $"0x{id:X}"));
                    LogInfo($"[{nameof(OutputDataViewModel)}] 已注册 CAN 报文观察者, " +
                        $"监听 CAN ID = {canIds}");
                }
                catch (Exception ex)
                {
                    LogError(ex, $"[{nameof(OutputDataViewModel)}] 注册 CAN 观察者失败");
                    _canObserver = null;
                }
            }
        }

        // ── 输出清空 ──

        /// <summary>
        /// 清空所有卡片输出状态：重置 UI + 清空数据缓存 + 发送全 0 测试帧。
        /// 由配置加载/重载的收尾统一调用（导航进入与右键重载共用），
        /// 确保页面默认不输出、且重载后不残留上一份配置期间已下发的输出。
        /// </summary>
        private void ClearAllOutputs()
        {
            // 1. 重置所有卡片 UI 状态
            foreach (var card in Cards)
            {
                card.IsSelected = false;
                card.PwmDutyCycle = 0;
            }

            // 2. 清空数据缓存 + 作废全部在途操作的回滚资格（P1-6 ③：清空后旧回滚无意义）
            _testFrameDataMap.Clear();
            _cardGeneration.Clear();
            LogInfo($"[{nameof(OutputDataViewModel)}] 已清空所有卡片输出状态和数据缓存");

            // 3. 若 CAN 可用，为每个 TestCanId 发送全 0 清空报文
            if (!_canManager.IsAvailable)
            {
                LogWarn($"[{nameof(OutputDataViewModel)}] CAN 不可用，跳过清空报文发送");
                return;
            }

            // P1-6 ⑤：GetConnectedChannel 竞态窗口捕获（硬件切换/释放时序）
            int channel;
            try
            {
                channel = _canManager.GetConnectedChannel();
            }
            catch (Exception ex)
            {
                LogWarn($"[{nameof(OutputDataViewModel)}] 获取连接通道失败（硬件状态切换中），跳过清空报文发送: {ex.Message}");
                return;
            }
            if (channel < 0)
            {
                LogWarn($"[{nameof(OutputDataViewModel)}] 无已连接通道，跳过清空报文发送");
                return;
            }

            if (_testFrameMap == null || _testFrameMap.Count == 0)
            {
                LogWarn($"[{nameof(OutputDataViewModel)}] 无测试帧配置，跳过清空报文发送");
                return;
            }

            _ = SendClearFramesAsync(channel);
        }

        /// <summary>为每个 TestCanId 发送一帧全 0 数据，清空 ECU 输出状态</summary>
        private async Task SendClearFramesAsync(int channel)
        {
            // M-8/M-23 修复：对 _testFrameMap 做快照，防止迭代中配置重新加载导致集合修改异常
            List<KeyValuePair<int, (uint CanId, bool IsCanFd, int DataLength)>> snapshot;
            try
            {
                snapshot = _testFrameMap?.ToList() ?? new();
            }
            catch (Exception ex)
            {
                LogError($"[{nameof(OutputDataViewModel)}] SendClearFramesAsync 快照失败: {ex.Message}");
                return;
            }

            if (snapshot.Count == 0) return;

            foreach (var kv in snapshot)
            {
                var (canId, isCanFd, dataLen) = kv.Value;
                if (dataLen <= 0) dataLen = 64;
                var data = new byte[dataLen];  // 全 0

                try
                {
                    var message = new CanMessage(
                        timestampUs: NowTimestampUs(), // P2-11：频率无关的微秒时间戳
                        channel: channel,
                        id: canId,
                        data: data,
                        direction: CanDirectionType.Tx,
                        frameFormat: isCanFd ? CanFrameFormat.CANFD : CanFrameFormat.CAN,
                        isCanFd: isCanFd,
                        bitRateSwitch: isCanFd);

                    // P1-5：清空输出属于用户显式命令，走高优先级避免被周期帧淘汰
                    bool success = await _canManager.SendAsync(message, CanSendOptions.HighPriority);
                    if (success)
                        LogInfo($"[{nameof(OutputDataViewModel)}] 清空输出帧发送成功 | ID=0x{canId:X}");
                    else
                        LogWarn($"[{nameof(OutputDataViewModel)}] 清空输出帧发送失败 | ID=0x{canId:X}");
                }
                catch (Exception ex)
                {
                    LogError($"[{nameof(OutputDataViewModel)}] 清空输出帧异常 | ID=0x{canId:X}: {ex.Message}");
                }
            }
        }

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;

        /// <summary>IRegionMemberLifetime：非持久化页面，切换视图时销毁</summary>
        public bool KeepAlive => false;

        /// <summary>P0-12：页面激活会话——防止异步初始化期间导航离开后注册观察者到已销毁 VM</summary>
        private readonly ActivationScope _activationScope = new();

        /// <summary>导航离开时取消在途配置加载、取消注册观察者，熄灭所有信号卡片</summary>
        public void OnNavigatedFrom(NavigationContext navigationContext)
        {
            // P0-12：离开激活会话，使在途初始化会话失效
            _activationScope.Leave();

            // P1-2：取消在途配置加载，使读文件与加载续体立即终止（AGENTS §3.4 / §11.3）
            CancelPendingLoad();

            LogInfo($"[{nameof(OutputDataViewModel)}] OnNavigatedFrom — 页面失活, 取消 CAN 订阅");
            DetachObserver();

            ClearAllRunning();
        }

        // ── IDestructible ──

        public void Destroy()
        {
            // P0-12：销毁同样使在途初始化会话失效
            _activationScope.Leave();

            // P1-2：销毁兜底——OnNavigatedFrom 未触发时同样取消在途加载（AGENTS §11.3）
            CancelPendingLoad();

            LogWarn($"[{nameof(OutputDataViewModel)}] Destroy — ViewModel 被销毁");
            DetachObserver();

            ClearAllRunning();
        }

        // ── CAN 消息处理 ──

        private void HandleMessageReceived(object sender, CanMessage message)
        {
            if (message.Direction != CanDirectionType.Rx) return;

            var map = _signalMap;
            if (map == null) return;
            if (!map.TryGetValue(message.Id, out var signals)) return;

            // 在接收线程上完成位运算，只收集 IsRunning 状态
            var signalStates = new (int cardIndex, bool isHigh)[signals.Count];
            for (int i = 0; i < signals.Count; i++)
            {
                var info = signals[i];
                if (message.DataLength > info.ByteIdx)
                {
                    int bit = (message.Data.Span[info.ByteIdx] >> info.BitOffset) & 0x01;
                    signalStates[i] = (info.CardIndex, bit == 1);
                }
                else
                {
                    signalStates[i] = (info.CardIndex, false);
                }
            }

            // 切回 UI 线程更新卡片状态（经 UiDispatcher 统一封送，优先级与原默认一致：AGENTS 3.3）
            UiDispatcher.TryBeginInvoke(() =>
            {
                // 断连已发生：本次回调是清空前排队的旧帧，写入会破坏「断连即全灭」的不变量
                if (_channelDisconnected) return;

                foreach (var (idx, high) in signalStates)
                {
                    if (idx < Cards.Count)
                    {
                        SetCardRunning(Cards[idx], high);
                    }
                }
            }, DispatcherPriority.Normal);
        }

        private void HandleChannelStatusChanged(object sender, ChannelStatusInfo status)
        {
            if (!status.IsConnected)
            {
                // 先置标志再排队：清空之前/之后执行的迟到帧回调都不得再写运行态
                _channelDisconnected = true;
                LogWarn($"[{nameof(OutputDataViewModel)}] CAN 通道已断开, 通道 {status.ChannelNumber}, 熄灭所有信号");
                UiDispatcher.TryBeginInvoke(ClearAllRunning, DispatcherPriority.Normal);
            }
            else
            {
                _channelDisconnected = false;
                var connected = _canManager.GetConnectedChannel();
                LogInfo($"[{nameof(OutputDataViewModel)}] CAN 通道 {status.ChannelNumber} 已连接, " +
                    $"当前活跃通道: {connected}");
            }
        }

        // ── 卡片运行统计（视图右下角悬浮统计徽标的数据源） ──

        /// <summary>
        /// IsRunning 的唯一变更入口（新建卡片的初始赋值除外）：仅状态真变化时写卡片并同步运行中计数。
        /// 集中写入口有两个目的：① 计数正确性——同一监控帧重复上报同一状态不会重复计数；
        /// ② 性能——计数 O(1) 增量维护，无需为统计全量扫描卡片集合（AGENTS §9.1）。
        /// </summary>
        private void SetCardRunning(OutputDataCardModel card, bool value)
        {
            if (card.IsRunning == value) return;

            card.IsRunning = value;
            RunningCardCount += value ? 1 : -1;
        }

        /// <summary>
        /// 熄灭全部卡片（导航离开/销毁/通道断开）：计数器一次性归零。
        /// 此处不复用 <see cref="SetCardRunning"/>——批量清空的增量总和恒为 -RunningCardCount，
        /// 逐张计算只是让 O(n) 的遍历再多做一遍无效通知。
        /// </summary>
        private void ClearAllRunning()
        {
            foreach (var card in Cards)
            {
                card.IsRunning = false;
            }

            RunningCardCount = 0;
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
                LogInfo($"[{nameof(OutputDataViewModel)}] 已注销 CAN 报文观察者");
            }
            catch (Exception ex)
            {
                LogError(ex, $"[{nameof(OutputDataViewModel)}] 注销 CAN 观察者失败");
            }
        }

        /// <summary>单个信号的解析元信息</summary>
        private struct SignalParseInfo
        {
            public int CardIndex;
            public int ByteIdx;
            public int BitOffset;
        }
    }
}
