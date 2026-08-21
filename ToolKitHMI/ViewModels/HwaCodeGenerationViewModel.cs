using Microsoft.Win32;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Navigation.Regions;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Data;
using ToolKitHMI.Globals;
using ToolKitHMI.Models;
using ToolKitHMI.Services;
using ToolKitHMI.Services.HwaIoGen;

namespace ToolKitHMI.ViewModels
{
    /// <summary>
    /// HwaCodeGeneration 页面 ViewModel
    /// 功能：拖拽加载 .h 头文件 → 解析所有 enum 枚举成员 →
    ///       生成 hwa_setoutput(枚举, array[index]); 代码 → 导出 .c 文件
    /// </summary>
    public class HwaCodeGenerationViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime
    {
        // ------------------------------------------------------------------ 字段
        private readonly ILogService _log;
        private readonly IHeaderParser _headerParser;
        private readonly IDoutConfigParser _doutConfigParser;

        [Conditional("ENABLE_LOG_HWACODEGEN")]
        private void LogDebug(string message) => _log.Debug(message);
        [Conditional("ENABLE_LOG_HWACODEGEN")]
        private void LogInfo(string message) => _log.Info(message);
        [Conditional("ENABLE_LOG_HWACODEGEN")]
        private void LogWarn(string message) => _log.Warn(message);
        private void LogError(string message) => _log.Error(message);
        private void LogError(Exception ex, string message) => _log.Error(ex, message);

        private string _dropHintText = "将 .h 头文件拖拽到此区域";
        private string _loadedFilePath = string.Empty;
        private string _loadedFileName = string.Empty;
        private string _statusText = "就绪 — 请拖入 .h 头文件";
        private string _generatedCode = string.Empty;
        private bool _hasFile;
        private bool _hasEnums;
        private string _targetEnumName = "INPUTS_ENUM";

        private bool _showInput = true;
        private bool _showOutput = true;
        private bool _showAdc = true;
        private string _searchText = string.Empty;
        private bool _isCanFd = false;   // false=CAN（每8字节切数组+独立CAN帧）  true=CANFD（每64字节切数组+独立CANFD帧）

        /// <summary>总线策略实例：与 _isCanFd 同步切换，所有 Generator 通过 ctx.Bus 访问协议差异</summary>
        private IBusStrategy _bus = new CanStrategy();
        private bool _isBusy;   // 解析/生成进行中，用于禁用命令按钮

        /// <summary>
        /// 代码生成器列表 — 按声明顺序编排，ExecuteGenerate 遍历此列表调用。
        /// 每个 IFunctionGenerator 负责一个独立的 C 函数或声明块。
        /// </summary>
        private readonly List<IFunctionGenerator> _generators;

        // ──────────── 缓存的类别计数（避免每次属性访问都 LINQ 遍历） ────────────
        private int _inputSelectedCount, _outputSelectedCount, _adcSelectedCount;
        private int _inputTotalCount, _outputTotalCount, _adcTotalCount;

        /// <summary>单文件最大允许大小（10 MB），防止 OOM</summary>
        private const long MaxFileSizeBytes = 10 * 1024 * 1024;

        /// <summary>当前加载的所有 .h 文件路径（支持多文件拖拽）</summary>
        private readonly List<string> _loadedFiles = new();

        /// <summary>当前加载的 .c 文件路径（用于解析输出配置结构体）</summary>
        private readonly List<string> _loadedCFiles = new();

        /// <summary>c_s_DOUT_CONFIG 完整解析结果（按数组顺序，一一对应 OUTPUTS_ENUM）</summary>
        private readonly List<DoutConfigModel> _doutConfigs = new();

        /// <summary>Output 成员名 → DoutConfigModel 快速索引（OutputIndex 去重，首次出现为准）</summary>
        private readonly Dictionary<string, DoutConfigModel> _doutConfigByName = new();

        /// <summary>
        /// 页面激活代际（规则 11.3）：KeepAlive=false 页面异步解析跨越 await 的续体，
        /// 写 VM 状态前必须经会话句柄 IsCurrent 校验，杜绝 zombie 续体写已销毁 VM。
        /// </summary>
        private readonly ActivationScope _activationScope = new();

        /// <summary>在途解析的取消令牌源（规则 11.3）：导航离开/销毁/新解析时取消</summary>
        private CancellationTokenSource? _parseCts;

