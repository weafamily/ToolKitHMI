using Microsoft.Win32;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Navigation.Regions;
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using Allinone.Globals;
using Allinone.Models;
using Allinone.Services;
using Allinone.Services.HwaIoGen;
using Allinone.Services.Logging.Abstractions;
using Allinone.Models.Hwa;
using Allinone.Models.Analog;
using Allinone.Models.Input;
using Allinone.Models.Output;

namespace Allinone.ViewModels
{
    /// <summary>
    /// 参数设置页面 ViewModel — IO 配置生成工具。
    /// 功能：拖拽加载 hwa_Io_test.c → 异步解析信号映射 → 生成 input/output/analog.json
    /// 非持久化页面：切换视图时销毁，下次进入重新加载。
    /// </summary>
    public class HwaJsonGenerationViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime
    {
        private readonly ILogService _log;
        private readonly IIoSourceParser _ioSourceParser;
        private CancellationTokenSource? _cts;
        private ParsedIoResult? _lastResult;

        /// <summary>
        /// 页面激活代际（规则 11.3）：KeepAlive=false 页面解析/生成跨越 await 的续体，
        /// 写 VM 状态前必须经会话句柄 IsCurrent 校验，杜绝 zombie 续体写已销毁 VM。
        /// </summary>
        private readonly ActivationScope _activationScope = new();

        // P2-16：日志符号独立（原复用 ENABLE_LOG_SETTINGS——JSON 页日志应可单独开关）
        [Conditional("ENABLE_LOG_HWAJSON")]
        private void LogDebug(string message) => _log.Debug(message);
        [Conditional("ENABLE_LOG_HWAJSON")]
        private void LogInfo(string message) => _log.Info(message);
        [Conditional("ENABLE_LOG_HWAJSON")]
        private void LogWarn(string message) => _log.Warn(message);
        private void LogError(string message) => _log.Error(message);
        private void LogError(Exception ex, string message) => _log.Error(ex, message);

        /// <summary>单文件最大允许大小（10 MB），防止 OOM</summary>
        private const long MaxFileSizeBytes = 10 * 1024 * 1024;

        private static readonly JsonSerializerOptions _jsonWriteOptions = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = null,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        // ── 属性字段 ──
        private string _dropHintText = "将 .c 源文件拖拽到此区域";
        private string _loadedFilePath = string.Empty;
        private string _loadedFileName = string.Empty;
        private string _statusText = "就绪 — 请拖入 .c 源文件";
        private bool _hasFile;
        private bool _hasResult;
        private bool _isBusy;

        private int _inputFrameCount;
        private int _inputSignalCount;
        private int _outputFrameCount;
        private int _outputTestFrameCount;
        private int _outputSignalCount;
        private int _adcFrameCount;
        private int _adcSignalCount;
        private int _warningCount;

        // ───────────────────────────────────────────────────── 构造

        public HwaJsonGenerationViewModel(ILogService log, IIoSourceParser ioSourceParser)
        {
            // P2-5：构造函数参数非空校验（AGENTS 2.4）
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _ioSourceParser = ioSourceParser ?? throw new ArgumentNullException(nameof(ioSourceParser));

            // P1-9：解析中禁用浏览/拖拽换文件（与 CodeGen 页 M-14 守卫一致）——
            // 防止解析续体把旧文件结果灌入新文件 UI / 生成用错数据
            BrowseFileCommand = new DelegateCommand(ExecuteBrowseFile, () => !IsBusy)
                .ObservesProperty(() => IsBusy);
            DropFilesCommand = new DelegateCommand<string[]>(ExecuteDropFiles, _ => !IsBusy)
                .ObservesProperty(() => IsBusy);
            ParseCommand = new DelegateCommand(async () => await ExecuteParseAsync(), () => HasFile && !IsBusy)
                .ObservesProperty(() => HasFile)
                .ObservesProperty(() => IsBusy);
            GenerateCommand = new DelegateCommand(async () => await ExecuteGenerateAsync(), () => HasResult && !IsBusy)
                .ObservesProperty(() => HasResult)
                .ObservesProperty(() => IsBusy);

            LogDebug($"[{nameof(HwaJsonGenerationViewModel)}] 构造函数");
        }

        // ───────────────────────────────────────────────────── 属性

