using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using Prism.Mvvm;
using Prism.Navigation.Regions;
using ToolKitHMI.Globals;
using ToolKitHMI.Models;
using ToolKitHMI.Services;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Common;
using ToolKitHMI.Services.Can.Observer;

namespace ToolKitHMI.ViewModels
{
    /// <summary>
    /// 实时模拟量数据页面 ViewModel。
    /// 每次导航到 AnalogDataView 时创建新实例（Transient），离开时销毁。
    ///
    /// 工作流程：
    ///   1. 构造时从 analog.json 加载 ADC 信号配置，按 FrameIndex 建立 CanId → 信号解析映射表
    ///   2. OnNavigatedTo 时通过 ObserverExtensions.CreateMessageObserver 创建匿名观察者，
    ///      注册到 ICanServiceManager
    ///   3. 收到匹配 CanId 的 Rx 报文后，按 ByteIdx 读取 AD 原始值（0-255）
    ///   4. 收到报文 → IsRunning=true（点亮图标），更新 AdValue
    ///   5. OnNavigatedFrom 时取消注册观察者 + 熄灭所有信号卡片
    ///   6. Destroy 时释放资源（兜底）
    /// </summary>
    public class AnalogDataViewModel : BindableBase, INavigationAware, IDestructible
    {
        private readonly ILogService _log;
        private readonly ICanServiceManager _canManager;
        private readonly JsonSerializerOptions _jsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = null,
        };

        private AnalogFrameConfig? _frameConfig;

        /// <summary>CAN 驱动匿名观察者（标准模式）</summary>
        private ICanMessageObserver? _canObserver;

        /// <summary>
        /// CanId → 信号解析映射表。
        /// Key = CAN ID (uint)，Value = 该帧中各信号的 (卡片索引, 字节偏移) 列表。
        /// </summary>
        private Dictionary<uint, List<AnalogParseInfo>>? _signalMap;

        /// <summary>瀑布流卡片集合</summary>
        public ObservableCollection<AnalogDataCardModel> Cards { get; } = new();

        public AnalogDataViewModel(ILogService log, ICanServiceManager canManager)
        {
            _log = log;
            _canManager = canManager;
            _log.Debug($"[{nameof(AnalogDataViewModel)}] 构造函数");
            LoadConfiguration();
        }

        // ── 配置加载 ──

        /// <summary>从 analog.json 加载 ADC 信号配置，建立 CanId → 信号解析映射表</summary>
        private void LoadConfiguration()
        {
            string? json = null;

            var configPath = FindConfigPath();
            if (!string.IsNullOrEmpty(configPath) && File.Exists(configPath))
            {
                json = File.ReadAllText(configPath, System.Text.Encoding.UTF8);
                _log.Info($"[{nameof(AnalogDataViewModel)}] 使用外部配置文件: {configPath}");
            }
            else
            {
                json = EmbeddedResourceHelper.ReadResourceAsString("Files.analog.json");
                _log.Info($"[{nameof(AnalogDataViewModel)}] 使用嵌入式资源配置");
            }

            if (string.IsNullOrEmpty(json))
            {
                _log.Error($"[{nameof(AnalogDataViewModel)}] 未找到 analog.json 配置文件, " +
                    $"已搜索: {Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Files", "analog.json")}");
                return;
            }

            try
            {
                _frameConfig = JsonSerializer.Deserialize<AnalogFrameConfig>(json, _jsonOptions);

                if (_frameConfig?.Signals == null || _frameConfig.Signals.Count == 0)
                {
                    _log.Warn($"[{nameof(AnalogDataViewModel)}] analog.json 中没有有效信号配置");
                    _frameConfig = null;
                    return;
                }

                if (_frameConfig?.Frames == null || _frameConfig.Frames.Count == 0)
                {
                    _log.Warn($"[{nameof(AnalogDataViewModel)}] analog.json 中没有有效的帧配置");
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

                for (int i = 0; i < sorted.Count; i++)
                {
                    var sig = sorted[i];

                    if (!frameByIndex.TryGetValue(sig.FrameIndex, out var frame))
                    {
                        _log.Warn($"[{nameof(AnalogDataViewModel)}] 信号 {sig.EnumId} 的 FrameIndex={sig.FrameIndex} " +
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
                        CardIndex = i,
                        ByteIdx = sig.ByteIdx,
                    });

                    Cards.Add(new AnalogDataCardModel
                    {
                        Title = sig.EnumId,
                        SubTitle = $"{sig.AdcType} | Byte{sig.ByteIdx}",
                        Value = "--",
                        AdValue = "--",
                        IsRunning = false,
                    });
                }

                var canIds = string.Join(", ", _signalMap.Keys.Select(id => $"0x{id:X}"));
                _log.Info($"[{nameof(AnalogDataViewModel)}] 成功加载 {Cards.Count} 张模拟量卡片，" +
                    $"监听 {_signalMap.Count} 个 CAN ID: {canIds}");
            }
            catch (Exception ex)
            {
                _log.Error(ex, $"[{nameof(AnalogDataViewModel)}] 加载 analog.json 失败");
                _frameConfig = null;
                _signalMap = null;
            }
        }

