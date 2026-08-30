using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Data;
using Microsoft.Win32;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Navigation.Regions;
using Allinone.Globals;
using Allinone.Services;
using Allinone.Services.Excel;
using Allinone.Services.Excel.Common;

namespace Allinone.ViewModels
{
    /// <summary>
    /// CDD 模块信号拆分 + 源文件映射 ViewModel。
    /// <para><b>功能链路：</b></para>
    /// <list type="number">
    /// <item>拖入 Model SignalList（如 B70KS_Model_SignalList_R.xlsx），遍历所有 Sheet 解析输入 / 输出信号；</item>
    /// <item>依据 Input Remark / Output Remark 列的 <c>#CDD_XXX#</c> 标记确定信号所属 CDD 模块；</item>
    /// <item>导出新 Excel：Sheet 以 CDD 模块命名，每个 Sheet 先列全部输入信号、再列全部输出信号；</item>
    /// <item>拖入 .c / .h 文件或文件夹（可多次追加），扫描所有 CDD 模块信号在源码中的映射情况；</item>
    /// <item>导出映射结果 Excel（同样按 CDD 模块分 Sheet，标注每条信号是否映射及命中文件）。</item>
    /// </list>
    /// <para><b>映射数据源说明：</b>映射扫描基于内存中解析得到的拆分结果，它与「刚导出的 Excel」内容一致
    /// （该 Excel 即该结果的物化），避免因回读文件、依赖列顺序而引入额外脆弱性。</para>
    /// </summary>
    public class CddSignalMappingViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime
    {
        private readonly ICddSignalSplitterService _splitter;
        private readonly ISourceSignalMappingService _mappingService;
        private readonly IExcelService _excelService;
        private readonly ILogService _log;

        private string _signalListPath = string.Empty;
        private bool _isBusy;
        private string _statusText = "请拖入 Model SignalList Excel 文件";
        private string _mappingStatusText = "请拖入 .c / .h 文件或文件夹，再执行映射扫描";

        /// <summary>解析结果（解析完成时产生；输入文件变更时置 null，联动禁用导出按钮）。</summary>
        private CddSignalSplitResult? _splitResult;

        /// <summary>映射结果（扫描完成时产生）。</summary>
        private SourceMappingResult? _mappingResult;

        /// <summary>上次导出的拆分表路径（供用户核对「刚输出的 Excel 文件」）。</summary>
        private string _exportedSplitPath = string.Empty;

        /// <summary>解析的取消令牌源（导航离开时 Cancel，中断进行中的解析）。</summary>
        private CancellationTokenSource? _parseCts;

        /// <summary>映射扫描的取消令牌源。</summary>
        private CancellationTokenSource? _scanCts;

        /// <summary>导出（拆分表 / 映射结果）的取消令牌源。</summary>
        private CancellationTokenSource? _exportCts;

        /// <summary>未归类到任何 CDD 模块的信号所在 Sheet 名称。</summary>
        private const string UnclassifiedSheetName = "未分类";

        [Conditional("ENABLE_LOG_CDDSIGNALMAPPING")]
        private void LogDebug(string message) => _log.Debug(message);
        [Conditional("ENABLE_LOG_CDDSIGNALMAPPING")]
        private void LogInfo(string message) => _log.Info(message);
        [Conditional("ENABLE_LOG_CDDSIGNALMAPPING")]
        private void LogWarn(string message) => _log.Warn(message);
        private void LogError(string message) => _log.Error(message);
        private void LogError(Exception ex, string message) => _log.Error(ex, message);