        /// <summary>拖拽区提示文字</summary>
        public string DropHintText
        {
            get => _dropHintText;
            set => SetProperty(ref _dropHintText, value);
        }

        /// <summary>已加载文件完整路径</summary>
        public string LoadedFilePath
        {
            get => _loadedFilePath;
            set => SetProperty(ref _loadedFilePath, value);
        }

        /// <summary>已加载文件名（仅文件名）</summary>
        public string LoadedFileName
        {
            get => _loadedFileName;
            set => SetProperty(ref _loadedFileName, value);
        }

        /// <summary>底部状态文字</summary>
        public string StatusText
        {
            get => _statusText;
            set => SetProperty(ref _statusText, value);
        }

        /// <summary>是否已加载文件</summary>
        public bool HasFile
        {
            get => _hasFile;
            set => SetProperty(ref _hasFile, value);
        }

        /// <summary>是否已成功解析</summary>
        public bool HasResult
        {
            get => _hasResult;
            set => SetProperty(ref _hasResult, value);
        }

        /// <summary>解析/生成进行中</summary>
        public bool IsBusy
        {
            get => _isBusy;
            set => SetProperty(ref _isBusy, value);
        }

        public int InputFrameCount { get => _inputFrameCount; set => SetProperty(ref _inputFrameCount, value); }
        public int InputSignalCount { get => _inputSignalCount; set => SetProperty(ref _inputSignalCount, value); }
        public int OutputFrameCount { get => _outputFrameCount; set => SetProperty(ref _outputFrameCount, value); }
        public int OutputTestFrameCount { get => _outputTestFrameCount; set => SetProperty(ref _outputTestFrameCount, value); }
        public int OutputSignalCount { get => _outputSignalCount; set => SetProperty(ref _outputSignalCount, value); }
        public int AdcFrameCount { get => _adcFrameCount; set => SetProperty(ref _adcFrameCount, value); }
        public int AdcSignalCount { get => _adcSignalCount; set => SetProperty(ref _adcSignalCount, value); }
        public int WarningCount { get => _warningCount; set => SetProperty(ref _warningCount, value); }

        /// <summary>解析告警明细</summary>
        public ObservableCollection<string> Warnings { get; } = new();

        // ───────────────────────────────────────────────────── 命令

        public DelegateCommand BrowseFileCommand { get; }
        public DelegateCommand<string[]> DropFilesCommand { get; }
        public DelegateCommand ParseCommand { get; }
        public DelegateCommand GenerateCommand { get; }

        // ───────────────────────────────────────────────────── 命令实现

        private void ExecuteBrowseFile()
        {
            string? dir = Path.GetDirectoryName(LoadedFilePath);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                dir = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);

            var dlg = new OpenFileDialog
            {
                Title = "选择 hwa_Io_test.c 源文件",
                Filter = "C 源文件 (*.c)|*.c|所有文件 (*.*)|*.*",
                InitialDirectory = dir
            };
            if (dlg.ShowDialog() == true)
                LoadFile(dlg.FileName);
        }

        private void ExecuteDropFiles(string[]? files)
        {
            if (files == null || files.Length == 0) return;

            // 只接受 .c 文件
            bool anyC = false;
            foreach (var f in files)
            {
                if (f.EndsWith(".c", StringComparison.OrdinalIgnoreCase))
                {
                    LoadFile(f);
                    anyC = true;
                    break;  // 只取第一个 .c
                }
            }
            if (!anyC)
            {
                StatusText = "仅支持 .c 源文件";
            }
        }

        private void LoadFile(string path)
        {
            try
            {
                ValidateFileSize(path);
                LoadedFilePath = path;
                LoadedFileName = Path.GetFileName(path);
                HasFile = true;
                HasResult = false;
                DropHintText = $"已加载：{LoadedFileName}";
                StatusText = "文件已加载 — 点击「解析 .c 文件」开始解析";
                LogInfo($"[SettingsViewModel] 加载文件：{path}");
            }
            catch (Exception ex)
            {
                StatusText = $"加载失败：{ex.Message}";
                LogError($"[SettingsViewModel] 加载文件失败 {path}：{ex.Message}");
            }
        }

