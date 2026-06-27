using Microsoft.Win32;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Navigation.Regions;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Data;
using ToolKitHMI.Globals;
using ToolKitHMI.Models;
using ToolKitHMI.Services;

namespace ToolKitHMI.ViewModels
{
    /// <summary>
    /// HistoryReplay 页面 ViewModel
    /// 功能：拖拽加载 .h 头文件 → 解析所有 enum 枚举成员 →
    ///       生成 hwa_setoutput(枚举, array[index]); 代码 → 导出 .c 文件
    /// </summary>
    public class HistoryReplayViewModel : BindableBase, INavigationAware, IDestructible
    {
        // ------------------------------------------------------------------ 字段
        private readonly ILogService _log;

        private string _dropHintText = "将 .h 头文件拖拽到此区域";
        private string _loadedFilePath = string.Empty;
        private string _loadedFileName = string.Empty;
        private string _statusText = "就绪 — 请拖入 .h 文件";
        private string _generatedCode = string.Empty;
        private bool _hasFile;
        private bool _hasEnums;
        private string _targetEnumName = "INPUTS_ENUM";

        // Legacy 代码生成默认值（原配置区输入框移除后改为内部常量）
        private const string LegacyFuncName = "SetOutputs";
        private const string LegacyArrayName = "array";
        private bool _showInput = true;
        private bool _showOutput = true;
        private bool _showAdc = true;
        private bool _showLegacy = true;
        private bool _isCanFd = false;   // false=CAN（每8字节切数组+独立CAN帧）  true=CANFD（单一大数组+一次发送）

        /// <summary>当前加载的所有 .h 文件路径（支持多文件拖拽）</summary>
        private readonly List<string> _loadedFiles = new();

        /// <summary>当前加载的 .c 文件路径（用于解析输出配置结构体）</summary>
        private readonly List<string> _loadedCFiles = new();

        /// <summary>Output 成员名 → u8_outputType 映射（从 .c 文件 c_s_DOUT_CONFIG 数组解析）</summary>
        private readonly Dictionary<string, string> _outputTypeMap = new();