        // ------------------------------------------------------------------ 构造
        public HwaCodeGenerationViewModel(ILogService log, IHeaderParser headerParser, IDoutConfigParser doutConfigParser)
        {
            // P2-5：构造函数参数非空校验（AGENTS 2.4）
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _headerParser = headerParser ?? throw new ArgumentNullException(nameof(headerParser));
            _doutConfigParser = doutConfigParser ?? throw new ArgumentNullException(nameof(doutConfigParser));

            // 代码生成器列表 — 顺序决定生成代码中函数的出现顺序
            _generators = new List<IFunctionGenerator>
            {
                new GlobalDeclarationsGenerator(),
                new BitPackMonitorGenerator(MemberCategory.Input),
                new HwaTestInputGenerator(),
                new BitPackMonitorGenerator(MemberCategory.Output),
                new HwaTestOutputGenerator(),
                new HwaRxCalloutGenerator(),
                new AdcMonitorGenerator(),
            };

            ParseCommand = new DelegateCommand(async () => await ExecuteParseAsync(), () => HasFile && !IsBusy)
                .ObservesProperty(() => HasFile)
                .ObservesProperty(() => IsBusy);
            GenerateCommand = new DelegateCommand(ExecuteGenerate, () => HasEnums && !IsBusy)
                .ObservesProperty(() => HasEnums)
                .ObservesProperty(() => IsBusy);
            SaveCommand = new DelegateCommand(ExecuteSave, () => !string.IsNullOrWhiteSpace(GeneratedCode) && !IsBusy)
                .ObservesProperty(() => GeneratedCode)
                .ObservesProperty(() => IsBusy);
            BrowseFileCommand = new DelegateCommand(ExecuteBrowseFile, () => !IsBusy)
                // P1-9：解析中禁用浏览换文件（与 DropFilesCommand 守卫一致）——
                // 防止解析续体把旧文件结果灌入新文件 UI
                .ObservesProperty(() => IsBusy);
            // M-14 修复：解析过程中禁用拖拽，防止 _loadedFiles 集合竞态
            DropFilesCommand = new DelegateCommand<string[]>(ExecuteDropFiles, _ => !IsBusy)
                .ObservesProperty(() => IsBusy);

            LogDebug($"[{nameof(HwaCodeGenerationViewModel)}] 构造");
        }

        // ------------------------------------------------------------------ 属性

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

        /// <summary>生成的 .c 文件代码预览</summary>
        public string GeneratedCode
        {
            get => _generatedCode;
            set => SetProperty(ref _generatedCode, value);
        }

        /// <summary>是否已加载文件</summary>
        public bool HasFile
        {
            get => _hasFile;
            set => SetProperty(ref _hasFile, value);
        }

        /// <summary>是否已解析到枚举</summary>
        public bool HasEnums
        {
            get => _hasEnums;
            set => SetProperty(ref _hasEnums, value);
        }

        /// <summary>解析/生成进行中（用于禁用命令按钮、显示忙状态）</summary>
        public bool IsBusy
        {
            get => _isBusy;
            set => SetProperty(ref _isBusy, value);
        }

        /// <summary>
        /// 目标枚举类型名（默认 INPUTS_ENUM）。
        /// 解析时仅提取该 typedef enum 的成员，避免把 DIN_ENUM/HALL_IN_ENUM 等
        /// 其它枚举也带进生成代码。
        /// </summary>
        public string TargetEnumName
        {
            get => _targetEnumName;
            set => SetProperty(ref _targetEnumName, value);
        }

        /// <summary>解析出的枚举成员列表（DataGrid 数据源）</summary>
        public ObservableCollection<EnumMemberModel> EnumMembers { get; }
            = new ObservableCollection<EnumMemberModel>();

        // ──────────── 类别筛选开关（控制 DataGrid 显示哪些类别的成员） ────────────
        public bool ShowInput
        {
            get => _showInput;
            set
            {
                if (SetProperty(ref _showInput, value))
                {
                    ToggleCategorySelection(MemberCategory.Input, value);
                    ApplyCategoryFilter();
                }
            }
        }
        public bool ShowOutput
        {
            get => _showOutput;
            set
            {
                if (SetProperty(ref _showOutput, value))
                {
                    ToggleCategorySelection(MemberCategory.Output, value);
                    ApplyCategoryFilter();
                }
            }
        }
        public bool ShowAdc
        {
            get => _showAdc;
            set
            {
                if (SetProperty(ref _showAdc, value))
                {
                    ToggleCategorySelection(MemberCategory.AdcMcu, value);
                    ToggleCategorySelection(MemberCategory.AdcMux, value);
                    ApplyCategoryFilter();
                }
            }
        }

        /// <summary>切换指定类别的所有成员的选中状态</summary>
        private void ToggleCategorySelection(MemberCategory category, bool isSelected)
        {
            foreach (var m in EnumMembers)
            {
                if (m.Category == category)
                    m.IsSelected = isSelected;
            }
        }

        /// <summary>搜索框文本（按成员名模糊匹配，不区分大小写）</summary>
        public string SearchText
        {
            get => _searchText;
            set { if (SetProperty(ref _searchText, value)) ApplyCategoryFilter(); }
        }