        /// <summary>查找 analog.json 配置文件路径</summary>
        private static string? FindConfigPath()
        {
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;

            var candidates = new[]
            {
                Path.Combine(baseDir, "Files", "analog.json"),
            };

            foreach (var p in candidates)
            {
                if (File.Exists(p)) return p;
            }

            // 从 BaseDirectory 上溯查找
            try
            {
                var dir = new DirectoryInfo(baseDir);
                for (int i = 0; i < 4; i++)
                {
                    var tryPath = Path.Combine(dir.FullName, "analog.json");
                    if (File.Exists(tryPath)) return tryPath;
                    dir = dir.Parent;
                    if (dir == null) break;
                }
            }
            catch
            {
                // 忽略路径遍历异常
            }

            return null;
        }

        // ── INavigationAware ──

        /// <summary>导航到此页面时：创建匿名观察者并注册到 CAN 管理器</summary>
        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            _log.Info($"[{nameof(AnalogDataViewModel)}] OnNavigatedTo — 页面激活，共 {Cards.Count} 张卡片");

            if (_canObserver != null) return;

            if (!_canManager.IsAvailable)
            {
                _log.Warn($"[{nameof(AnalogDataViewModel)}] CAN 管理器不可用，跳过观察者注册");
                return;
            }

            if (_signalMap == null || _signalMap.Count == 0)
            {
                _log.Warn($"[{nameof(AnalogDataViewModel)}] 信号映射表为空，跳过观察者注册");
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
                _log.Info($"[{nameof(AnalogDataViewModel)}] 已注册 CAN 报文观察者, " +
                    $"监听 CAN ID = {canIds}");
            }
            catch (Exception ex)
            {
                _log.Error(ex, $"[{nameof(AnalogDataViewModel)}] 注册 CAN 观察者失败");
                _canObserver = null;
            }
        }

        /// <summary>始终允许导航到此页面</summary>
        public bool IsNavigationTarget(NavigationContext navigationContext) => true;

        /// <summary>导航离开时取消注册观察者，熄灭所有信号卡片</summary>
        public void OnNavigatedFrom(NavigationContext navigationContext)
        {
            _log.Info($"[{nameof(AnalogDataViewModel)}] OnNavigatedFrom — 页面失活, 取消 CAN 订阅");
            DetachObserver();

            foreach (var card in Cards)
            {
                card.IsRunning = false;
            }
        }

        // ── IDestructible ──

        public void Destroy()
        {
            _log.Warn($"[{nameof(AnalogDataViewModel)}] Destroy — ViewModel 被销毁");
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

            // 在接收线程上收集 AD 值
            var adUpdates = new (int cardIndex, string adValue)[signals.Count];
            for (int i = 0; i < signals.Count; i++)
            {
                var info = signals[i];
                if (message.DataLength > info.ByteIdx)
                {
                    adUpdates[i] = (info.CardIndex, message.Data[info.ByteIdx].ToString());
                }
                else
                {
                    adUpdates[i] = (info.CardIndex, "--");
                }
            }

            // 切回 UI 线程更新卡片
            Application.Current?.Dispatcher.Invoke(() =>
            {
                foreach (var (idx, adVal) in adUpdates)
                {
                    if (idx < Cards.Count)
                    {
                        Cards[idx].AdValue = adVal;
                        Cards[idx].IsRunning = true;
                    }
                }
            });
        }

        /// <summary>通道连接状态变化回调</summary>
        private void HandleChannelStatusChanged(object sender, ChannelStatusInfo status)
        {
            if (!status.IsConnected)
            {
                _log.Warn($"[{nameof(AnalogDataViewModel)}] CAN 通道已断开, 通道 {status.ChannelNumber}, 熄灭所有信号");
                Application.Current?.Dispatcher.Invoke(() =>
                {
                    foreach (var card in Cards)
                    {
                        card.AdValue = "--";
                        card.IsRunning = false;
                    }
                });
            }
            else
            {
                var connected = _canManager.GetConnectedChannel();
                _log.Info($"[{nameof(AnalogDataViewModel)}] CAN 通道 {status.ChannelNumber} 已连接, " +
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
                _log.Info($"[{nameof(AnalogDataViewModel)}] 已注销 CAN 报文观察者");
            }
            catch (Exception ex)
            {
                _log.Error(ex, $"[{nameof(AnalogDataViewModel)}] 注销 CAN 观察者失败");
            }
        }

        /// <summary>单个模拟量信号的解析元信息</summary>
        private struct AnalogParseInfo
        {
            public int CardIndex;
            public int ByteIdx;
        }
    }
}
