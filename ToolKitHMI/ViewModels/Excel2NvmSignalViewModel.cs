using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data;
using System.IO;
using System.Text;
using System.Windows.Data;
using System.Diagnostics;
using Microsoft.Win32;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Navigation.Regions;
using ToolKitHMI.Services.Excel.Common;
using ToolKitHMI.Services;
using ToolKitHMI.Services.Excel;

namespace ToolKitHMI.ViewModels
{
    public class Excel2NvmSignalViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime
    {
        private readonly IEPRMSignalParserService _parserService;
        private readonly IExcelService _excelService;
        private readonly IRteTypeParserService _rteTypeParserService;
        private readonly ICddE2CodeGeneratorService _cddE2CodeGeneratorService;
        private readonly ILogService _log;

        private string _filePath = string.Empty;
        private string _exportedFilePath = string.Empty;
        private string _rteTypeFilePath = string.Empty;
        private bool _isBusy;
        private string _statusText = "Please select excel files for parsing";

        // === CDD_E2_Cfg.c 代码生成相关 ===
        private string _cddE2ExcelPath = string.Empty;
        private string _generateStatusText = "Drag CDD_E2_Cfg_Generated.xlsx to generate";
        private byte[] _generatedCCodeBytes = Array.Empty<byte>();

        /// <summary>上次导出表的全行数据（解析时读取并缓存，导出时用于占位保留与排序）。</summary>
        private List<PreviousE2Row>? _prevExportRows;

        /// <summary>Rte_Type.h 解析出的结构体字典（结构体名 → 信息），导出时用于填充 VALUE_MEMBER 等列。</summary>
        private Dictionary<string, RteStructInfo>? _rteTypeDict;

        /// <summary>上次导出表已变更但未重新解析的标志：为 true 时禁用导出按钮，需重新解析 SignalList 后才能导出。</summary>
        private bool _isExportedFileDirty;

        /// <summary>Rte_Type.h 已变更但未重新解析的标志：为 true 时禁用导出按钮，需重新解析 SignalList 后才能导出。</summary>
        private bool _isRteTypeFileDirty;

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
                    // 上次导出表变更：缓存失效，需重新解析 SignalList 后才能导出
                    _prevExportRows = null;
                    _isExportedFileDirty = true;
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
                    // Rte_Type.h 变更：缓存失效，需重新解析 SignalList 后才能导出
                    _rteTypeDict = null;
                    _isRteTypeFileDirty = true;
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

        public ObservableCollection<SignalRecord> SignalRecords { get; } = new();

        public ICollectionView SignalRecordsView { get; }