        /// <summary>
        /// 总线模式开关：false=CAN（每 8 字节切换数组 s_au8_xxxDataN[8]，每数组对应一个 CAN 帧 + 独立 ID）；
        ///               true =CANFD（每 64 字节切换数组 s_au8_xxxDataN[64]，每数组对应一个 CANFD 帧 + 独立 ID + CANIF_FD_FLAG）。
        /// 切换时刷新所有成员的 CodePreview，使预览立即反映新模式。
        /// </summary>
        public bool IsCanFd
        {
            get => _isCanFd;
            set
            {
                if (SetProperty(ref _isCanFd, value))
                {
                    _bus = value ? new CanFdStrategy() : new CanStrategy();
                    GeneratedCode = string.Empty;
                    UpdateCodePreviews();
                }
            }
        }

        /// <summary>各类别已勾选成员数（用于标题栏徽章显示，值由 RefreshCategoryCounts 缓存）</summary>
        public int InputSelectedCount  => _inputSelectedCount;
        public int OutputSelectedCount => _outputSelectedCount;
        public int AdcSelectedCount    => _adcSelectedCount;
        public int InputTotalCount  => _inputTotalCount;
        public int OutputTotalCount => _outputTotalCount;
        public int AdcTotalCount    => _adcTotalCount;

        private int _selectedCount;
        /// <summary>已勾选成员总数（用于状态提示，随 checkbox 勾选实时变化）</summary>
        public int SelectedCount
        {
            get => _selectedCount;
            private set => SetProperty(ref _selectedCount, value);
        }

        /// <summary>
        /// 根据 ShowInput/ShowOutput/ShowAdc + SearchText 过滤 EnumMembers 的默认视图。
        /// 类别筛选和搜索文本同时生效（AND 关系）。
        /// </summary>
        private void ApplyCategoryFilter()
        {
            var view = CollectionViewSource.GetDefaultView(EnumMembers);
            view.Filter = obj =>
            {
                if (obj is not EnumMemberModel m) return true;

                // 1. 类别筛选
                bool categoryVisible = m.Category switch
                {
                    MemberCategory.Input  => ShowInput,
                    MemberCategory.Output => ShowOutput,
                    MemberCategory.AdcMcu or MemberCategory.AdcMux => ShowAdc,
                    // null 或未知类别默认不显示
                    _ => false
                };
                if (!categoryVisible) return false;

                // 2. 搜索文本筛选（不区分大小写）
                if (!string.IsNullOrWhiteSpace(SearchText) &&
                    !m.MemberName.Contains(SearchText, StringComparison.OrdinalIgnoreCase))
                    return false;

                return true;
            };
        }

        /// <summary>刷新各类别计数属性（DataGrid 徽章显示）。单次遍历缓存，避免重复 LINQ。</summary>
        private void RefreshCategoryCounts()
        {
            int inSel = 0, outSel = 0, adcSel = 0;
            int inTot = 0, outTot = 0, adcTot = 0;

            foreach (var m in EnumMembers)
            {
                switch (m.Category)
                {
                    case MemberCategory.Input:    inTot++;  if (m.IsSelected) inSel++;  break;
                    case MemberCategory.Output:   outTot++; if (m.IsSelected) outSel++; break;
                    case MemberCategory.AdcMcu:
                    case MemberCategory.AdcMux:   adcTot++; if (m.IsSelected) adcSel++; break;
                    // null 或未知类别不计入任何统计
                    default: break;
                }
            }

            _inputSelectedCount  = inSel;   _outputSelectedCount = outSel;
            _adcSelectedCount    = adcSel;
            _inputTotalCount     = inTot;   _outputTotalCount    = outTot;
            _adcTotalCount       = adcTot;
            SelectedCount = inSel + outSel + adcSel;

            RaisePropertyChanged(nameof(InputTotalCount));
            RaisePropertyChanged(nameof(OutputTotalCount));
            RaisePropertyChanged(nameof(AdcTotalCount));
            RaisePropertyChanged(nameof(InputSelectedCount));
            RaisePropertyChanged(nameof(OutputSelectedCount));
            RaisePropertyChanged(nameof(AdcSelectedCount));
        }

