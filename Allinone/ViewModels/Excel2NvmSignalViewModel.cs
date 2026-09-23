using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Data;
using System.Diagnostics;
using Microsoft.Win32;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Navigation.Regions;
using Allinone.Globals;
using Allinone.Services.Excel.Common;
using Allinone.Services;
using Allinone.Services.Excel;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.ViewModels
{
    public class Excel2NvmSignalViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime
    {
        private readonly IE2SignalPipelineService _pipelineService;
        private readonly IExcelService _excelService;
        private readonly ICddE2CodeGeneratorService _cddE2CodeGeneratorService;
        private readonly ILogService _log;

        private string _filePath = string.Empty;
        private string _exportedFilePath = string.Empty;
        private string _rteTypeFilePath = string.Empty;
        private bool _isBusy;
        private string _statusText = "Please select excel files for parsing";

        // === CDD_E2_Cfg.c 代码生成相关 ===
        private string _cddE2ExcelPath = string.Empty;
        private string _generateStatusText = "Please drag CDD_E2_Cfg_Generated.xlsx to generate";
        private byte[] _generatedCCodeBytes = Array.Empty<byte>();

        /// <summary>管道处理结果（解析完成时产生；文件路径变更时置 null，联动禁用导出按钮）。</summary>
        private E2PipelineResult? _pipelineResult;

        /// <summary>管道解析的取消令牌源（导航离开时 Cancel，中断进行中的解析）。</summary>
        private CancellationTokenSource? _parseCts;

        [Conditional("ENABLE_LOG_EXCEL2NVMSIGNAL")]
        private void LogDebug(string message) => _log.Debug(message);
        [Conditional("ENABLE_LOG_EXCEL2NVMSIGNAL")]
        private void LogInfo(string message) => _log.Info(message);
        [Conditional("ENABLE_LOG_EXCEL2NVMSIGNAL")]
        private void LogWarn(string message) => _log.Warn(message);
        private void LogError(string message) => _log.Error(message);
        private void LogError(Exception ex, string message) => _log.Error(ex, message);

        public string FilePath
        {
            get => _filePath;
            set
            {
                if (SetProperty(ref _filePath, value))
                {
                    // P1-8：输入文件变更 → 旧管道结果失效（导出/生成必须基于当前文件重新解析，
                    // 否则会导出旧文件的数据）；IsExportEnabled 联动禁用
                    _pipelineResult = null;
                    RaisePropertyChanged(nameof(IsParseEnabled));
                    RaisePropertyChanged(nameof(DropHintText));
                    RaisePropertyChanged(nameof(IsExportEnabled));
                }
            }
        }

        /// <summary>
        /// 上次导出的 Excel 文件路径（可选）。解析时读取其 EPRM sheet 的 SWC_E2_WRITE_PORT 列顺序，
        /// 作为本次匹配组的排序基准：已有组按原序，新增组追加到最后。
        /// </summary>
        public string ExportedFilePath
        {
            get => _exportedFilePath;
            set
            {
                if (SetProperty(ref _exportedFilePath, value))
                {
                    // 管道结果失效，需重新解析 SignalList 后才能导出
                    _pipelineResult = null;
                    RaisePropertyChanged(nameof(ExportedDropHintText));
                    RaisePropertyChanged(nameof(IsExportEnabled));
                }
            }
        }

        /// <summary>
        /// Rte_Type.h 头文件路径（可选）。解析时读取其中的结构体定义，导出时用于填充
        /// SWC_E2_VALUE_MEMBER / SWC_E2_VALUE_MEMBER_DATA_TYPE / NV_DATA_TYPE_CALSS 等列。
        /// </summary>
        public string RteTypeFilePath
        {
            get => _rteTypeFilePath;
            set
            {
                if (SetProperty(ref _rteTypeFilePath, value))
                {
                    // 管道结果失效，需重新解析 SignalList 后才能导出
                    _pipelineResult = null;
                    RaisePropertyChanged(nameof(RteTypeDropHintText));
                    RaisePropertyChanged(nameof(IsExportEnabled));
                }
            }
        }

        public bool IsBusy
        {
            get => _isBusy;
            set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    RaisePropertyChanged(nameof(IsParseEnabled));
                    RaisePropertyChanged(nameof(IsExportEnabled));
                    RaisePropertyChanged(nameof(IsGenerateEnabled));
                    RaisePropertyChanged(nameof(IsSaveCCodeEnabled));
                }
            }
        }

        public string StatusText
        {
            get => _statusText;
            set => SetProperty(ref _statusText, value);
        }

        public string DropHintText
        {
            get => string.IsNullOrWhiteSpace(FilePath) ? "Select The Model SignalList Excel File" : Path.GetFileName(FilePath);
        }

        /// <summary>上次导出表拖拽区提示文本：未选择时提示选择，已选择时显示文件名。</summary>
        public string ExportedDropHintText
        {
            get => string.IsNullOrWhiteSpace(ExportedFilePath) ? "Select Previous Exported Excel (optional)" : Path.GetFileName(ExportedFilePath);
        }

        /// <summary>Rte_Type.h 拖拽区提示文本：未选择时提示选择，已选择时显示文件名。</summary>
        public string RteTypeDropHintText
        {
            get => string.IsNullOrWhiteSpace(RteTypeFilePath) ? "Select Rte_Type.h (optional)" : Path.GetFileName(RteTypeFilePath);
        }

        // === CDD_E2_Cfg.c 代码生成相关属性 ===

        /// <summary>CDD_E2_Cfg_Generated.xlsx 文件路径（代码生成的输入）。</summary>
        public string CddE2ExcelPath
        {
            get => _cddE2ExcelPath;
            set
            {
                if (SetProperty(ref _cddE2ExcelPath, value))
                {
                    RaisePropertyChanged(nameof(CddE2ExcelHintText));
                    RaisePropertyChanged(nameof(IsGenerateEnabled));
                    // 数据源变更后需重新生成代码才能保存
                    _generatedCCodeBytes = Array.Empty<byte>();
                    RaisePropertyChanged(nameof(IsSaveCCodeEnabled));
                }
            }
        }

        /// <summary>CDD_E2 Excel 拖拽区提示文本。</summary>
        public string CddE2ExcelHintText
        {
            get => string.IsNullOrWhiteSpace(CddE2ExcelPath) ? "Drag .xlsx / .xls here or click to select" : Path.GetFileName(CddE2ExcelPath);
        }

        /// <summary>代码生成状态文本。</summary>
        public string GenerateStatusText
        {
            get => _generateStatusText;
            set => SetProperty(ref _generateStatusText, value);
        }

        /// <summary>生成按钮可用性（模板文件可选，仅需选择 Excel）。</summary>
        public bool IsGenerateEnabled => !IsBusy && !string.IsNullOrWhiteSpace(CddE2ExcelPath);

        /// <summary>保存按钮可用性。</summary>
        public bool IsSaveCCodeEnabled => !IsBusy && _generatedCCodeBytes.Length > 0;

        public string RecordCountText => $"{SignalRecords.Count(r => r.IsPaired)} paired | {SignalRecords.Count(r => !r.IsPaired && r.Category == SignalCategory.CddE2)} cfg | {SignalRecords.Count(r => r.Category == SignalCategory.CddIo)} io | {SignalRecords.Count(r => r.Category == SignalCategory.CddBsw)} bsw";

        // P2-15：BatchObservableCollection——解析结果批量 AddRange（单次 CollectionChanged 通知，
        // RecordCountText 单次重算；原逐条 Add 每次触发 4 次 Count 重算 → O(n²)）
        public BatchObservableCollection<SignalRecord> SignalRecords { get; } = new();

        public ICollectionView SignalRecordsView { get; }

        public bool IsParseEnabled => !IsBusy && !string.IsNullOrWhiteSpace(FilePath);
        public bool IsExportEnabled => !IsBusy && _pipelineResult != null && SignalRecords.Count > 0;

        public DelegateCommand SelectFileCommand { get; }
        public DelegateCommand<string[]> DropFilesCommand { get; }
        public DelegateCommand SelectExportedFileCommand { get; }
        public DelegateCommand<string[]> DropExportedFilesCommand { get; }
        public DelegateCommand SelectRteTypeFileCommand { get; }
        public DelegateCommand<string[]> DropRteTypeFilesCommand { get; }
        public DelegateCommand ParseCommand { get; }
        public DelegateCommand ExportCommand { get; }

        // === CDD_E2_Cfg.c 代码生成命令 ===
        public DelegateCommand SelectCddE2ExcelCommand { get; }
        public DelegateCommand<string[]> DropCddE2ExcelCommand { get; }
        public DelegateCommand GenerateCCodeCommand { get; }
        public DelegateCommand SaveCCodeCommand { get; }

        public Excel2NvmSignalViewModel(
            IE2SignalPipelineService pipelineService,
            IExcelService excelService,
            ICddE2CodeGeneratorService cddE2CodeGeneratorService,
            ILogService log)
        {
            _pipelineService = pipelineService ?? throw new ArgumentNullException(nameof(pipelineService));
            _excelService = excelService ?? throw new ArgumentNullException(nameof(excelService));
            _cddE2CodeGeneratorService = cddE2CodeGeneratorService ?? throw new ArgumentNullException(nameof(cddE2CodeGeneratorService));
            _log = log ?? throw new ArgumentNullException(nameof(log));

            SelectFileCommand = new DelegateCommand(OnSelectFile);
            DropFilesCommand = new DelegateCommand<string[]>(OnDropFiles);
            SelectExportedFileCommand = new DelegateCommand(OnSelectExportedFile);
            DropExportedFilesCommand = new DelegateCommand<string[]>(OnDropExportedFiles);
            SelectRteTypeFileCommand = new DelegateCommand(OnSelectRteTypeFile);
            DropRteTypeFilesCommand = new DelegateCommand<string[]>(OnDropRteTypeFiles);
            ParseCommand = new DelegateCommand(OnParseAsync);
            ExportCommand = new DelegateCommand(OnExportAsync);

            SelectCddE2ExcelCommand = new DelegateCommand(OnSelectCddE2Excel);
            DropCddE2ExcelCommand = new DelegateCommand<string[]>(OnDropCddE2Excel);
            GenerateCCodeCommand = new DelegateCommand(OnGenerateCCodeAsync, () => IsGenerateEnabled)
                .ObservesProperty(() => IsBusy)
                .ObservesProperty(() => CddE2ExcelPath);
            // P2-15：谓词改读 IsSaveCCodeEnabled（属性 + 变更通知）——原直接读 _generatedCCodeBytes
            // 字段无法 ObservesProperty，生成后按钮不刷新
            SaveCCodeCommand = new DelegateCommand(OnSaveCCode, () => IsSaveCCodeEnabled)
                .ObservesProperty(() => IsSaveCCodeEnabled)
                .ObservesProperty(() => IsBusy);

            SignalRecordsView = CollectionViewSource.GetDefaultView(SignalRecords);
            SignalRecordsView.Filter = obj => ((SignalRecord)obj).IsPaired;
            SignalRecordsView.GroupDescriptions.Add(new PropertyGroupDescription("GroupName"));
            // 仅按 SignalType 排序（Input 在前、Output 在后）；组顺序由插入顺序决定，
            // 以便在解析时按"上次导出表顺序"重排 SignalRecords 后，预览顺序与导出顺序一致
            SignalRecordsView.SortDescriptions.Add(new SortDescription("SignalType", ListSortDirection.Ascending));

            SignalRecords.CollectionChanged += OnSignalRecordsCollectionChanged;
        }

        private void OnSignalRecordsCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            RaisePropertyChanged(nameof(IsExportEnabled));
            RaisePropertyChanged(nameof(RecordCountText));
        }

        private void OnSelectFile()
        {
            var openFileDialog = new OpenFileDialog
            {
                Filter = "Excel Files (*.xlsx;*.xls)|*.xlsx;*.xls|All Files (*.*)|*.*",
                Title = "Select Excel File",
                Multiselect = false
            };

            if (openFileDialog.ShowDialog() == true)
            {
                FilePath = openFileDialog.FileName;
            }
        }

        private void OnDropFiles(string[]? files)
        {
            if (files == null || files.Length == 0) return;

            var excelFile = files.FirstOrDefault(f =>
                f.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".xls", StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrEmpty(excelFile))
            {
                FilePath = excelFile;
            }
        }

        private void OnSelectExportedFile()
        {
            var openFileDialog = new OpenFileDialog
            {
                Filter = "Excel Files (*.xlsx;*.xls)|*.xlsx;*.xls|All Files (*.*)|*.*",
                Title = "Select Previous Exported Excel File",
                Multiselect = false
            };

            if (openFileDialog.ShowDialog() == true)
            {
                ExportedFilePath = openFileDialog.FileName;
            }
        }

        private void OnDropExportedFiles(string[]? files)
        {
            if (files == null || files.Length == 0) return;

            var excelFile = files.FirstOrDefault(f =>
                f.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".xls", StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrEmpty(excelFile))
            {
                ExportedFilePath = excelFile;
            }
        }

        private void OnSelectRteTypeFile()
        {
            var openFileDialog = new OpenFileDialog
            {
                Filter = "Header Files (*.h)|*.h|All Files (*.*)|*.*",
                Title = "Select Rte_Type.h File",
                Multiselect = false
            };

            if (openFileDialog.ShowDialog() == true)
            {
                RteTypeFilePath = openFileDialog.FileName;
            }
        }

        private void OnDropRteTypeFiles(string[]? files)
        {
            if (files == null || files.Length == 0) return;

            var hFile = files.FirstOrDefault(f =>
                f.EndsWith(".h", StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrEmpty(hFile))
            {
                RteTypeFilePath = hFile;
            }
        }

        // =====================================================================
        // CDD_E2_Cfg.c 代码生成命令实现
        // =====================================================================

        private void OnSelectCddE2Excel()
        {
            var openFileDialog = new OpenFileDialog
            {
                Filter = "Excel Files (*.xlsx;*.xls)|*.xlsx;*.xls|All Files (*.*)|*.*",
                Title = "Select CDD_E2_Cfg_Generated Excel File",
                Multiselect = false
            };

            if (openFileDialog.ShowDialog() == true)
            {
                CddE2ExcelPath = openFileDialog.FileName;
            }
        }

        private void OnDropCddE2Excel(string[]? files)
        {
            if (files == null || files.Length == 0) return;

            var excelFile = files.FirstOrDefault(f =>
                f.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".xls", StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrEmpty(excelFile))
            {
                CddE2ExcelPath = excelFile;
            }
        }

        // async void 包装器：作为 DelegateCommand 的 Action 入口，确保 Core 中未捕获的异常不会导致进程崩溃
        private async void OnGenerateCCodeAsync()
        {
            try
            {
                await OnGenerateCCodeAsyncCore();
            }
            catch (Exception ex)
            {
                LogError(ex, "OnGenerateCCodeAsync 未捕获异常");
            }
        }

        private async Task OnGenerateCCodeAsyncCore()
        {
            if (string.IsNullOrWhiteSpace(CddE2ExcelPath))
            {
                LogWarn("Generate aborted: no CDD_E2 Excel file selected");
                GenerateStatusText = "Please select CDD_E2_Cfg_Generated.xlsx first";
                return;
            }
            if (!File.Exists(CddE2ExcelPath))
            {
                LogWarn($"Excel file does not exist: {CddE2ExcelPath}");
                GenerateStatusText = "Excel file does not exist";
                return;
            }

            try
            {
                IsBusy = true;
                GenerateStatusText = "Generating C code...";

                var result = await _cddE2CodeGeneratorService.GenerateBytesAsync(CddE2ExcelPath);

                if (result.Success)
                {
                    _generatedCCodeBytes = result.Content;
                    GenerateStatusText = $"Generate complete: {result.TotalRows} rows ({result.BaseTypeCount} BaseType + {result.StructTypeCount} StructType), {result.PlaceholderCount} placeholder, {result.Content.Length} bytes";
                    LogInfo($"CDD_E2.c 代码生成完成: {result.TotalRows} rows, {result.PlaceholderCount} placeholder, {result.Content.Length} bytes");
                    RaisePropertyChanged(nameof(IsSaveCCodeEnabled));
                }
                else
                {
                    _generatedCCodeBytes = Array.Empty<byte>();
                    GenerateStatusText = $"Generate failed: {result.ErrorMessage}";
                    LogError($"CDD_E2.c 代码生成失败: {result.ErrorMessage}");
                    RaisePropertyChanged(nameof(IsSaveCCodeEnabled));
                }
            }
            catch (Exception ex)
            {
                LogError(ex, "Generate C code failed");
                _generatedCCodeBytes = Array.Empty<byte>();
                GenerateStatusText = $"Generate failed: {ex.Message}";
                RaisePropertyChanged(nameof(IsSaveCCodeEnabled));
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void OnSaveCCode()
        {
            if (_generatedCCodeBytes.Length == 0)
            {
                LogWarn("Save aborted: no generated code to save");
                return;
            }

            var saveFileDialog = new SaveFileDialog
            {
                Filter = "C Source Files (*.c)|*.c|All Files (*.*)|*.*",
                Title = "Save CDD_E2_Cfg.c File",
                DefaultExt = ".c",
                FileName = $"CDD_E2_Cfg_{DateTime.Now:yyyyMMddHHmmss}.c"
            };

            if (saveFileDialog.ShowDialog() != true)
            {
                LogInfo("Save canceled by user");
                return;
            }

            try
            {
                File.WriteAllBytes(saveFileDialog.FileName, _generatedCCodeBytes);
                GenerateStatusText = $"Saved to: {saveFileDialog.FileName} ({_generatedCCodeBytes.Length} bytes)";
                LogInfo($"CDD_E2_Cfg.c 保存成功: {saveFileDialog.FileName} ({_generatedCCodeBytes.Length} bytes)");
            }
            catch (Exception ex)
            {
                LogError(ex, "Save C code failed");
                GenerateStatusText = $"Save failed: {ex.Message}";
            }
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
            if (!ValidateFilePath()) return;

            // 取消上次未完成的解析（防止用户快速双击触发两个并发解析）
            _parseCts?.Cancel();
            _parseCts?.Dispose();

            // 使用局部变量 + ReferenceEquals 守卫，
            // 避免旧解析的 finally 块误销毁新解析的 CTS
            var cts = new CancellationTokenSource();
            _parseCts = cts;

            try
            {
                IsBusy = true;
                StatusText = "Parsing Excel data...";

                var token = cts.Token;

                // 快照：防止异步等待期间用户修改 ExportedFilePath / RteTypeFilePath 导致数据一致性问题
                string signalListPath = FilePath;
                string? prevExportPath = ExportedFilePath;
                string? rteTypePath = RteTypeFilePath;

                _pipelineResult = await _pipelineService.ProcessAsync(
                    signalListPath, prevExportPath, rteTypePath, token);

                // P0-8 修复：代际身份校验——本解析已被更新的解析取代（或已取消）时，
                // 旧续体必须静默退出，不得写入任何状态（避免旧数据覆盖新结果）
                if (!ReferenceEquals(_parseCts, cts) || cts.IsCancellationRequested)
                    return;

                // 异步完成后校验路径是否仍与快照一致，不一致则丢弃结果
                if (!string.Equals(signalListPath, FilePath, StringComparison.Ordinal))
                {
                    LogWarn("Parse discarded: SignalList path changed during async processing");
                    StatusText = "Parse discarded: Input file changed during processing, please re-parse";
                    _pipelineResult = null;
                    return;
                }
                if (!string.Equals(prevExportPath, ExportedFilePath, StringComparison.Ordinal))
                {
                    LogWarn("Parse discarded: Previous Export path changed during async processing");
                    StatusText = "Parse discarded: Previous export file changed during processing, please re-parse";
                    _pipelineResult = null;
                    return;
                }
                if (!string.Equals(rteTypePath, RteTypeFilePath, StringComparison.Ordinal))
                {
                    LogWarn("Parse discarded: Rte_Type.h path changed during async processing");
                    StatusText = "Parse discarded: Rte_Type.h changed during processing, please re-parse";
                    _pipelineResult = null;
                    return;
                }

                // P2-15：批量填充（单次通知 → RecordCountText 单次重算，消除 O(n²)）
                SignalRecords.Clear();
                SignalRecords.AddRange(_pipelineResult.SignalRecords);

                RaisePropertyChanged(nameof(IsExportEnabled));

                var r = _pipelineResult;
                if (r.PrevExportRows != null && r.PrevExportRows.Count > 0)
                {
                    StatusText = r.MatchedGroupCount > 0
                        ? $"Parse complete, {r.MatchedGroupCount} group(s): {r.ExistingCount} existing + {r.NewCount} new, {r.PlaceholderCount} placeholder(s) retained ({r.TotalRecordCount} records, {r.CfgCount} cfg, {r.IoInputCount} io_in, {r.IoOutputCount} io_out, {r.BswCount} bsw)"
                        : $"Parse complete, no group, {r.PlaceholderCount} placeholder(s) retained ({r.CfgCount} cfg, {r.IoInputCount} io_in, {r.IoOutputCount} io_out, {r.BswCount} bsw)";
                    LogInfo($"Parse complete: {r.TotalRecordCount} records, {r.MatchedGroupCount} groups ({r.ExistingCount} existing, {r.NewCount} new), {r.PlaceholderCount} placeholders, {r.CfgCount} cfg, {r.IoInputCount} io_in, {r.IoOutputCount} io_out, {r.BswCount} bsw");
                }
                else
                {
                    StatusText = r.MatchedGroupCount > 0
                        ? $"Parse complete, {r.MatchedGroupCount} signal matching group(s) generated ({r.TotalRecordCount} records, {r.CfgCount} cfg, {r.IoInputCount} io_in, {r.IoOutputCount} io_out, {r.BswCount} bsw)"
                        : $"Parse complete, no signal matching group generated ({r.CfgCount} cfg, {r.IoInputCount} io_in, {r.IoOutputCount} io_out, {r.BswCount} bsw)";
                    LogInfo($"Parse complete: {r.TotalRecordCount} records, {r.MatchedGroupCount} matched groups, {r.CfgCount} cfg, {r.IoInputCount} io_in, {r.IoOutputCount} io_out, {r.BswCount} bsw");
                }
            }
            catch (OperationCanceledException)
            {
                // P0-8 修复：仅当前解析（未被取代）的取消才更新状态——旧解析被新解析取消时
                // 不得污染新解析的 StatusText / _pipelineResult
                if (!ReferenceEquals(_parseCts, cts))
                    return;
                LogInfo("Parse cancelled by user");
                StatusText = "Parse cancelled";
                _pipelineResult = null;
            }
            catch (Exception ex)
            {
                // P0-8 修复：旧解析失败同样不得清空新解析的 SignalRecords / 状态
                if (!ReferenceEquals(_parseCts, cts))
                    return;
                LogError(ex, "Parse Excel failed");
                SignalRecords.Clear();
                _pipelineResult = null;
                StatusText = $"Parse failed: {ex.Message}";
            }
            finally
            {
                // 只销毁本解析的 CTS；若已被新解析替换，不破坏新解析的资源
                cts.Dispose();
                // P0-8 修复：IsBusy 生命周期归属当前解析——旧 finally 不得提前复位新解析的 IsBusy
                if (ReferenceEquals(_parseCts, cts))
                {
                    _parseCts = null;
                    IsBusy = false;
                }
            }
        }

        // async void 包装器：作为 DelegateCommand 的 Action 入口，确保 Core 中未捕获的异常不会导致进程崩溃
        private async void OnExportAsync()
        {
            try
            {
                await OnExportAsyncCore();
            }
            catch (Exception ex)
            {
                LogError(ex, "OnExportAsync 未捕获异常");
            }
        }

        private async Task OnExportAsyncCore()
        {
            if (SignalRecords.Count == 0)
            {
                LogWarn("Export aborted: no records to export");
                return;
            }

            var saveFileDialog = new SaveFileDialog
            {
                Filter = "Excel Files (*.xlsx)|*.xlsx|Excel 97-2003 (*.xls)|*.xls|CSV Files (*.csv)|*.csv",
                Title = "Export Excel File",
                DefaultExt = ".xlsx",
                FileName = $"CDD_E2_Cfg_{DateTime.Now:yyyyMMddHHmmss}.xlsx"
            };

            if (saveFileDialog.ShowDialog() != true)
            {
                LogInfo("Export canceled by user");
                return;
            }

            try
            {
                IsBusy = true;
                StatusText = "Exporting Excel file...";

                // P1-8：管道结果失效语义——输入/辅助文件变更后 _pipelineResult 已置 null，
                // 此处显式校验（不依赖 `!` 与 try 兜底）：失效即拒绝导出，提示重新解析
                var pr = _pipelineResult;
                if (pr == null)
                {
                    LogWarn("Export aborted: pipeline result is stale (input changed), please re-parse");
                    StatusText = "Export aborted: input changed, please re-parse";
                    return;
                }
                var rows = pr.E2PortRows;

                var columns = new List<ExcelColumnMapping<E2PortRow>>
                {
                    new("No", x => x.No) { Width = 6, IsStrikethroughRow = x => x.IsPlaceholder },
                    new("SWC_E2_PORT_DATA_TYPE", x => x.SwcE2PortDataType) { Width = 35 },
                    new("SWC_E2_VALUE_MEMBER", x => x.SwcE2ValueMember) { Width = 30 },
                    new("SWC_E2_VALUE_MEMBER_DATA_TYPE", x => x.SwcE2ValueMemberDataType) { Width = 45 },
                    new("BLOCK", x => x.Block) { Width = 20 },
                    new("NV_DATA_TYPE_CALSS", x => x.NvDataTypeClass) { Width = 25 },
                    new("SWC_E2_WRITE_PORT", x => x.SwcE2WritePort) { Width = 45 },
                    new("SWC_E2_READ_PORT", x => x.SwcE2ReadPort) { Width = 45 },
                    new("NV_DATA_PORT", x => x.NvDataPort) { Width = 25 },
                    new("SWC_E2_INIT_VALUE", x => x.SwcE2InitValue) { Width = 25 },
                    new("Remark", x => x.Remark) { Width = 30 }
                };

                await _excelService.ExportListToExcelAsync(rows, saveFileDialog.FileName, columns, "EPRM");

                // === CFG Sheet：只读配置信号（CddE2 && IsPaired == false），同名信号去重 ===
                var cfgRecords = SignalRecords
                    .Where(r => !r.IsPaired && r.Category == SignalCategory.CddE2)
                    .OrderBy(r => r.GroupName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(r => r.InterfaceName, StringComparer.OrdinalIgnoreCase)
                    .GroupBy(r => r.InterfaceName, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .ToList();

                int cfgSeq = 0;
                var cfgRows = cfgRecords.Select(r => new CfgRow
                {
                    No = ++cfgSeq,
                    SignalType = r.SignalType.ToString(),
                    InterfaceName = r.InterfaceName,
                    DataType = r.DataType,
                    Description = r.Description,
                    DetailDescription = r.DetailDescription,
                    SpecialProcessing = r.SpecialProcessing
                }).ToList();

                var cfgColumns = new List<ExcelColumnMapping<CfgRow>>
                {
                    new("No", x => x.No) { Width = 6 },
                    new("信号类型", x => x.SignalType) { Width = 10 },
                    new("接口名称", x => x.InterfaceName) { Width = 45 },
                    new("数据类型", x => x.DataType) { Width = 30 },
                    new("信号说明", x => x.Description) { Width = 40 },
                    new("详细说明", x => x.DetailDescription) { Width = 50 },
                    new("特殊处理", x => x.SpecialProcessing) { Width = 40 }
                };

                await _excelService.AppendListToExcelAsync(cfgRows, saveFileDialog.FileName, cfgColumns, "CFG");

                // === CDD_IO_INPUT Sheet：CDD_IO 标记的 Input 信号，同名去重 ===
                var cddIoInRecords = SignalRecords
                    .Where(r => r.Category == SignalCategory.CddIo && r.SignalType == SignalType.Input)
                    .OrderBy(r => r.GroupName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(r => r.InterfaceName, StringComparer.OrdinalIgnoreCase)
                    .GroupBy(r => r.InterfaceName, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .ToList();

                int ioInSeq = 0;
                var cddIoInRows = cddIoInRecords.Select(r => new CfgRow
                {
                    No = ++ioInSeq,
                    SignalType = r.SignalType.ToString(),
                    InterfaceName = r.InterfaceName,
                    DataType = r.DataType,
                    Description = r.Description,
                    DetailDescription = r.DetailDescription,
                    SpecialProcessing = r.SpecialProcessing
                }).ToList();

                await _excelService.AppendListToExcelAsync(cddIoInRows, saveFileDialog.FileName, cfgColumns, "CDD_IO_INPUT");

                // === CDD_IO_OUTPUT Sheet：CDD_IO 标记的 Output 信号，同名去重 ===
                var cddIoOutRecords = SignalRecords
                    .Where(r => r.Category == SignalCategory.CddIo && r.SignalType == SignalType.Output)
                    .OrderBy(r => r.GroupName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(r => r.InterfaceName, StringComparer.OrdinalIgnoreCase)
                    .GroupBy(r => r.InterfaceName, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .ToList();

                int ioOutSeq = 0;
                var cddIoOutRows = cddIoOutRecords.Select(r => new CfgRow
                {
                    No = ++ioOutSeq,
                    SignalType = r.SignalType.ToString(),
                    InterfaceName = r.InterfaceName,
                    DataType = r.DataType,
                    Description = r.Description,
                    DetailDescription = r.DetailDescription,
                    SpecialProcessing = r.SpecialProcessing
                }).ToList();

                await _excelService.AppendListToExcelAsync(cddIoOutRows, saveFileDialog.FileName, cfgColumns, "CDD_IO_OUTPUT");

                // === CDD_BSW Sheet：CDD_BSW 标记的信号（Input + Output 合并），同名去重 ===
                var cddBswRecords = SignalRecords
                    .Where(r => r.Category == SignalCategory.CddBsw)
                    .OrderBy(r => r.GroupName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(r => r.InterfaceName, StringComparer.OrdinalIgnoreCase)
                    .GroupBy(r => r.InterfaceName, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .ToList();

                int bswSeq = 0;
                var cddBswRows = cddBswRecords.Select(r => new CfgRow
                {
                    No = ++bswSeq,
                    SignalType = r.SignalType.ToString(),
                    InterfaceName = r.InterfaceName,
                    DataType = r.DataType,
                    Description = r.Description,
                    DetailDescription = r.DetailDescription,
                    SpecialProcessing = r.SpecialProcessing
                }).ToList();

                await _excelService.AppendListToExcelAsync(cddBswRows, saveFileDialog.FileName, cfgColumns, "CDD_BSW");

                StatusText = pr.PrevExportRows != null && pr.PrevExportRows.Count > 0
                    ? $"Saved to {saveFileDialog.FileName} ({rows.Count} EPRM: {pr.NewCount} new + {pr.PlaceholderCount} placeholder, {cfgRows.Count} cfg, {cddIoInRows.Count} io_in, {cddIoOutRows.Count} io_out, {cddBswRows.Count} bsw)"
                    : $"Saved to {saveFileDialog.FileName} ({rows.Count} EPRM + {cfgRows.Count} cfg, {cddIoInRows.Count} io_in, {cddIoOutRows.Count} io_out, {cddBswRows.Count} bsw)";
                LogInfo($"Export successful: {saveFileDialog.FileName} ({rows.Count} EPRM, {pr.PlaceholderCount} placeholders, {pr.NewCount} new, {cfgRows.Count} cfg, {cddIoInRows.Count} io_in, {cddIoOutRows.Count} io_out, {cddBswRows.Count} bsw)");
            }
            catch (Exception ex)
            {
                LogError(ex, "Export Excel failed");
                StatusText = $"Export failed: {ex.Message}";
            }
            finally
            {
                IsBusy = false;
            }
        }

        private bool ValidateFilePath()
        {
            if (string.IsNullOrWhiteSpace(FilePath))
            {
                LogWarn("Parse aborted: no file selected");
                StatusText = "Please select an Excel file first";
                return false;
            }
            if (!File.Exists(FilePath))
            {
                LogWarn($"File does not exist: {FilePath}");
                StatusText = "File does not exist";
                return false;
            }
            return true;
        }

        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            LogInfo($"[{nameof(Excel2NvmSignalViewModel)}] OnNavigatedTo");
        }

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;

        /// <summary>IRegionMemberLifetime：页面是否持久化缓存</summary>
        public bool KeepAlive => false;

        public void OnNavigatedFrom(NavigationContext navigationContext)
        {
            // P2-15：导航离开即取消进行中的解析（§4.2 三重清理——不等待 Destroy 兜底；
            // 页面 KeepAlive=false，离开即销毁，Cancel 后由 Destroy 完成 Dispose）
            try { _parseCts?.Cancel(); } catch (ObjectDisposedException) { } // CTS 已释放（AGENTS §5.2.1-2）
            LogInfo($"[{nameof(Excel2NvmSignalViewModel)}] OnNavigatedFrom");
        }

        public void Destroy()
        {
            // 取消进行中的解析（防止 ViewModel 卸载后管道仍在后台运行）
            try { _parseCts?.Cancel(); _parseCts?.Dispose(); } catch (ObjectDisposedException) { } // CTS 已释放（AGENTS §5.2.1-2）
            _parseCts = null;
            SignalRecords.CollectionChanged -= OnSignalRecordsCollectionChanged;
            LogWarn($"[{nameof(Excel2NvmSignalViewModel)}] Destroy");
        }
    }
}
