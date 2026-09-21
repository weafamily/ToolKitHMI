using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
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
    ///   1. OnNavigatedTo 时经 IJsonConfigLoader 加载 input.json（外部 Files\input.json 优先，
    ///      内嵌资源 Files.input.json 兜底），按 FrameIndex 建立 CanId → 信号解析映射表
    ///   2. 配置加载完成后通过 ObserverExtensions.CreateMessageObserver 创建匿名观察者，
    ///      注册到 ICanServiceManager
    ///   3. 收到匹配 CanId 的 Rx 报文后，按 ByteIdx/BitOffset 解析各位状态
    ///   4. 位=1 点亮卡片状态图标，位=0 熄灭
    ///   5. OnNavigatedFrom 时取消注册观察者 + 熄灭所有信号卡片
    ///   6. Destroy 时释放资源（兜底）
    /// </summary>
    public class InputDataViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime
    {
        private readonly ILogService _log;
        private readonly ICanServiceManager _canManager;
        private readonly IJsonConfigLoader _configLoader;

        /// <summary>内嵌配置资源逻辑名（随产物分发的兜底配置）</summary>
        private const string EmbeddedConfigResource = "Files.input.json";

        /// <summary>外部覆盖配置文件名（运行目录 Files 子目录下，可手工替换）</summary>
        private const string ExternalConfigFileName = "input.json";

        private InputFrameConfig? _frameConfig;

        /// <summary>
        /// CAN 驱动匿名观察者（标准模式，参照 CAN_ARCHITECTURE_ANALYSIS.md §10.2）。
        /// </summary>
        private ICanMessageObserver? _canObserver;

        [Conditional("ENABLE_LOG_INPUTDATA")]
        private void LogDebug(string message) => _log.Debug(message);
        [Conditional("ENABLE_LOG_INPUTDATA")]
        private void LogInfo(string message) => _log.Info(message);
        [Conditional("ENABLE_LOG_INPUTDATA")]
        private void LogWarn(string message) => _log.Warn(message);
        private void LogError(string message) => _log.Error(message);
        private void LogError(Exception ex, string message) => _log.Error(ex, message);

        /// <summary>
        /// CanId → 信号解析映射表。
        /// Key = CAN ID (uint)，Value = 该帧中各信号的 (卡片索引, 字节偏移, 位偏移) 列表。
        /// </summary>
        private Dictionary<uint, List<SignalParseInfo>>? _signalMap;

        /// <summary>瀑布流卡片集合（DataTemplate 中 WrapPanel 自适应列数）</summary>
        public ObservableCollection<InputDataCardModel> Cards { get; } = new();

        /// <summary>P0-12：页面激活会话——防止异步初始化期间导航离开后注册观察者到已销毁 VM</summary>
        private readonly ActivationScope _activationScope = new();

        public InputDataViewModel(ILogService log, ICanServiceManager canManager, IJsonConfigLoader configLoader)
        {
            // P2-5：构造函数参数非空校验（AGENTS 2.4）
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _canManager = canManager ?? throw new ArgumentNullException(nameof(canManager));
            _configLoader = configLoader ?? throw new ArgumentNullException(nameof(configLoader));
            LogDebug($"[{nameof(InputDataViewModel)}] 构造函数");
            // 配置加载延迟到 OnNavigatedTo（异步读文件，避免阻塞 UI 线程）
        }

        // ── 配置加载 ──

        /// <summary>
        /// 从 input.json 异步加载信号配置，建立 CanId → 信号解析映射表。
        /// 来源优先级由 <see cref="IJsonConfigLoader"/> 统一处理：
        /// 运行目录 Files\input.json → 内嵌资源 Files.input.json。
        /// </summary>
        private async Task LoadConfigurationAsync()
        {
            // 每次加载前重置：IsNavigationTarget 恒为 true 时同一实例可被重复导航复用，
            // 若按追加语义写入，Cards 会翻倍且 CardIndex 与 Cards 索引错位
            Cards.Clear();
            _frameConfig = null;
            _signalMap = null;

            var result = await _configLoader.LoadAsync<InputFrameConfig>(EmbeddedConfigResource, ExternalConfigFileName);
            LogConfigLoadResult(result);

            if (!result.Success || result.Value == null) return;

            try
            {
                _frameConfig = result.Value;

                if (_frameConfig.Signals == null || _frameConfig.Signals.Count == 0)
                {
                    LogWarn($"[{nameof(InputDataViewModel)}] input.json 中没有有效信号配置");
                    _frameConfig = null;
                    return;
                }

                if (_frameConfig?.Frames == null || _frameConfig.Frames.Count == 0)
                {
                    LogWarn($"[{nameof(InputDataViewModel)}] input.json 中没有有效的帧配置");
                    _frameConfig = null;
                    return;
                }

                // 建立 FrameIndex → InputFrameInfo 快速查找
                var frameByIndex = _frameConfig.Frames.ToDictionary(f => f.FrameIndex);

                // 构建 CanId → 信号解析映射表
                _signalMap = new Dictionary<uint, List<SignalParseInfo>>();

                // 按 FrameIndex → ByteIdx → BitOffset 排序，确保多帧场景下卡片按帧分组
                var sorted = _frameConfig.Signals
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
                    if (!_signalMap.ContainsKey(canId))
                    {
                        _signalMap[canId] = new List<SignalParseInfo>();
                    }

                    _signalMap[canId].Add(new SignalParseInfo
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

                var canIds = string.Join(", ", _signalMap.Keys.Select(id => $"0x{id:X}"));
                LogInfo($"[{nameof(InputDataViewModel)}] 成功加载 {Cards.Count} 张信号卡片，" +
                    $"监听 {_signalMap.Count} 个 CAN ID: {canIds}");
            }
            catch (Exception ex)
            {
                LogError(ex, $"[{nameof(InputDataViewModel)}] 加载 input.json 失败");
                _frameConfig = null;
                _signalMap = null;
            }
        }

        // ── INavigationAware ──

        /// <summary>导航到此页面时：异步加载配置，再创建匿名观察者并注册到 CAN 管理器</summary>
        public async void OnNavigatedTo(NavigationContext navigationContext)
        {
            // P0-12：进入激活会话——await 期间导航离开会使本会话失效，
            // 加载完成后的续体经 IsCurrent 校验，杜绝注册到已销毁 VM
            var session = _activationScope.Enter();

            // 先异步加载配置（读文件不阻塞 UI 线程），加载完成后再注册观察者
            await LoadConfigurationAsync();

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

        /// <summary>导航离开时取消注册观察者，熄灭所有信号卡片</summary>
        public void OnNavigatedFrom(NavigationContext navigationContext)
        {
            // P0-12：离开激活会话，使在途初始化会话失效
            _activationScope.Leave();

            LogInfo($"[{nameof(InputDataViewModel)}] OnNavigatedFrom — 页面失活, 取消 CAN 订阅");
            DetachObserver();

            foreach (var card in Cards)
            {
                card.IsRunning = false;
            }
        }

        // ── IDestructible ──

        /// <summary>ViewModel 被销毁时取消注册（兜底安全网）</summary>
        public void Destroy()
        {
            // P0-12：销毁同样使在途初始化会话失效
            _activationScope.Leave();

            LogWarn($"[{nameof(InputDataViewModel)}] Destroy — ViewModel 被销毁");
            DetachObserver();

            foreach (var card in Cards)
            {
                card.IsRunning = false;
            }
        }

        // ── CAN 消息处理（标准模式回调） ──

        /// <summary>
        /// 收到 CAN 报文回调。
        /// 1. 过滤非 Rx 报文
        /// 2. 按 CanId 查找信号映射表
        /// 3. 按 ByteIdx/BitOffset 解析各位状态
        /// 4. 位=1 → IsRunning=true（点亮图标），位=0 → IsRunning=false（熄灭图标）
        /// </summary>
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
                    int bit = (message.Data[info.ByteIdx] >> info.BitOffset) & 0x01;
                    signalStates[i] = (info.CardIndex, bit == 1);
                }
                else
                {
                    signalStates[i] = (info.CardIndex, false);
                }
            }

            // 切回 UI 线程更新卡片状态图标（经 UiDispatcher 统一封送，优先级与原默认一致：AGENTS 3.3）
            UiDispatcher.TryBeginInvoke(() =>
            {
                foreach (var (idx, high) in signalStates)
                {
                    if (idx < Cards.Count)
                    {
                        Cards[idx].IsRunning = high;
                    }
                }
            }, DispatcherPriority.Normal);
        }

        /// <summary>通道连接状态变化回调</summary>
        private void HandleChannelStatusChanged(object sender, ChannelStatusInfo status)
        {
            if (!status.IsConnected)
            {
                LogWarn($"[{nameof(InputDataViewModel)}] CAN 通道已断开, 通道 {status.ChannelNumber}, 熄灭所有信号");
                UiDispatcher.TryBeginInvoke(() =>
                {
                    foreach (var card in Cards)
                    {
                        card.IsRunning = false;
                    }
                }, DispatcherPriority.Normal);
            }
            else
            {
                var connected = _canManager.GetConnectedChannel();
                LogInfo($"[{nameof(InputDataViewModel)}] CAN 通道 {status.ChannelNumber} 已连接, " +
                    $"当前活跃通道: {connected}");
            }
        }

        // ── 私有辅助 ──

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