        private async Task ExecuteParseAsync()
        {
            if (!HasFile || string.IsNullOrEmpty(LoadedFilePath)) return;

            // P2-16：替换 CTS 前取消并释放旧实例（原仅 Cancel——WaitHandle 惰性分配泄漏极轻微但应显式释放）
            var previousCts = _cts;
            _cts = new CancellationTokenSource();
            try { previousCts?.Cancel(); } catch (ObjectDisposedException) { } // CTS 已释放（AGENTS §5.2.1-2）
            try { previousCts?.Dispose(); } catch (ObjectDisposedException) { } // CTS 已释放（AGENTS §5.2.1-1）
            var ct = _cts.Token;
            // 规则 11.3：进入本次操作代际——await 续体写 VM 状态前经 IsCurrent 校验
            var session = _activationScope.Enter();

            IsBusy = true;
            StatusText = "解析中…";
            Warnings.Clear();

            try
            {
                // 后台线程读取文件
                string source = await Task.Run(
                    () => File.ReadAllText(LoadedFilePath, Encoding.UTF8), ct);

                // 后台线程解析
                ParsedIoResult result = await Task.Run(
                    () => _ioSourceParser.Parse(source, ct), ct);

                // 规则 11.3：代际校验——导航离开/销毁或新操作取代后，不再写 VM 状态
                if (!session.IsCurrent) return;

                _lastResult = result;

                // UI 线程更新统计
                UpdateStatistics(result);
                HasResult = true;
                StatusText = $"解析完成 — Input {result.InputSignals.Count} 项 / Output {result.OutputSignals.Count} 项 / ADC {result.AdcSignals.Count} 项";
                LogInfo($"[SettingsViewModel] 解析完成 — Input:{result.InputSignals.Count} Output:{result.OutputSignals.Count} ADC:{result.AdcSignals.Count} 告警:{result.Warnings.Count}");
            }
            catch (OperationCanceledException)
            {
                // 已取消（新操作/导航离开/销毁）：不写状态，避免覆盖新操作状态或 zombie 写（规则 11.3）
                LogInfo("[SettingsViewModel] 解析已取消");
            }
            catch (Exception ex)
            {
                if (session.IsCurrent)
                {
                    StatusText = $"解析失败：{ex.Message}";
                    HasResult = false;
                }
                LogError($"[SettingsViewModel] 解析异常：{ex}");
            }
            finally
            {
                // 仅当前代际管理 IsBusy——过期会话不清除新操作的状态
                if (session.IsCurrent) IsBusy = false;
            }
        }

        private async Task ExecuteGenerateAsync()
        {
            if (_lastResult == null) return;

            // P2-16：替换 CTS 前取消并释放旧实例（同 ExecuteParseAsync）
            var previousCts = _cts;
            _cts = new CancellationTokenSource();
            try { previousCts?.Cancel(); } catch (ObjectDisposedException) { } // CTS 已释放（AGENTS §5.2.1-2）
            try { previousCts?.Dispose(); } catch (ObjectDisposedException) { } // CTS 已释放（AGENTS §5.2.1-1）
            var ct = _cts.Token;
            // 规则 11.3：进入本次操作代际——await 续体写 VM 状态前经 IsCurrent 校验
            var session = _activationScope.Enter();

            IsBusy = true;
            StatusText = "生成 JSON 中…";

            try
            {
                string outputDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Files");
                Directory.CreateDirectory(outputDir);

                string sourceFileName = LoadedFileName;
                string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

                ParsedIoResult result = _lastResult;

                // P2-2：Task.Run 传 ct（启动取消支持；内层 WriteJsonAsync 已传 ct）
                await Task.Run(async () =>
                {
                    // 1. input.json
                    var inputCfg = BuildInputConfig(result, sourceFileName, now);
                    await WriteJsonAsync(Path.Combine(outputDir, "input.json"), inputCfg, ct);

                    // 2. output.json（修正格式）
                    var outputCfg = BuildOutputConfig(result, sourceFileName, now);
                    await WriteJsonAsync(Path.Combine(outputDir, "output.json"), outputCfg, ct);

                    // 3. analog.json
                    var analogCfg = BuildAnalogConfig(result, sourceFileName, now);
                    await WriteJsonAsync(Path.Combine(outputDir, "analog.json"), analogCfg, ct);
                }, ct);

                // 规则 11.3：代际校验——导航离开/销毁或新操作取代后，不再写 VM 状态
                if (!session.IsCurrent) return;

                StatusText = $"已生成 3 个 JSON 至 {outputDir}";
                LogInfo($"[SettingsViewModel] JSON 生成完毕：{outputDir}");
            }
            catch (OperationCanceledException)
            {
                // 已取消（新操作/导航离开/销毁）：不写状态，避免覆盖新操作状态或 zombie 写（规则 11.3）
                LogInfo("[SettingsViewModel] 生成已取消");
            }
            catch (Exception ex)
            {
                if (session.IsCurrent)
                    StatusText = $"生成失败：{ex.Message}";
                LogError($"[SettingsViewModel] 生成异常：{ex}");
            }
            finally
            {
                // 仅当前代际管理 IsBusy——过期会话不清除新操作的状态
                if (session.IsCurrent) IsBusy = false;
            }
        }

