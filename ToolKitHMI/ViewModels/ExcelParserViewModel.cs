using System.Collections.ObjectModel;
using System.ComponentModel;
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
    public class ExcelParserViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime
    {
        private readonly IEPRMSignalParserService _parserService;
        private readonly IExcelService _excelService;
        private readonly ILogService _log;

        private string _filePath = string.Empty;
        private bool _isBusy;
        private string _statusText = "Please select an Excel file to parse";

        [Conditional("ENABLE_LOG_EXCELPARSER")]
        private void LogDebug(string message) => _log.Debug(message);
        [Conditional("ENABLE_LOG_EXCELPARSER")]
        private void LogInfo(string message) => _log.Info(message);
        [Conditional("ENABLE_LOG_EXCELPARSER")]
        private void LogWarn(string message) => _log.Warn(message);
        [Conditional("ENABLE_LOG_EXCELPARSER")]
        private void LogError(string message) => _log.Error(message);
        [Conditional("ENABLE_LOG_EXCELPARSER")]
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
            get => string.IsNullOrWhiteSpace(FilePath) ? "Select Excel File" : Path.GetFileName(FilePath);
        }

        public string RecordCountText => $"{SignalRecords.Count} records";

        public ObservableCollection<SignalRecord> SignalRecords { get; } = new();

        public ICollectionView SignalRecordsView { get; }

        public bool IsParseEnabled => !IsBusy && !string.IsNullOrWhiteSpace(FilePath);
        public bool IsExportEnabled => !IsBusy && SignalRecords.Count > 0;

        public DelegateCommand SelectFileCommand { get; }
        public DelegateCommand<string[]> DropFilesCommand { get; }
        public DelegateCommand ParseCommand { get; }
        public DelegateCommand ExportCommand { get; }

        public ExcelParserViewModel(IEPRMSignalParserService parserService, IExcelService excelService, ILogService log)
        {
            _parserService = parserService ?? throw new ArgumentNullException(nameof(parserService));
            _excelService = excelService ?? throw new ArgumentNullException(nameof(excelService));
            _log = log ?? throw new ArgumentNullException(nameof(log));

            SelectFileCommand = new DelegateCommand(OnSelectFile);
            DropFilesCommand = new DelegateCommand<string[]>(OnDropFiles);
            ParseCommand = new DelegateCommand(OnParseAsync);
            ExportCommand = new DelegateCommand(OnExportAsync);

            SignalRecordsView = CollectionViewSource.GetDefaultView(SignalRecords);
            SignalRecordsView.GroupDescriptions.Add(new PropertyGroupDescription("GroupName"));
            SignalRecordsView.SortDescriptions.Add(new SortDescription("GroupName", ListSortDirection.Ascending));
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

                SignalRecords.Clear();
                foreach (var record in records)
                {
                    SignalRecords.Add(record);
                }

                StatusText = SignalRecords.Count > 0
                    ? $"Parse complete, {SignalRecords.Count} EPRM signal records found"
                    : "Parse complete, no matching EPRM signal records";
                LogInfo($"Parse complete: {SignalRecords.Count} records");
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

                var groups = SignalRecords
                    .GroupBy(r => r.GroupName)
                    .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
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
                    // 值成员名取输出/输入接口名（输出优先）
                    string valueMember = writePort != string.Empty ? writePort : readPort;

                    string inputSpecial = inputs.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.SpecialProcessing))?.SpecialProcessing ?? string.Empty;
                    string outputSpecial = outputs.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.SpecialProcessing))?.SpecialProcessing ?? string.Empty;
                    string remark = !string.IsNullOrEmpty(inputSpecial) ? inputSpecial : outputSpecial;

                    seq++;
                    rows.Add(new E2PortRow
                    {
                        No = seq,
                        SwcE2PortDataType = dataType,
                        // 以下字段在 EPRM 源数据中无直接对应项，按语义补全映射或填空字符串
                        SwcE2ValueMember = valueMember,
                        SwcE2ValueMemberDataType = dataType,
                        Block = g.Key ?? string.Empty,
                        NvDataTypeClass = string.Empty,   // 源数据无对应字段
                        SwcE2WritePort = writePort,
                        SwcE2ReadPort = readPort,
                        NvDataPort = string.Empty,        // 源数据无对应字段
                        SwcE2InitValue = string.Empty,    // 源数据无对应字段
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

                await _excelService.ExportListToExcelAsync(rows, saveFileDialog.FileName, columns, "E2 Ports");

                StatusText = $"Export complete ({rows.Count} groups)";
                LogInfo($"Export successful: {saveFileDialog.FileName} ({rows.Count} groups)");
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
            LogInfo($"[{nameof(ExcelParserViewModel)}] OnNavigatedTo");
        }

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;

        /// <summary>IRegionMemberLifetime：页面是否持久化缓存</summary>
        public bool KeepAlive => false;

        public void OnNavigatedFrom(NavigationContext navigationContext)
        {
            LogInfo($"[{nameof(ExcelParserViewModel)}] OnNavigatedFrom");
        }

        public void Destroy()
        {
            LogWarn($"[{nameof(ExcelParserViewModel)}] Destroy");
            SignalRecords.CollectionChanged -= OnSignalRecordsCollectionChanged;
        }
    }
}