        public CddSignalMappingViewModel(
            ICddSignalSplitterService splitter,
            ISourceSignalMappingService mappingService,
            IExcelService excelService,
            ILogService log)
        {
            _splitter = splitter ?? throw new ArgumentNullException(nameof(splitter));
            _mappingService = mappingService ?? throw new ArgumentNullException(nameof(mappingService));
            _excelService = excelService ?? throw new ArgumentNullException(nameof(excelService));
            _log = log ?? throw new ArgumentNullException(nameof(log));

            SelectSignalListCommand = new DelegateCommand(OnSelectSignalList);
            DropSignalListCommand = new DelegateCommand<string[]>(OnDropSignalList);
            ParseCommand = new DelegateCommand(OnParseAsync)
                .ObservesProperty(() => IsBusy)
                .ObservesProperty(() => SignalListPath);
            ExportSplitCommand = new DelegateCommand(OnExportSplitAsync)
                .ObservesProperty(() => IsBusy)
                .ObservesProperty(() => IsExportSplitEnabled);

            SelectSourcesCommand = new DelegateCommand(OnSelectSourcesAsync);
            DropSourcesCommand = new DelegateCommand<string[]>(OnDropSourcesAsync);
            ClearSourcesCommand = new DelegateCommand(OnClearSources)
                .ObservesProperty(() => IsBusy);
            ScanMappingCommand = new DelegateCommand(OnScanMappingAsync)
                .ObservesProperty(() => IsBusy)
                .ObservesProperty(() => IsScanEnabled);
            ExportMappingCommand = new DelegateCommand(OnExportMappingAsync)
                .ObservesProperty(() => IsBusy)
                .ObservesProperty(() => IsExportMappingEnabled);

            MappingRecordsView = CollectionViewSource.GetDefaultView(MappingRecords);
            MappingRecordsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SourceMappingRecord.CddModule)));
            MappingRecordsView.SortDescriptions.Add(new SortDescription(nameof(SourceMappingRecord.SignalType), ListSortDirection.Ascending));

            MappingRecords.CollectionChanged += OnMappingRecordsCollectionChanged;
        }

        // ───────────────────────────────────────────────────────────── 属性

        /// <summary>SignalList Excel 文件路径。</summary>
        public string SignalListPath
        {
            get => _signalListPath;
            set
            {
                if (SetProperty(ref _signalListPath, value))
                {
                    // 输入文件变更 → 旧解析结果失效（导出必须基于当前文件重新解析）
                    _splitResult = null;
                    _mappingResult = null;
                    RaisePropertyChanged(nameof(IsParseEnabled));
                    RaisePropertyChanged(nameof(IsExportSplitEnabled));
                    RaisePropertyChanged(nameof(IsScanEnabled));
                    RaisePropertyChanged(nameof(IsExportMappingEnabled));
                    RaisePropertyChanged(nameof(SignalListHintText));
                }
            }
        }

        /// <summary>SignalList 拖拽区提示文本。</summary>
        public string SignalListHintText
        {
            get => string.IsNullOrWhiteSpace(SignalListPath) ? "Select The Model SignalList Excel File" : Path.GetFileName(SignalListPath);
        }

        public bool IsBusy
        {
            get => _isBusy;
            set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    RaisePropertyChanged(nameof(IsParseEnabled));
                    RaisePropertyChanged(nameof(IsExportSplitEnabled));
                    RaisePropertyChanged(nameof(IsScanEnabled));
                    RaisePropertyChanged(nameof(IsExportMappingEnabled));
                }
            }
        }

        /// <summary>解析 / 导出状态文本。</summary>
        public string StatusText
        {
            get => _statusText;
            set => SetProperty(ref _statusText, value);
        }

        /// <summary>映射扫描状态文本。</summary>
        public string MappingStatusText
        {
            get => _mappingStatusText;
            set => SetProperty(ref _mappingStatusText, value);
        }

        /// <summary>上次导出的拆分表文件名（空则显示占位提示）。</summary>
        public string ExportedSplitText
        {
            get => string.IsNullOrWhiteSpace(_exportedSplitPath) ? "尚未导出" : Path.GetFileName(_exportedSplitPath);
        }

        /// <summary>源文件 / 文件夹路径集合（支持多次拖拽追加）。</summary>
        public ObservableCollection<string> SourcePaths { get; } = new();

        /// <summary>源文件区提示文本。</summary>
        public string SourceHintText => SourcePaths.Count == 0
            ? "拖拽 .c / .h 文件或文件夹到此处"
            : $"已加入 {SourcePaths.Count} 项";

        public string RecordCountText => _splitResult == null
            ? "尚未解析"
            : $"{_splitResult.ModuleNames.Count} 个 CDD 模块 | 输入 {_splitResult.InputCount} | 输出 {_splitResult.OutputCount} | 未分类 {_splitResult.UnclassifiedCount}";

        public string MappingCountText => _mappingResult == null
            ? "尚未扫描"
            : $"已映射 {_mappingResult.MappedCount} | 未映射 {_mappingResult.UnmappedCount} | 合计 {_mappingResult.Records.Count}";

        // 批量填充：单次 CollectionChanged 通知，避免 O(n²) 重算
        public BatchObservableCollection<SourceMappingRecord> MappingRecords { get; } = new();

        public ICollectionView MappingRecordsView { get; }

        public bool IsParseEnabled => !IsBusy && !string.IsNullOrWhiteSpace(SignalListPath);
        public bool IsExportSplitEnabled => !IsBusy && _splitResult != null && _splitResult.Signals.Count > 0;
        public bool IsScanEnabled => !IsBusy && _splitResult != null && SourcePaths.Count > 0;
        public bool IsExportMappingEnabled => !IsBusy && _mappingResult != null && MappingRecords.Count > 0;

        // ───────────────────────────────────────────────────────────── 命令

        public DelegateCommand SelectSignalListCommand { get; }
        public DelegateCommand<string[]> DropSignalListCommand { get; }
        public DelegateCommand ParseCommand { get; }
        public DelegateCommand ExportSplitCommand { get; }

        public DelegateCommand SelectSourcesCommand { get; }
        public DelegateCommand<string[]> DropSourcesCommand { get; }
        public DelegateCommand ClearSourcesCommand { get; }
        public DelegateCommand ScanMappingCommand { get; }
        public DelegateCommand ExportMappingCommand { get; }

        private void OnMappingRecordsCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            RaisePropertyChanged(nameof(IsExportMappingEnabled));
            RaisePropertyChanged(nameof(MappingCountText));
        }

        // ───────────────────────────────────────────────────────────── 命令实现

        private void OnSelectSignalList()
        {
            var dialog = new OpenFileDialog
            {
                Filter = "Excel Files (*.xlsx;*.xls)|*.xlsx;*.xls|All Files (*.*)|*.*",
                Title = "Select Model SignalList Excel File",
                Multiselect = false
            };

            if (dialog.ShowDialog() == true)
                SignalListPath = dialog.FileName;
        }

        private void OnDropSignalList(string[]? files)
        {
            if (files == null || files.Length == 0) return;

            var excelFile = files.FirstOrDefault(f =>
                f.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".xls", StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrEmpty(excelFile))
                SignalListPath = excelFile;
        }

        // async void 包装器：作为 DelegateCommand 的 Action 入口，确保未捕获异常不会导致进程崩溃
        private async void OnSelectSourcesAsync()
        {
            var dialog = new OpenFileDialog
            {
                Filter = "Source Files (*.c;*.h)|*.c;*.h|All Files (*.*)|*.*",
                Title = "Select .c / .h Files",
                Multiselect = true
            };

            if (dialog.ShowDialog() != true) return;

            try
            {
                await AppendSourcesAsync(dialog.FileNames);
            }
            catch (Exception ex)
            {
                LogError(ex, "OnSelectSourcesAsync 未捕获异常");
            }
        }

        /// <summary>拖拽加入源文件 / 文件夹（支持多次拖拽、自动去重）。</summary>
        // async void 包装器：作为 DelegateCommand 的 Action 入口
        private async void OnDropSourcesAsync(string[]? paths)
        {
            try
            {
                await AppendSourcesAsync(paths);
            }
            catch (Exception ex)
            {
                LogError(ex, "OnDropSourcesAsync 未捕获异常");
            }
        }

        /// <summary>
        /// 追加源文件 / 文件夹（支持多次拖拽、自动去重）。
        /// <para>路径存在性校验会访问文件系统（拖入项可能是网络路径，单次可达数百毫秒），
        /// 因此放到线程池执行，避免阻塞 UI 线程；校验完成后再回到 UI 线程更新集合。</para>
        /// </summary>
        private async Task AppendSourcesAsync(IEnumerable<string>? paths)
        {
            if (paths == null) return;

            var candidates = paths
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (candidates.Count == 0) return;

            var existing = await Task.Run(() =>
                candidates.Where(p => Directory.Exists(p) || File.Exists(p)).ToList());

            foreach (var path in candidates.Except(existing, StringComparer.OrdinalIgnoreCase))
                LogWarn($"映射源路径不存在，已忽略: {path}");

            int added = 0;
            foreach (var path in existing)
            {
                if (SourcePaths.Contains(path)) continue;

                SourcePaths.Add(path);
                added++;
            }

            if (added > 0)
            {
                // 源文件集合变化 → 先前映射结果失效，需重新扫描
                _mappingResult = null;
                RaisePropertyChanged(nameof(SourceHintText));
                RaisePropertyChanged(nameof(IsScanEnabled));
                RaisePropertyChanged(nameof(IsExportMappingEnabled));
                MappingStatusText = $"已加入 {SourcePaths.Count} 项源文件 / 文件夹，可执行映射扫描";
            }
        }

        private void OnClearSources()
        {
            if (SourcePaths.Count == 0) return;

            SourcePaths.Clear();
            _mappingResult = null;
            MappingRecords.Clear();
            RaisePropertyChanged(nameof(SourceHintText));
            RaisePropertyChanged(nameof(IsScanEnabled));
            RaisePropertyChanged(nameof(IsExportMappingEnabled));
            MappingStatusText = "已清空源文件列表";
        }

        // async void 包装器：作为 DelegateCommand 的 Action 入口，确保 Core 中未捕获的异常不会导致进程崩溃
        private async void OnParseAsync()
        {
            try
            {
                await OnParseAsyncCore();
            }
            catch (Exception ex)
            {
                LogError(ex, "OnParseAsync 未捕获异常");
            }
        }

        private async Task OnParseAsyncCore()
        {
            if (string.IsNullOrWhiteSpace(SignalListPath))
            {
                LogWarn("解析中止：未选择 SignalList 文件");
                StatusText = "请先选择 SignalList Excel 文件";
                return;
            }
            // 取消上次未完成的解析（防止用户快速双击触发两个并发解析）
            _parseCts?.Cancel();
            _parseCts?.Dispose();

            // 局部变量 + ReferenceEquals 守卫，避免旧解析的 finally 块误销毁新解析的 CTS
            var cts = new CancellationTokenSource();
            _parseCts = cts;

            try
            {
                IsBusy = true;
                StatusText = "正在解析 SignalList...";

                string snapshotPath = SignalListPath;

                // 文件存在性校验放到线程池：路径可能位于网络驱动器，单次可达数百毫秒，
                // 直接在 UI 线程调用会阻塞界面
                if (!await Task.Run(() => File.Exists(snapshotPath), cts.Token))
                {
                    LogWarn($"解析中止：文件不存在 {snapshotPath}");
                    StatusText = "文件不存在";
                    return;
                }

                var result = await _splitter.SplitByCddModuleAsync(snapshotPath, cts.Token);

                if (!ReferenceEquals(_parseCts, cts) || cts.IsCancellationRequested)
                    return;

                // 异步完成后校验路径是否仍与快照一致，不一致则丢弃结果
                if (!string.Equals(snapshotPath, SignalListPath, StringComparison.Ordinal))
                {
                    LogWarn("解析结果丢弃：异步处理期间输入文件已变更");
                    StatusText = "解析已丢弃：输入文件在处理期间被修改，请重新解析";
                    _splitResult = null;
                    return;
                }

                _splitResult = result;
                _mappingResult = null;

                // 解析结果仅保留在 _splitResult 供导出 / 映射扫描使用，不再填充界面集合
                MappingRecords.Clear();

                RaisePropertyChanged(nameof(IsExportSplitEnabled));
                RaisePropertyChanged(nameof(IsScanEnabled));
                RaisePropertyChanged(nameof(RecordCountText));

                StatusText = $"解析完成：{result.ModuleNames.Count} 个 CDD 模块，输入 {result.InputCount} / 输出 {result.OutputCount}，未分类 {result.UnclassifiedCount}，共 {result.Signals.Count} 条";
                LogInfo($"CDD 拆分解析完成: {result.Signals.Count} 条，模块 {result.ModuleNames.Count} 个（输入 {result.InputCount}，输出 {result.OutputCount}，未分类 {result.UnclassifiedCount}）");
            }
            catch (OperationCanceledException)
            {
                if (!ReferenceEquals(_parseCts, cts)) return;
                LogInfo("解析已取消");
                StatusText = "解析已取消";
                _splitResult = null;
            }
            catch (Exception ex)
            {
                if (!ReferenceEquals(_parseCts, cts)) return;
                LogError(ex, "解析 SignalList 失败");
                _splitResult = null;
                StatusText = $"解析失败: {ex.Message}";
            }
            finally
            {
                cts.Dispose();
                if (ReferenceEquals(_parseCts, cts))
                {
                    _parseCts = null;
                    IsBusy = false;
                }
            }
        }

        // async void 包装器：作为 DelegateCommand 的 Action 入口
        private async void OnExportSplitAsync()
        {
            try
            {
                await OnExportSplitAsyncCore();
            }
            catch (Exception ex)
            {
                LogError(ex, "OnExportSplitAsync 未捕获异常");
            }
        }

        private async Task OnExportSplitAsyncCore()
        {
            var split = _splitResult;
            if (split == null || split.Signals.Count == 0)
            {
                LogWarn("导出中止：无解析结果");
                StatusText = "请先解析 SignalList";
                return;
            }

            var dialog = new SaveFileDialog
            {
                Filter = "Excel Files (*.xlsx)|*.xlsx",
                Title = "Export CDD Module Signals Excel",
                DefaultExt = ".xlsx",
                FileName = $"CDD_Module_Signals_{DateTime.Now:yyyyMMddHHmmss}.xlsx"
            };

            if (dialog.ShowDialog() != true)
            {
                LogInfo("导出取消（用户取消）");
                return;
            }

            // 取消上次未完成的导出（防止用户快速双击触发两个并发导出写同一文件）
            _exportCts?.Cancel();
            _exportCts?.Dispose();

            // 局部变量 + ReferenceEquals 守卫，避免旧导出的 finally 块误销毁新导出的 CTS
            var cts = new CancellationTokenSource();
            _exportCts = cts;

            try
            {
                IsBusy = true;
                StatusText = "正在导出 CDD 模块拆分表...";

                // 汇总统计与分模块行构建属 CPU 密集操作：SignalList 常达上万条信号，
                // 若在 UI 线程按模块逐次遍历全表（原实现 O(模块数 × 信号数)）会造成明显卡顿，故放到线程池
                var (summaryRows, moduleSheets) = await Task.Run(() => BuildSplitSheets(split), cts.Token);

                if (!ReferenceEquals(_exportCts, cts) || cts.IsCancellationRequested) return;

                var summaryColumns = new List<ExcelColumnMapping<CddModuleSummaryRow>>
                {
                    new("CDD模块", x => x.CddModule) { Width = 24 },
                    new("输入信号数", x => x.InputCount) { Width = 12 },
                    new("输出信号数", x => x.OutputCount) { Width = 12 },
                    new("合计", x => x.TotalCount) { Width = 10 }
                };

                await _excelService.ExportListToExcelAsync(summaryRows, dialog.FileName, summaryColumns, "汇总");

                // === 各 CDD 模块 Sheet：先所有输入信号，再所有输出信号 ===
                var signalColumns = BuildSignalColumns();
                foreach (var sheet in moduleSheets)
                {
                    if (cts.IsCancellationRequested) return;
                    await _excelService.AppendListToExcelAsync(sheet.Rows, dialog.FileName, signalColumns, sheet.SheetName);
                }

                _exportedSplitPath = dialog.FileName;
                RaisePropertyChanged(nameof(ExportedSplitText));
                StatusText = $"已导出: {dialog.FileName}（{moduleSheets.Count} 个 Sheet，输入 {split.InputCount} / 输出 {split.OutputCount}）";
                LogInfo($"CDD 模块拆分表导出成功: {dialog.FileName}（{moduleSheets.Count} 个 Sheet）");
            }
            catch (OperationCanceledException)
            {
                if (!ReferenceEquals(_exportCts, cts)) return;
                LogInfo("导出已取消");
                StatusText = "导出已取消";
            }
            catch (Exception ex)
            {
                if (!ReferenceEquals(_exportCts, cts)) return;
                LogError(ex, "导出 CDD 模块拆分表失败");
                StatusText = $"导出失败: {ex.Message}";
            }
            finally
            {
                cts.Dispose();
                if (ReferenceEquals(_exportCts, cts))
                {
                    _exportCts = null;
                    IsBusy = false;
                }
            }
        }

        // async void 包装器：作为 DelegateCommand 的 Action 入口
        private async void OnScanMappingAsync()
        {
            try
            {
                await OnScanMappingAsyncCore();
            }
            catch (Exception ex)
            {
                LogError(ex, "OnScanMappingAsync 未捕获异常");
            }
        }

        private async Task OnScanMappingAsyncCore()
        {
            var split = _splitResult;
            if (split == null)
            {
                LogWarn("映射扫描中止：无解析结果");
                MappingStatusText = "请先解析 SignalList";
                return;
            }
            if (SourcePaths.Count == 0)
            {
                LogWarn("映射扫描中止：未加入源文件");
                MappingStatusText = "请先拖入 .c / .h 文件或文件夹";
                return;
            }

            _scanCts?.Cancel();
            _scanCts?.Dispose();

            var cts = new CancellationTokenSource();
            _scanCts = cts;

            try
            {
                IsBusy = true;
                MappingStatusText = "正在扫描源文件映射...";

                var sources = SourcePaths.ToArray();
                var result = await _mappingService.ScanAsync(split, sources, cts.Token);

                if (!ReferenceEquals(_scanCts, cts) || cts.IsCancellationRequested)
                    return;

                _mappingResult = result;
                MappingRecords.Clear();
                MappingRecords.AddRange(result.Records);

                RaisePropertyChanged(nameof(IsExportMappingEnabled));
                RaisePropertyChanged(nameof(MappingCountText));

                MappingStatusText = $"映射完成：已映射 {result.MappedCount} / 未映射 {result.UnmappedCount}（合计 {result.Records.Count}）";
                LogInfo($"源文件映射扫描完成: 已映射 {result.MappedCount}，未映射 {result.UnmappedCount}，合计 {result.Records.Count}");
            }
            catch (OperationCanceledException)
            {
                if (!ReferenceEquals(_scanCts, cts)) return;
                LogInfo("映射扫描已取消");
                MappingStatusText = "映射扫描已取消";
                _mappingResult = null;
            }
            catch (Exception ex)
            {
                if (!ReferenceEquals(_scanCts, cts)) return;
                LogError(ex, "映射扫描失败");
                MappingRecords.Clear();
                _mappingResult = null;
                MappingStatusText = $"映射扫描失败: {ex.Message}";
            }
            finally
            {
                cts.Dispose();
                if (ReferenceEquals(_scanCts, cts))
                {
                    _scanCts = null;
                    IsBusy = false;
                }
            }
        }

        // async void 包装器：作为 DelegateCommand 的 Action 入口
        private async void OnExportMappingAsync()
        {
            try
            {
                await OnExportMappingAsyncCore();
            }
            catch (Exception ex)
            {
                LogError(ex, "OnExportMappingAsync 未捕获异常");
            }
        }

        private async Task OnExportMappingAsyncCore()
        {
            var mapping = _mappingResult;
            if (mapping == null || mapping.Records.Count == 0)
            {
                LogWarn("映射导出中止：无扫描结果");
                MappingStatusText = "请先执行映射扫描";
                return;
            }

            var dialog = new SaveFileDialog
            {
                Filter = "Excel Files (*.xlsx)|*.xlsx",
                Title = "Export Signal Mapping Result Excel",
                DefaultExt = ".xlsx",
                FileName = $"CDD_Signal_Mapping_{DateTime.Now:yyyyMMddHHmmss}.xlsx"
            };

            if (dialog.ShowDialog() != true)
            {
                LogInfo("映射导出取消（用户取消）");
                return;
            }

            // 取消上次未完成的导出（防止用户快速双击触发两个并发导出写同一文件）
            _exportCts?.Cancel();
            _exportCts?.Dispose();

            // 局部变量 + ReferenceEquals 守卫，避免旧导出的 finally 块误销毁新导出的 CTS
            var cts = new CancellationTokenSource();
            _exportCts = cts;

            try
            {
                IsBusy = true;
                MappingStatusText = "正在导出映射结果表...";

                // 汇总统计与分模块行构建放到线程池：与拆分表同理，避免在 UI 线程逐模块遍历全表
                var (summaryRows, mappingSheets) = await Task.Run(() => BuildMappingSheets(mapping), cts.Token);

                if (!ReferenceEquals(_exportCts, cts) || cts.IsCancellationRequested) return;

                var summaryColumns = new List<ExcelColumnMapping<CddModuleSummaryRow>>
                {
                    new("CDD模块", x => x.CddModule) { Width = 24 },
                    new("输入信号数", x => x.InputCount) { Width = 12 },
                    new("输出信号数", x => x.OutputCount) { Width = 12 },
                    new("合计", x => x.TotalCount) { Width = 10 }
                };

                await _excelService.ExportListToExcelAsync(summaryRows, dialog.FileName, summaryColumns, "汇总");

                // === 各 CDD 模块 Sheet：输入在前、输出在后 ===
                var mappingColumns = new List<ExcelColumnMapping<SourceMappingExportRow>>
                {
                    new("No", x => x.No) { Width = 6 },
                    new("信号类型", x => x.SignalType) { Width = 10 },
                    new("信号名", x => x.SignalName) { Width = 45 },
                    new("数据类型", x => x.DataType) { Width = 30 },
                    new("说明", x => x.Description) { Width = 40 },
                    new("是否映射", x => x.IsMappedText) { Width = 10 },
                    new("命中文件", x => x.FirstMatchedFile) { Width = 45 },
                    new("命中文件数", x => x.MatchCount) { Width = 12 }
                };

                foreach (var sheet in mappingSheets)
                {
                    if (cts.IsCancellationRequested) return;
                    await _excelService.AppendListToExcelAsync(sheet.Rows, dialog.FileName, mappingColumns, sheet.SheetName);
                }

                MappingStatusText = $"已导出: {dialog.FileName}（{mappingSheets.Count} 个 Sheet，已映射 {mapping.MappedCount} / 未映射 {mapping.UnmappedCount}）";
                LogInfo($"映射结果导出成功: {dialog.FileName}（{mappingSheets.Count} 个 Sheet，已映射 {mapping.MappedCount}，未映射 {mapping.UnmappedCount}）");
            }
            catch (OperationCanceledException)
            {
                if (!ReferenceEquals(_exportCts, cts)) return;
                LogInfo("映射结果导出已取消");
                MappingStatusText = "导出已取消";
            }
            catch (Exception ex)
            {
                if (!ReferenceEquals(_exportCts, cts)) return;
                LogError(ex, "导出映射结果失败");
                MappingStatusText = $"导出失败: {ex.Message}";
            }
            finally
            {
                cts.Dispose();
                if (ReferenceEquals(_exportCts, cts))
                {
                    _exportCts = null;
                    IsBusy = false;
                }
            }
        }

        // ───────────────────────────────────────────────────────────── 私有辅助

        /// <summary>构建信号导出列映射。</summary>
        private static List<ExcelColumnMapping<CddSignalExportRow>> BuildSignalColumns()
        {
            return new List<ExcelColumnMapping<CddSignalExportRow>>
            {
                new("No", x => x.No) { Width = 6 },
                new("信号类型", x => x.SignalType) { Width = 10 },
                new("信号名", x => x.SignalName) { Width = 45 },
                new("数据类型", x => x.DataType) { Width = 30 },
                new("说明", x => x.Description) { Width = 40 },
                new("详细说明", x => x.DetailDescription) { Width = 50 },
                new("特殊接口处理", x => x.SpecialProcessing) { Width = 40 },
                new("源Sheet", x => x.SourceSheet) { Width = 20 },
                new("Remark", x => x.Remark) { Width = 30 }
            };
        }

        /// <summary>构建信号导出行：先全部输入信号，再全部输出信号。</summary>
        private static List<CddSignalExportRow> BuildSignalRows(IEnumerable<CddSignalRecord> signals)
        {
            var list = signals.ToList();
            var rows = new List<CddSignalExportRow>(list.Count);
            int no = 0;

            foreach (var s in list.Where(x => x.SignalType == SignalType.Input))
                rows.Add(ToExportRow(s, ++no));

            foreach (var s in list.Where(x => x.SignalType == SignalType.Output))
                rows.Add(ToExportRow(s, ++no));

            return rows;
        }

        private static CddSignalExportRow ToExportRow(CddSignalRecord s, int no)
        {
            return new CddSignalExportRow
            {
                No = no,
                SignalType = s.SignalType == SignalType.Input ? "输入" : "输出",
                SignalName = s.SignalName,
                DataType = s.DataType,
                Description = s.Description,
                DetailDescription = s.DetailDescription,
                SpecialProcessing = s.SpecialProcessing,
                SourceSheet = s.SourceSheet,
                Remark = s.Remark
            };
        }

        /// <summary>构建映射导出行：先全部输入信号，再全部输出信号。</summary>
        private static List<SourceMappingExportRow> BuildMappingRows(IEnumerable<SourceMappingRecord> records)
        {
            var list = records.ToList();
            var rows = new List<SourceMappingExportRow>(list.Count);
            int no = 0;

            foreach (var r in list.Where(x => x.SignalType == SignalType.Input))
                rows.Add(ToMappingRow(r, ++no));

            foreach (var r in list.Where(x => x.SignalType == SignalType.Output))
                rows.Add(ToMappingRow(r, ++no));

            return rows;
        }

        private static SourceMappingExportRow ToMappingRow(SourceMappingRecord r, int no)
        {
            return new SourceMappingExportRow
            {
                No = no,
                SignalType = r.SignalType == SignalType.Input ? "输入" : "输出",
                SignalName = r.SignalName,
                DataType = r.DataType,
                Description = r.Description,
                IsMappedText = r.IsMapped ? "是" : "否",
                FirstMatchedFile = r.FirstMatchedFile,
                MatchCount = r.MatchCount
            };
        }

        /// <summary>
        /// 规范化 Excel Sheet 名称：剔除非法字符（: \ / ? * [ ]）并截断到 31 字符（Excel 上限）。
        /// </summary>
        private static string SanitizeSheetName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return UnclassifiedSheetName;

            var invalid = new[] { ':', '\\', '/', '?', '*', '[', ']' };
            var sb = new StringBuilder(name.Length);
            foreach (var c in name.Trim())
            {
                sb.Append(invalid.Contains(c) ? '_' : c);
                if (sb.Length >= 31) break;
            }

            var result = sb.ToString();
            return string.IsNullOrWhiteSpace(result) ? UnclassifiedSheetName : result;
        }

        /// <summary>待导出的拆分表 Sheet 数据（在线程池中构建）。</summary>
        private sealed record ModuleSheet(string SheetName, List<CddSignalExportRow> Rows);

        /// <summary>待导出的映射结果 Sheet 数据（在线程池中构建）。</summary>
        private sealed record MappingSheet(string SheetName, List<SourceMappingExportRow> Rows);

        /// <summary>
        /// 构建拆分表导出数据：按 CDD 模块<b>一次性分组</b>（O(n)），生成汇总行与各模块 Sheet 行。
        /// <para>仅在线程池中调用。原实现对每个模块各遍历一次全表，复杂度 O(模块数 × 信号数)；
        /// SignalList 常达上万条信号、数十个模块，在 UI 线程执行会造成明显卡顿。</para>
        /// </summary>
        private static (List<CddModuleSummaryRow> Summary, List<ModuleSheet> Sheets) BuildSplitSheets(CddSignalSplitResult split)
        {
            // CddModule 为 null / 空时统一归入「未分类」
            var byModule = split.Signals
                .GroupBy(s => s.CddModule ?? string.Empty, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

            var summary = new List<CddModuleSummaryRow>();
            var sheets = new List<ModuleSheet>();

            foreach (var module in split.ModuleNames)
            {
                var records = byModule.GetValueOrDefault(module);
                if (records == null || records.Count == 0) continue;

                summary.Add(CountSignalSummary(module, records));
                sheets.Add(new ModuleSheet(SanitizeSheetName(module), BuildSignalRows(records)));
            }

            // 未分类 Sheet（Remark 无 #CDD_XXX# 标记）
            if (byModule.TryGetValue(string.Empty, out var unclassified) && unclassified.Count > 0)
            {
                summary.Add(CountSignalSummary(UnclassifiedSheetName, unclassified));
                sheets.Add(new ModuleSheet(UnclassifiedSheetName, BuildSignalRows(unclassified)));
            }

            return (summary, sheets);
        }

        private static CddModuleSummaryRow CountSignalSummary(string module, List<CddSignalRecord> records)
        {
            int inputCount = records.Count(x => x.SignalType == SignalType.Input);
            return new CddModuleSummaryRow
            {
                CddModule = module,
                InputCount = inputCount,
                OutputCount = records.Count - inputCount,
                TotalCount = records.Count
            };
        }

        /// <summary>
        /// 构建映射结果导出数据：按 CDD 模块一次性分组（O(n)），同 <see cref="BuildSplitSheets"/>。
        /// </summary>
        private static (List<CddModuleSummaryRow> Summary, List<MappingSheet> Sheets) BuildMappingSheets(SourceMappingResult mapping)
        {
            var byModule = mapping.Records
                .GroupBy(r => r.CddModule ?? string.Empty, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

            var summary = new List<CddModuleSummaryRow>();
            var sheets = new List<MappingSheet>();

            foreach (var module in mapping.ModuleNames)
            {
                var records = byModule.GetValueOrDefault(module ?? string.Empty);
                if (records == null || records.Count == 0) continue;

                var displayName = string.IsNullOrEmpty(module) ? UnclassifiedSheetName : module;
                summary.Add(CountMappingSummary(displayName, records));
                sheets.Add(new MappingSheet(SanitizeSheetName(displayName), BuildMappingRows(records)));
            }

            return (summary, sheets);
        }

        private static CddModuleSummaryRow CountMappingSummary(string displayName, List<SourceMappingRecord> records)
        {
            int inputCount = records.Count(x => x.SignalType == SignalType.Input);
            return new CddModuleSummaryRow
            {
                CddModule = displayName,
                InputCount = inputCount,
                OutputCount = records.Count - inputCount,
                TotalCount = records.Count
            };
        }

        // ───────────────────────────────────────────────────────────── 导航生命周期

        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            LogInfo($"[{nameof(CddSignalMappingViewModel)}] OnNavigatedTo");
        }

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;

        /// <summary>IRegionMemberLifetime：页面不持久化（KeepAlive=false）。</summary>
        public bool KeepAlive => false;

        public void OnNavigatedFrom(NavigationContext navigationContext)
        {
            // 导航离开即取消进行中的解析/扫描/导出（页面 KeepAlive=false，离开即销毁）
            try { _parseCts?.Cancel(); _scanCts?.Cancel(); _exportCts?.Cancel(); } catch (Exception ex) { LogError(ex, "取消进行中的任务失败"); }
            LogInfo($"[{nameof(CddSignalMappingViewModel)}] OnNavigatedFrom");
        }

        public void Destroy()
        {
            try { _parseCts?.Cancel(); _parseCts?.Dispose(); } catch (Exception ex) { LogError(ex, "释放解析 CTS 失败"); }
            try { _scanCts?.Cancel(); _scanCts?.Dispose(); } catch (Exception ex) { LogError(ex, "释放扫描 CTS 失败"); }
            try { _exportCts?.Cancel(); _exportCts?.Dispose(); } catch (Exception ex) { LogError(ex, "释放导出 CTS 失败"); }
            _parseCts = null;
            _scanCts = null;
            _exportCts = null;
            MappingRecords.CollectionChanged -= OnMappingRecordsCollectionChanged;
            LogWarn($"[{nameof(CddSignalMappingViewModel)}] Destroy");
        }
    }
}
