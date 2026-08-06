using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data;
using System.IO;
using System.Windows.Data;
using System.Diagnostics;
using Microsoft.Win32;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Navigation.Regions;
using ToolKitHMI.Models.ExcelParser;
using ToolKitHMI.Services;
using ToolKitHMI.Services.Excel;

namespace ToolKitHMI.ViewModels
{
    public class Excel2NvmSignalViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime
    {
        private readonly IEPRMSignalParserService _parserService;
        private readonly IExcelService _excelService;
        private readonly ILogService _log;

        private string _filePath = string.Empty;
        private string _exportedFilePath = string.Empty;
        private bool _isBusy;
        private string _statusText = "Please select excel files for parsing";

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
                    RaisePropertyChanged(nameof(IsParseEnabled));
                    RaisePropertyChanged(nameof(DropHintText));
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
                    RaisePropertyChanged(nameof(ExportedDropHintText));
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

        public string RecordCountText => $"{SignalRecords.Count(r => r.IsPaired)} paired | {SignalRecords.Count(r => !r.IsPaired)} cfg";

        public ObservableCollection<SignalRecord> SignalRecords { get; } = new();

        public ICollectionView SignalRecordsView { get; }

        public bool IsParseEnabled => !IsBusy && !string.IsNullOrWhiteSpace(FilePath);
        public bool IsExportEnabled => !IsBusy && SignalRecords.Count > 0;

        public DelegateCommand SelectFileCommand { get; }
        public DelegateCommand<string[]> DropFilesCommand { get; }
        public DelegateCommand SelectExportedFileCommand { get; }
        public DelegateCommand<string[]> DropExportedFilesCommand { get; }
        public DelegateCommand ParseCommand { get; }
        public DelegateCommand ExportCommand { get; }