        // ───────────────────────────────────────────────────── 统计更新

        private void UpdateStatistics(ParsedIoResult r)
        {
            InputFrameCount = r.InputFrames.Count;
            InputSignalCount = r.InputSignals.Count;
            OutputFrameCount = r.OutputMonitorFrames.Count;
            OutputTestFrameCount = r.OutputTestFrames.Count;
            OutputSignalCount = r.OutputSignals.Count;
            AdcFrameCount = r.AdcFrames.Count;
            AdcSignalCount = r.AdcSignals.Count;
            WarningCount = r.Warnings.Count;

            Warnings.Clear();
            foreach (var w in r.Warnings)
                Warnings.Add(w);
        }

        // ───────────────────────────────────────────────────── JSON 构建

        private static InputFrameConfig BuildInputConfig(ParsedIoResult r, string sourceFile, string now)
        {
            var cfg = new InputFrameConfig
            {
                GeneratedAt = now,
                SourceFiles = new() { sourceFile },
                SignalCount = r.InputSignals.Count,
            };

            foreach (var f in r.InputFrames)
            {
                cfg.Frames.Add(new InputFrameInfo
                {
                    FrameIndex = f.FrameIndex,
                    CanId = f.CanId,
                    CanIdHex = f.CanIdHex,
                    IsCanFd = f.IsCanFd,
                    DataLength = f.DataLength,
                    ArrayName = f.ArrayName,
                });
            }

            foreach (var s in r.InputSignals)
            {
                cfg.Signals.Add(new InputSignalConfig
                {
                    EnumId = s.EnumId,
                    FrameIndex = s.FrameIndex,
                    ByteIdx = s.ByteIdx,
                    BitOffset = s.BitOffset,
                    Description = string.Empty,
                });
            }

            return cfg;
        }

        private static OutputFrameConfig BuildOutputConfig(ParsedIoResult r, string sourceFile, string now)
        {
            var cfg = new OutputFrameConfig
            {
                GeneratedAt = now,
                SourceFiles = new() { sourceFile },
                SignalCount = r.OutputSignals.Count,
            };

            foreach (var tf in r.OutputTestFrames)
            {
                cfg.TestFrames.Add(new OutputTestFrameInfo
                {
                    TestFrameIndex = tf.TestFrameIndex,
                    CanId = tf.CanId,
                    CanIdHex = tf.CanIdHex,
                    IsCanFd = tf.IsCanFd,
                    DataLength = tf.DataLength,
                    ArrayName = tf.ArrayName,
                });
            }

            foreach (var f in r.OutputMonitorFrames)
            {
                cfg.Frames.Add(new OutputFrameInfo
                {
                    FrameIndex = f.FrameIndex,
                    CanId = f.CanId,
                    CanIdHex = f.CanIdHex,
                    IsCanFd = f.IsCanFd,
                    DataLength = f.DataLength,
                    ArrayName = f.ArrayName,
                });
            }

            foreach (var s in r.OutputSignals)
            {
                cfg.Signals.Add(new OutputSignalConfig
                {
                    EnumId = s.EnumId,
                    IsPwm = s.IsPwm,
                    TestFrameIndex = s.TestFrameIndex,
                    TestByteIdx = s.TestByteIdx < 0 ? 0 : s.TestByteIdx,
                    TestBitOffset = s.TestBitOffset < 0 ? 0 : s.TestBitOffset,
                    FrameIndex = s.FrameIndex,
                    MonitorByteIdx = s.MonitorByteIdx < 0 ? 0 : s.MonitorByteIdx,
                    MonitorBitOffset = s.MonitorBitOffset < 0 ? 0 : s.MonitorBitOffset,
                    Description = string.Empty,
                });
            }

            return cfg;
        }