        // ------------------------------------------------------------------ 构造
        public HistoryReplayViewModel(ILogService log)
        {
            _log = log;

            ParseCommand = new DelegateCommand(ExecuteParse, () => HasFile)
                .ObservesProperty(() => HasFile);
            GenerateCommand = new DelegateCommand(ExecuteGenerate, () => HasEnums)
                .ObservesProperty(() => HasEnums);
            SaveCommand = new DelegateCommand(ExecuteSave, () => !string.IsNullOrWhiteSpace(GeneratedCode))
                .ObservesProperty(() => GeneratedCode);
            SelectAllCommand = new DelegateCommand(ExecuteSelectAll);
            DeselectAllCommand = new DelegateCommand(ExecuteDeselectAll);
            BrowseFileCommand = new DelegateCommand(ExecuteBrowseFile);
            DropFilesCommand = new DelegateCommand<string[]>(ExecuteDropFiles);

            _log.Debug($"[{nameof(HistoryReplayViewModel)}] 构造");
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
        public bool ShowInput  { get => _showInput;  set { if (SetProperty(ref _showInput,  value)) ApplyCategoryFilter(); } }
        public bool ShowOutput { get => _showOutput; set { if (SetProperty(ref _showOutput, value)) ApplyCategoryFilter(); } }
        public bool ShowAdc    { get => _showAdc;    set { if (SetProperty(ref _showAdc,    value)) ApplyCategoryFilter(); } }
        public bool ShowLegacy { get => _showLegacy; set { if (SetProperty(ref _showLegacy, value)) ApplyCategoryFilter(); } }

        /// <summary>
        /// 总线模式开关：false=CAN（每 8 字节切换数组 s_au8_xxxDataN，每数组对应一个 CAN 帧 + 独立 ID）；
        ///               true =CANFD（单一数组 s_au8_xxxData0，所有字节连续，一次 CANFD 发送）。
        /// 切换时刷新所有成员的 CodePreview，使预览立即反映新模式。
        /// </summary>
        public bool IsCanFd
        {
            get => _isCanFd;
            set
            {
                if (SetProperty(ref _isCanFd, value))
                    UpdateCodePreviews();
            }
        }

        /// <summary>各类别已勾选成员数（用于标题栏徽章显示）</summary>
        public int InputSelectedCount  => EnumMembers.Count(m => m.Category == "Input"  && m.IsSelected);
        public int OutputSelectedCount => EnumMembers.Count(m => m.Category == "Output" && m.IsSelected);
        public int AdcSelectedCount     => EnumMembers.Count(m => (m.Category == "AdcMcu" || m.Category == "AdcMux") && m.IsSelected);
        public int LegacySelectedCount => EnumMembers.Count(m => m.Category == "Legacy" && m.IsSelected);
        public int InputTotalCount  => EnumMembers.Count(m => m.Category == "Input");
        public int OutputTotalCount => EnumMembers.Count(m => m.Category == "Output");
        public int AdcTotalCount    => EnumMembers.Count(m => m.Category == "AdcMcu" || m.Category == "AdcMux");
        public int LegacyTotalCount => EnumMembers.Count(m => m.Category == "Legacy");

        /// <summary>
        /// 根据 ShowInput/ShowOutput/ShowAdc 过滤 EnumMembers 的默认视图。
        /// Legacy 成员始终显示（其筛选开关已移除，改为 CANFD 模式切换）。
        /// 在筛选开关变化、解析完成后调用。
        /// </summary>
        private void ApplyCategoryFilter()
        {
            var view = CollectionViewSource.GetDefaultView(EnumMembers);
            view.Filter = obj =>
            {
                if (obj is not EnumMemberModel m) return true;
                return m.Category switch
                {
                    "Input"  => ShowInput,
                    "Output" => ShowOutput,
                    "AdcMcu" or "AdcMux" => ShowAdc,
                    _       => true   // Legacy 及其它分类始终显示
                };
            };
        }

        /// <summary>刷新各类别计数属性（DataGrid 徽章显示）</summary>
        private void RefreshCategoryCounts()
        {
            RaisePropertyChanged(nameof(InputTotalCount));
            RaisePropertyChanged(nameof(OutputTotalCount));
            RaisePropertyChanged(nameof(AdcTotalCount));
            RaisePropertyChanged(nameof(LegacyTotalCount));
            RaisePropertyChanged(nameof(InputSelectedCount));
            RaisePropertyChanged(nameof(OutputSelectedCount));
            RaisePropertyChanged(nameof(AdcSelectedCount));
            RaisePropertyChanged(nameof(LegacySelectedCount));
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
        public DelegateCommand SelectAllCommand { get; }
        public DelegateCommand DeselectAllCommand { get; }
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
            EnumMembers.Clear();
            HasEnums = false;

            // 单文件时同步 TargetEnumName（多文件时该属性不再用于决定成员分类，
            // 每个 EnumMemberModel 自带 Category，TargetEnumName 仅作显示参考）
            if (hFiles.Count == 1)
            {
                var (target, _) = InferTargetAndCategory(Path.GetFileName(hFiles[0]));
                TargetEnumName = target;
            }

            _log.Info($"[HeaderParser] 加载文件：{string.Join("; ", hFiles)}");
        }

        /// <summary>
        /// 根据文件名推断该文件需解析的目标枚举与分类列表。
        /// 一个文件可对应多个枚举：
        ///   *input*  → INPUTS_ENUM/Input + AN_MCU_ENUM/AdcMcu + AN_MUX_ENUM/AdcMux
        ///   *output* → OUTPUTS_ENUM/Output
        ///   其它     → 空串/Legacy（解析文件内所有枚举）
        /// </summary>
        private static List<(string target, string category)> InferTargetsAndCategories(string fileName)
        {
            string fn = (fileName ?? string.Empty).ToUpperInvariant();
            if (fn.Contains("INPUT"))
                return new()
                {
                    ("INPUTS_ENUM", "Input"),
                    ("AN_MCU_ENUM", "AdcMcu"),
                    ("AN_MUX_ENUM", "AdcMux"),
                };
            if (fn.Contains("OUTPUT"))
                return new() { ("OUTPUTS_ENUM", "Output") };
            return new() { (string.Empty, "Legacy") };
        }

        /// <summary>向后兼容：取首个目标用于 TargetEnumName 显示参考。</summary>
        private static (string target, string category) InferTargetAndCategory(string fileName)
        {
            var list = InferTargetsAndCategories(fileName);
            return list.Count > 0 ? list[0] : (string.Empty, "Legacy");
        }

        // ------------------------------------------------------------------ 私有方法

        private void ExecuteBrowseFile()
        {
            var dlg = new OpenFileDialog
            {
                Title = "选择 C 头/源文件（可多选）",
                Filter = "C 文件 (*.h;*.c)|*.h;*.c|C 头文件 (*.h)|*.h|C 源文件 (*.c)|*.c|所有文件 (*.*)|*.*",
                Multiselect = true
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

        private void ExecuteParse()
        {
            if (!HasFile) return;

            try
            {
                EnumMembers.Clear();

                // 解析 .c 文件中 c_s_DOUT_CONFIG 数组，构建 Output 成员名 → u8_outputType 映射
                // 用于判定 Output 成员是否为 PWM 类型（影响 OutputMonitor 生成格式）
                _outputTypeMap.Clear();
                foreach (var cPath in _loadedCFiles)
                {
                    try
                    {
                        var cSource = File.ReadAllText(cPath, Encoding.UTF8);
                        ParseOutputConfigTypes(cSource);
                        _log.Info($"[HeaderParser] 解析输出配置 {Path.GetFileName(cPath)} → {_outputTypeMap.Count} 项");
                    }
                    catch (Exception ex)
                    {
                        _log.Warn($"[HeaderParser] 解析 .c 文件失败 {cPath}：{ex.Message}");
                    }
                }

                // 每种 Category 独立计数 GlobalIndex（位打包/帧打包各自独立）
                var counters = new Dictionary<string, int>
                {
                    ["Input"] = 0, ["Output"] = 0,
                    ["AdcMcu"] = 0, ["AdcMux"] = 0, ["Legacy"] = 0
                };
                int totalFiles = 0;

                foreach (var filePath in _loadedFiles)
                {
                    string source = File.ReadAllText(filePath, Encoding.UTF8);
                    string fileName = Path.GetFileName(filePath);

                    // 同一文件可解析多个目标枚举（inputs 文件 → INPUTS_ENUM + AN_MCU_ENUM + AN_MUX_ENUM）
                    foreach (var (target, category) in InferTargetsAndCategories(fileName))
                    {
                        int startIndex = counters[category];
                        var members = ParseEnums(source, target, category, startIndex);

                        // Output 成员：根据 .c 文件中 c_s_DOUT_CONFIG 的 u8_outputType 判定是否 PWM
                        if (category == "Output")
                        {
                            foreach (var m in members)
                            {
                                if (_outputTypeMap.TryGetValue(m.MemberName, out var outType))
                                    m.IsPwm = outType.Contains("PWM", StringComparison.OrdinalIgnoreCase);
                            }
                        }

                        counters[category] = startIndex + members.Count;

                        foreach (var m in members)
                            EnumMembers.Add(m);

                        if (members.Count > 0)
                            _log.Info($"[HeaderParser] {fileName} → {category}/{target} 解析 {members.Count} 个成员");
                    }
                    totalFiles++;
                }

                HasEnums = EnumMembers.Count > 0;
                UpdateCodePreviews();

                // 订阅每个成员的 IsSelected 变化，实时刷新标题栏徽章计数
                foreach (var m in EnumMembers)
                    m.PropertyChanged -= Member_PropertyChanged;
                foreach (var m in EnumMembers)
                    m.PropertyChanged += Member_PropertyChanged;

                ApplyCategoryFilter();
                RefreshCategoryCounts();

                if (HasEnums)
                {
                    StatusText = $"解析完成 — {totalFiles} 个文件共 {EnumMembers.Count} 个成员，点击「生成代码」";
                    _log.Info($"[HeaderParser] 解析完成，共 {EnumMembers.Count} 个枚举成员");
                }
                else
                {
                    StatusText = "未找到任何目标枚举定义，请确认文件内容";
                    _log.Warn($"[HeaderParser] 未发现枚举：{string.Join("; ", _loadedFiles)}");
                }
            }
            catch (Exception ex)
            {
                StatusText = $"解析失败：{ex.Message}";
                _log.Error($"[HeaderParser] 解析异常：{ex}");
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

            var sb = new StringBuilder();
            sb.AppendLine("/**");
            sb.AppendLine($" * Auto-generated by ToolKitHMI HeaderParser");
            sb.AppendLine($" * Source: {LoadedFileName}");
            sb.AppendLine($" * Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine(" */");
            sb.AppendLine();

            bool first = true;
            // 按 Category 分组生成对应函数体；同组内传入所有成员以保留位序（未勾选的注释掉）
            // AdcMcu + AdcMux 合并到同一个 AdcMonitor 函数（MCU 段在前，MUX 段在后，帧序连续）
            foreach (var category in new[] { "Input", "Output", "Adc", "Legacy" })
            {
                if (category == "Adc")
                {
                    var mcuAll = EnumMembers.Where(m => m.Category == "AdcMcu").ToList();
                    var muxAll = EnumMembers.Where(m => m.Category == "AdcMux").ToList();
                    if (!mcuAll.Any(m => m.IsSelected) && !muxAll.Any(m => m.IsSelected)) continue;

                    if (!first) sb.AppendLine();
                    sb.Append(BuildAdcMonitorFunction(mcuAll, muxAll));
                    first = false;
                    continue;
                }

                var groupAll = EnumMembers.Where(m => m.Category == category).ToList();
                if (!groupAll.Any(m => m.IsSelected)) continue;

                if (!first) sb.AppendLine();
                if (category == "Legacy")
                    sb.Append(BuildLegacyFunction(groupAll));
                else
                    sb.Append(BuildBitPackFunction(groupAll, CategoryToMode(category)));
                first = false;
            }

            GeneratedCode = sb.ToString();
            StatusText = $"代码生成完毕 — {selected.Count} 行，点击「保存 .c 文件」导出";
            _log.Info($"[HeaderParser] 生成代码 {selected.Count} 行");
        }

        /// <summary>
        /// 生成 AdcMonitor 函数体（符合 Hwa_Io_Gen.c 中 void AdcMonitor(void) 格式）。
        ///   - AN_MCU_ENUM 成员：每成员 1 个字节槽 → s_au8_AdcDataX[n] = HWA_GetAnalogMcuData(MEMBER);
        ///   - AN_MUX_ENUM 成员：每成员 8 个通道槽 → s_au8_AdcDataX[n] = HWA_GetAnalogMuxData(MEMBER, MUX_CHn);
        ///   - CAN   模式：每 8 个槽位为一帧，对应一个 s_au8_AdcDataN[8] 数组 + 独立 CAN 发送块
        ///   - CANFD 模式：单一数组 s_au8_AdcData0[64]，所有槽连续，一次 CANFD 发送
        ///   - CAN   模式帧序号 → 数组后缀：0-9 用数字，10+ 用 A-Z
        ///   - CAN   模式 CAN ID：帧 0-8 用 0x6F7+frame，帧 9+ 用 0x7F0+(frame-9)（与原文件一致）
        ///   - CANFD 模式 CAN ID：0x6F7（单一帧）
        ///   - MCU 段在前，MUX 段在后；MCU 段不足 8 的部分用 0x00 填充
        ///   - 未勾选成员：保留槽位，行以 // 注释
        /// </summary>
        private string BuildAdcMonitorFunction(List<EnumMemberModel> mcuMembers, List<EnumMemberModel> muxMembers)
        {
            // 1. 构建槽位列表：每槽 = (代码表达式, 是否勾选)
            //    MCU 成员 → 1 槽；MUX 成员 → 8 槽（MUX_CH0..MUX_CH7）
            var slots = new List<(string expr, bool selected)>();
            foreach (var m in mcuMembers.OrderBy(m => m.GlobalIndex))
                slots.Add(($"HWA_GetAnalogMcuData({m.MemberName})", m.IsSelected));

            string[] muxChannels = { "MUX_CH0","MUX_CH1","MUX_CH2","MUX_CH3","MUX_CH4","MUX_CH5","MUX_CH6","MUX_CH7" };
            foreach (var m in muxMembers.OrderBy(m => m.GlobalIndex))
                foreach (var ch in muxChannels)
                    slots.Add(($"HWA_GetAnalogMuxData({m.MemberName},{ch})", m.IsSelected));

            int totalSlots = slots.Count;

            var sb = new StringBuilder();
            sb.AppendLine("void AdcMonitor(void)");
            sb.AppendLine("{");

            if (_isCanFd)
            {
                // ─────────── CANFD 模式：每 64 槽一帧，每帧独立数组 + CAN 发送块 ───────────
                // CANFD 单帧最大 64 字节，槽位超过 64 时切换到 s_au8_AdcData1[0] 继续
                const int slotsPerFrame = 64;
                int frameCount = (totalSlots + slotsPerFrame - 1) / slotsPerFrame;
                if (frameCount == 0) frameCount = 1;

                // 声明所有数组（每帧 64 字节）
                for (int f = 0; f < frameCount; f++)
                    sb.AppendLine($"    UINT8 s_au8_AdcData{AdcFrameSuffix(f)}[64]={{{string.Join(",", Enumerable.Repeat("0", slotsPerFrame))}}};");

                sb.AppendLine();
                sb.AppendLine("    Can_PduType s_pduInfo;    ");
                sb.AppendLine("    s_pduInfo.swPduHandle = 0;");

                // 逐帧生成：64 槽一帧，含数组赋值 + CAN 发送块
                for (int f = 0; f < frameCount; f++)
                {
                    string arrName = $"s_au8_AdcData{AdcFrameSuffix(f)}";
                    int frameStart = f * slotsPerFrame;
                    int frameEnd = Math.Min(frameStart + slotsPerFrame, totalSlots);
                    int usedSlots = frameEnd - frameStart;
                    // 实际发送长度：本帧使用的槽数向上取 8 对齐（最小 8）
                    int sendLen = Math.Max(8, (usedSlots + 7) / 8 * 8);

                    sb.AppendLine();
                    for (int s = 0; s < slotsPerFrame; s++)
                    {
                        int idx = frameStart + s;
                        if (idx < totalSlots)
                        {
                            var (expr, sel) = slots[idx];
                            string line = $"    {arrName}[{s}] = {expr};";
                            sb.AppendLine(sel ? line : "//" + line);
                        }
                        else
                        {
                            // 不足 64 的部分用 0x00 填充
                            sb.AppendLine($"    {arrName}[{s}] = 0x00;");
                        }
                    }

                    sb.AppendLine();
                    sb.AppendLine($"    s_pduInfo.sdu = {arrName};");
                    sb.AppendLine($"    s_pduInfo.length = {sendLen};");
                    sb.AppendLine($"    s_pduInfo.id = 0x{AdcCanId(f):X3};");
                    sb.AppendLine();
                    sb.AppendLine("    BCM_TestTransmit_HWA(s_pduInfo.id, s_pduInfo.sdu, s_pduInfo.length);");
                }
            }
            else
            {
                // ─────────── CAN 模式：每 8 槽一帧，每帧独立数组 + CAN 发送块 ───────────
                int frameCount = (totalSlots + 7) / 8;
                if (frameCount == 0) frameCount = 1;  // 至少声明一个数组，与原文件一致

                // 声明所有数组（与原文件风格一致，每行一个）
                for (int f = 0; f < frameCount; f++)
                    sb.AppendLine($"    UINT8 s_au8_AdcData{AdcFrameSuffix(f)}[8]={{0,0,0,0,0,0,0,0}};");

                sb.AppendLine();
                sb.AppendLine("    Can_PduType s_pduInfo;    ");
                sb.AppendLine("    s_pduInfo.length = 8;    ");
                sb.AppendLine("    s_pduInfo.swPduHandle = 0;");

                // 逐帧生成：8 槽一帧，含数组赋值 + CAN 发送块
                for (int f = 0; f < frameCount; f++)
                {
                    string arrName = $"s_au8_AdcData{AdcFrameSuffix(f)}";
                    sb.AppendLine();

                    for (int s = 0; s < 8; s++)
                    {
                        int idx = f * 8 + s;
                        if (idx < totalSlots)
                        {
                            var (expr, sel) = slots[idx];
                            string line = $"    {arrName}[{s}] = {expr};";
                            sb.AppendLine(sel ? line : "//" + line);
                        }
                        else
                        {
                            // 数据末尾不足 8 的部分用 0x00 填充（与原文件 AdcData3 一致）
                            sb.AppendLine($"    {arrName}[{s}] = 0x00;");
                        }
                    }

                    sb.AppendLine();
                    sb.AppendLine($"    s_pduInfo.sdu = {arrName};");
                    sb.AppendLine($"    s_pduInfo.id = 0x{AdcCanId(f):X3};");
                    sb.AppendLine();
                    sb.AppendLine("    BCM_TestTransmit_HWA(s_pduInfo.id, s_pduInfo.sdu, s_pduInfo.length);");
                }
            }

            sb.AppendLine();
            sb.AppendLine("}");
            return sb.ToString();
        }

        /// <summary>
        /// AdcMonitor 帧序号 → 数组后缀：0-9 用数字字符，10-35 用 A-Z 字母。
        /// 与 Hwa_Io_Gen.c 中 s_au8_AdcData0..9, A..N 命名一致。
        /// </summary>
        private static string AdcFrameSuffix(int frame) =>
            frame < 10 ? frame.ToString() : ((char)('A' + frame - 10)).ToString();

        /// <summary>
        /// AdcMonitor 帧序号 → CAN ID。
        /// 帧 0-8 用 0x6F7+frame（0x6F7..0x6FF）；
        /// 帧 9+  用 0x7F0+(frame-9)（0x7F0..），与 Hwa_Io_Gen.c 原始 ID 序列一致。
        /// </summary>
        private static int AdcCanId(int frame) =>
            frame < 9 ? 0x6F7 + frame : 0x7F0 + (frame - 9);

        /// <summary>
        /// 生成 InputMonitor/OutputMonitor 函数体（位打包格式）。
        /// 成员按 GlobalIndex 连续打包进 UINT8[8] 数组，
        ///   byteIdx = GlobalIndex / 8，bitIdx = GlobalIndex % 8。
        /// 未勾选的成员保留其位序（行被注释掉），与 Hwa_Io_Gen.c 中既有写法一致。
        /// </summary>
        private string BuildBitPackFunction(List<EnumMemberModel> members, GenMode mode)
        {
            bool isInput = mode == GenMode.Input;
            string funcName = isInput ? "InputMonitor" : "OutputMonitor";
            string arrayBase = isInput ? "s_au8_inputData" : "s_au8_outputData";
            string getter = isInput ? "HWA_GetInput" : "HWA_GetOutputStatus";
            // CAN ID 基址：InputMonitor=0x6F0，OutputMonitor=0x6F2（与 Hwa_Io_Gen.c 原文件一致）
            int canIdBase = isInput ? 0x6F0 : 0x6F2;

            var sb = new StringBuilder();
            sb.AppendLine($"void {funcName}(void)");
            sb.AppendLine("{");

            // 计算实际使用的字节数（最后一个成员所在字节 +1，至少 1）
            int totalBytes = members.Count > 0 ? (members.Max(m => m.GlobalIndex) / 8 + 1) : 1;

            if (_isCanFd)
            {
                // ─────────── CANFD 模式：每 64 字节一帧，每帧独立数组 + CAN 发送块 ───────────
                // CANFD 单帧最大 64 字节，字节数超过 64 时切换到 s_au8_xxxData1[0] 继续
                const int bytesPerFrame = 64;
                int frameCount = (totalBytes + bytesPerFrame - 1) / bytesPerFrame;
                if (frameCount < 1) frameCount = 1;

                // 声明所有数组（每帧 64 字节）
                for (int f = 0; f < frameCount; f++)
                    sb.AppendLine($"    UINT8 {arrayBase}{f}[{bytesPerFrame}]={{{string.Join(",", Enumerable.Repeat("0", bytesPerFrame))}}};");

                sb.AppendLine();
                sb.AppendLine("    Can_PduType s_pduInfo;    ");
                sb.AppendLine("    s_pduInfo.swPduHandle = 0;");

                // 每帧生成位打包 + 独立 CAN 发送块
                for (int f = 0; f < frameCount; f++)
                {
                    string dataArray = $"{arrayBase}{f}";
                    int frameStartByte = f * bytesPerFrame;
                    int frameEndByte = Math.Min(frameStartByte + bytesPerFrame, totalBytes);
                    int usedBytes = frameEndByte - frameStartByte;
                    // 实际发送长度：本帧使用的字节数向上取 8 对齐（最小 8）
                    int sendLen = Math.Max(8, (usedBytes + 7) / 8 * 8);

                    // 该帧对应的成员（GlobalIndex/8 落在该帧字节范围内）
                    var frameMembers = members
                        .Where(m => m.GlobalIndex / 8 >= frameStartByte && m.GlobalIndex / 8 < frameEndByte)
                        .OrderBy(m => m.GlobalIndex)
                        .ToList();

                    sb.AppendLine();
                    sb.AppendLine($"    //Frame {f}");
                    AppendBitPackBytes(sb, frameMembers, arrayBase, getter,
                        arrayIdxOffset: frameStartByte, bytesPerArray: bytesPerFrame, arrayNameOverride: dataArray);

                    sb.AppendLine();
                    sb.AppendLine($"    s_pduInfo.sdu = {dataArray};");
                    sb.AppendLine($"    s_pduInfo.length = {sendLen};");
                    sb.AppendLine($"    s_pduInfo.id = 0x{canIdBase + f:X3};");
                    sb.AppendLine();
                    sb.AppendLine("    BCM_TestTransmit_HWA(s_pduInfo.id, s_pduInfo.sdu, s_pduInfo.length);");
                    sb.AppendLine("    ");
                }
            }
            else
            {
                // ─────────── CAN 模式：每 8 字节切换数组，每数组对应一个 CAN 帧 ───────────
                int arrayCount = (totalBytes + 7) / 8;
                if (arrayCount < 1) arrayCount = 1;

                // 声明所有数组
                for (int i = 0; i < arrayCount; i++)
                    sb.AppendLine($"    UINT8 {arrayBase}{i}[8]={{0,0,0,0,0,0,0,0}};");

                sb.AppendLine();
                sb.AppendLine("    Can_PduType s_pduInfo;    ");
                sb.AppendLine("    s_pduInfo.length = 8;    ");
                sb.AppendLine("    s_pduInfo.swPduHandle = 0;");

                // 每个数组生成位打包 + 独立 CAN 发送块
                for (int arrIdx = 0; arrIdx < arrayCount; arrIdx++)
                {
                    string dataArray = $"{arrayBase}{arrIdx}";
                    // 该数组对应的字节范围 [arrIdx*8, arrIdx*8+8)
                    var arrMembers = members
                        .Where(m => m.GlobalIndex / 8 >= arrIdx * 8 && m.GlobalIndex / 8 < (arrIdx + 1) * 8)
                        .OrderBy(m => m.GlobalIndex)
                        .ToList();

                    sb.AppendLine();
                    sb.AppendLine($"    //Array {arrIdx}");
                    AppendBitPackBytes(sb, arrMembers, arrayBase, getter,
                        arrayIdxOffset: arrIdx * 8, bytesPerArray: 8, arrayNameOverride: dataArray);

                    sb.AppendLine();
                    sb.AppendLine($"    s_pduInfo.sdu = {dataArray};");
                    sb.AppendLine($"    s_pduInfo.id = 0x{canIdBase + arrIdx:X3};");
                    sb.AppendLine();
                    sb.AppendLine("    BCM_TestTransmit_HWA(s_pduInfo.id, s_pduInfo.sdu, s_pduInfo.length);");
                    sb.AppendLine("    ");
                }
            }

            sb.AppendLine("}");
            return sb.ToString();
        }

        /// <summary>
        /// 按 8 字节块逐位输出位打包行（带 &lt;&lt; 对齐），未勾选成员以注释保留位序。
        /// CANFD 模式：arrayIdxOffset=0, bytesPerArray=总长, arrayNameOverride=null（用 {arrayBase}0）
        /// CAN   模式：arrayIdxOffset=该数组起始字节, bytesPerArray=8, arrayNameOverride=该数组名
        /// </summary>
        private void AppendBitPackBytes(StringBuilder sb, List<EnumMemberModel> members,
            string arrayBase, string getter, int arrayIdxOffset, int bytesPerArray,
            string? arrayNameOverride = null)
        {
            string dataArray = arrayNameOverride ?? $"{arrayBase}0";

            int minByte = members.Count > 0 ? members.Min(m => m.GlobalIndex) / 8 : arrayIdxOffset;
            int maxByte = members.Count > 0 ? members.Max(m => m.GlobalIndex) / 8 : arrayIdxOffset;

            for (int absByte = minByte; absByte <= maxByte; absByte++)
            {
                int localByte = absByte - arrayIdxOffset;   // 该数组内的字节下标（CAN 模式 0~7；CANFD 模式 0..N-1）
                if (localByte < 0 || localByte >= bytesPerArray) continue;

                sb.AppendLine();
                sb.AppendLine($"    //Byte {absByte}");
                var byteMembers = members
                    .Where(m => m.GlobalIndex / 8 == absByte)
                    .OrderBy(m => m.GlobalIndex)
                    .ToList();

                int alignWidth = byteMembers.Count > 0
                    ? byteMembers.Max(m => GetGetterExpr(m.MemberName, getter, m.IsPwm).Length)
                    : 0;

                foreach (var m in byteMembers)
                {
                    int bitIdx = m.GlobalIndex % 8;
                    string line = BuildBitPackLine(m.MemberName, localByte, bitIdx, dataArray, getter, alignWidth, m.IsPwm);
                    sb.AppendLine(m.IsSelected ? line : "//" + line);
                }
            }
        }

        /// <summary>生成 hwa_setoutput(Member, array[index]) 旧格式函数（兼容非 IN/OUT 枚举）。</summary>
        private string BuildLegacyFunction(List<EnumMemberModel> members)
        {
            string funcName = LegacyFuncName;
            string arrName = LegacyArrayName;

            var sb = new StringBuilder();
            sb.AppendLine($"void {funcName}(void)");
            sb.AppendLine("{");

            var groups = members
                .Where(m => m.IsSelected)
                .GroupBy(m => m.EnumTypeName);
            bool first = true;
            foreach (var group in groups)
            {
                if (!first) sb.AppendLine();
                sb.AppendLine($"    /* enum {group.Key} */");
                foreach (var member in group)
                    sb.AppendLine($"    hwa_setoutput({member.MemberName}, {arrName}[{member.GlobalIndex}]);");
                first = false;
            }

            sb.AppendLine("}");
            return sb.ToString();
        }

        private void ExecuteSave()
        {
            if (string.IsNullOrWhiteSpace(GeneratedCode)) return;

            // 从生成代码中提取首个 void 函数名作为建议文件名；提取失败回退到 Hwa_Io_Gen
            string funcName = "Hwa_Io_Gen";
            var match = Regex.Match(GeneratedCode, @"void\s+(\w+)\s*\(", RegexOptions.Multiline);
            if (match.Success) funcName = match.Groups[1].Value;

            string suggest = Path.Combine(
                Path.GetDirectoryName(LoadedFilePath) ?? Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                $"{funcName}.c");

            var dlg = new SaveFileDialog
            {
                Title = "保存生成的 .c 文件",
                Filter = "C 源文件 (*.c)|*.c|所有文件 (*.*)|*.*",
                FileName = suggest
            };

            if (dlg.ShowDialog() == true)
            {
                File.WriteAllText(dlg.FileName, GeneratedCode, new UTF8Encoding(false));
                StatusText = $"已保存：{Path.GetFileName(dlg.FileName)}";
                _log.Info($"[HeaderParser] 保存至：{dlg.FileName}");
            }
        }

        private void ExecuteSelectAll()
        {
            foreach (var m in EnumMembers) m.IsSelected = true;
            RefreshCategoryCounts();
        }

        private void ExecuteDeselectAll()
        {
            foreach (var m in EnumMembers) m.IsSelected = false;
            RefreshCategoryCounts();
        }

        // ------------------------------------------------------------------ 代码生成模式

        /// <summary>
        /// 代码生成模式（由成员的 Category 决定）：
        ///   Input  — 对应 INPUTS_ENUM，生成 InputMonitor 函数体（HWA_GetInput 位打包）
        ///   Output — 对应 OUTPUTS_ENUM，生成 OutputMonitor 函数体（HWA_GetOutputStatus 位打包）
        ///   AdcMcu — 对应 AN_MCU_ENUM，生成 AdcMonitor 中 HWA_GetAnalogMcuData 段（每成员1字节槽）
        ///   AdcMux — 对应 AN_MUX_ENUM，生成 AdcMonitor 中 HWA_GetAnalogMuxData 段（每成员8通道）
        ///   Legacy — 其它枚举，回退到 hwa_setoutput(Member, array[index]) 旧格式
        /// </summary>
        private enum GenMode { Legacy, Input, Output, AdcMcu, AdcMux }

        /// <summary>将成员 Category 字符串映射到 GenMode。</summary>
        private static GenMode CategoryToMode(string category)
        {
            return category switch
            {
                "Input"  => GenMode.Input,
                "Output" => GenMode.Output,
                "AdcMcu" => GenMode.AdcMcu,
                "AdcMux" => GenMode.AdcMux,
                _        => GenMode.Legacy
            };
        }

        /// <summary>生成单个成员的代码预览行（与最终生成代码格式一致，按成员 Category 决定格式）。</summary>
        private string BuildMemberLine(EnumMemberModel m)
        {
            var mode = CategoryToMode(m.Category);
            int byteIdx = m.GlobalIndex / 8;
            int bitIdx = m.GlobalIndex % 8;
            switch (mode)
            {
                case GenMode.Input:
                    return $"    s_au8_inputData0[{byteIdx}] |=  HWA_GetInput({m.MemberName})          << {bitIdx};";
                case GenMode.Output:
                    return $"    s_au8_outputData0[{byteIdx}] |=  HWA_GetOutputStatus({m.MemberName})          << {bitIdx};";
                case GenMode.AdcMcu:
                    // AdcMonitor 中 MCU 成员每成员占 1 个字节槽位（非位打包）
                    return $"    s_au8_AdcData?[{m.GlobalIndex % 8}] =  HWA_GetAnalogMcuData({m.MemberName});";
                case GenMode.AdcMux:
                    // AdcMonitor 中 MUX 成员展开为 8 个通道（MUX_CH0..MUX_CH7）
                    return $"    s_au8_AdcData?[?]  =  HWA_GetAnalogMuxData({m.MemberName}, MUX_CH0..7);   // ×8";
                default:
                    return $"    hwa_setoutput({m.MemberName}, {LegacyArrayName}[{m.GlobalIndex}]);";
            }
        }

        /// <summary>
        /// 生成单个位打包成员行（带 &lt;&lt; 对齐）。
        /// 格式：    s_au8_inputData0[byteIdx] |=  HWA_GetInput(MEMBER)          &lt;&lt; bitIdx;
        /// alignWidth 为 getter 表达式部分的目标宽度，用 PadRight 填充使同字节块内 &lt;&lt; 对齐。
        /// isPwm=true（仅 Output 类别）时生成三元格式 ((HWA_GetOutputStatus(MEMBER)>0)?1:0)。
        /// </summary>
        private static string BuildBitPackLine(string memberName, int byteIdx, int bitIdx,
            string dataArray, string getter, int alignWidth, bool isPwm = false)
        {
            string getterExpr = GetGetterExpr(memberName, getter, isPwm);
            string padded = getterExpr.PadRight(alignWidth);
            return $"    {dataArray}[{byteIdx}] |=  {padded} << {bitIdx};";
        }

        /// <summary>
        /// 构建 getter 表达式。
        /// 非 PWM：getter(MemberName)；PWM（仅 Output）：((getter(MemberName)>0)?1:0)。
        /// </summary>
        private static string GetGetterExpr(string memberName, string getter, bool isPwm)
            => isPwm ? $"(({getter}({memberName})>0)?1:0)" : $"{getter}({memberName})";

        /// <summary>
        /// 解析完成后重新生成每个成员的 CodePreview，保证 UI 预览与最终生成代码一致。
        /// Input/Output 成员按字节块对齐 &lt;&lt;，与最终生成代码格式完全相同。
        /// CANFD 模式：单一数组 s_au8_xxxData0[byteIdx]，byteIdx 连续递增。
        /// CAN   模式：每 8 字节切换数组 s_au8_xxxDataN[localByte]，localByte 0~7。
        /// AdcMcu/AdcMux 类似 Input/Output，支持 CAN/CANFD 切换：
        ///   MCU 成员每成员 1 槽；MUX 成员每成员 8 槽（MCU 段在前，MUX 段在后，槽位连续）。
        /// </summary>
        private void UpdateCodePreviews()
        {
            // ─── AdcMcu + AdcMux 合并处理（MCU 段在前，MUX 段在后，槽位连续） ───
            var mcuMembers = EnumMembers.Where(m => m.Category == "AdcMcu").OrderBy(m => m.GlobalIndex).ToList();
            var muxMembers = EnumMembers.Where(m => m.Category == "AdcMux").OrderBy(m => m.GlobalIndex).ToList();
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

                // Legacy 预览
                if (mode == GenMode.Legacy)
                {
                    foreach (var m in catGroup)
                        m.CodePreview = BuildMemberLine(m);
                    continue;
                }

                // Input/Output 预览（位打包）
                bool isInput = mode == GenMode.Input;
                string arrayBase = isInput ? "s_au8_inputData" : "s_au8_outputData";
                string getter = isInput ? "HWA_GetInput" : "HWA_GetOutputStatus";

                // 按字节块（每 8 成员一组）生成预览
                foreach (var byteBlock in catGroup.GroupBy(m => m.GlobalIndex / 8))
                {
                    var blockMembers = byteBlock.OrderBy(m => m.GlobalIndex).ToList();
                    int alignWidth = blockMembers.Count > 0
                        ? blockMembers.Max(m => GetGetterExpr(m.MemberName, getter, m.IsPwm).Length)
                        : 0;

                    foreach (var m in blockMembers)
                    {
                        int bitIdx = m.GlobalIndex % 8;
                        int absByte = m.GlobalIndex / 8;

                        string dataArray;
                        int dispByte;
                        if (_isCanFd)
                        {
                            // CANFD：每 64 字节一帧，帧内下标连续 0~63
                            int frameIdx = absByte / 64;
                            dataArray = $"{arrayBase}{frameIdx}";
                            dispByte = absByte % 64;
                        }
                        else
                        {
                            // CAN：每 8 字节切数组，数组内下标 0~7
                            int arrIdx = absByte / 8;
                            dataArray = $"{arrayBase}{arrIdx}";
                            dispByte = absByte % 8;
                        }

                        m.CodePreview = BuildBitPackLine(m.MemberName, dispByte, bitIdx, dataArray, getter, alignWidth, m.IsPwm);
                    }
                }
            }
        }

        /// <summary>
        /// 生成 Adc 槽位预览行。
        /// CANFD 模式：每 64 槽一帧 s_au8_AdcDataN[localSlot]，localSlot=slot%64。
        /// CAN   模式：每 8 槽一帧 s_au8_AdcDataN[localSlot]，localSlot=slot%8。
        /// </summary>
        private string BuildAdcSlotLine(int slot, string expr)
        {
            if (_isCanFd)
            {
                int frame = slot / 64;
                int localSlot = slot % 64;
                string arrName = $"s_au8_AdcData{AdcFrameSuffix(frame)}";
                return $"    {arrName}[{localSlot}] = {expr};";
            }
            else
            {
                int frame = slot / 8;
                int localSlot = slot % 8;
                string arrName = $"s_au8_AdcData{AdcFrameSuffix(frame)}";
                return $"    {arrName}[{localSlot}] = {expr};";
            }
        }

        // ------------------------------------------------------------------ 核心解析逻辑

        /// <summary>
        /// 从 C 头文件源码中提取指定名称的 enum 块，返回其成员列表。
        /// 当 <paramref name="targetEnumName"/> 非空时，仅解析 typedef 别名或 tag
        /// 与之匹配的枚举（如 INPUTS_ENUM），其余枚举（DIN_ENUM/HALL_IN_ENUM 等）忽略。
        /// 支持：
        ///  - typedef enum { ... } TypeName;
        ///  - enum TypeName { ... };
        ///  - enum { ... };（匿名枚举）
        ///  - 成员带显式值 MEMBER = 0x10,
        ///  - // 行注释 和 /* 块注释 */ 剥除
        ///  - 自动剔除 NUM_OF_xxx 计数结尾标记（非真实输入）
        /// </summary>
        private static List<EnumMemberModel> ParseEnums(string source, string targetEnumName, string category, int startIndex)
        {
            // 1. 去掉行注释 // ... 和块注释 /* ... */
            source = Regex.Replace(source, @"//[^\n]*", " ");
            source = Regex.Replace(source, @"/\*.*?\*/", " ", RegexOptions.Singleline);

            var result = new List<EnumMemberModel>();
            int globalIndex = startIndex;
            bool hasTarget = !string.IsNullOrWhiteSpace(targetEnumName);
            string target = (targetEnumName ?? string.Empty).Trim();

            // 2. 匹配枚举块
            //    typedef enum [TagName] { ... } TypedefName;
            //    enum [TagName] { ... };
            var enumBlockPattern = new Regex(
                @"(?:typedef\s+)?enum\s*(?<tag>\w+)?\s*\{(?<body>[^}]*)\}\s*(?<alias>\w+)?\s*;",
                RegexOptions.Singleline | RegexOptions.Compiled);

            foreach (Match blockMatch in enumBlockPattern.Matches(source))
            {
                string tag = blockMatch.Groups["tag"].Value.Trim();
                string alias = blockMatch.Groups["alias"].Value.Trim();
                string body = blockMatch.Groups["body"].Value;

                // 类型名优先用 typedef 别名，其次用 tag，都没有则用 anonymous
                string typeName = !string.IsNullOrEmpty(alias) ? alias
                                : !string.IsNullOrEmpty(tag) ? tag
                                : "anonymous";

                // 仅解析目标枚举（如 INPUTS_ENUM），跳过其它枚举块；
                // Legacy 模式（targetEnumName 空）则解析所有枚举
                if (hasTarget &&
                    !string.Equals(typeName, target, StringComparison.OrdinalIgnoreCase))
                    continue;

                // 3. 按逗号拆分成员，逐一解析
                var memberPattern = new Regex(
                    @"(?<name>[A-Za-z_]\w*)\s*(?:=\s*(?<val>[^,\n]+))?",
                    RegexOptions.Compiled);

                foreach (var segment in body.Split(','))
                {
                    string seg = segment.Trim();
                    if (string.IsNullOrWhiteSpace(seg)) continue;

                    var m = memberPattern.Match(seg);
                    if (!m.Success) continue;

                    string memberName = m.Groups["name"].Value.Trim();
                    string explicitVal = m.Groups["val"].Value.Trim();

                    // 过滤掉 C 关键字和全小写 typedef 名称漏进来的情况
                    if (IsCKeyword(memberName)) continue;

                    // 剔除 NUM_OF_xxx 计数结尾标记（如 NUM_OF_INPUTS），它们不是真实输入
                    if (memberName.StartsWith("NUM_OF_", StringComparison.Ordinal))
                        continue;

                    // Adc 类别过滤：剔除 ADC 信号计数哨兵成员。
                    // hwa_inputs_cfg.h 中：
                    //   - AIN_MCU_SLAVE_COUNT_AN  (AN_MCU_ENUM 中的计数哨兵，非真实 ADC 通道)
                    //   - AN_MUX_SLAVE_COUNT      (AN_MUX_ENUM 中的计数哨兵)
                    // 后续真实成员通过 =XXX_SLAVE_COUNT 引用哨兵值作为起点（如
                    //   AIN_R_WIPER_LOW_SPEED_OUT_DIAG_AN = AIN_MCU_SLAVE_COUNT_AN），
                    // 这些引用者是真实 ADC 成员，必须保留。
                    // 因此过滤依据是成员名（"="左边）包含 "SLAVE_COUNT"，而非显式值。
                    if ((category == "AdcMcu" || category == "AdcMux")
                        && memberName.Contains("SLAVE_COUNT", StringComparison.Ordinal))
                        continue;

                    result.Add(new EnumMemberModel
                    {
                        EnumTypeName = typeName,
                        MemberName = memberName,
                        ExplicitValue = string.IsNullOrEmpty(explicitVal) ? null : explicitVal,
                        Category = category,
                        GlobalIndex = globalIndex++,
                        IsSelected = true
                    });
                }
            }

            return result;
        }

        /// <summary>
        /// 解析 .c 文件中 c_s_DOUT_CONFIG 数组，提取每个 Output 成员的 u8_outputType。
        /// 数组结构：{memberName, u8_outputType, ...}，提取第 1、2 字段构建映射。
        /// 用于判定 Output 成员是否为 PWM 类型（u8_outputType 含 "PWM" → IsPwm=true）。
        /// </summary>
        private void ParseOutputConfigTypes(string source)
        {
            // 定位 c_s_DOUT_CONFIG[...] = { ... } 数组内容
            int startIdx = source.IndexOf("c_s_DOUT_CONFIG", StringComparison.Ordinal);
            if (startIdx < 0) return;
            int braceStart = source.IndexOf('{', startIdx);
            if (braceStart < 0) return;
            int braceEnd = source.IndexOf("};", braceStart, StringComparison.Ordinal);
            if (braceEnd < 0) return;
            string arrayContent = source.Substring(braceStart, braceEnd - braceStart);

            // 匹配每个 {MEMBER, TYPE, ...} 条目的前两个字段（C 标识符）
            var entryRegex = new Regex(
                @"\{\s*([A-Za-z_][A-Za-z_0-9]*)\s*,\s*([A-Za-z_][A-Za-z_0-9]*)\s*,",
                RegexOptions.Compiled);

            foreach (Match m in entryRegex.Matches(arrayContent))
            {
                string member = m.Groups[1].Value;
                string outType = m.Groups[2].Value;
                if (!_outputTypeMap.ContainsKey(member))
                    _outputTypeMap[member] = outType;
            }
        }

        private static readonly HashSet<string> _cKeywords = new(StringComparer.Ordinal)
        {
            "auto","break","case","char","const","continue","default","do","double",
            "else","enum","extern","float","for","goto","if","inline","int","long",
            "register","restrict","return","short","signed","sizeof","static","struct",
            "switch","typedef","union","unsigned","void","volatile","while","NULL",
            "true","false","bool","uint8_t","uint16_t","uint32_t","uint64_t",
            "int8_t","int16_t","int32_t","int64_t","size_t"
        };

        private static bool IsCKeyword(string name) => _cKeywords.Contains(name);

        // ------------------------------------------------------------------ Prism 生命周期

        public void OnNavigatedTo(NavigationContext navigationContext)
            => _log.Info($"[{nameof(HistoryReplayViewModel)}] OnNavigatedTo");

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;

        public void OnNavigatedFrom(NavigationContext navigationContext)
            => _log.Info($"[{nameof(HistoryReplayViewModel)}] OnNavigatedFrom");

        public void Destroy()
        {
            EnumMembers.Clear();
            _log.Warn($"[{nameof(HistoryReplayViewModel)}] Destroy");
        }
    }
}