        /// <summary>成员属性变化时刷新计数（IsSelected 勾选/取消）</summary>
        private void Member_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(EnumMemberModel.IsSelected))
                RefreshCategoryCounts();
        }

        // ------------------------------------------------------------------ 命令

        public DelegateCommand ParseCommand { get; }
        public DelegateCommand GenerateCommand { get; }
        public DelegateCommand SaveCommand { get; }
        public DelegateCommand BrowseFileCommand { get; }
        /// <summary>拖拽加载文件命令（参数：string[] 文件路径，由 DropZoneFileDropBehavior 调用）</summary>
        public DelegateCommand<string[]> DropFilesCommand { get; }

        // ------------------------------------------------------------------ 公共方法（供 View code-behind 调用）

        /// <summary>加载单个 .h 文件（向后兼容，浏览器单选场景）</summary>
        public void LoadFile(string filePath) => LoadFiles(new[] { filePath });

        /// <summary>
        /// 加载多个 .h 文件（拖拽场景）。
        /// 支持一次性拖入 inputs/outputs 多个头文件，每个文件独立推断目标枚举与分类，
        /// 解析时按 Category 分别计数 GlobalIndex，生成时按 Category 分组输出。
        /// </summary>
        public void LoadFiles(IEnumerable<string> filePaths)
        {
            var hFiles = filePaths
                .Where(p => p.EndsWith(".h", StringComparison.OrdinalIgnoreCase) && File.Exists(p))
                .ToList();
            var cFiles = filePaths
                .Where(p => p.EndsWith(".c", StringComparison.OrdinalIgnoreCase) && File.Exists(p))
                .ToList();

            if (hFiles.Count == 0)
            {
                StatusText = "未发现有效的 .h 头文件";
                return;
            }

            _loadedFiles.Clear();
            _loadedFiles.AddRange(hFiles);
            _loadedCFiles.Clear();
            _loadedCFiles.AddRange(cFiles);

            // LoadedFilePath 取第一个文件，用于保存对话框默认目录
            LoadedFilePath = hFiles[0];
            LoadedFileName = string.Join(", ", hFiles.Select(Path.GetFileName));
            int totalLoaded = hFiles.Count + cFiles.Count;
            DropHintText = totalLoaded == 1
                ? (hFiles.Count == 1 ? Path.GetFileName(hFiles[0]) : Path.GetFileName(cFiles[0]))
                : $"已加载 {hFiles.Count} 个 .h + {cFiles.Count} 个 .c 文件：{LoadedFileName}";
            HasFile = true;
            StatusText = $"已加载 {totalLoaded} 个文件  —  点击「解析枚举」开始";
            GeneratedCode = string.Empty;
            // 退订旧成员事件再清空（避免内存泄漏）
            foreach (var m in EnumMembers)
                m.PropertyChanged -= Member_PropertyChanged;
            EnumMembers.Clear();
            HasEnums = false;

            // 单文件时同步 TargetEnumName（多文件时该属性不再用于决定成员分类，
            // 每个 EnumMemberModel 自带 Category，TargetEnumName 仅作显示参考）
            if (hFiles.Count == 1)
            {
                var inferred = _headerParser.InferTargetAndCategory(Path.GetFileName(hFiles[0]));
                TargetEnumName = inferred?.target ?? string.Empty;
            }

            LogInfo($"[HeaderParser] 加载文件：{string.Join("; ", hFiles)}");
        }

        // ------------------------------------------------------------------ 私有方法

        private void ExecuteBrowseFile()
        {
            // 默认目录：优先使用已加载文件所在目录，空则回退到桌面
            string? dir = Path.GetDirectoryName(LoadedFilePath);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                dir = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);

            var dlg = new OpenFileDialog
            {
                Title = "选择 C 头/源文件（可多选）",
                Filter = "C 文件 (*.h;*.c)|*.h;*.c|C 头文件 (*.h)|*.h|C 源文件 (*.c)|*.c|所有文件 (*.*)|*.*",
                Multiselect = true,
                InitialDirectory = dir
            };
            if (dlg.ShowDialog() == true)
                LoadFiles(dlg.FileNames);
        }

        /// <summary>
        /// 拖拽加载文件命令执行体（由 DropZoneFileDropBehavior 触发）。
        /// 参数为筛选后的 .h 文件路径数组。
        /// </summary>
        private void ExecuteDropFiles(string[]? files)
        {
            if (files == null || files.Length == 0) return;
            LoadFiles(files);
        }

        private async Task ExecuteParseAsync()
        {
            if (!HasFile) return;

            // 规则 11.3：替换 CTS 前取消并释放旧实例（新解析取代在途解析）；
            // 进入本次操作代际——await 续体写 VM 状态前经 IsCurrent 校验。
            var previousCts = _parseCts;
            _parseCts = new CancellationTokenSource();
            try { previousCts?.Cancel(); } catch { }
            try { previousCts?.Dispose(); } catch { }
            var ct = _parseCts.Token;
            var session = _activationScope.Enter();

            IsBusy = true;
            StatusText = "解析中…";

            try
            {
                // ── 先退订旧成员的 PropertyChanged 事件，再清空集合（避免内存泄漏） ──
                foreach (var m in EnumMembers)
                    m.PropertyChanged -= Member_PropertyChanged;
                EnumMembers.Clear();

                // ── P1-18：预读 .h 文件内容（供 DoutConfigParser 解析 OUTPUTS_TABLE 宏格式）──
                // 文件 I/O 在后台线程执行（10MB×N 文件不再卡死 UI）；
                // 同时构建内容缓存（filePath → text）供主解析复用——消除同一文件的二次读取。
                var (headerSources, hFileContents) = await Task.Run(() =>
                {
                    var contents = new Dictionary<string, string>(StringComparer.Ordinal);
                    var sources = new List<string>();
                    foreach (var hPath in _loadedFiles.ToList())
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            ValidateFileSize(hPath);
                            var text = ReadFileWithAutoEncoding(hPath);
                            contents[hPath] = text;
                            sources.Add(text);
                        }
                        catch (Exception ex)
                        {
                            LogWarn($"[HeaderParser] 预读 .h 文件失败 {hPath}：{ex.Message}");
                        }
                    }
                    return (sources, contents);
                }, ct);

                // 规则 11.3：代际校验——await 期间导航离开/销毁或被新解析取代则静默退出
                if (!session.IsCurrent) return;

                // ── 解析输出配置 → List<DoutConfigModel> ──
                // 优先级：先从 .h 文件解析 OUTPUTS_DEFINE（副本宏格式），
                //         再从 .c 文件解析硬编码格式（原始格式）作为补充。
                //         .c 文件传 null 作为 headerSources，避免 .c 的 Parse 内部
                //         重复调用 ParseOutputsTable 产生干扰。
                _doutConfigs.Clear();
                _doutConfigByName.Clear();
                var hdrSrc = headerSources.Count > 0 ? headerSources : null;

                // 1+2. 输出配置解析（OUTPUTS_TABLE 宏格式 + .c 硬编码格式）在后台线程执行
                // P1-18：解析（正则）同样不阻塞 UI；.c 文件在此读取（.h 复用预读缓存）
                await Task.Run(() =>
                {
                    // 1. 先从 .h 文件解析 OUTPUTS_DEFINE(...) 调用（副本格式）
                    if (hdrSrc != null)
                    {
                        var headerConfigs = _doutConfigParser.Parse("OUTPUTS_TABLE", hdrSrc);
                        _doutConfigs.AddRange(headerConfigs);
                        foreach (var cfg in headerConfigs)
                        {
                            if (!_doutConfigByName.ContainsKey(cfg.OutputIndex))
                                _doutConfigByName[cfg.OutputIndex] = cfg;
                        }
                        if (headerConfigs.Count > 0)
                            LogInfo($"[HeaderParser] 从 .h 文件解析 OUTPUTS_DEFINE → {headerConfigs.Count} 项");
                    }

                    // 2. 再从 .c 文件解析硬编码格式（原始格式），仅补充 .h 未覆盖的条目
                    foreach (var cPath in _loadedCFiles.ToList())
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            ValidateFileSize(cPath);
                            var cSource = ReadFileWithAutoEncoding(cPath);
                            // 传 null：只走 ParseHardcoded 路径，不触发 ParseOutputsTable
                            var parsedConfigs = _doutConfigParser.Parse(cSource, null);
                            foreach (var cfg in parsedConfigs)
                            {
                                if (!_doutConfigByName.ContainsKey(cfg.OutputIndex))
                                {
                                    _doutConfigByName[cfg.OutputIndex] = cfg;
                                    _doutConfigs.Add(cfg);
                                }
                            }
                            if (parsedConfigs.Count > 0)
                                LogInfo($"[HeaderParser] 解析 .c 硬编码配置 {Path.GetFileName(cPath)} → {parsedConfigs.Count} 项");
                        }
                        catch (Exception ex)
                        {
                            LogWarn($"[HeaderParser] 解析 .c 文件失败 {cPath}：{ex.Message}");
                        }
                    }
                }, ct);

                // 规则 11.3：代际校验（第二处 await 之后）
                if (!session.IsCurrent) return;

                // ── 在后台线程解析 .h 文件（文件 I/O + 正则解析，避免阻塞 UI） ──
                var counters = new Dictionary<MemberCategory, int>
                {
                    [MemberCategory.Input] = 0, [MemberCategory.Output] = 0,
                    [MemberCategory.AdcMcu] = 0, [MemberCategory.AdcMux] = 0
                };
                var allMembers = new List<EnumMemberModel>();
                int totalFiles = 0;
                var parseErrors = new List<string>();

                await Task.Run(() =>
                {
                    // M-14 修复：使用快照防止迭代中 _loadedFiles 被修改
                    var fileList = _loadedFiles.ToList();
                    foreach (var filePath in fileList)
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            ValidateFileSize(filePath);
                            // P1-18：复用预读缓存（消除同一文件的二次读取）
                            string source = hFileContents.TryGetValue(filePath, out var cached)
                                ? cached
                                : ReadFileWithAutoEncoding(filePath);
                            string fileName = Path.GetFileName(filePath);

                            foreach (var (target, category) in _headerParser.InferTargetsAndCategories(fileName))
                            {
                                int startIndex = counters[category];
                                var members = _headerParser.ParseEnums(source, target, category, startIndex);

                                // Output 成员：根据 c_s_DOUT_CONFIG 的 outputType 判定是否 PWM
                                if (category == MemberCategory.Output)
                                {
                                    foreach (var m in members)
                                    {
                                        if (_doutConfigByName.TryGetValue(m.MemberName, out var cfg))
                                            m.IsPwm = cfg.IsPwmType;
                                    }
                                }

                                // 更新计数器：取最大 GlobalIndex + 1（支持显式值跳跃）
                                counters[category] = members.Count > 0
                                    ? members.Max(m => m.GlobalIndex) + 1
                                    : startIndex;

                                allMembers.AddRange(members);

                                if (members.Count > 0)
                                    LogInfo($"[HeaderParser] {fileName} → {category}/{target} 解析 {members.Count} 个成员");
                            }
                            totalFiles++;
                        }
                        catch (Exception ex)
                        {
                            parseErrors.Add($"{Path.GetFileName(filePath)}: {ex.Message}");
                            LogWarn($"[HeaderParser] 解析 .h 文件失败 {filePath}：{ex.Message}");
                        }
                    }
                }, ct);

                // 规则 11.3：代际校验（第三处 await 之后）——通过后才写 UI 状态
                if (!session.IsCurrent) return;

                // ── UI 线程：将解析结果添加到 ObservableCollection 并订阅事件 ──
                foreach (var m in allMembers)
                {
                    EnumMembers.Add(m);
                    m.PropertyChanged += Member_PropertyChanged;
                }

                HasEnums = EnumMembers.Count > 0;
                UpdateCodePreviews();
                ApplyCategoryFilter();
                RefreshCategoryCounts();

                if (parseErrors.Count > 0)
                {
                    StatusText = $"解析完成（{parseErrors.Count} 个文件失败）— {EnumMembers.Count} 个成员";
                }
                else if (HasEnums)
                {
                    StatusText = $"解析完成 — {totalFiles} 个文件共 {EnumMembers.Count} 个成员，点击「生成代码」";
                    LogInfo($"[HeaderParser] 解析完成，共 {EnumMembers.Count} 个枚举成员");
                }
                else
                {
                    StatusText = "未找到任何目标枚举定义，请确认文件内容";
                    LogWarn($"[HeaderParser] 未发现枚举：{string.Join("; ", _loadedFiles)}");
                }
            }
            catch (OperationCanceledException)
            {
                // 已取消（新解析取代/导航离开/销毁）：不写状态，避免覆盖新操作状态或 zombie 写（规则 11.3）
                LogInfo("[HeaderParser] 解析已取消");
            }
            catch (Exception ex)
            {
                if (session.IsCurrent)
                    StatusText = $"解析失败：{ex.Message}";
                LogError($"[HeaderParser] 解析异常：{ex}");
            }
            finally
            {
                // 仅当前代际管理 IsBusy——过期会话不清除新操作的状态
                if (session.IsCurrent) IsBusy = false;
            }
        }

        private void ExecuteGenerate()
        {
            var selected = EnumMembers.Where(m => m.IsSelected).ToList();
            if (selected.Count == 0)
            {
                StatusText = "没有勾选任何枚举成员，请至少勾选一项";
                return;
            }

            // 一次性快照全部成员，避免在生成过程中响应 UI 变更
            var allMembersSnapshot = EnumMembers.ToList();
            var ctx = new GenerationContext
            {
                AllMembers = allMembersSnapshot,
                DoutConfigByName = _doutConfigByName,
                Bus = _bus,
            };

            var sb = new StringBuilder();
            sb.AppendLine("/**");
            sb.AppendLine($" * Auto-generated by ToolKitHMI CodeGenerator");
            sb.AppendLine($" * Source: {LoadedFileName}");
            sb.AppendLine($" * Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine(" */");
            sb.AppendLine();

            // 遍历生成器列表，每个生成器自行判断是否需要生成
            bool first = true;
            foreach (var gen in _generators)
            {
                if (!gen.ShouldGenerate(ctx)) continue;
                if (!first) sb.AppendLine();
                sb.Append(gen.Generate(ctx));
                first = false;
            }

            GeneratedCode = sb.ToString();
            int lineCount = GeneratedCode.Split('\n').Length;
            StatusText = $"代码生成完毕 — 勾选 {selected.Count} 个成员生成 {lineCount} 行代码，点击「保存 .c 文件」导出";
            LogInfo($"[CodeGenerator] 勾选 {selected.Count} 个成员生成代码 {lineCount} 行");
        }

        private void ExecuteSave()
        {
            if (string.IsNullOrWhiteSpace(GeneratedCode)) return;

            // 确定建议保存目录：优先使用已加载文件所在目录，空则回退到桌面
            string? dir = Path.GetDirectoryName(LoadedFilePath);
            if (string.IsNullOrEmpty(dir))
                dir = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            string suggest = Path.Combine(dir, "hwa_Io_test.c");

            var dlg = new SaveFileDialog
            {
                Title = "保存生成的 .c 文件",
                Filter = "C 源文件 (*.c)|*.c|所有文件 (*.*)|*.*",
                FileName = suggest
            };

            if (dlg.ShowDialog() == true)
            {
                // P0-9 修复：保存经 CodeFileSaver 封装——IO 异常转换为结果对象，命令层零裸奔
                var result = CodeFileSaver.SaveTextUtf8(dlg.FileName, GeneratedCode);
                if (result.Success)
                {
                    StatusText = $"已保存：{Path.GetFileName(dlg.FileName)}";
                    LogInfo($"[HeaderParser] 保存至：{dlg.FileName}");
                }
                else
                {
                    StatusText = $"保存失败：{result.ErrorMessage}";
                    LogError($"保存 .c 文件失败（{dlg.FileName}）：{result.ErrorMessage}");
                }
            }
        }

        // ------------------------------------------------------------------ 代码生成模式

        /// <summary>
        /// 代码生成模式（由成员的 Category 决定）：
        ///   Input  — 对应 INPUTS_ENUM，生成 InputMonitor 函数体（HWA_GetInput 位打包）
        ///   Output — 对应 OUTPUTS_ENUM，生成 OutputMonitor 函数体（HWA_GetOutputStatus 位打包）
        ///   AdcMcu — 对应 AN_MCU_ENUM，生成 AdcMonitor 中 HWA_GetAnalogMcuData 段（每成员1字节槽）
        ///   AdcMux — 对应 AN_MUX_ENUM，生成 AdcMonitor 中 HWA_GetAnalogMuxData 段（每成员8通道）
        /// </summary>
        private enum GenMode { Input, Output, AdcMcu, AdcMux }

        /// <summary>将成员 Category 枚举映射到 GenMode。null 视为未分类，返回 GenMode.Input。</summary>
        private static GenMode CategoryToMode(MemberCategory? category)
        {
            return category switch
            {
                MemberCategory.Input  => GenMode.Input,
                MemberCategory.Output => GenMode.Output,
                MemberCategory.AdcMcu => GenMode.AdcMcu,
                MemberCategory.AdcMux => GenMode.AdcMux,
                null => GenMode.Input,
                _ => throw new ArgumentException($"Unknown category: {category}")
            };
        }

        /// <summary>
        /// 解析完成后重新生成每个成员的 CodePreview，保证 UI 预览与最终生成代码一致。
        /// Input/Output 成员按字节块对齐 &lt;&lt;，与最终生成代码格式完全相同。
        /// CANFD 模式：每 64 字节切数组 s_au8_xxxDataN[localByte]，localByte 0~63。
        /// CAN   模式：每 8 字节切数组 s_au8_xxxDataN[localByte]，localByte 0~7。
        /// AdcMcu/AdcMux 类似 Input/Output，支持 CAN/CANFD 切换：
        ///   MCU 成员每成员 1 槽；MUX 成员每成员 8 槽（MCU 段在前，MUX 段在后，槽位连续）。
        /// </summary>
        private void UpdateCodePreviews()
        {
            // ─── AdcMcu + AdcMux 合并处理（MCU 段在前，MUX 段在后，槽位连续） ───
            var mcuMembers = EnumMembers.Where(m => m.Category == MemberCategory.AdcMcu).OrderBy(m => m.GlobalIndex).ToList();
            var muxMembers = EnumMembers.Where(m => m.Category == MemberCategory.AdcMux).OrderBy(m => m.GlobalIndex).ToList();
            int mcuCount = mcuMembers.Count;

            foreach (var catGroup in EnumMembers.GroupBy(m => m.Category))
            {
                var mode = CategoryToMode(catGroup.Key);

                // AdcMcu 预览：每成员 1 槽
                if (mode == GenMode.AdcMcu)
                {
                    foreach (var m in catGroup)
                    {
                        int slot = m.GlobalIndex;  // MCU 段槽位 = GlobalIndex
                        m.CodePreview = BuildAdcSlotLine(slot, $"HWA_GetAnalogMcuData({m.MemberName})");
                    }
                    continue;
                }

                // AdcMux 预览：每成员 8 槽（起始槽位 = mcuCount + GlobalIndex*8）
                if (mode == GenMode.AdcMux)
                {
                    foreach (var m in catGroup)
                    {
                        int startSlot = mcuCount + m.GlobalIndex * 8;
                        m.CodePreview = BuildAdcSlotLine(startSlot, $"HWA_GetAnalogMuxData({m.MemberName},MUX_CH0)") + "   // +CH1..CH7";
                    }
                    continue;
                }

                // Input/Output 预览（位打包）
                bool isInput = mode == GenMode.Input;
                string arrayBase = isInput ? "s_au8_inputData" : "s_au8_outputData";
                string getter = isInput ? "HWA_GetInput" : "HWA_GetOutputStatus";
                int bytesPerFrame = _bus.BytesPerFrame;

                // 按字节块（每 8 成员一组）生成预览
                foreach (var byteBlock in catGroup.GroupBy(m => m.GlobalIndex / 8))
                {
                    var blockMembers = byteBlock.OrderBy(m => m.GlobalIndex).ToList();
                    int alignWidth = blockMembers.Count > 0
                        ? blockMembers.Max(m => CodeGenHelpers.GetGetterExpr(m.MemberName, getter, m.IsPwm).Length)
                        : 0;

                    foreach (var m in blockMembers)
                    {
                        int bitIdx = m.GlobalIndex % 8;
                        int absByte = m.GlobalIndex / 8;

                        // 帧内下标：CAN 每 8 字节切数组（localByte=absByte%8），CANFD 每 64 字节切数组（localByte=absByte%64）
                        int frameIdx = absByte / bytesPerFrame;
                        string dataArray = $"{arrayBase}{frameIdx}";
                        int dispByte = absByte % bytesPerFrame;

                        m.CodePreview = CodeGenHelpers.BuildBitPackLine(m.MemberName, dispByte, bitIdx, dataArray, getter, alignWidth, m.IsPwm);
                    }
                }
            }
        }

        /// <summary>
        /// 生成 Adc 槽位预览行。
        /// 帧长由 _bus.BytesPerFrame 决定（CAN=8 / CANFD=64），每帧对应一个 s_au8_AdcDataN 数组。
        /// </summary>
        private string BuildAdcSlotLine(int slot, string expr)
        {
            int slotsPerFrame = _bus.BytesPerFrame;
            int frame = slot / slotsPerFrame;
            int localSlot = slot % slotsPerFrame;
            string arrName = $"s_au8_AdcData{CodeGenHelpers.AdcFrameSuffix(frame)}";
            return $"    {arrName}[{localSlot}] = {expr};";
        }

        // ------------------------------------------------------------------ 辅助方法

        /// <summary>
        /// 按 UTF-8 格式读取文件内容。
        /// 严格按 UTF-8 解码（不依赖 BOM），非法字节以 U+FFFD 替换。
        /// 保持与保存端（UTF-8 无 BOM）一致，实现编解码统一。
        /// </summary>
        private static string ReadFileWithAutoEncoding(string path)
        {
            // File.ReadAllText 默认使用 UTF-8 的 DecoderFallback.ReplacementFallback，
            // 非法字节会替换为 U+FFFD，但不影响合法字符的解析。
            return File.ReadAllText(path, Encoding.UTF8);
        }

        /// <summary>
        /// 校验文件大小是否在允许范围内，超出则抛出异常。
        /// </summary>
        private static void ValidateFileSize(string path)
        {
            var fi = new FileInfo(path);
            if (fi.Length > MaxFileSizeBytes)
                throw new InvalidOperationException(
                    $"文件大小 {fi.Length / 1024.0 / 1024.0:F1} MB 超过限制 {MaxFileSizeBytes / 1024 / 1024} MB");
        }

        // ------------------------------------------------------------------ Prism 生命周期

        /// <summary>
        /// 取消在途解析并释放 CTS（规则 11.3）：导航离开/销毁时调用。
        /// M-20 模式：先 Cancel 再 Dispose，防御 ObjectDisposedException。
        /// </summary>
        private void CancelInFlightParse()
        {
            var cts = _parseCts;
            _parseCts = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch (ObjectDisposedException) { }
                try { cts.Dispose(); } catch (ObjectDisposedException) { }
            }
        }

        public void OnNavigatedTo(NavigationContext navigationContext)
            => LogInfo($"[{nameof(HwaCodeGenerationViewModel)}] OnNavigatedTo");

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;

        /// <summary>IRegionMemberLifetime：页面是否持久化缓存</summary>
        public bool KeepAlive => false;

        public void OnNavigatedFrom(NavigationContext navigationContext)
        {
            // 规则 11.3：离开页面——取消在途解析 + 失效代际，杜绝 zombie 续体写已销毁 VM
            CancelInFlightParse();
            _activationScope.Leave();
            LogInfo($"[{nameof(HwaCodeGenerationViewModel)}] OnNavigatedFrom");
        }

        public void Destroy()
        {
            // 规则 11.3：销毁兜底——取消在途解析 + 失效代际（OnNavigatedFrom 未触发时）
            CancelInFlightParse();
            _activationScope.Leave();

            // M-15 修复：使用快照防止 Destroy 与解析任务并发修改 EnumMembers 导致迭代异常
            List<EnumMemberModel> memberSnapshot;
            try { memberSnapshot = EnumMembers.ToList(); }
            catch (Exception ex)
            {
                // P2-1：并发清理竞态下的快照兜底（返回空列表继续清理），记录便于诊断
                LogDebug($"[{nameof(HwaCodeGenerationViewModel)}] Destroy 快照失败: {ex.Message}");
                memberSnapshot = new();
            }

            foreach (var m in memberSnapshot)
            {
                try { m.PropertyChanged -= Member_PropertyChanged; }
                catch { }
            }

            try { EnumMembers.Clear(); } catch { }
            try { _loadedFiles.Clear(); } catch { }
            try { _loadedCFiles.Clear(); } catch { }
            try { _doutConfigs.Clear(); } catch { }
            try { _doutConfigByName.Clear(); } catch { }
            LogWarn($"[{nameof(HwaCodeGenerationViewModel)}] Destroy");
        }
    }
}
