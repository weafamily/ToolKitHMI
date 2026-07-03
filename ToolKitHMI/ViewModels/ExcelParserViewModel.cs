using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using Microsoft.Win32;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Navigation.Regions;
using ToolKitHMI.Models.ExcelParser;
using ToolKitHMI.Services;
using ToolKitHMI.Services.Excel;

namespace ToolKitHMI.ViewModels
{
    public class ExcelParserViewModel : BindableBase, INavigationAware, IDestructible
    {
        private readonly IExcelParserService _parserService;
        private readonly IExcelService _excelService;
        private readonly ILogService _log;

        private string _filePath = string.Empty;
        private bool _isBusy;
        private string _statusText = "Please select an Excel file to parse";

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

        public ExcelParserViewModel(IExcelParserService parserService, IExcelService excelService, ILogService log)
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

        private async void OnParseAsync()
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
                _log.Info($"Parse complete: {SignalRecords.Count} records");
            }
            catch (Exception ex)
            {
                _log.Error(ex, "Parse Excel failed");
                SignalRecords.Clear();
                StatusText = $"Parse failed: {ex.Message}";
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async void OnExportAsync()
        {
            if (SignalRecords.Count == 0)
            {
                _log.Warn("Export aborted: no records to export");
                return;
            }

            var saveFileDialog = new SaveFileDialog
            {
                Filter = "Excel Files (*.xlsx)|*.xlsx|Excel 97-2003 (*.xls)|*.xls|CSV Files (*.csv)|*.csv",
                Title = "Export Excel File",
                DefaultExt = ".xlsx",
                FileName = $"EPRM_Signals_{DateTime.Now:yyyyMMddHHmmss}.xlsx"
            };

            if (saveFileDialog.ShowDialog() != true)
            {
                _log.Info("Export canceled by user");
                return;
            }

            try
            {
                IsBusy = true;
                StatusText = "Exporting Excel file...";

                await _excelService.ExportListToExcelAsync(SignalRecords, saveFileDialog.FileName);

                StatusText = "Export complete";
                _log.Info($"Export successful: {saveFileDialog.FileName}");
            }
            catch (Exception ex)
            {
                _log.Error(ex, "Export Excel failed");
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
                _log.Warn("Parse aborted: no file selected");
                StatusText = "Please select an Excel file first";
                return false;
            }
            if (!File.Exists(FilePath))
            {
                _log.Warn($"File does not exist: {FilePath}");
                StatusText = "File does not exist";
                return false;
            }
            return true;
        }

        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            _log.Info($"[{nameof(ExcelParserViewModel)}] OnNavigatedTo");
        }

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;

        public void OnNavigatedFrom(NavigationContext navigationContext)
        {
            _log.Info($"[{nameof(ExcelParserViewModel)}] OnNavigatedFrom");
        }

        public void Destroy()
        {
            _log.Warn($"[{nameof(ExcelParserViewModel)}] Destroy");
            SignalRecords.CollectionChanged -= OnSignalRecordsCollectionChanged;
        }
    }
}
