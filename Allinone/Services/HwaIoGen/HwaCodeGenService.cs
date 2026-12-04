using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Globals;
using Allinone.Models;
using Allinone.Services.Logging.Abstractions;
using Allinone.Models.Hwa;

namespace Allinone.Services.HwaIoGen
{
    /// <summary>
    /// HWA IO 代码生成服务实现 — 编排 HeaderParser + DoutConfigParser + 7 个 IFunctionGenerator，
    /// 封装文件解析、代码生成与成员预览的完整业务流程。
    /// </summary>
    public sealed class HwaCodeGenService : IHwaCodeGenService
    {
        private readonly ILogService _log;
        private readonly IHeaderParser _headerParser;
        private readonly IDoutConfigParser _doutConfigParser;
        private readonly IHwaCanIdConfigProvider? _canIdConfigProvider;

        /// <summary>单文件最大允许大小（10 MB），防止 OOM</summary>
        private const long MaxFileSizeBytes = 10 * 1024 * 1024;

        /// <summary>
        /// 代码生成器列表 — 按声明顺序编排，Generate 遍历此列表调用。
        /// 每个 IFunctionGenerator 负责一个独立的 C 函数或声明块。
        /// </summary>
        private readonly List<IFunctionGenerator> _generators;

        private void LogDebug(string message) => _log.Debug(message);
        private void LogInfo(string message) => _log.Info(message);
        private void LogWarn(string message) => _log.Warn(message);
        private void LogError(string message) => _log.Error(message);
        private void LogError(Exception ex, string message) => _log.Error(ex, message);

        /// <summary>
        /// 构造函数 — 依赖经 DI 注入（AGENTS 2.3/10.5）。
        /// canIdConfigProvider 可选（向后兼容：测试手动 new 时不注入；正式运行由容器注入）。
        /// </summary>
        public HwaCodeGenService(ILogService log, IHeaderParser headerParser, IDoutConfigParser doutConfigParser,
            IHwaCanIdConfigProvider? canIdConfigProvider = null)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _headerParser = headerParser ?? throw new ArgumentNullException(nameof(headerParser));
            _doutConfigParser = doutConfigParser ?? throw new ArgumentNullException(nameof(doutConfigParser));
            _canIdConfigProvider = canIdConfigProvider;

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
        }

        /// <inheritdoc/>
        public async Task<HwaParseResult> AsyncParse(
            IReadOnlyList<string> headerFiles,
            IReadOnlyList<string> cFiles,
            CancellationToken cancellationToken = default,
            bool inputMacroExpandEnabled = true,
            bool outputMacroExpandEnabled = true)
        {
            // 文件 I/O + 正则解析在后台线程执行，避免阻塞 UI（调用方通常在 UI 线程）
            return await Task.Run(() => ParseCore(headerFiles, cFiles, cancellationToken, inputMacroExpandEnabled, outputMacroExpandEnabled), cancellationToken);
        }