        public Excel2NvmSignalViewModel(IEPRMSignalParserService parserService, IExcelService excelService, ILogService log)
        {
            _parserService = parserService ?? throw new ArgumentNullException(nameof(parserService));
            _excelService = excelService ?? throw new ArgumentNullException(nameof(excelService));
            _log = log ?? throw new ArgumentNullException(nameof(log));

            SelectFileCommand = new DelegateCommand(OnSelectFile);
            DropFilesCommand = new DelegateCommand<string[]>(OnDropFiles);
            SelectExportedFileCommand = new DelegateCommand(OnSelectExportedFile);
            DropExportedFilesCommand = new DelegateCommand<string[]>(OnDropExportedFiles);
            ParseCommand = new DelegateCommand(OnParseAsync);
            ExportCommand = new DelegateCommand(OnExportAsync);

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

        /// <summary>
        /// 异步读取上次导出 Excel 的 EPRM sheet，按行序提取 SWC_E2_WRITE_PORT 列值，作为本次导出的排序基准。
        /// 读取失败或列缺失时返回空列表（不影响解析，仅退化为字母序）。
        /// </summary>
        private async Task<List<string>> SafeReadPreviousWritePortsAsync(string filePath)
        {
            try
            {
                var dt = await _excelService.ReadExcelToDataTableAsync(filePath, "EPRM");
                if (dt == null || dt.Rows.Count == 0) return new List<string>();

                // 定位列名（容错：忽略大小写）
                string? writePortCol = null;
                foreach (DataColumn col in dt.Columns)
                {
                    if (string.Equals(col.ColumnName, "SWC_E2_WRITE_PORT", StringComparison.OrdinalIgnoreCase))
                    {
                        writePortCol = col.ColumnName;
                        break;
                    }
                }
                if (writePortCol == null)
                {
                    LogWarn($"上次导出表 [{Path.GetFileName(filePath)}] 未找到 SWC_E2_WRITE_PORT 列，忽略排序基准");
                    return new List<string>();
                }

                var result = new List<string>(dt.Rows.Count);
                foreach (DataRow row in dt.Rows)
                {
                    var v = row[writePortCol]?.ToString()?.Trim() ?? string.Empty;
                    result.Add(v);
                }
                LogInfo($"读取上次导出表排序基准: {result.Count} 行 WRITE_PORT");
                return result;
            }
            catch (Exception ex)
            {
                LogError(ex, $"读取上次导出表失败: {filePath}");
                return new List<string>();
            }
        }

        /// <summary>
        /// 按 <paramref name="prevWritePorts"/> 顺序重排信号记录。
        /// <para>匹配组（IsPaired）按上次导出表中的 WRITE_PORT 出现顺序排列；新增的匹配组追加到最后，
        /// 组间按 GroupName 字母序；只读配置信号（!IsPaired）统一放在所有匹配组之后。</para>
        /// <para>若 <paramref name="prevWritePorts"/> 为空，则匹配组按 GroupName 字母序（保持原有行为）。</para>
        /// </summary>
        private static List<SignalRecord> ReorderRecords(List<SignalRecord> records, List<string>? prevWritePorts)
        {
            var matchedGroups = records
                .Where(r => r.IsPaired)
                .GroupBy(r => r.GroupName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var cfgRecords = records.Where(r => !r.IsPaired).ToList();

            IEnumerable<IGrouping<string, SignalRecord>> orderedGroups;
            if (prevWritePorts != null && prevWritePorts.Count > 0)
            {
                orderedGroups = matchedGroups
                    .Select(g => new
                    {
                        Group = g,
                        WritePort = g.FirstOrDefault(r => r.SignalType == SignalType.Output)?.InterfaceName ?? string.Empty
                    })
                    .Select(x => new
                    {
                        x.Group,
                        x.WritePort,
                        PrevIdx = prevWritePorts.FindIndex(s => string.Equals(s, x.WritePort, StringComparison.OrdinalIgnoreCase))
                    })
                    .OrderBy(x => x.PrevIdx == -1 ? 1 : 0)                       // 已有组(0) 优先于 新增组(1)
                    .ThenBy(x => x.PrevIdx == -1 ? int.MaxValue : x.PrevIdx)     // 已有组按上次顺序
                    .ThenBy(x => x.Group.Key, StringComparer.OrdinalIgnoreCase)  // 新增组按 GroupName 字母序
                    .Select(x => x.Group);
            }
            else
            {
                orderedGroups = matchedGroups.OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
            }

            var result = new List<SignalRecord>(records.Count);
            foreach (var g in orderedGroups)
            {
                // 组内 Input 在前、Output 在后
                foreach (var r in g.OrderBy(r => r.SignalType))
                    result.Add(r);
            }
            result.AddRange(cfgRecords);
            return result;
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

            try
            {
                IsBusy = true;
                StatusText = "Parsing Excel data...";

                var records = await _parserService.ParseEprmSignalsAsync(FilePath);

                // 若指定了上次导出表，读取其 EPRM sheet 的 WRITE_PORT 顺序作为排序基准（后台线程，避免阻塞 UI）
                List<string>? prevWritePorts = null;
                if (!string.IsNullOrWhiteSpace(ExportedFilePath) && File.Exists(ExportedFilePath))
                {
                    prevWritePorts = await SafeReadPreviousWritePortsAsync(ExportedFilePath);
                }

                // 按"上次导出表顺序"重排：已有组按原序，新增同组信号追加到最后；未指定时按 GroupName 字母序
                records = ReorderRecords(records, prevWritePorts);

                SignalRecords.Clear();
                foreach (var record in records)
                {
                    SignalRecords.Add(record);
                }

                // 信号匹配组 = 同 GroupName 下 Input+Output 配对成功的组（IsPaired==true），按 GroupName 去重计数
                int matchedGroupCount = SignalRecords
                    .Where(r => r.IsPaired)
                    .Select(r => r.GroupName)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count();
                // cfg 数按 InterfaceName 去重，与导出 CFG sheet 的去重逻辑一致（见 OnExportAsyncCore）
                int cfgCount = SignalRecords
                    .Where(r => !r.IsPaired)
                    .Select(r => r.InterfaceName)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count();
                StatusText = matchedGroupCount > 0
                    ? $"Parse complete, {matchedGroupCount} signal matching group(s) generated ({SignalRecords.Count} records, {cfgCount} cfg)"
                    : "Parse complete, no signal matching group generated";
                LogInfo($"Parse complete: {SignalRecords.Count} records, {matchedGroupCount} matched groups, {cfgCount} cfg");
            }
            catch (Exception ex)
            {
                LogError(ex, "Parse Excel failed");
                SignalRecords.Clear();
                StatusText = $"Parse failed: {ex.Message}";
            }
            finally
            {
                IsBusy = false;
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

                // === E2 Ports Sheet：配对信号（IsPaired == true）===
                // 组顺序由 SignalRecords 插入顺序决定（解析时已按"上次导出表顺序"重排），此处不再字母序排序，
                // 以保证导出顺序与预览一致：已有组按上次顺序，新增组追加到最后
                var groups = SignalRecords
                    .Where(r => r.IsPaired)
                    .GroupBy(r => r.GroupName)
                    .ToList();

                int seq = 0;
                var rows = new List<E2PortRow>();
                foreach (var g in groups)
                {
                    var outputs = g.Where(r => r.SignalType == SignalType.Output).ToList();
                    var inputs = g.Where(r => r.SignalType == SignalType.Input).ToList();

                    string writePort = outputs.FirstOrDefault()?.InterfaceName ?? string.Empty;
                    string readPort = inputs.FirstOrDefault()?.InterfaceName ?? string.Empty;
                    string dataType = outputs.FirstOrDefault()?.DataType
                                   ?? inputs.FirstOrDefault()?.DataType
                                   ?? string.Empty;

                    string inputSpecial = inputs.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.SpecialProcessing))?.SpecialProcessing ?? string.Empty;
                    string outputSpecial = outputs.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.SpecialProcessing))?.SpecialProcessing ?? string.Empty;
                    string remark = !string.IsNullOrEmpty(inputSpecial) ? inputSpecial : outputSpecial;

                    seq++;
                    rows.Add(new E2PortRow
                    {
                        No = seq,
                        SwcE2PortDataType = dataType,
                        SwcE2ValueMember = string.Empty,            // 源数据无对应字段
                        SwcE2ValueMemberDataType = string.Empty,    // 源数据无对应字段
                        Block = string.Empty,                       // 源数据无对应字段
                        NvDataTypeClass = string.Empty,             // 源数据无对应字段
                        SwcE2WritePort = writePort,
                        SwcE2ReadPort = readPort,
                        NvDataPort = string.Empty,                  // 源数据无对应字段
                        SwcE2InitValue = string.Empty,              // 源数据无对应字段
                        Remark = remark
                    });
                }

