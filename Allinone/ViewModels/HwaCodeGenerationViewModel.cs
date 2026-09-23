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
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using Allinone.Globals;
using Allinone.Models;
using Allinone.Services;
using Allinone.Services.HwaIoGen;
using Allinone.Services.Logging.Abstractions;
using Allinone.Models.Hwa;
using Allinone.Models.Can;

namespace Allinone.ViewModels
{
    /// <summary>
    /// HwaCodeGeneration 页面 ViewModel
    /// 功能：拖拽加载 .h 头文件 → 委托 IHwaCodeGenService 解析枚举成员 →
    ///       生成 hwa_setoutput(枚举, array[index]); 代码 → 导出 .c 文件
    /// 业务逻辑（文件解析、代码生成、成员预览）全部委托 IHwaCodeGenService，
    /// ViewModel 仅负责 UI 状态绑定、命令编排、文件对话框与生命周期管理。
    /// </summary>
    public class HwaCodeGenerationViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime
    {
        // ------------------------------------------------------------------ 字段
        private readonly ILogService _log;
        private readonly IHwaCodeGenService _codeGenService;
        private readonly IHwaCanIdConfigProvider _canIdConfigProvider;
        /// <summary>配置链基址配置（不含帧级修正）——经 Provider 三优先级加载或运行时写入后更新；
        /// 生效配置 = 本基址 + <see cref="_manualFrameIds"/>，见 <see cref="CurrentCanIdConfig"/></summary>
        private HwaCanIdConfig _canIdBaseConfig = HwaCanIdConfig.Default;
        /// <summary>配置链加载的默认配置（外部 JSON > 内嵌资源 > 硬编码）——「清空头文件」恢复目标</summary>
        private HwaCanIdConfig _defaultCanIdConfig = HwaCanIdConfig.Default;
        /// <summary>配置来源展示——用于面板与 StatusText 提示</summary>
        private string _canIdConfigSourceDisplay = "硬编码默认";
        /// <summary>配置来源枚举</summary>
        private HwaCanIdConfigSource _canIdConfigSource = HwaCanIdConfigSource.FallbackHardcode;
        /// <summary>配置链默认配置的来源展示（清空头文件后恢复显示用）</summary>
        private string _defaultCanIdConfigSourceDisplay = "硬编码默认";
        /// <summary>配置链默认配置的来源枚举</summary>
        private HwaCanIdConfigSource _defaultCanIdConfigSource = HwaCanIdConfigSource.FallbackHardcode;

        // ──────────── 右侧 CAN ID 配置面板（GridSplitter 常驻展开）专属字段 ────────────
        private int _canIdInputFrames = 1;
        private int _canIdOutputFrames = 1;
        private int _canIdAdcFrames = 1;
        private int _canIdRxFrames = 1;
        private bool _isCanIdPanelReady;             // 面板属性初始化完成标志
        /// <summary>帧映射手动修正存储（key = HwaCanIdConfig.BuildFrameOverrideKey，value = 修正后 CAN ID）。
        /// 与 <see cref="_canIdBaseConfig"/> 共同构成生效配置（见 <see cref="CurrentCanIdConfig"/>）——
        /// 单元格编辑即时写入，无独立「应用」步骤；会话内持久（帧数变化时保留），
        /// 基址配置切换（加载/重置/清空）时重建。</summary>
        private readonly Dictionary<string, int> _manualFrameIds = new();
        /// <summary>勾选变化 → 自动重新生成防抖定时器（UI 线程构造，Tick 回调走 Dispatcher 队列）</summary>
        private readonly DispatcherTimer _regenDebounce;
        /// <summary>防抖间隔（毫秒）：勾选静置该时长后才重新生成（AGENTS 9.2：定时器周期 ≥100ms）</summary>
        private const int RegenDebounceIntervalMs = 300;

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
        private bool _isCanFd = true;    // false=CAN（每8字节切数组+独立CAN帧）  true=CANFD（每64字节切数组+独立CANFD帧）——默认选中 FD 帧
        private bool _inputEnumMacroExpandEnabled = true;   // 默认开启 X-Macro 宏展开（保持既有解析行为）
        private bool _outputEnumMacroExpandEnabled = true;  // 默认开启 OUTPUTS_TABLE 占位展开（保持既有解析行为）

        /// <summary>总线策略实例：与 _isCanFd 同步切换，传递给 IHwaCodeGenService</summary>
        private IBusStrategy _bus = new CanFdStrategy();
        private bool _isBusy;   // 解析/生成进行中，用于禁用命令按钮
        /// <summary>
        /// 忙状态设置代际号——用于与 Background 优先级延迟调度协作。
        /// 每次 ExecuteParseAsync 开始时递增（偶数=待设置），finally 结束时再递增（奇数=已结束）。
        /// 延迟调度的 IsBusy=true 回调捕获代际号，执行前比对：
        /// 若代际号不再匹配（例如 finally 已递增号、或被新解析取代），
        /// 则跳过 IsBusy=true，避免覆盖掉已结算的 false 状态。
        /// </summary>
        private int _busySetVersion;

        // ──────────── 缓存的类别计数（避免每次属性访问都 LINQ 遍历） ────────────
        private int _inputTotalCount, _outputTotalCount, _adcTotalCount;

        /// <summary>当前加载的所有 .h 文件路径（支持多文件拖拽）</summary>
        private readonly List<string> _loadedFiles = new();

        /// <summary>当前加载的 .c 文件路径（用于解析输出配置结构体）</summary>
        private readonly List<string> _loadedCFiles = new();

        /// <summary>Output 成员名 → DoutConfigModel 快速索引（从解析结果缓存，供 Generate 使用）</summary>
        private IReadOnlyDictionary<string, DoutConfigModel> _doutConfigByName
            = new Dictionary<string, DoutConfigModel>();

        /// <summary>
        /// 页面激活代际（规则 11.3）：KeepAlive=false 页面异步解析跨越 await 的续体，
        /// 写 VM 状态前必须经会话句柄 IsCurrent 校验，杜绝 zombie 续体写已销毁 VM。
        /// </summary>
        private readonly ActivationScope _activationScope = new();

        /// <summary>在途解析的取消令牌源（规则 11.3）：导航离开/销毁/新解析时取消</summary>
        private CancellationTokenSource? _parseCts;

        /// <summary>忙期重新生成脏标记：RequestRegeneration 被 IsBusy 拦断时置位，
        /// 解析/生成回落空闲（IsBusy=false）后补一次生成，避免忙期变更静默丢弃。</summary>
        private bool _pendingRegenDirty;

        /// <summary>生成线程防重入标志（0=空闲，1=生成中）：防止后台化生成与防抖/自动链路重入并发写入。</summary>
        private int _generating;