        /// <summary>
        /// 解析核心逻辑（同步实现，由 AsyncParse 经 Task.Run 调用）。
        /// 三阶段：预读 .h → 解析 DoutConfig → 解析枚举。
        /// </summary>
        private HwaParseResult ParseCore(
            IReadOnlyList<string> headerFiles,
            IReadOnlyList<string> cFiles,
            CancellationToken ct,
            bool inputMacroExpandEnabled,
            bool outputMacroExpandEnabled)
        {
            // ── 1. 预读 .h 文件内容（供 DoutConfigParser 解析 OUTPUTS_TABLE 宏格式 + 枚举解析复用） ──
            var hFileContents = new Dictionary<string, string>(StringComparer.Ordinal);
            var headerSources = new List<string>();
            // X-Macro 宏上下文：仅当输入宏展开开关开启时从所有 .h 文件累积宏定义；
            // 关闭时传 null → HeaderParser 不做 INPUT/ADC 的 Expand 预处理，回退不展开的原样解析。
            // （输出宏展开独立于该上下文，由 outputMacroExpandEnabled 在 ParseEnums 层控制 OUTPUTS_TABLE 占位）
            HeaderMacroTable? macroContext = inputMacroExpandEnabled ? new HeaderMacroTable() : null;
            foreach (var hPath in headerFiles)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    ValidateFileSize(hPath);
                    var text = ReadFileWithAutoEncoding(hPath);
                    hFileContents[hPath] = text;
                    headerSources.Add(text);
                    // 捕获宏定义（对象宏 + 函数宏，如 SLAVE1/2_DIGITAL_INPUT_TABLE + DI1/DI2_DEFINE）。
                    // 配置宏文件（hwa_YTM32Config1.h/2.h）文件名不含 INPUT/OUTPUT，本阶段不会被当作
                    // 枚举目标解析，仅作为宏上下文来源——HeaderParser 展开 INPUTS_ENUM 时复用。
                    macroContext?.Capture(text);
                }
                catch (Exception ex)
                {
                    LogWarn($"[HeaderParser] 预读 .h 文件失败 {hPath}：{ex.Message}");
                }
            }

            // ── 2. 解析输出配置 → DoutConfigModel ──
            // 优先级：先从 .h 文件解析 OUTPUTS_DEFINE（副本宏格式），
            //         再从 .c 文件解析硬编码格式（原始格式）作为补充。
            var doutConfigByName = new Dictionary<string, DoutConfigModel>(StringComparer.Ordinal);

            // 2a. 从 .h 文件解析 OUTPUTS_DEFINE(...) 调用（副本格式）
            if (headerSources.Count > 0)
            {
                var headerConfigs = _doutConfigParser.ParseFromHeaders(headerSources);
                foreach (var cfg in headerConfigs)
                {
                    if (!doutConfigByName.ContainsKey(cfg.OutputIndex))
                        doutConfigByName[cfg.OutputIndex] = cfg;
                }
                if (headerConfigs.Count > 0)
                    LogInfo($"[HeaderParser] 从 .h 文件解析 OUTPUTS_DEFINE → {headerConfigs.Count} 项");
            }

            // 2b. 从 .c 文件解析硬编码格式，仅补充 .h 未覆盖的条目
            foreach (var cPath in cFiles)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    ValidateFileSize(cPath);
                    var cSource = ReadFileWithAutoEncoding(cPath);
                    var parsedConfigs = _doutConfigParser.ParseFromCSource(cSource);
                    foreach (var cfg in parsedConfigs)
                    {
                        if (!doutConfigByName.ContainsKey(cfg.OutputIndex))
                            doutConfigByName[cfg.OutputIndex] = cfg;
                    }
                    if (parsedConfigs.Count > 0)
                        LogInfo($"[HeaderParser] 解析 .c 硬编码配置 {Path.GetFileName(cPath)} → {parsedConfigs.Count} 项");
                }
                catch (Exception ex)
                {
                    LogWarn($"[HeaderParser] 解析 .c 文件失败 {cPath}：{ex.Message}");
                }
            }

            // ── 3. 解析 .h 文件枚举（文件 I/O + 正则解析） ──
            var counters = new Dictionary<MemberCategory, int>
            {
                [MemberCategory.Input] = 0,
                [MemberCategory.Output] = 0,
                [MemberCategory.AdcMcu] = 0,
                [MemberCategory.AdcMux] = 0,
            };
            var allMembers = new List<EnumMemberModel>();
            var parseErrors = new List<string>();
            int totalFiles = 0;

            foreach (var filePath in headerFiles)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    ValidateFileSize(filePath);
                    // 复用预读缓存（消除同一文件的二次读取）
                    string source = hFileContents.TryGetValue(filePath, out var cached)
                        ? cached
                        : ReadFileWithAutoEncoding(filePath);
                    string fileName = Path.GetFileName(filePath);

                    foreach (var (target, category) in _headerParser.InferTargetsAndCategories(fileName))
                    {
                        int startIndex = counters[category];
                        var members = _headerParser.ParseEnums(source, target, category, startIndex, macroContext, outputMacroExpandEnabled);

                        // Output 成员：根据 c_s_DOUT_CONFIG 的 outputType 判定 PWM（HWA_vTestOutput 用）
                        // 与已知类型（决定 OutputMonitor 的 getter 形态）；未命中配置项的成员保持 Unknown
                        if (category == MemberCategory.Output)
                        {
                            foreach (var m in members)
                            {
                                if (doutConfigByName.TryGetValue(m.MemberName, out var cfg))
                                {
                                    m.IsPwm = cfg.IsPwmType;
                                    m.OutputTypeKind = OutputTypeClassifier.Classify(cfg.OutputType);
                                }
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

            if (allMembers.Count > 0)
                LogInfo($"[HeaderParser] 解析完成，共 {allMembers.Count} 个枚举成员");

            // Output 成员：标记 H 桥组成员（OutputMonitor 的 getter 改为 >0 且 !=TLE9210X_HIGHZ，
            // 不能沿用 >0——HWA_SetOutput(..., TLE9210X_HIGHZ) 后状态值 255 > 0 会被误判为有输出）。
            // 帧长只影响 FrameCount，不影响分组与形态，此处传 CAN 帧长即可。
            var outputMembers = allMembers.Where(m => m.Category == MemberCategory.Output).ToList();
            if (outputMembers.Count > 0)
            {
                var outputLayout = OutputLayoutPlanner.Plan(outputMembers, doutConfigByName, new CanStrategy().BytesPerFrame);
                var outputByName = new Dictionary<string, EnumMemberModel>(StringComparer.Ordinal);
                foreach (var m in outputMembers)
                    outputByName[m.MemberName] = m;
                foreach (var group in outputLayout.HBridgeGroups)
                {
                    foreach (var name in group.MemberNames)
                    {
                        if (outputByName.TryGetValue(name, out var member))
                            member.IsHBridgeMember = true;
                    }
                }
            }

            return new HwaParseResult
            {
                Members = allMembers,
                DoutConfigByName = doutConfigByName,
                ParsedFileCount = totalFiles,
                Errors = parseErrors,
            };
        }

        /// <inheritdoc/>
        public string Generate(
            IReadOnlyList<EnumMemberModel> allMembers,
            IReadOnlyDictionary<string, DoutConfigModel> doutConfigByName,
            IBusStrategy bus,
            string sourceName)
            => Generate(allMembers, doutConfigByName, bus, sourceName, canIdConfig: null);

        /// <inheritdoc/>
        public string Generate(
            IReadOnlyList<EnumMemberModel> allMembers,
            IReadOnlyDictionary<string, DoutConfigModel> doutConfigByName,
            IBusStrategy bus,
            string sourceName,
            HwaCanIdConfig? canIdConfig)
        {
            var ctx = new GenerationContext
            {
                AllMembers = allMembers,
                DoutConfigByName = doutConfigByName,
                Bus = bus,
                CanIdConfig = canIdConfig,
            };

            var sb = new StringBuilder();
            sb.AppendLine("/**");
            sb.AppendLine($" * Auto-generated by Allinone CodeGenerator");
            sb.AppendLine($" * Source: {sourceName}");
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

            int lineCount = 0;
            foreach (var ch in sb.ToString())
                if (ch == '\n') lineCount++;
            LogInfo($"[CodeGenerator] 生成代码 {lineCount} 行");

            return sb.ToString();
        }

        /// <inheritdoc/>
        public void UpdateCodePreviews(IReadOnlyList<EnumMemberModel> members, IBusStrategy bus)
        {
            // ─── AdcMcu + AdcMux 合并处理（MCU 段在前，MUX 段在后，槽位连续） ───
            int mcuCount = members.Count(m => m.Category == MemberCategory.AdcMcu);

            foreach (var catGroup in members.GroupBy(m => m.Category))
            {
                var mode = CategoryToMode(catGroup.Key);

                // AdcMcu 预览：每成员 1 槽
                if (mode == GenMode.AdcMcu)
                {
                    foreach (var m in catGroup)
                    {
                        int slot = m.GlobalIndex;  // MCU 段槽位 = GlobalIndex
                        m.CodePreview = BuildAdcSlotLine(slot, $"HWA_GetAnalogMcuData({m.MemberName})", bus);
                    }
                    continue;
                }

                // AdcMux 预览：每成员 8 槽（起始槽位 = mcuCount + GlobalIndex*8）
                if (mode == GenMode.AdcMux)
                {
                    foreach (var m in catGroup)
                    {
                        int startSlot = mcuCount + m.GlobalIndex * 8;
                        m.CodePreview = BuildAdcSlotLine(startSlot, $"HWA_GetAnalogMuxData({m.MemberName},MUX_CH0)", bus) + "   // +CH1..CH7";
                    }
                    continue;
                }

                // Input/Output 预览（位打包）
                bool isInput = mode == GenMode.Input;
                string arrayBase = isInput ? "s_au8_inputData" : "s_au8_outputData";
                string getter = isInput ? "HWA_GetInput" : "HWA_GetOutputStatus";
                int bytesPerFrame = bus.BytesPerFrame;

                // 按字节块（每 8 成员一组）生成预览
                foreach (var byteBlock in catGroup.GroupBy(m => m.GlobalIndex / 8))
                {
                    var blockMembers = byteBlock.OrderBy(m => m.GlobalIndex).ToList();
                    int alignWidth = blockMembers.Count > 0
                        ? blockMembers.Max(m => CodeGenHelpers.GetGetterExpr(m, getter).Length)
                        : 0;

                    foreach (var m in blockMembers)
                    {
                        int bitIdx = m.GlobalIndex % 8;
                        int absByte = m.GlobalIndex / 8;

                        // 帧内下标：CAN 每 8 字节切数组（localByte=absByte%8），CANFD 每 64 字节切数组（localByte=absByte%64）
                        int frameIdx = absByte / bytesPerFrame;
                        string dataArray = $"{arrayBase}{frameIdx}";
                        int dispByte = absByte % bytesPerFrame;

                        m.CodePreview = CodeGenHelpers.BuildBitPackLine(m, dispByte, bitIdx, dataArray, getter, alignWidth);
                    }
                }
            }
        }

        // ──────────── 预览辅助 ────────────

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
                _ => throw new ArgumentException($"Unknown category: {category}"),
            };
        }

        /// <summary>
        /// 生成 Adc 槽位预览行。
        /// 帧长由 <paramref name="bus"/>.BytesPerFrame 决定（CAN=8 / CANFD=64），每帧对应一个 s_au8_AdcDataN 数组。
        /// </summary>
        private static string BuildAdcSlotLine(int slot, string expr, IBusStrategy bus)
        {
            int slotsPerFrame = bus.BytesPerFrame;
            int frame = slot / slotsPerFrame;
            int localSlot = slot % slotsPerFrame;
            string arrName = $"s_au8_AdcData{CodeGenHelpers.AdcFrameSuffix(frame)}";
            return $"    {arrName}[{localSlot}] = {expr};";
        }

        // ──────────── 文件 I/O 辅助 ────────────

        /// <summary>
        /// 按 UTF-8 格式读取文件内容。
        /// 严格按 UTF-8 解码（不依赖 BOM），非法字节以 U+FFFD 替换。
        /// 保持与保存端（UTF-8 无 BOM）一致，实现编解码统一。
        /// </summary>
        private static string ReadFileWithAutoEncoding(string path)
        {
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
    }
}