                var columns = new List<ExcelColumnMapping<E2PortRow>>
                {
                    new("No", x => x.No) { Width = 6 },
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

                // === CFG Sheet：只读配置信号（IsPaired == false），同名信号去重 ===
                var cfgRecords = SignalRecords
                    .Where(r => !r.IsPaired)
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

                StatusText = $"Export complete ({rows.Count} EPRM + {cfgRows.Count} cfg)";
                LogInfo($"Export successful: {saveFileDialog.FileName} ({rows.Count} EPRM, {cfgRows.Count} cfg)");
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

        /// <summary>
        /// E2 端口导出行模型（按 GroupName 分组后的每一行）。
        /// </summary>
        private sealed class E2PortRow
        {
            public int No { get; set; }
            public string SwcE2PortDataType { get; set; } = string.Empty;
            public string SwcE2ValueMember { get; set; } = string.Empty;
            public string SwcE2ValueMemberDataType { get; set; } = string.Empty;
            public string Block { get; set; } = string.Empty;
            public string NvDataTypeClass { get; set; } = string.Empty;
            public string SwcE2WritePort { get; set; } = string.Empty;
            public string SwcE2ReadPort { get; set; } = string.Empty;
            public string NvDataPort { get; set; } = string.Empty;
            public string SwcE2InitValue { get; set; } = string.Empty;
            public string Remark { get; set; } = string.Empty;
        }

        /// <summary>
        /// 只读配置信号导出行模型（无配对 Output 的 Input 信号）。
        /// </summary>
        private sealed class CfgRow
        {
            public int No { get; set; }
            public string SignalType { get; set; } = string.Empty;
            public string InterfaceName { get; set; } = string.Empty;
            public string DataType { get; set; } = string.Empty;
            public string Description { get; set; } = string.Empty;
            public string DetailDescription { get; set; } = string.Empty;
            public string SpecialProcessing { get; set; } = string.Empty;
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
            LogInfo($"[{nameof(Excel2NvmSignalViewModel)}] OnNavigatedFrom");
        }

        public void Destroy()
        {
            LogWarn($"[{nameof(Excel2NvmSignalViewModel)}] Destroy");
            SignalRecords.CollectionChanged -= OnSignalRecordsCollectionChanged;
        }
    }
}