        // ------------------------------------------------------------------ 构造
        public HwaCodeGenerationViewModel(ILogService log, IHwaCodeGenService codeGenService,
            IHwaCanIdConfigProvider canIdConfigProvider)
        {
            // P2-5：构造函数参数非空校验（AGENTS 2.4）
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _codeGenService = codeGenService ?? throw new ArgumentNullException(nameof(codeGenService));
            _canIdConfigProvider = canIdConfigProvider ?? throw new ArgumentNullException(nameof(canIdConfigProvider));

            // 勾选变化 → 防抖自动重新生成（拖入文件即自动解析+生成，无手动生成按钮）
            _regenDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(RegenDebounceIntervalMs) };
            _regenDebounce.Tick += OnRegenDebounceTick;
            // 保存按钮不按帧 ID 校验结果置灰（有能力生成即可点），校验由 ExecuteSave 保存前兜底执行：
            // 未通过时以 StatusText 说明原因并中止——避免"按钮莫名灰掉、用户不知为何、也无从反馈"
            SaveCommand = new DelegateCommand(ExecuteSave, () => !string.IsNullOrWhiteSpace(GeneratedCode) && !IsBusy)
                .ObservesProperty(() => GeneratedCode)
                .ObservesProperty(() => IsBusy);
            BrowseFileCommand = new DelegateCommand(async () => await ExecuteBrowseFileAsync(), () => !IsBusy)
                // P1-9：解析中禁用浏览换文件（与 DropFilesCommand 守卫一致）——
                // 防止解析续体把旧文件结果灌入新文件 UI
                .ObservesProperty(() => IsBusy);
            // M-14 修复：解析过程中禁用拖拽，防止 _loadedFiles 集合竞态
            DropFilesCommand = new DelegateCommand<string[]>(async f => await ExecuteDropFilesAsync(f), _ => !IsBusy)
                .ObservesProperty(() => IsBusy);
            ClearFilesCommand = new DelegateCommand(ExecuteClearFiles, () => HasFile && !IsBusy)
                .ObservesProperty(() => HasFile)
                .ObservesProperty(() => IsBusy);

            CanIdPreviewRows = new ObservableCollection<CanIdPreviewRow>();
            _isCanIdPanelReady = true;
            RefreshCanIdPreview();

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
            set
            {
                if (SetProperty(ref _isBusy, value))
                    RaisePropertyChanged(nameof(IsInputEnabled));
            }
        }

        /// <summary>
        /// 文件输入与总线模式控件可用性：异步解析/生成期间禁用 CanFd CheckBox 与 CANID配置面板开关。
        /// 切换总线/面板开关会重算预览与 CanId 帧映射，与后台成员填充存在数据竞争，须与 IsBusy 联动禁用。
        /// </summary>
        public bool IsInputEnabled => !IsBusy;

        /// <summary>
        /// 当前生效的 CAN ID 配置 = 配置链基址 + 面板当前帧修正（唯一装配点）。
        /// 只读投影、无缓存状态：帧单元格编辑即时并入修正表，生效配置随即变化，
        /// 故无独立「应用 / 仅本次生效」步骤。基址变更经 <see cref="ApplyCanIdConfig"/>。
        /// </summary>
        public HwaCanIdConfig CurrentCanIdConfig => _canIdBaseConfig.WithFrameIdOverrides(_manualFrameIds);

        /// <summary>CAN ID 配置来源描述（供面板与状态提示显示）</summary>
        public string CanIdConfigSourceDisplay => _canIdConfigSourceDisplay;

        // ═══════════════════ 右侧 CAN ID 配置面板（GridSplitter）绑定属性 ═══════════════════

        private string _canIdValidationText = string.Empty;
        private bool _isCanIdValidationPassed;

        /// <summary>帧 ID 校验问题清单（每条问题一行，面板结果区 ListBox 数据源）：
        /// 每次校验结果按当前状态整体重建（时间戳行头 + 报告行），每条携带所属结果状态以独立着色；
        /// 校验结果为空（清空头文件等重置场景）时整表清空。</summary>
        public ObservableCollection<CanIdValidationEntry> CanIdValidationIssues { get; } = new();