        public bool IsParseEnabled => !IsBusy && !string.IsNullOrWhiteSpace(FilePath);
        public bool IsExportEnabled => !IsBusy && !_isExportedFileDirty && !_isRteTypeFileDirty && SignalRecords.Count > 0;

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
            IEPRMSignalParserService parserService,
            IExcelService excelService,
            IRteTypeParserService rteTypeParserService,
            ICddE2CodeGeneratorService cddE2CodeGeneratorService,
            ILogService log)
        {
            _parserService = parserService ?? throw new ArgumentNullException(nameof(parserService));
            _excelService = excelService ?? throw new ArgumentNullException(nameof(excelService));
            _rteTypeParserService = rteTypeParserService ?? throw new ArgumentNullException(nameof(rteTypeParserService));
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
            SaveCCodeCommand = new DelegateCommand(OnSaveCCode, () => !IsBusy && _generatedCCodeBytes.Length > 0)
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

        /// <summary>
        /// 异步读取上次导出 Excel 的 EPRM sheet 全行数据，用于排序基准与已删除信号的占位保留。
        /// 读取失败或列缺失时返回空列表（不影响解析，仅退化为字母序、无占位）。
        /// </summary>
        private async Task<List<PreviousE2Row>> SafeReadPreviousExportRowsAsync(string filePath)
        {
            try
            {
                var dt = await _excelService.ReadExcelToDataTableAsync(filePath, "EPRM");
                if (dt == null || dt.Rows.Count == 0) return new List<PreviousE2Row>();

                // 列名解析器（忽略大小写；Remark 兼容"接口初始值备注"别名）
                string? Col(string name, params string[] aliases)
                {
                    foreach (DataColumn c in dt.Columns)
                    {
                        if (string.Equals(c.ColumnName, name, StringComparison.OrdinalIgnoreCase))
                            return c.ColumnName;
                    }
                    foreach (var a in aliases)
                        foreach (DataColumn c in dt.Columns)
                            if (string.Equals(c.ColumnName, a, StringComparison.OrdinalIgnoreCase))
                                return c.ColumnName;
                    return null;
                }

                string? cDataType = Col("SWC_E2_PORT_DATA_TYPE");
                string? cValueMember = Col("SWC_E2_VALUE_MEMBER");
                string? cValueMemberDt = Col("SWC_E2_VALUE_MEMBER_DATA_TYPE");
                string? cBlock = Col("BLOCK");
                string? cNvClass = Col("NV_DATA_TYPE_CALSS");
                string? cWritePort = Col("SWC_E2_WRITE_PORT");
                string? cReadPort = Col("SWC_E2_READ_PORT");
                string? cNvPort = Col("NV_DATA_PORT");
                string? cInitVal = Col("SWC_E2_INIT_VALUE");
                string? cRemark = Col("Remark", "接口初始值备注");

                if (cWritePort == null)
                {
                    LogWarn($"上次导出表 [{Path.GetFileName(filePath)}] 未找到 SWC_E2_WRITE_PORT 列，忽略排序基准与占位");
                    return new List<PreviousE2Row>();
                }

                string Str(DataRow row, string? col) => col == null ? string.Empty : (row[col]?.ToString()?.Trim() ?? string.Empty);

                var result = new List<PreviousE2Row>(dt.Rows.Count);
                foreach (DataRow row in dt.Rows)
                {
                    result.Add(new PreviousE2Row
                    {
                        SwcE2PortDataType = Str(row, cDataType),
                        SwcE2ValueMember = Str(row, cValueMember),
                        SwcE2ValueMemberDataType = Str(row, cValueMemberDt),
                        Block = Str(row, cBlock),
                        NvDataTypeClass = Str(row, cNvClass),
                        SwcE2WritePort = Str(row, cWritePort),
                        SwcE2ReadPort = Str(row, cReadPort),
                        NvDataPort = Str(row, cNvPort),
                        SwcE2InitValue = Str(row, cInitVal),
                        Remark = Str(row, cRemark)
                    });
                }
                LogInfo($"读取上次导出表: {result.Count} 行");
                return result;
            }
            catch (Exception ex)
            {
                LogError(ex, $"读取上次导出表失败: {filePath}");
                return new List<PreviousE2Row>();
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

        /// <summary>
        /// 构建导出 E2 Ports 行列表：按上次导出表顺序合并。
        /// <para>
        /// 上次导出表中的每行：若其 SWC_E2_WRITE_PORT 在当前输入中存在 → 用当前输入数据刷新（保持上次顺序位置）；
        /// 若不存在（已删除）→ 原样保留上次导出行作为<b>占位行</b>。当前输入中不在上次导出表里的组 → 作为新增追加到最后（按 GroupName 字母序）。
        /// </para>
        /// <para>占位行会随导出表持久保留：下次以本次导出表为"上次导出表"时，占位行仍匹配不到当前输入、继续作为占位。</para>
        /// <para>未提供 <paramref name="prevRows"/> 时，退化为按 SignalRecords 顺序输出当前组（保持原行为）。</para>
        /// </summary>
        /// <param name="records">当前输入表解析出的全部信号记录。</param>
        /// <param name="prevRows">上次导出表的全行数据（按行序）；可为 null。</param>
        /// <param name="rteTypeDict">Rte_Type.h 解析出的结构体字典；可为 null（不填充 VALUE_MEMBER 等列）。</param>
        /// <param name="placeholderCount">输出：被保留为占位的行数（上次有、当前已删除）。</param>
        /// <param name="newCount">输出：新增组数（当前有、上次没有）。</param>
        internal static List<E2PortRow> BuildE2PortRowsWithPlaceholders(
            List<SignalRecord> records,
            List<PreviousE2Row>? prevRows,
            Dictionary<string, RteStructInfo>? rteTypeDict,
            out int placeholderCount,
            out int newCount)
        {
            // 当前输入的配对组（按 records 出现顺序），并建立 WRITE_PORT -> group 索引
            var orderedCurrent = records
                .Where(r => r.IsPaired)
                .GroupBy(r => r.GroupName, StringComparer.OrdinalIgnoreCase)
                .Select(g => (Group: g, WritePort: g.FirstOrDefault(r => r.SignalType == SignalType.Output)?.InterfaceName ?? string.Empty))
                .Where(x => !string.IsNullOrEmpty(x.WritePort))
                .ToList();

            var currentByWritePort = new Dictionary<string, IGrouping<string, SignalRecord>>(StringComparer.OrdinalIgnoreCase);
            foreach (var x in orderedCurrent)
            {
                if (!currentByWritePort.ContainsKey(x.WritePort))
                    currentByWritePort[x.WritePort] = x.Group;
            }

            var rows = new List<E2PortRow>();
            var remaining = new HashSet<string>(currentByWritePort.Keys, StringComparer.OrdinalIgnoreCase);
            placeholderCount = 0;
            newCount = 0;

            if (prevRows != null && prevRows.Count > 0)
            {
                // 第一阶段：按上次导出顺序合并已有组与占位组
                foreach (var prev in prevRows)
                {
                    if (string.IsNullOrEmpty(prev.SwcE2WritePort))
                        continue; // WRITE_PORT 为空的异常行跳过

                    if (currentByWritePort.ContainsKey(prev.SwcE2WritePort))
                    {
                        // 已有组：基准已包含全部列内容（含手工维护的 VALUE_MEMBER/BLOCK/INIT_VALUE 等），
                        // 原样保留以与基准保持一致；仅通过 remaining 移除标记其仍存在
                        rows.Add(BuildPlaceholderRow(prev, isPlaceholder: false));
                        remaining.Remove(prev.SwcE2WritePort);
                    }
                    else
                    {
                        // 已删除组：原样保留为占位（导出时应用删除线样式）
                        rows.Add(BuildPlaceholderRow(prev, isPlaceholder: true));
                        placeholderCount++;
                    }
                }

                // 第二阶段：新增组（不在上次导出表中）按 GroupName 字母序追加到最后
                var newGroups = orderedCurrent
                    .Where(x => remaining.Contains(x.WritePort))
                    .OrderBy(x => x.Group.Key, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                newCount = newGroups.Count;
                foreach (var x in newGroups)
                    rows.Add(BuildE2PortRowFromGroup(x.Group, rteTypeDict));
            }
            else
            {
                // 无上次导出表：按 SignalRecords 顺序输出当前组（保持原行为）
                foreach (var x in orderedCurrent)
                    rows.Add(BuildE2PortRowFromGroup(x.Group, rteTypeDict));
            }

            // 重新编号
            for (int i = 0; i < rows.Count; i++)
                rows[i].No = i + 1;

            return rows;
        }

        /// <summary>
        /// 从当前输入的一个配对组构建 E2 端口行（数据来自最新输入）。
        /// <para>若提供 <paramref name="rteTypeDict"/>，则按 SWC_E2_PORT_DATA_TYPE 对应的结构体定义填充：
        /// 类别 A（Cnt+单数据字段）→ VALUE_MEMBER/VALUE_MEMBER_DATA_TYPE 取该字段，NV_DATA_TYPE_CALSS=BaseType；
        /// 类别 B（Cnt+多数据字段）→ NV_DATA_TYPE_CALSS=StructType，VALUE_MEMBER 等列填 None；
        /// 无 Cnt 或未匹配 → 全部填空字符串。</para>
        /// </summary>
        private static E2PortRow BuildE2PortRowFromGroup(
            IGrouping<string, SignalRecord> g,
            Dictionary<string, RteStructInfo>? rteTypeDict)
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

            // 默认值：源数据无对应字段
            string valueMember = string.Empty;
            string valueMemberDataType = string.Empty;
            string nvDataTypeClass = string.Empty;
            string nvDataPort = string.Empty;
            string initValue = string.Empty;
            string block = string.Empty;

            // 按 SWC_E2_PORT_DATA_TYPE 在 Rte_Type.h 中查找结构体定义
            if (rteTypeDict != null
                && !string.IsNullOrWhiteSpace(dataType)
                && rteTypeDict.TryGetValue(dataType, out var structInfo))
            {
                switch (structInfo.Category)
                {
                    case RteStructCategory.BaseType:
                        // 类别 A：Cnt + 单个数据字段
                        var field = structInfo.DataFields[0];
                        valueMember = field.Name;
                        valueMemberDataType = field.Type;
                        nvDataTypeClass = "BaseType";
                        nvDataPort = "None";
                        initValue = "0";
                        block = "Block1";
                        break;
                    case RteStructCategory.StructType:
                        // 类别 B：Cnt + 多个数据字段
                        valueMember = "None";
                        valueMemberDataType = "None";
                        nvDataTypeClass = "StructType";
                        nvDataPort = $"NV_SWC_{g.Key}";
                        initValue = "0";
                        block = "None";
                        break;
                    default:
                        // 无 Cnt 或未识别：保持空字符串
                        break;
                }
            }

            return new E2PortRow
            {
                SwcE2PortDataType = dataType,
                SwcE2ValueMember = valueMember,
                SwcE2ValueMemberDataType = valueMemberDataType,
                Block = block,
                NvDataTypeClass = nvDataTypeClass,
                SwcE2WritePort = writePort,
                SwcE2ReadPort = readPort,
                NvDataPort = nvDataPort,
                SwcE2InitValue = initValue,
                Remark = remark
            };
        }

        /// <summary>
        /// 从上次导出行构建保留行：原样保留全部字段数据。
        /// </summary>
        /// <param name="prev">上次导出表的一行。</param>
        /// <param name="isPlaceholder">true 表示占位行（当前输入已删除，仅保留基准数据）；false 表示已有组（当前输入仍存在，与基准保持一致）。</param>
        private static E2PortRow BuildPlaceholderRow(PreviousE2Row prev, bool isPlaceholder)
        {
            return new E2PortRow
            {
                SwcE2PortDataType = prev.SwcE2PortDataType,
                SwcE2ValueMember = prev.SwcE2ValueMember,
                SwcE2ValueMemberDataType = prev.SwcE2ValueMemberDataType,
                Block = prev.Block,
                NvDataTypeClass = prev.NvDataTypeClass,
                SwcE2WritePort = prev.SwcE2WritePort,
                SwcE2ReadPort = prev.SwcE2ReadPort,
                NvDataPort = prev.NvDataPort,
                SwcE2InitValue = prev.SwcE2InitValue,
                Remark = prev.Remark,
                IsPlaceholder = isPlaceholder
            };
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

                // 若指定了上次导出表，读取其 EPRM sheet 全行数据：用于排序基准 + 已删除信号占位保留
                _prevExportRows = null;
                List<string>? prevWritePorts = null;
                if (!string.IsNullOrWhiteSpace(ExportedFilePath) && File.Exists(ExportedFilePath))
                {
                    _prevExportRows = await SafeReadPreviousExportRowsAsync(ExportedFilePath);
                    prevWritePorts = _prevExportRows
                        .Select(r => r.SwcE2WritePort)
                        .ToList();
                }

                // 若指定了 Rte_Type.h，解析其中的结构体定义：用于导出时填充 VALUE_MEMBER 等列
                _rteTypeDict = null;
                if (!string.IsNullOrWhiteSpace(RteTypeFilePath) && File.Exists(RteTypeFilePath))
                {
                    _rteTypeDict = await _rteTypeParserService.ParseRteTypeAsync(RteTypeFilePath);
                    LogInfo($"Rte_Type.h 解析完成: {_rteTypeDict.Count} 个结构体");
                }

                // 按"上次导出表顺序"重排：已有组按原序，新增同组信号追加到最后；未指定时按 GroupName 字母序
                records = ReorderRecords(records, prevWritePorts);

                SignalRecords.Clear();
                foreach (var record in records)
                {
                    SignalRecords.Add(record);
                }

                // 解析成功：上次导出表与 Rte_Type.h 均已重新加载，清除 dirty 标志，恢复导出按钮可用性
                _isExportedFileDirty = false;
                _isRteTypeFileDirty = false;
                RaisePropertyChanged(nameof(IsExportEnabled));

                // 信号匹配组 = 同 GroupName 下 Input+Output 配对成功的组（IsPaired==true），按 GroupName 去重计数
                int matchedGroupCount = SignalRecords
                    .Where(r => r.IsPaired)
                    .Select(r => r.GroupName)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count();
                // cfg 数按 InterfaceName 去重，与导出 CFG sheet 的去重逻辑一致（见 OnExportAsyncCore）
                int cfgCount = SignalRecords
                    .Where(r => !r.IsPaired && r.Category == SignalCategory.CddE2)
                    .Select(r => r.InterfaceName)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count();
                // CDD_IO 信号数（Input + Output 各自去重后的计数）
                int ioInputCount = SignalRecords
                    .Where(r => r.Category == SignalCategory.CddIo && r.SignalType == SignalType.Input)
                    .Select(r => r.InterfaceName)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count();
                int ioOutputCount = SignalRecords
                    .Where(r => r.Category == SignalCategory.CddIo && r.SignalType == SignalType.Output)
                    .Select(r => r.InterfaceName)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count();
                // CDD_BSW 信号数（按 InterfaceName 去重）
                int bswCount = SignalRecords
                    .Where(r => r.Category == SignalCategory.CddBsw)
                    .Select(r => r.InterfaceName)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count();

                // 与上次导出表比对：已有/新增/占位（已删除）计数
                int existingCount = 0, newCount = 0, placeholderCount = 0;
                if (_prevExportRows != null && _prevExportRows.Count > 0)
                {
                    var currentWritePorts = SignalRecords
                        .Where(r => r.IsPaired && r.SignalType == SignalType.Output)
                        .Select(r => r.InterfaceName)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var prevWritePortsSet = _prevExportRows
                        .Where(x => !string.IsNullOrWhiteSpace(x.SwcE2WritePort))
                        .Select(x => x.SwcE2WritePort)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    existingCount = currentWritePorts.Count(w => prevWritePortsSet.Contains(w));
                    newCount = matchedGroupCount - existingCount;
                    placeholderCount = _prevExportRows.Count(x =>
                        !string.IsNullOrWhiteSpace(x.SwcE2WritePort) && !currentWritePorts.Contains(x.SwcE2WritePort));
                }

                if (_prevExportRows != null && _prevExportRows.Count > 0)
                {
                    StatusText = matchedGroupCount > 0
                        ? $"Parse complete, {matchedGroupCount} group(s): {existingCount} existing + {newCount} new, {placeholderCount} placeholder(s) retained ({SignalRecords.Count} records, {cfgCount} cfg, {ioInputCount} io_in, {ioOutputCount} io_out, {bswCount} bsw)"
                        : $"Parse complete, no group, {placeholderCount} placeholder(s) retained ({cfgCount} cfg, {ioInputCount} io_in, {ioOutputCount} io_out, {bswCount} bsw)";
                    LogInfo($"Parse complete: {SignalRecords.Count} records, {matchedGroupCount} groups ({existingCount} existing, {newCount} new), {placeholderCount} placeholders, {cfgCount} cfg, {ioInputCount} io_in, {ioOutputCount} io_out, {bswCount} bsw");
                }
                else
                {
                    StatusText = matchedGroupCount > 0
                        ? $"Parse complete, {matchedGroupCount} signal matching group(s) generated ({SignalRecords.Count} records, {cfgCount} cfg, {ioInputCount} io_in, {ioOutputCount} io_out, {bswCount} bsw)"
                        : $"Parse complete, no signal matching group generated ({cfgCount} cfg, {ioInputCount} io_in, {ioOutputCount} io_out, {bswCount} bsw)";
                    LogInfo($"Parse complete: {SignalRecords.Count} records, {matchedGroupCount} matched groups, {cfgCount} cfg, {ioInputCount} io_in, {ioOutputCount} io_out, {bswCount} bsw");
                }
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
                // 合并上次导出表：已有组按上次顺序刷新数据，已删除组保留为占位行，新增组追加到最后
                var recordsList = SignalRecords.ToList();
                var rows = BuildE2PortRowsWithPlaceholders(recordsList, _prevExportRows, _rteTypeDict, out int placeholderCount, out int newCount);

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

                StatusText = _prevExportRows != null && _prevExportRows.Count > 0
                    ? $"Export complete ({rows.Count} EPRM: {newCount} new + {placeholderCount} placeholder, {cfgRows.Count} cfg, {cddIoInRows.Count} io_in, {cddIoOutRows.Count} io_out, {cddBswRows.Count} bsw)"
                    : $"Export complete ({rows.Count} EPRM + {cfgRows.Count} cfg, {cddIoInRows.Count} io_in, {cddIoOutRows.Count} io_out, {cddBswRows.Count} bsw)";
                LogInfo($"Export successful: {saveFileDialog.FileName} ({rows.Count} EPRM, {placeholderCount} placeholders, {newCount} new, {cfgRows.Count} cfg, {cddIoInRows.Count} io_in, {cddIoOutRows.Count} io_out, {cddBswRows.Count} bsw)");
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
        internal sealed class E2PortRow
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

            /// <summary>
            /// 是否为占位行（基准有、当前输入已删除的信号）。
            /// <para>仅用于导出时应用删除线样式，不导出为 Excel 列。</para>
            /// </summary>
            public bool IsPlaceholder { get; set; }
        }

        /// <summary>
        /// 上次导出表的一行（仅用于读取与占位保留，不含 No）。
        /// </summary>
        internal sealed class PreviousE2Row
        {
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