        private static AnalogFrameConfig BuildAnalogConfig(ParsedIoResult r, string sourceFile, string now)
        {
            var cfg = new AnalogFrameConfig
            {
                GeneratedAt = now,
                SourceFiles = new() { sourceFile },
                SignalCount = r.AdcSignals.Count,
            };

            foreach (var f in r.AdcFrames)
            {
                cfg.Frames.Add(new InputFrameInfo
                {
                    FrameIndex = f.FrameIndex,
                    CanId = f.CanId,
                    CanIdHex = f.CanIdHex,
                    IsCanFd = f.IsCanFd,
                    DataLength = f.DataLength,
                    ArrayName = f.ArrayName,
                });
            }

            foreach (var s in r.AdcSignals)
            {
                cfg.Signals.Add(new AnalogSignalConfig
                {
                    EnumId = s.EnumId,
                    AdcType = s.AdcType,
                    FrameIndex = s.FrameIndex,
                    ByteIdx = s.ByteIdx,
                    BitOffset = s.BitOffset,
                    Description = string.Empty,
                });
            }

            return cfg;
        }

        // ───────────────────────────────────────────────────── JSON 写盘（原子写）

        private static async Task WriteJsonAsync<T>(string path, T data, CancellationToken ct)
        {
            string json = JsonSerializer.Serialize(data, _jsonWriteOptions);
            ct.ThrowIfCancellationRequested();

            // 临时文件 + 原子替换，避免写一半被中断造成损坏
            string tmp = path + ".tmp";
            await File.WriteAllTextAsync(tmp, json, new UTF8Encoding(false), ct);
            ct.ThrowIfCancellationRequested();

            if (File.Exists(path))
                File.Replace(tmp, path, null);
            else
                File.Move(tmp, path);
        }

        // ───────────────────────────────────────────────────── 辅助

        private static void ValidateFileSize(string path)
        {
            var fi = new FileInfo(path);
            if (fi.Length > MaxFileSizeBytes)
                throw new InvalidOperationException($"文件大小 {fi.Length / 1024.0 / 1024.0:F1} MB 超过限制 {MaxFileSizeBytes / 1024 / 1024} MB");
        }

        // ───────────────────────────────────────────────────── 导航/生命周期

        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            LogInfo($"[{nameof(HwaJsonGenerationViewModel)}] OnNavigatedTo — 页面激活");
        }

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;

        /// <summary>IRegionMemberLifetime：页面是否持久化缓存</summary>
        public bool KeepAlive => false;

        public void OnNavigatedFrom(NavigationContext navigationContext)
        {
            // 规则 11.3：离开页面——取消在途解析/生成 + 失效代际，杜绝 zombie 续体写已销毁 VM
            CancelInFlightWork();
            _activationScope.Leave();
            LogInfo($"[{nameof(HwaJsonGenerationViewModel)}] OnNavigatedFrom — 页面失活");
        }

        public void Destroy()
        {
            LogWarn($"[{nameof(HwaJsonGenerationViewModel)}] Destroy — ViewModel 被销毁");
            // 规则 11.3：销毁兜底——取消在途操作 + 失效代际（OnNavigatedFrom 未触发时）
            CancelInFlightWork();
            _activationScope.Leave();
            _lastResult = null;

            // Warnings 为 ObservableCollection，Clear 会触发 CollectionChanged 通知（订阅者异常会向上传播），
            // 无法归入容忍语境，按非容忍处理——致命异常不吞，其余记录后继续（AGENTS §5.2）
            try { Warnings.Clear(); }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw; // 致命异常不吞，交全局防线（AGENTS §5.2）
                LogWarn($"[{nameof(HwaJsonGenerationViewModel)}] Destroy 清空告警列表异常：{ex.Message}");
            }
        }

        /// <summary>
        /// 取消在途解析/生成并释放 CTS（规则 11.3）：导航离开/销毁时调用。
        /// M-20 修复：先 Cancel 再 Dispose，并防御 ObjectDisposedException。
        /// </summary>
        private void CancelInFlightWork()
        {
            var cts = _cts;
            _cts = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch (ObjectDisposedException) { }
                try { cts.Dispose(); } catch (ObjectDisposedException) { }
            }
        }
    }
}