        /// <summary>帧 ID 校验结果文本（空 = 尚未校验；非空 = 最近一次校验结果）。
        /// setter 按 <c>\n</c> 拆分重建 <see cref="CanIdValidationIssues"/>——
        /// 帧 ID 校验由单元格编辑即时触发（每次按键一次），故结果区只呈现当前状态、不做历史追加。</summary>
        public string CanIdValidationText
        {
            get => _canIdValidationText;
            private set
            {
                if (SetProperty(ref _canIdValidationText, value))
                {
                    CanIdValidationIssues.Clear();
                    if (!string.IsNullOrEmpty(value))
                    {
                        CanIdValidationIssues.Add(new CanIdValidationEntry($"[{DateTime.Now:HH:mm:ss}]", IsCanIdValidationPassed));
                        foreach (var line in value.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                            CanIdValidationIssues.Add(new CanIdValidationEntry(line, IsCanIdValidationPassed));
                    }
                    RaisePropertyChanged(nameof(HasCanIdValidationResult));
                    // 结果存在性翻转（清空/首次校验）联动 CanIdValidationFailed 通知
                    RaisePropertyChanged(nameof(CanIdValidationFailed));
                }
            }
        }

        /// <summary>是否已有校验结果（控制校验结果文本可见性）。</summary>
        public bool HasCanIdValidationResult => !string.IsNullOrEmpty(_canIdValidationText);

        /// <summary>帧 ID 校验是否失败（已执行校验且存在问题）。仅"校验过且失败"时为 true，
        /// 未校验或校验通过均为 false——作为 <see cref="ExecuteSave"/> 保存前中止判断的依据；
        /// 该结果不参与 <see cref="SaveCommand"/> 的 CanExecute（保存按钮不按校验结果置灰），
        /// 保存前仍会兜底校验一次后决定是否放行。</summary>
        public bool CanIdValidationFailed => HasCanIdValidationResult && !IsCanIdValidationPassed;

        /// <summary>最近一次帧 ID 校验是否通过（通过 = 绿色文本，存在问题 = 红色文本）。</summary>
        public bool IsCanIdValidationPassed
        {
            get => _isCanIdValidationPassed;
            private set
            {
                // 通过状态翻转会联动 CanIdValidationFailed 通知（保存前中止判断的依据）
                if (SetProperty(ref _isCanIdValidationPassed, value))
                    RaisePropertyChanged(nameof(CanIdValidationFailed));
            }
        }

        /// <summary>右侧面板帧映射预览行（ItemsSource 绑定）。</summary>
        public ObservableCollection<CanIdPreviewRow> CanIdPreviewRows { get; }

        // ────────────────────── 命令（公共属性，供 XAML Command 绑定） ──────────────────────

        /// <summary>
        /// 写入运行时生效的 CAN ID 基址配置（不含帧级修正，修正表由面板单元格编辑独立维护，
        /// 本方法不触碰）。校验失败返回错误文本；成功返回 null。
        /// </summary>
        public string? ApplyCanIdConfig(HwaCanIdConfig config)
        {
            if (config == null) return "配置不能为空";
            string? error = config.Validate();
            if (error != null) return error;
            _canIdBaseConfig = config;
            _canIdConfigSource = HwaCanIdConfigSource.FallbackHardcode; // 运行时写入视作非配置链来源
            _canIdConfigSourceDisplay = "运行时指定（未持久化）";
            RaisePropertyChanged(nameof(CurrentCanIdConfig));
            RaisePropertyChanged(nameof(CanIdConfigSourceDisplay));
            RefreshCanIdPreview();
            return null;
        }

        /// <summary>恢复为内置默认（不删除外部 JSON——仅运行时回退到内嵌默认配置）</summary>
        public void ResetCanIdConfigToDefault()
        {
            _canIdBaseConfig = HwaCanIdConfig.Default;
            _canIdConfigSource = HwaCanIdConfigSource.EmbeddedResource;
            _canIdConfigSourceDisplay = "已重置为内嵌默认（已保存的外部 JSON 未删除）";
            RaisePropertyChanged(nameof(CurrentCanIdConfig));
            RaisePropertyChanged(nameof(CanIdConfigSourceDisplay));
            ResetCanIdPanelOverrides();
        }

        // ══════════════════════ 右侧 CAN ID 配置面板：校验与辅助 ══════════════════════

        /// <summary>
        /// 执行帧 ID 校验：结果写入 <see cref="IsCanIdValidationPassed"/> / <see cref="CanIdValidationText"/>
        /// 与重复帧橙色高亮，并由 <see cref="CanIdValidationFailed"/> 给出保存前中止依据。
        /// 触发点：① 帧单元格编辑（即时，替代原「帧ID校验」按钮）；
        /// ② 预览行结构变化后按当前行重算；③ <see cref="ExecuteSave"/> 保存前兜底。
        /// 不写 StatusText——状态栏由生成/解析链路掌管，校验结果以面板结果区呈现。
        /// </summary>
        private void RunFrameIdValidation()
        {
            try
            {
                var (passed, report) = BuildFrameIdValidationReport();
                IsCanIdValidationPassed = passed;
                CanIdValidationText = report;
                if (passed) LogInfo($"帧 ID 校验通过：{report}");
                else LogWarn($"帧 ID 校验发现问题：{report}");
            }
            catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
            {
                LogError(ex, "帧 ID 校验异常");
                IsCanIdValidationPassed = false;
                CanIdValidationText = $"校验失败：{ex.Message}";
            }
        }

        /// <summary>
        /// 构建帧 ID 校验报告，覆盖帧映射手动修正区域全部单元格：
        /// 1) 合理性/范围——十六进制可解析且在 [0x000, 0x7FF]（CanIdFrameCell.IsValid）；
        /// 2) 重复分配——同一 CAN ID 被多个帧占用（含跨函数：Input/Output/Adc/Rx 同总线收发）。
        /// 返回 (是否通过, 报告文本)；通过时报告含总帧数统计。
        /// </summary>
        internal (bool Passed, string Report) BuildFrameIdValidationReport()
        {
            // 重置上次校验的重复高亮标记（单元格全部清空，仅本次检测出的重复帧置位）
            foreach (var row in CanIdPreviewRows)
                foreach (var cell in row.FrameCells)
                    cell.HasValidationIssue = false;

            var formatErrors = new List<string>();
            // 同一 CanId → 占用帧列表（函数名, 帧序号）；跨函数共用一张表（同总线 ID 冲突）
            var byValue = new Dictionary<int, List<(string FuncName, int FrameIndex)>>();

            foreach (var row in CanIdPreviewRows)
            {
                foreach (var cell in row.FrameCells)
                {
                    if (!cell.IsValid)
                    {
                        formatErrors.Add($"{row.FunctionName} 帧{cell.FrameIndex:D2}");
                        continue;
                    }
                    int value = cell.ParsedValue!.Value;
                    if (!byValue.TryGetValue(value, out var holders))
                    {
                        holders = new List<(string, int)>();
                        byValue[value] = holders;
                    }
                    holders.Add((row.FunctionName, cell.FrameIndex));
                }
            }

            var issues = new List<string>();
            // 参与重复分配的帧（用于 UI 橙色高亮提醒）
            var duplicateHolders = new List<(string FuncName, int FrameIndex)>();
            if (formatErrors.Count > 0)
            {
                issues.Add($"格式/范围错误 {formatErrors.Count} 处：{string.Join("、", formatErrors)}（期望 0x000 – 0x7FF）");
            }

            foreach (var dup in byValue.Where(kv => kv.Value.Count > 1).OrderBy(kv => kv.Key))
            {
                string frames = string.Join(" / ", dup.Value.Select(t => $"{t.FuncName} 帧{t.FrameIndex:D2}"));
                issues.Add($"重复 ID 0x{dup.Key:X3}：{frames}");
                duplicateHolders.AddRange(dup.Value);
            }

            // 标记重复帧单元格高亮（橙色提醒），供 UI DataTrigger 显示
            foreach (var (func, idx) in duplicateHolders)
            {
                var row = CanIdPreviewRows.FirstOrDefault(r => r.FunctionName == func);
                var cell = row?.FrameCells.FirstOrDefault(c => c.FrameIndex == idx);
                if (cell != null) cell.HasValidationIssue = true;
            }

            if (issues.Count == 0)
            {
                int total = CanIdPreviewRows.Sum(r => r.FrameCells.Count);
                return (true, $"校验通过：{total} 帧全部合法，无重复 ID");
            }
            // 分号后跟换行：面板结果区按「每条问题一行」拆分显示
            return (false, string.Join("；\n", issues));
        }

        /// <summary>
        /// 配置链侧基址切换（配置链加载 / 重置默认 / 清空头文件）后：清空帧修正表 + 刷新预览。
        /// 这三个入口伴随函数/帧布局整体更替，上一布局下的帧修正失去参照意义，故一并清空；
        /// 编程入口 <see cref="ApplyCanIdConfig"/> 为刻意例外——帧修正为绝对 ID、独立于基址，不予清空
        /// （回归用例：HwaCanIdPanelTests.ApplyCanIdConfig_AfterManualEdit_KeepsOverrideAndRecomputesOthers）。
        /// </summary>
        private void ResetCanIdPanelOverrides()
        {
            _manualFrameIds.Clear();
            RaisePropertyChanged(nameof(CurrentCanIdConfig));
            if (_isCanIdPanelReady) RefreshCanIdPreview();
        }

        /// <summary>
        /// 按 EnumMembers 当前状态重新估算各函数帧数（供预览列表使用）。
        /// 口径与生成器一致，均按总线帧长（_bus.BytesPerFrame：CAN=8 / CANFD=64）切帧：
        ///   - InputMonitor/OutputMonitor（BitPackMonitorGenerator）：成员位打包，每帧 bytesPerFrame×8 成员
        ///   - AdcMonitor（AdcMonitorGenerator）：MCU 成员 1 槽 + MUX 成员 8 槽，每帧 bytesPerFrame 槽
        ///   - 接收回调（HwaRxCalloutGenerator）：OutputLayoutPlanner 单点规划的 Output 缓冲真实帧数
        /// </summary>
        internal void RefreshCanIdFrameCounts()
        {
            int bytesPerFrame = _bus.BytesPerFrame;

            // BitPackMonitorGenerator 口径：ceil(成员数 / (帧字节 × 8))，下限 1
            int bitsPerFrame = bytesPerFrame * 8;
            int inputCount = EnumMembers?.Count(m => m.Category == MemberCategory.Input) ?? 0;
            int outputCount = EnumMembers?.Count(m => m.Category == MemberCategory.Output) ?? 0;
            _canIdInputFrames = Math.Max(1, (inputCount + bitsPerFrame - 1) / bitsPerFrame);
            _canIdOutputFrames = Math.Max(1, (outputCount + bitsPerFrame - 1) / bitsPerFrame);

            // AdcMonitorGenerator 口径：ceil(槽位数 / 帧字节)，下限 1
            int adcMcu = EnumMembers?.Count(m => m.Category == MemberCategory.AdcMcu) ?? 0;
            int adcMux = EnumMembers?.Count(m => m.Category == MemberCategory.AdcMux) ?? 0;
            int adcSlots = adcMcu + adcMux * 8;
            _canIdAdcFrames = Math.Max(1, (adcSlots + bytesPerFrame - 1) / bytesPerFrame);

            // HwaRxCalloutGenerator 口径：OutputLayoutPlanner 单点规划帧数（与生成器/全局缓冲声明同源）
            var outputs = EnumMembers?.Where(m => m.Category == MemberCategory.Output).ToList()
                ?? new List<EnumMemberModel>();
            _canIdRxFrames = OutputLayoutPlanner.Plan(outputs, _doutConfigByName, bytesPerFrame).FrameCount;
        }

        /// <summary>按基址配置重建帧映射预览行（含手动修正单元格）。
        /// 单元格 computed 必须取纯基址计算值（故此处传 <see cref="_canIdBaseConfig"/>，不含帧修正），
        /// 修正态由 <see cref="_manualFrameIds"/> 单独叠加显示；若 computed 含修正会使
        /// CreateFrameCell 误判冗余（stored == computed）并清除修正存储。
        /// 行结构（帧数/基址）变化后，已有校验结果按新行重算，避免旧结果滞留导致保存门控失效。</summary>
        internal void RefreshCanIdPreview()
        {
            if (!_isCanIdPanelReady) return;

            // 全量帧显示（无截断）——帧数口径与生成器一致，见 RefreshCanIdFrameCounts
            CanIdPreviewRows.Clear();
            CanIdPreviewRows.Add(BuildCanIdPreviewRow("InputMonitor", _canIdBaseConfig, _canIdInputFrames));
            CanIdPreviewRows.Add(BuildCanIdPreviewRow("OutputMonitor", _canIdBaseConfig, _canIdOutputFrames));
            CanIdPreviewRows.Add(BuildCanIdPreviewRow("AdcMonitor", _canIdBaseConfig, _canIdAdcFrames));
            CanIdPreviewRows.Add(BuildCanIdRxPreviewRow(_canIdBaseConfig, _canIdRxFrames));

            if (HasCanIdValidationResult) RunFrameIdValidation();
        }

        /// <summary>
        /// 构建监控函数修正行。每帧一个可编辑单元格（帧序号两位零填充前缀 + 0xXXX 文本框），
        /// UI 层 WrapPanel 逐单元格布局——整帧作为原子元素换行，各列天然对齐。
        /// </summary>
        private CanIdPreviewRow BuildCanIdPreviewRow(string funcName, HwaCanIdConfig cfg, int frames)
        {
            var cells = new List<CanIdFrameCell>(frames);
            for (int f = 0; f < frames; f++)
                cells.Add(CreateFrameCell(funcName, f, cfg.GetMonitorCanId(funcName, f)));
            return new CanIdPreviewRow(funcName, frames, cells);
        }

        /// <summary>接收回调修正行：帧序号恒递增（与 HwaRxCalloutGenerator 同语义）；列表最后一行（无底部分隔线）。</summary>
        private CanIdPreviewRow BuildCanIdRxPreviewRow(HwaCanIdConfig cfg, int frames)
        {
            var cells = new List<CanIdFrameCell>(frames);
            for (int f = 0; f < frames; f++)
                cells.Add(CreateFrameCell(HwaCanIdConfig.RxCalloutFuncName, f, cfg.GetRxCalloutPduId(f)));
            return new CanIdPreviewRow(HwaCanIdConfig.RxCalloutFuncName, frames, cells, isLastRow: true);
        }

        /// <summary>
        /// 构造帧单元格：优先显示手动修正值；修正值已与计算值一致时视为冗余并从存储移除。
        /// </summary>
        private CanIdFrameCell CreateFrameCell(string funcName, int frameIndex, int computed)
        {
            int? manual = null;
            string key = HwaCanIdConfig.BuildFrameOverrideKey(funcName, frameIndex);
            if (_manualFrameIds.TryGetValue(key, out int stored))
            {
                if (stored == computed) _manualFrameIds.Remove(key);
                else manual = stored;
            }
            return new CanIdFrameCell(frameIndex, computed, manual, cell => OnFrameCellEdited(funcName, cell));
        }

        /// <summary>
        /// 帧单元格编辑回调（编辑即生效，替代原「帧ID校验 + 仅本次生效」两步操作）：
        /// 合法修正写入修正表（改回计算值则移除）→ 生效配置随即变化（<see cref="CurrentCanIdConfig"/>
        /// 为「基址 + 修正表」投影，无需额外应用）→ 立即全量校验（结果区 + 橙色高亮 + 保存门控）→
        /// 防抖重新生成代码，使 GeneratedCode 按新帧 ID 输出。
        /// </summary>
        private void OnFrameCellEdited(string funcName, CanIdFrameCell cell)
        {
            string key = HwaCanIdConfig.BuildFrameOverrideKey(funcName, cell.FrameIndex);
            if (cell.IsValid)
            {
                if (cell.IsManual) _manualFrameIds[key] = cell.ParsedValue!.Value;
                else _manualFrameIds.Remove(key);
            }
            RaisePropertyChanged(nameof(CurrentCanIdConfig));

            RunFrameIdValidation();
            RequestRegeneration();
        }

        /// <summary>
        /// 目标枚举类型名（默认 INPUTS_ENUM，仅作显示参考）。
        /// </summary>
        public string TargetEnumName
        {
            get => _targetEnumName;
            set => SetProperty(ref _targetEnumName, value);
        }

        /// <summary>解析出的枚举成员列表（DataGrid 数据源，BatchObservableCollection 支持批量替换无闪烁）</summary>
        public BatchObservableCollection<EnumMemberModel> EnumMembers { get; }
            = new BatchObservableCollection<EnumMemberModel>();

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

        /// <summary>把类别筛选开关的勾选状态同步到成员集合：重解析（如宏展开开关切换）会重建成员
        /// （默认全勾选，IsSelected=true），需把被取消勾选的类别（ShowX=false）成员重新置为未勾选，
        /// 避免隐藏类别成员被悄悄重新勾选，导致 SelectedCount 与类别 CheckBox 显示不一致。</summary>
        private void ApplyCategorySelectionToMembers()
        {
            foreach (var m in EnumMembers)
            {
                bool categoryVisible = m.Category switch
                {
                    MemberCategory.Input  => ShowInput,
                    MemberCategory.Output => ShowOutput,
                    MemberCategory.AdcMcu or MemberCategory.AdcMux => ShowAdc,
                    // null 或未知类别默认不可见，同步置为未勾选
                    _ => false
                };
                if (!categoryVisible) m.IsSelected = false;
            }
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
                    // P0 修复（AGENTS 14.3）：setter 由 CheckBox TwoWay 绑定驱动——
                    // UpdateCodePreviews 异常会逃逸到绑定引擎，必须在属性内隔离
                    try
                    {
                        _bus = value ? new CanFdStrategy() : new CanStrategy();
                        GeneratedCode = string.Empty;
                        _codeGenService.UpdateCodePreviews(EnumMembers.ToList(), _bus);
                        // 总线切换 → 帧切分口径变化（CAN 8字节/帧 ↔ CANFD 64字节/帧），CanId 预览联动刷新
                        RefreshCanIdFrameCounts();
                        RefreshCanIdPreview();
                        // 总线口径变化 → 自动按新模式重新生成代码（生成按钮已移除）；
                        // 否则 GeneratedCode 滞留空值导致保存按钮永久禁用（守卫由 RequestRegeneration 前置）
                        RequestRegeneration(debounce: false);
                    }
                    catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
                    {
                        StatusText = $"总线模式切换失败：{ex.Message}";
                        LogError(ex, "[CodeGenerator] 切换总线模式异常");
                    }
                }
            }
        }

        /// <summary>
        /// 枚举宏展开开关：true（默认）=解析前用 HeaderMacroTable 展开 INPUTS_ENUM 等枚举体引用的
        /// config 宏（X-Macro）；false=关闭宏展开，回退不展开的原样解析。
        /// 即时生效：已有文件且非忙态时切换，立即按新模式重新解析+生成。
        /// </summary>
        public bool InputEnumMacroExpandEnabled
        {
            get => _inputEnumMacroExpandEnabled;
            set
            {
                if (SetProperty(ref _inputEnumMacroExpandEnabled, value))
                {
                    // 切换影响成员集合本身（展开/不展开），非仅重新生成——需完整重新解析。
                    // 仅已有文件且非忙态时触发（忙态下 IsInputEnabled 禁用，正常无法交互）。
                    if (HasFile && !IsBusy)
                    {
                        try { _ = ExecuteAutoParseAndGenerateAsync(); }
                        catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
                        {
                            StatusText = $"宏展开开关重解析失败：{ex.Message}";
                            LogError(ex, "[HeaderParser] 宏展开开关重解析异常");
                        }
                    }
                }
            }
        }

        /// <summary>
        /// 输出宏展开开关：true（默认）=解析 OUTPUTS_ENUM 时将 OUTPUTS_TABLE 占位还原为真实 SO_XX 成员；
        /// false=保留占位不展开。独立于 <see cref="InputEnumMacroExpandEnabled"/>（输入/输出两条展开路径互不干扰）。
        /// 即时生效：已有文件且非忙态时切换，立即按新模式重新解析+生成。
        /// </summary>
        public bool OutputEnumMacroExpandEnabled
        {
            get => _outputEnumMacroExpandEnabled;
            set
            {
                if (SetProperty(ref _outputEnumMacroExpandEnabled, value))
                {
                    // 切换影响成员集合本身（展开/不展开），非仅重新生成——需完整重新解析。
                    // 仅已有文件且非忙态时触发（忙态下 IsInputEnabled 禁用，正常无法交互）。
                    if (HasFile && !IsBusy)
                    {
                        try { _ = ExecuteAutoParseAndGenerateAsync(); }
                        catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
                        {
                            StatusText = $"输出宏展开开关重解析失败：{ex.Message}";
                            LogError(ex, "[HeaderParser] 输出宏展开开关重解析异常");
                        }
                    }
                }
            }
        }

        /// <summary>各类别成员总数（用于类别 CheckBox 标签计数显示，值由 RefreshCategoryCounts 缓存）</summary>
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
        /// 根据 ShowInput/ShowOutput/ShowAdc 过滤 EnumMembers 的默认视图。
        /// 类别筛选为行显示唯一开关（搜索功能已移除）。
        /// </summary>
        private void ApplyCategoryFilter()
        {
            var view = CollectionViewSource.GetDefaultView(EnumMembers);
            view.Filter = obj =>
            {
                if (obj is not EnumMemberModel m) return true;

                // 类别筛选
                bool categoryVisible = m.Category switch
                {
                    MemberCategory.Input  => ShowInput,
                    MemberCategory.Output => ShowOutput,
                    MemberCategory.AdcMcu or MemberCategory.AdcMux => ShowAdc,
                    // null 或未知类别默认不显示
                    _ => false
                };

                return categoryVisible;
            };
        }

        /// <summary>刷新各类别成员总数（类别 CheckBox 标签计数显示）与已勾选总数（状态提示）。
        /// 单次遍历缓存，避免重复 LINQ。</summary>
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

            _inputTotalCount     = inTot;   _outputTotalCount    = outTot;
            _adcTotalCount       = adcTot;
            SelectedCount = inSel + outSel + adcSel;

            RaisePropertyChanged(nameof(InputTotalCount));
            RaisePropertyChanged(nameof(OutputTotalCount));
            RaisePropertyChanged(nameof(AdcTotalCount));
        }

        /// <summary>成员属性变化时刷新计数（IsSelected 勾选/取消）并防抖重新生成代码</summary>
        private void Member_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(EnumMemberModel.IsSelected))
            {
                RefreshCategoryCounts();
                // 勾选变化 → 统一请求入口防抖后自动重新生成（文件输入自动链路后无手动「生成代码」按钮）；
                // 停止-重启模式：连续勾选仅最后一次触发
                RequestRegeneration();
            }
        }

        // ------------------------------------------------------------------ 命令

        public DelegateCommand SaveCommand { get; }
        public DelegateCommand BrowseFileCommand { get; }
        /// <summary>拖拽加载文件命令（参数：string[] 文件路径，由 DropZoneFileDropBehavior 调用）</summary>
        public DelegateCommand<string[]> DropFilesCommand { get; }
        /// <summary>清空已加载文件命令（重置到初始状态）</summary>
        public DelegateCommand ClearFilesCommand { get; }

        // ------------------------------------------------------------------ 公共方法（供 View code-behind 调用）

        /// <summary>
        /// 加载 .h/.c 文件（拖拽/浏览场景）。
        /// 支持多次拖拽追加：每次拖入的新文件追加到已加载列表，重复路径自动跳过。
        /// 每个文件独立推断目标枚举与分类，解析时按 Category 分别计数 GlobalIndex。
        /// </summary>
        /// <returns>true = 本次新增了文件（调用方应触发自动解析+生成链路）；false = 无有效文件或全部重复。</returns>
        public bool LoadFiles(IEnumerable<string> filePaths)
        {
            var hFiles = filePaths
                .Where(p => p.EndsWith(".h", StringComparison.OrdinalIgnoreCase) && File.Exists(p))
                .ToList();
            var cFiles = filePaths
                .Where(p => p.EndsWith(".c", StringComparison.OrdinalIgnoreCase) && File.Exists(p))
                .ToList();

            if (hFiles.Count == 0 && cFiles.Count == 0)
            {
                StatusText = "未发现有效的 .h / .c 文件";
                return false;
            }

            // 追加模式：跳过已加载的重复文件路径（Windows 路径不区分大小写）
            var existingH = new HashSet<string>(_loadedFiles, StringComparer.OrdinalIgnoreCase);
            var existingC = new HashSet<string>(_loadedCFiles, StringComparer.OrdinalIgnoreCase);
            int newHCount = 0, newCCount = 0;

            foreach (var f in hFiles)
            {
                if (existingH.Add(f)) { _loadedFiles.Add(f); newHCount++; }
            }
            foreach (var f in cFiles)
            {
                if (existingC.Add(f)) { _loadedCFiles.Add(f); newCCount++; }
            }

            if (newHCount == 0 && newCCount == 0)
            {
                StatusText = "文件已加载，无需重复添加";
                return false;
            }

            // LoadedFilePath 取第一个文件，用于保存对话框默认目录
            if (string.IsNullOrEmpty(LoadedFilePath) && _loadedFiles.Count > 0)
                LoadedFilePath = _loadedFiles[0];
            LoadedFileName = string.Join(", ", _loadedFiles.Select(Path.GetFileName));
            int totalH = _loadedFiles.Count;
            int totalC = _loadedCFiles.Count;
            int totalLoaded = totalH + totalC;
            DropHintText = totalLoaded == 1
                ? Path.GetFileName(_loadedFiles.Count > 0 ? _loadedFiles[0] : _loadedCFiles[0])
                : $"已加载 {totalH} 个 .h + {totalC} 个 .c 文件：{LoadedFileName}";
            HasFile = true;
            string addedMsg = (newHCount + newCCount) == 1 ? "新增 1 个文件" : $"新增 {newHCount + newCCount} 个文件";
            StatusText = $"{addedMsg}，累计 {totalLoaded} 个文件 — 正在解析并生成代码…";
            GeneratedCode = string.Empty;
            // 新文件解析启动前取消在途的勾选防抖重生成（防旧成员快照生成与新解析结果竞争）
            _regenDebounce.Stop();
            // 退订旧成员事件再清空（避免内存泄漏）
            foreach (var m in EnumMembers)
                m.PropertyChanged -= Member_PropertyChanged;
            EnumMembers.ClearItemsBatch();
            HasEnums = false;

            LogInfo($"[HeaderParser] 加载文件：新增 {newHCount} .h + {newCCount} .c，累计 {totalLoaded} 个");
            return true;
        }

        /// <summary>
        /// 清空已加载文件，重置到初始状态。
        /// 退订成员事件 + 清空集合 + 重置 UI 状态。
        /// </summary>
        private void ExecuteClearFiles()
        {
            _regenDebounce.Stop();
            _loadedFiles.Clear();
            _loadedCFiles.Clear();
            LoadedFilePath = string.Empty;
            LoadedFileName = string.Empty;
            DropHintText = "将 .h 头文件拖拽到此区域";
            HasFile = false;
            HasEnums = false;
            GeneratedCode = string.Empty;
            StatusText = "已清空 — 请拖入 .h 头文件";
            foreach (var m in EnumMembers)
                m.PropertyChanged -= Member_PropertyChanged;
            EnumMembers.ClearItemsBatch();

            // ── 同步 CanId 面板：恢复配置链默认（外部 JSON > 内嵌资源 > 硬编码），
            //    清空帧映射手动修正，帧映射区域回落 JSON 嵌入式资源默认值 ──
            _canIdBaseConfig = _defaultCanIdConfig;
            _canIdConfigSource = _defaultCanIdConfigSource;
            _canIdConfigSourceDisplay = _defaultCanIdConfigSourceDisplay;
            RaisePropertyChanged(nameof(CurrentCanIdConfig));
            RaisePropertyChanged(nameof(CanIdConfigSourceDisplay));
            // 帧区域已重置为默认：清空校验结果与重复高亮（旧结果不再描述当前状态）
            CanIdValidationText = string.Empty;
            foreach (var row in CanIdPreviewRows)
                foreach (var cell in row.FrameCells)
                    cell.HasValidationIssue = false;
            RefreshCanIdFrameCounts();
            ResetCanIdPanelOverrides();

            LogInfo("[HeaderParser] 清空已加载文件");
        }

        // ------------------------------------------------------------------ 私有方法

        private async Task ExecuteBrowseFileAsync()
        {
            // P0 修复（AGENTS 14.3）：命令回调全覆盖 try-catch——
            // 对话框/路径异常（系统对话框 COM 失败、非法路径字符等）不得逃逸到 UI 线程
            try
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
                if (dlg.ShowDialog() == true && LoadFiles(dlg.FileNames))
                    await ExecuteAutoParseAndGenerateAsync();
            }
            catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
            {
                StatusText = $"打开文件对话框失败：{ex.Message}";
                LogError(ex, "[HeaderParser] 浏览文件异常");
            }
        }

        /// <summary>
        /// 拖拽加载文件命令执行体（由 DropZoneFileDropBehavior 触发）。
        /// 参数为筛选后的 .h 文件路径数组；新增文件成功后自动执行解析+生成链路。
        /// </summary>
        private async Task ExecuteDropFilesAsync(string[]? files)
        {
            if (files == null || files.Length == 0) return;
            // P0 修复（AGENTS 14.3）：Behavior 调用链上无任何 catch——
            // LoadFiles/自动链路异常会逃逸到 WPF 拖放事件处理器，必须在命令层隔离
            try
            {
                if (LoadFiles(files))
                    await ExecuteAutoParseAndGenerateAsync();
            }
            catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
            {
                StatusText = $"加载拖入文件失败：{ex.Message}";
                LogError(ex, "[HeaderParser] 拖拽加载文件异常");
            }
        }

        private async Task ExecuteParseAsync()
        {
            if (!HasFile) return;

            // 规则 11.3：替换 CTS 前取消并释放旧实例（新解析取代在途解析）；
            // 进入本次操作代际——await 续体写 VM 状态前经 IsCurrent 校验。
            var previousCts = _parseCts;
            _parseCts = new CancellationTokenSource();
            try { previousCts?.Cancel(); } catch (ObjectDisposedException) { } // CTS 已释放（AGENTS §5.2.1-2）
            try { previousCts?.Dispose(); } catch (ObjectDisposedException) { } // CTS 已释放（AGENTS §5.2.1-1）
            var ct = _parseCts.Token;
            var session = _activationScope.Enter();

            // 延迟到 DispatcherPriority.Background 设置忙状态：
            // 让出当前输入帧完成按钮 IsPressed→弹起 的视觉过渡，
            // 避免 IsBusy=true 触发 4 个命令同步禁用 + StatusText 重渲染
            // 与按钮按下态瞬切堆在同一帧，造成"一排齐闪"观感。
            //（Background 优先级在 Input 之后、Render 之前执行）
            //
            // 代际号保护：延迟回调执行前检查 _busySetVersion 是否仍匹配——
            // 若解析极快完成（如 Mock ReturnsAsync），finally 已递增版本号并设 IsBusy=false，
            // 此处检测到版本不匹配即跳过，避免延迟回调覆盖已结算的 false 状态。
            var expectedVersion = Interlocked.Increment(ref _busySetVersion);
            UiDispatcher.TryBeginInvoke(() =>
            {
                if (Volatile.Read(ref _busySetVersion) != expectedVersion) return;
                IsBusy = true;
                StatusText = "解析中…";
            }, DispatcherPriority.Background);

            try
            {
                // ── 先退订旧成员的 PropertyChanged 事件，再清空集合（避免内存泄漏） ──
                foreach (var m in EnumMembers)
                    m.PropertyChanged -= Member_PropertyChanged;

                // ── 委托 IHwaCodeGenService 解析（文件 I/O + 正则解析在后台线程执行） ──
                var result = await _codeGenService.ParseAsync(_loadedFiles, _loadedCFiles, ct, _inputEnumMacroExpandEnabled, _outputEnumMacroExpandEnabled);

                // 规则 11.3：代际校验——await 期间导航离开/销毁或被新解析取代则静默退出
                if (!session.IsCurrent) return;

                // ── 缓存 DoutConfig 索引（供 ExecuteGenerate 使用） ──
                _doutConfigByName = result.DoutConfigByName;

                // ── 预览前置：在成员入集合前更新 CodePreview，避免入列后逐格刷新闪烁 ──
                _codeGenService.UpdateCodePreviews(result.Members, _bus);

                // ── 订阅新成员事件 ──
                foreach (var m in result.Members)
                    m.PropertyChanged += Member_PropertyChanged;

                // ── 单次原子替换：清空旧 + 添加新仅触发一次 Reset，DataGrid 单次重建 ──
                EnumMembers.ReplaceAll(result.Members);

                // 类别勾选一致性：重解析重建成员（默认全勾选）后，把被取消勾选的类别成员重新置为未勾选，
                // 再统计计数，保证 SelectedCount 与类别 CheckBox 显示一致（宏展开开关切换重解析即触发此路径）
                ApplyCategorySelectionToMembers();

                HasEnums = EnumMembers.Count > 0;
                RefreshCategoryCounts();

                // ── 同步 CanId 面板：成员数变化 → 帧数估算与预览实时刷新 ──
                // （面板展开时解析新文件，预览不再滞留旧估算值）
                RefreshCanIdFrameCounts();
                RefreshCanIdPreview();

                if (result.Errors.Count > 0)
                {
                    StatusText = $"解析完成（{result.Errors.Count} 个文件失败）— {EnumMembers.Count} 个成员";
                }
                else if (HasEnums)
                {
                    StatusText = $"解析完成 — {result.ParsedFileCount} 个文件共 {EnumMembers.Count} 个成员";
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
            catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
            {
                // P0 修复（AGENTS 5.2）：catch (Exception) 必须做致命分级——
                // 非致命转状态提示 + 日志；致命（OOM/SEH/StackOverflow 等）经 when 过滤器放行，
                // 交由全局防线让进程崩溃（finally 仍执行 IsBusy 复位）
                if (session.IsCurrent)
                    StatusText = $"解析失败：{ex.Message}";
                LogError($"[HeaderParser] 解析异常：{ex}");
            }
            finally
            {
                // 递增代际号：通知 Background 调度的 IsBusy=true 回调（若尚未执行）跳过，
                // 避免它在 finally 之后执行，把已结算的 false 状态覆盖回 true。
                Interlocked.Increment(ref _busySetVersion);
                // 仅当前代际管理 IsBusy——过期会话不清除新操作的状态
                if (session.IsCurrent)
                {
                    IsBusy = false;
                    // 忙期脏标记补生成：解析回落空闲（IsBusy=false）后，若忙期内有被 IsBusy 拦断的
                    // 重生成请求则补一次，避免忙期变更静默丢弃（规则 11.3 同 UI 线程读写，无需原子）
                    if (_pendingRegenDirty)
                    {
                        _pendingRegenDirty = false;
                        RequestRegeneration(debounce: false);
                    }
                }
            }
        }

        /// <summary>
        /// 文件输入自动链路：拖拽/浏览新增文件成功后，后台解析并立即生成代码。
        /// 代际校验用 <see cref="ActivationScope.IsActive"/> 而非 Enter 句柄——
        /// <see cref="ExecuteParseAsync"/> 内部 Enter 会取代外层句柄（OnNavigatedTo 同款约束）。
        /// </summary>
        private async Task ExecuteAutoParseAndGenerateAsync()
        {
            try
            {
                await ExecuteParseAsync();
                // 规则 11.3：解析期间导航离开/销毁则不继续生成；
                // 解析失败/取消/未找到枚举时 HasEnums=false，状态文案已由解析内部写
                if (!_activationScope.IsActive || !HasEnums) return;
                // 解析完成 → 首次生成（即时路径，统一请求入口）
                RequestRegeneration(debounce: false);
            }
            catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
            {
                // 兜底：ExecuteParseAsync/ExecuteGenerate 内部已有分级捕获，
                // 此处隔离链路编排层异常（AGENTS 14.3 异步命令全覆盖）
                StatusText = $"自动解析生成失败：{ex.Message}";
                LogError(ex, "[AutoPipeline] 自动解析生成链路异常");
            }
        }

        /// <summary>防抖到期回调：页面活跃且非忙时按最新勾选自动重新生成代码</summary>
        private void OnRegenDebounceTick(object? sender, EventArgs e)
        {
            _regenDebounce.Stop();
            // 幂等守卫：无解析结果、异步解析/生成进行中、页面已离开/销毁均不生成（规则 11.3）
            if (!HasEnums || IsBusy || !_activationScope.IsActive) return;
            _ = ExecuteGenerateAsync();
        }

        /// <summary>
        /// 重新生成统一请求入口（Mediator 收敛）：所有输入源变更——文件加载/勾选变化/总线切换/配置应用——
        /// 统一走此入口 → 防抖合并/忙期脏标记 → 单一 <see cref="ExecuteGenerateAsync"/>。
        /// 幂等守卫集中前置：无解析结果、异步忙、页面失效均不调度。
        /// </summary>
        /// <param name="debounce">true=经 300ms 防抖合并高频连续变更（如连续勾选）；false=立即生成（解析后首次/CanFd 切换/仅本次生效等需即时反馈路径）</param>
        private void RequestRegeneration(bool debounce = true)
        {
            if (!HasEnums || !_activationScope.IsActive) return;
            // 仅忙态被拦断：置脏标记，空闲回落（IsBusy=false）后补一次生成，避免"一次操作不生效"
            //（无枚举 / 页面失效仍直接返回，不置脏，杜绝僵尸补生成）
            if (IsBusy)
            {
                _pendingRegenDirty = true;
                return;
            }

            if (debounce)
            {
                // 停止-重启：高频连续变更仅最后一次触发
                _regenDebounce.Stop();
                _regenDebounce.Start();
            }
            else
            {
                _regenDebounce.Stop();
                _ = ExecuteGenerateAsync();
            }
        }

        private async Task ExecuteGenerateAsync()
        {
            // 幂等守卫：无解析结果不生成；_generating 原子防重入——后台化生成同一时刻仅一个在途，
            // 避免防抖 Tick 与自动链路在高频触发窗口内并发写入 GeneratedCode。
            if (!HasEnums || Interlocked.Exchange(ref _generating, 1) != 0) return;

            var selected = EnumMembers.Where(m => m.IsSelected).ToList();
            if (selected.Count == 0)
            {
                Interlocked.Exchange(ref _generating, 0);
                StatusText = "没有勾选任何枚举成员，请至少勾选一项";
                return;
            }

            // 一次性快照全部成员与依赖，避免生成期间响应 UI 变更（后台线程原样读取快照）
            var allMembersSnapshot = EnumMembers.ToList();
            var doutConfig = _doutConfigByName;
            var bus = _bus;
            var fileName = LoadedFileName;
            var canIdConfig = CurrentCanIdConfig;
            var ct = _parseCts?.Token ?? default;

            try
            {
                // 生成期统一忙态：禁用输入/保存（IsInputEnabled => !IsBusy），并提示进行中
                IsBusy = true;
                StatusText = "正在生成…";

                // 委托生成器在后台线程执行（大枚举不阻塞 UI），取消令牌对齐解析同一 _parseCts
                var code = await Task.Run(
                    () => _codeGenService.Generate(allMembersSnapshot, doutConfig, bus, fileName, canIdConfig),
                    ct);

                // 规则 11.3：后台续体写 VM 状态前须防 zombie——本方法复用 _parseCts 取消实现：
                // 页面导航离开/销毁时 Destroy 取消 token → Task.Run 抛 OperationCanceledException → 静默返回，不写状态
                if (code == null) throw new InvalidOperationException("代码生成器返回空结果");

                GeneratedCode = code;
                int lineCount = code.Split('\n').Length;
                StatusText = $"代码生成完毕 — 勾选 {selected.Count} 个成员生成 {lineCount} 行代码，点击「保存 .c 文件」导出";
                LogInfo($"[CodeGenerator] 勾选 {selected.Count} 个成员生成代码 {lineCount} 行");
            }
            catch (OperationCanceledException)
            {
                // 已取消（新解析取代/导航离开/销毁）：不写状态，避免覆盖新操作（规则 11.3）
                LogInfo("[CodeGenerator] 代码生成已取消");
            }
            catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
            {
                // P0 修复（AGENTS 14.3/5.2）：生成异常不得逃逸到 UI 线程——
                // 非致命转为状态提示 + 日志；致命异常经 when 过滤器放行（保留原始堆栈，
                // 交由全局防线让进程崩溃，避免不一致状态继续运行）
                GeneratedCode = string.Empty;
                StatusText = $"代码生成失败：{ex.Message}";
                LogError(ex, "[CodeGenerator] 代码生成异常");
            }
            finally
            {
                Interlocked.Exchange(ref _generating, 0);
                IsBusy = false;
            }
        }

        private void ExecuteSave()
        {
            if (string.IsNullOrWhiteSpace(GeneratedCode)) return;

            // 保存前主动触发一次帧 ID 校验：任一帧非法即中止保存，避免导出非法配置。
            // 保存按钮不按校验结果置灰，故本校验是唯一的保存门控——同时覆盖
            //「校验结果尚未产生、仅发生过非法编辑」的场景（编辑即校验，正常时结果已存在）
            RunFrameIdValidation();
            if (CanIdValidationFailed)
            {
                StatusText = "帧ID校验未通过，已取消保存，请修正后重试";
                LogWarn("[HeaderParser] 帧ID校验未通过，取消保存源文件");
                return;
            }

            // 确定建议保存目录：优先使用已加载文件所在目录，空则回退到桌面
            string? dir = Path.GetDirectoryName(LoadedFilePath);
            if (string.IsNullOrEmpty(dir))
                dir = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            // 建议文件名带生成时间戳（yyyyMMdd_HHmmss），多次导出互不覆盖
            string suggest = Path.Combine(dir, $"Hwa_Io_Gen_{DateTime.Now:yyyyMMdd_HHmmss}.c");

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

        public async void OnNavigatedTo(NavigationContext navigationContext)
        {
            LogInfo($"[{nameof(HwaCodeGenerationViewModel)}] OnNavigatedTo");
            // 进入页面后异步加载 CAN ID 配置（三优先级：外部JSON→内嵌→硬编码）。
            if (_canIdConfigProvider != null)
            {
                try
                {
                    var result = await _canIdConfigProvider.LoadAsync(CancellationToken.None)
                        .ConfigureAwait(true);
                    // 规则 11.3：await 期间导航离开/销毁则放弃写状态。
                    // 用 IsActive 单布尔校验而非代际句柄——OnNavigatedTo 与解析任务共享
                    // 同一 ActivationScope 的代际计数器，若用 Enter() 句柄会被解析的
                    // Enter 取代导致配置被静默丢弃；IsActive 仅在 Leave（导航离开/销毁）时变 false。
                    if (!_activationScope.IsActive) return;
                    if (result.Config.Validate() == null)
                    {
                        _canIdBaseConfig = result.Config;
                        _canIdConfigSource = result.Source;
                        _canIdConfigSourceDisplay = result.SourceDisplay;
                        // 记录配置链默认：清空头文件时恢复该默认（而非运行时写入的基址）
                        _defaultCanIdConfig = result.Config;
                        _defaultCanIdConfigSource = result.Source;
                        _defaultCanIdConfigSourceDisplay = result.SourceDisplay;
                        RaisePropertyChanged(nameof(CurrentCanIdConfig));
                        // 面板同步：外部 JSON 配置可能与构造期面板显示的默认值不同，
                        // 不同步会导致面板文本与实际生效配置不一致（面板残留旧基址计算值）
                        ResetCanIdPanelOverrides();
                    }
                }
                catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
                {
                    // P0 修复（AGENTS 5.2）：async void 中 catch (Exception) 必须致命分级——
                    // 非致命降级为硬编码默认；致命异常放行给全局防线（进程崩溃）
                    LogError(ex, "加载 CAN ID 配置失败，使用硬编码默认");
                }
            }
        }

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;

        /// <summary>IRegionMemberLifetime：页面是否持久化缓存</summary>
        public bool KeepAlive => false;

        public void OnNavigatedFrom(NavigationContext navigationContext)
        {
            // 规则 11.3：离开页面——取消在途解析 + 停防抖 + 失效代际，杜绝 zombie 续体写已销毁 VM
            _regenDebounce.Stop();
            CancelInFlightParse();
            _activationScope.Leave();
            LogInfo($"[{nameof(HwaCodeGenerationViewModel)}] OnNavigatedFrom");
        }

        public void Destroy()
        {
            // 规则 11.3：销毁兜底——取消在途解析 + 停防抖 + 失效代际（OnNavigatedFrom 未触发时）
            // DispatcherTimer.Stop 无特定异常类型，不属容忍语境，按非容忍处理（AGENTS §5.2）
            try { _regenDebounce.Stop(); }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw; // 致命异常不吞，交全局防线（AGENTS §5.2）
                LogDebug($"[{nameof(HwaCodeGenerationViewModel)}] Destroy 停止防抖定时器异常: {ex.Message}");
            }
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
                // 事件退订无特定异常类型，不属容忍语境，按非容忍处理（AGENTS §5.2）
                try { m.PropertyChanged -= Member_PropertyChanged; }
                catch (Exception ex)
                {
                    if (FatalExceptionClassifier.IsFatal(ex)) throw; // 致命异常不吞，交全局防线（AGENTS §5.2）
                    LogDebug($"[{nameof(HwaCodeGenerationViewModel)}] Destroy 退订成员事件异常: {ex.Message}");
                }
            }

            // ClearItemsBatch 经 BeginInvoke 调度且内部已隔离异常，Clear 通知订阅者异常可向上传播——
            // 无特定异常类型，不属容忍语境，按非容忍处理（AGENTS §5.2）
            try { EnumMembers.ClearItemsBatch(); }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw; // 致命异常不吞，交全局防线（AGENTS §5.2）
                LogDebug($"[{nameof(HwaCodeGenerationViewModel)}] Destroy 批量清空枚举成员异常: {ex.Message}");
            }

            // List<string>.Clear 无特定异常类型，不属容忍语境，按非容忍处理（AGENTS §5.2）
            try { _loadedFiles.Clear(); }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw; // 致命异常不吞，交全局防线（AGENTS §5.2）
                LogDebug($"[{nameof(HwaCodeGenerationViewModel)}] Destroy 清空已加载头文件列表异常: {ex.Message}");
            }

            // List<string>.Clear 无特定异常类型，不属容忍语境，按非容忍处理（AGENTS §5.2）
            try { _loadedCFiles.Clear(); }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw; // 致命异常不吞，交全局防线（AGENTS §5.2）
                LogDebug($"[{nameof(HwaCodeGenerationViewModel)}] Destroy 清空已加载源文件列表异常: {ex.Message}");
            }
            LogWarn($"[{nameof(HwaCodeGenerationViewModel)}] Destroy");
        }
    }
}
