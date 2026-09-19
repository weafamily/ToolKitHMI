using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Allinone.Models;
using Allinone.Services;
using Allinone.Services.HwaIoGen;
using Allinone.Tests.TestInfrastructure;
using Allinone.ViewModels;
using Xunit;
using Allinone.Services.Logging.Abstractions;
using Allinone.Models.Hwa;

namespace Allinone.Tests.ViewModels
{
    /// <summary>
    /// HwaCodeGenerationViewModel 右侧 CAN ID 配置面板测试。
    /// 覆盖：面板初始状态（TC-HWA-036）、展开刷新（TC-HWA-037）、重置默认（TC-HWA-046）、
    /// 配置级基址生效（TC-HWA-051）、基址变更后预览保留帧修正并按新基址重算、
    /// 解析完成/清空后面板预览即时同步（回归：面板展开时预览不再滞留旧估算值）、
    /// 帧单元格编辑即生效即校验（生效配置 = 基址 + 修正表；格式/范围错误、跨函数重复分配、
    /// 通过报告、保存门控、编辑后自动重新生成）。
    /// 「帧ID校验」「仅本次生效」两按钮已移除：编辑帧单元格即并入生效配置并即时校验，
    /// 基址仅经配置链（JSON/默认值）确定，非法输入守卫仅存在于帧单元格层。
    /// </summary>
    [Collection("WpfDispatcher")]
    public class HwaCanIdPanelTests : IDisposable
    {
        private readonly Mock<ILogService> _logMock = new(MockBehavior.Loose);
        private readonly Mock<IHwaCodeGenService> _codeGenServiceMock = new(MockBehavior.Loose);
        private readonly Mock<IHwaCanIdConfigProvider> _canIdConfigProviderMock = new(MockBehavior.Loose);
        private readonly string _tempDir;
        private readonly string _tempHeader;

        public HwaCanIdPanelTests()
        {
            // LoadAsync 返回硬编码默认（构造后 OnNavigatedTo 才异步加载，这里不参与断言）
            _canIdConfigProviderMock
                .Setup(p => p.LoadAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HwaCanIdConfigLoadResult
                {
                    Config = HwaCanIdConfig.Default,
                    Source = HwaCanIdConfigSource.FallbackHardcode,
                    SourceDisplay = "硬编码兜底（测试用）",
                });
            _tempDir = Path.Combine(Path.GetTempPath(), "HwaCanIdPanel_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _tempHeader = Path.Combine(_tempDir, "hwa_inputs_cfg.h");
            File.WriteAllText(_tempHeader, "typedef enum { MEM_A } INPUTS_ENUM;");
        }

        public void Dispose()
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }

        private HwaCodeGenerationViewModel CreateVm()
        {
            var vm = new HwaCodeGenerationViewModel(_logMock.Object, _codeGenServiceMock.Object, _canIdConfigProviderMock.Object);
            // IsCanFd 已默认勾选为 true(CANFD，64 字节/帧)；本文件用例全部按经典 CAN 帧数口径
            // （Input 130→3 帧 / Output 100→2 帧 / Rx 2 帧 / Adc 66 槽→9 帧）编写，
            // 显式切回 CAN 使总线确定化，避免依赖默认值导致帧数口径漂移。
            vm.IsCanFd = false;
            return vm;
        }

        private static Task InvokeParseAsync(HwaCodeGenerationViewModel vm)
        {
            var method = typeof(HwaCodeGenerationViewModel).GetMethod("ExecuteParseAsync",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            return (Task)method.Invoke(vm, null)!;
        }

        /// <summary>130 Input + 100 Output 成员：Input 3 帧 / Output 2 帧 / Rx 2 帧（与生成器同口径估算）。</summary>
        private static List<EnumMemberModel> BuildMultiFrameMembers()
        {
            var members = new List<EnumMemberModel>(230);
            for (int i = 0; i < 130; i++)
                members.Add(new EnumMemberModel { MemberName = $"IN_{i}", GlobalIndex = i, Category = MemberCategory.Input });
            for (int i = 0; i < 100; i++)
                members.Add(new EnumMemberModel { MemberName = $"OUT_{i}", GlobalIndex = 130 + i, Category = MemberCategory.Output });
            return members;
        }

        /// <summary>2 AdcMcu + 8 AdcMux = 66 槽位（AdcMonitorGenerator 口径：MCU 1 槽 + MUX 8 槽）。</summary>
        private static List<EnumMemberModel> BuildAdcMembers()
        {
            var members = new List<EnumMemberModel>(10);
            for (int i = 0; i < 2; i++)
                members.Add(new EnumMemberModel { MemberName = $"AN_MCU_{i}", GlobalIndex = i, Category = MemberCategory.AdcMcu });
            for (int i = 0; i < 8; i++)
                members.Add(new EnumMemberModel { MemberName = $"AN_MUX_{i}", GlobalIndex = 2 + i, Category = MemberCategory.AdcMux });
            return members;
        }

        /// <summary>
        /// Mock 解析并构造 VM、加载文件、执行解析。
        /// </summary>
        /// <param name="members">解析结果成员列表。</param>
        /// <param name="uiThreadVm">是否在 UI 线程构造 VM。VM 内含 <see cref="DispatcherTimer"/>
        /// 防抖重生成定时器，其 Dispatcher 在构造时捕获——测试线程无消息泵时 Tick 永不触发，
        /// 故断言"编辑帧单元格 → 防抖自动重新生成"的用例须传 true。</param>
        private async Task<HwaCodeGenerationViewModel> ParseMembersAsync(List<EnumMemberModel> members, bool uiThreadVm = false)
        {
            _codeGenServiceMock.Setup(s => s.ParseAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<bool>()))
                .ReturnsAsync(new HwaParseResult
                {
                    Members = members,
                    DoutConfigByName = new Dictionary<string, DoutConfigModel>(),
                    ParsedFileCount = 1,
                    Errors = new List<string>(),
                });

            HwaCodeGenerationViewModel? vm = null;
            Task? parseTask = null;
            if (uiThreadVm)
            {
                // 面板常驻展开，构造后即生成预览；无需显式展开标记
                await DispatcherHelper.InvokeAsync(() =>
                {
                    vm = CreateVm();
                    vm.LoadFiles(new[] { _tempHeader });
                    parseTask = InvokeParseAsync(vm);
                });
            }
            else
            {
                vm = CreateVm();
                await DispatcherHelper.InvokeAsync(() => vm.LoadFiles(new[] { _tempHeader }));
                await DispatcherHelper.InvokeAsync(() => { parseTask = InvokeParseAsync(vm); });
            }
            await parseTask!.WaitAsync(TimeSpan.FromSeconds(10));
            return vm!;
        }

        // ────────────────────────── TC-HWA-036：初始状态 ──────────────────────────

        [Fact]
        public void Constructor_CanIdPanel_InitialState_MatchesDefaults()
        {
            var vm = CreateVm();

            // 面板常驻展开，无 IsCanIdPanelVisible 折叠属性；构造后即按默认配置生成预览
            vm.CanIdValidationText.Should().BeEmpty("构造后尚未校验");
            vm.HasCanIdValidationResult.Should().BeFalse();
            vm.IsCanIdValidationPassed.Should().BeFalse();
            vm.CanIdValidationFailed.Should().BeFalse("未产生校验结果不拦截保存");
            vm.CurrentCanIdConfig.FrameIdOverrides.Should().BeEmpty("构造后无帧级修正");
            vm.CanIdPreviewRows.Should().HaveCount(4);
            vm.CanIdPreviewRows[0].FrameCells[0].Text.Should().Be("0x5FF", "InputMonitor 帧0 按默认配置基址计算");
            vm.CanIdPreviewRows[1].FrameCells[0].Text.Should().Be("0x6FF");
            vm.CanIdPreviewRows[2].FrameCells[0].Text.Should().Be("0x7FF");
            vm.CanIdPreviewRows[3].FrameCells[0].Text.Should().Be("0x5F0", "接收回调帧0 = RxCallout 基址");
        }

        // （原 IsCanIdPanelVisible_SetTrue_RefreshesPreview4Rows 已随 CheckBox/折叠属性移除，
        //   面板常驻展开，构造后即时生成 4 行预览，由 TC-HWA-036 的计数/顺序断言覆盖）

        // ────────────────────────── TC-HWA-046：重置默认 ──────────────────────────

        [Fact]
        public void ResetCanIdConfigToDefault_AfterCustomApply_RestoresDefaultsAndSyncsPanel()
        {
            var vm = CreateVm();
            vm.ApplyCanIdConfig(new HwaCanIdConfig
            {
                InputMonitorBaseId = 0x100,
                OutputMonitorBaseId = 0x200,
                AdcMonitorBaseId = 0x300,
                RxCalloutBaseId = 0x400,
            });

            vm.ResetCanIdConfigToDefault();

            vm.CurrentCanIdConfig.InputMonitorBaseId.Should().Be(0x5FF);
            vm.CurrentCanIdConfig.OutputMonitorBaseId.Should().Be(0x6FF);
            vm.CurrentCanIdConfig.AdcMonitorBaseId.Should().Be(0x7FF);
            vm.CurrentCanIdConfig.RxCalloutBaseId.Should().Be(0x5F0);
            vm.CanIdPreviewRows[0].FrameCells[0].Text.Should().Be("0x5FF", "预览单元格随重置回落默认基址计算值");
        }

        // ────────────────────────── TC-HWA-051：配置级基址生效（运行时写入基址） ──────────────────────────

        [Fact]
        public void ApplyCanIdConfig_RxBaseChange_TakesEffectInPreviewAndEffectiveConfig()
        {
            var vm = CreateVm();

            // 基址变更仅经配置链或运行时写入（基址输入已移除）
            vm.ApplyCanIdConfig(new HwaCanIdConfig { RxCalloutBaseId = 0x600 });

            vm.CurrentCanIdConfig.RxCalloutBaseId.Should().Be(0x600, "基址写入后生效");
            vm.CurrentCanIdConfig.InputMonitorBaseId.Should().Be(0x5FF, "未修改的基址保持默认");
            vm.CurrentCanIdConfig.OutputMonitorBaseId.Should().Be(0x6FF);
            vm.CurrentCanIdConfig.AdcMonitorBaseId.Should().Be(0x7FF);
            vm.CurrentCanIdConfig.GetRxCalloutPduId(0).Should().Be(0x600, "接收回调按配置基址计算");
            vm.CanIdPreviewRows.Single(r => r.FunctionName == HwaCanIdConfig.RxCalloutFuncName)
                .FrameCells[0].Text.Should().Be("0x600", "预览单元格同步配置级基址");
        }

        // ─────────────── 回归：面板展开时解析完成 → 预览即时同步（无需重开面板） ───────────────

        [Fact]
        public async Task ExecuteParseAsync_PanelVisible_RefreshesCanIdPreviewImmediately()
        {
            // Arrange：130 Input + 100 Output → Input 3 帧（帧0=0x5FF/帧1=0x5FE/帧2=0x5FD），
            // Output 2 帧（帧1=0x6FE），Rx 2 帧（帧1=0x5F1，非 PWM 100 成员=13 字节 → 2 帧）
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());

            // Assert：预览行已按新成员数刷新（修复前滞留单帧旧值，须重开面板才更新）
            vm.CanIdPreviewRows.Should().HaveCount(4);
            var inputRow = vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor");
            inputRow.FrameCount.Should().Be(3, "130 Input 成员 → 3 帧");
            inputRow.DisplayName.Should().Be("InputMonitor(3)", "标题行带帧数目统计");
            inputRow.FrameCells.Should().HaveCount(3);
            inputRow.FrameCells[2].FrameLabel.Should().Be("帧02=", "帧标签两位零填充前缀");
            inputRow.FrameCells[2].Text.Should().Be("0x5FD", "解析完成即刷新");
            inputRow.FrameCells[2].IsManual.Should().BeFalse("未修正单元格为计算值");
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "OutputMonitor")
                .FrameCells[1].Text.Should().Be("0x6FE");
            vm.CanIdPreviewRows.Single(r => r.FunctionName == HwaCanIdConfig.RxCalloutFuncName)
                .FrameCells[1].Text.Should().Be("0x5F1", "100 Output 成员 → 2 接收帧");
            vm.CanIdPreviewRows.Count(r => r.IsLastRow).Should().Be(1, "仅最后一行（接收回调）无底部分隔线");
            vm.CanIdPreviewRows.Last().IsLastRow.Should().BeTrue();
        }

        [Fact]
        public async Task ClearFilesCommand_AfterParse_CanIdPreviewFallsBackToSingleFrame()
        {
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor")
                .FrameCells[2].Text.Should().Be("0x5FD", "前置：解析后多帧预览");

            // Act：清空文件（命令在生产中由 UI 按钮触发，镜像其线程模型：
            // ClearItemsBatch 仅在集合访问线程同步执行，非该线程时异步调度后返回）
            await DispatcherHelper.InvokeAsync(() => vm.ClearFilesCommand.Execute());

            // Assert：成员清空 → 预览回落单帧默认
            vm.EnumMembers.Should().BeEmpty();
            var inputRow = vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor");
            inputRow.FrameCells.Should().HaveCount(1, "清空后帧数估算回落 1 帧");
            inputRow.FrameCells[0].FrameLabel.Should().Be("帧00=");
            inputRow.FrameCells[0].Text.Should().Be("0x5FF");
            var rxRow = vm.CanIdPreviewRows.Single(r => r.FunctionName == HwaCanIdConfig.RxCalloutFuncName);
            rxRow.FrameCells.Should().HaveCount(1);
            rxRow.FrameCells[0].Text.Should().Be("0x5F0");
        }

        // ─────────── 回归：AdcMonitor 帧数估算与生成器总线口径一致（CANFD 不再多显帧） ───────────

        [Fact]
        public async Task AdcMonitor_FrameEstimation_MatchesGeneratorAcrossBusModes()
        {
            // 2 AdcMcu + 8 AdcMux = 66 槽：
            //   CAN（8 槽/帧）  → ceil(66/8)  = 9 帧（帧8=0x7F7）
            //   CANFD（64 槽/帧）→ ceil(66/64) = 2 帧（帧1=0x7FE）——修复前硬编码 8 槽/帧，CANFD 误显 8+ 帧
            var vm = await ParseMembersAsync(BuildAdcMembers());

            var adcRow = vm.CanIdPreviewRows.Single(r => r.FunctionName == "AdcMonitor");
            adcRow.FrameCount.Should().Be(9, "经典 CAN 66 槽 → 9 帧");
            adcRow.FrameCells.Should().HaveCount(9);
            adcRow.FrameCells[8].FrameLabel.Should().Be("帧08=");
            adcRow.FrameCells[8].Text.Should().Be("0x7F7");

            vm.IsCanFd = true;   // 总线切换 → 预览联动刷新（集合重建，重新取行）

            adcRow = vm.CanIdPreviewRows.Single(r => r.FunctionName == "AdcMonitor");
            adcRow.FrameCount.Should().Be(2, "CANFD 66 槽 → 2 帧，与生成器一致");
            adcRow.FrameCells.Select(c => c.Text).Should().Equal(new[] { "0x7FF", "0x7FE" },
                "CANFD 实际只生成 2 帧，预览不得多显");
        }

        // ─────────── 回归：预览无截断——超过 8 帧全量显示 ───────────

        [Fact]
        public async Task RefreshCanIdPreview_FramesBeyond8_ShownWithoutTruncation()
        {
            // 600 Input 成员（经典 CAN 64 成员/帧）→ ceil(600/64) = 10 帧，帧9=0x5F6（0x5FF-9）
            var members = new List<EnumMemberModel>(600);
            for (int i = 0; i < 600; i++)
                members.Add(new EnumMemberModel { MemberName = $"IN_{i}", GlobalIndex = i, Category = MemberCategory.Input });
            var vm = await ParseMembersAsync(members);

            var inputRow = vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor");
            inputRow.FrameCount.Should().Be(10, "600 Input 成员 → 10 帧");
            inputRow.FrameCells.Should().HaveCount(10);
            inputRow.FrameCells[7].Text.Should().Be("0x5F8", "前 8 帧照常显示");
            inputRow.FrameCells[9].Text.Should().Be("0x5F6", "第 9、10 帧不再被截断（修复前 maxPerFunc=8 丢弃）");
        }

        // ─────────── 帧映射手动修正：单元格编辑即并入生效配置（无独立「仅本次生效」步骤） ───────────

        [Fact]
        public async Task FrameCell_Edit_ImmediatelyUpdatesEffectiveConfig()
        {
            // Arrange：Input 3 帧（帧2 计算值 0x5FD）
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            var inputRow = vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor");

            // Act：手动修正帧 2 → 0x5FA（无额外应用步骤）
            inputRow.FrameCells[2].Text = "0x5FA";

            // Assert：生效配置立即按修正值返回帧 ID，其余帧保持计算值
            vm.CurrentCanIdConfig.GetMonitorCanId("InputMonitor", 2).Should().Be(0x5FA, "修正帧按手动值");
            vm.CurrentCanIdConfig.GetMonitorCanId("InputMonitor", 0).Should().Be(0x5FF, "未修正帧保持计算值");
            vm.CurrentCanIdConfig.GetMonitorCanId("InputMonitor", 1).Should().Be(0x5FE);
            vm.CurrentCanIdConfig.FrameIdOverrides.Should().ContainKey(
                HwaCanIdConfig.BuildFrameOverrideKey("InputMonitor", 2), "修正值进入覆盖表");
        }

        [Fact]
        public async Task FrameCell_EditToInvalidText_FailsValidationThenFixRestores()
        {
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            var cell = vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[2];

            // Act 1：输入非法文本
            cell.Text = "GG";

            // Assert 1：编辑即校验 → 失败结果写入面板，保存门控置位
            vm.IsCanIdValidationPassed.Should().BeFalse("非法单元格使帧 ID 校验不通过");
            vm.CanIdValidationFailed.Should().BeTrue("校验失败 → 禁止保存");
            vm.CanIdValidationText.Should().Contain("格式/范围错误").And.Contain("InputMonitor 帧02");

            // Act 2：改回合法值
            cell.Text = "0x5FA";

            // Assert 2：编辑即重新校验 → 通过，门控解除
            vm.IsCanIdValidationPassed.Should().BeTrue();
            vm.CanIdValidationFailed.Should().BeFalse();
            cell.IsManual.Should().BeTrue("0x5FA ≠ 计算值 0x5FD → 手动修正态");
        }

        [Fact]
        public async Task FrameCell_EditBackToComputed_RemovesOverride()
        {
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            var cell = vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[2];

            cell.Text = "0x5FA";   // 修正
            vm.CurrentCanIdConfig.FrameIdOverrides.Should().HaveCount(1, "前置：修正已并入生效配置");

            // Act：改回计算值
            cell.Text = "0x5FD";

            // Assert：覆盖移除，配置按计算值
            cell.IsManual.Should().BeFalse("改回计算值 → 非手动修正态");
            vm.CurrentCanIdConfig.FrameIdOverrides.Should().BeEmpty("改回计算值 → 覆盖移除");
            vm.CurrentCanIdConfig.GetMonitorCanId("InputMonitor", 2).Should().Be(0x5FD);
        }

        // ─────── 回归：基址变更后预览重建，帧修正保留（计算配置须剥离已生效修正） ───────

        [Fact]
        public async Task ApplyCanIdConfig_AfterManualEdit_KeepsOverrideAndRecomputesOthers()
        {
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());

            // Arrange：Input 3 帧（帧2 计算值 0x5FD），修正帧 2 → 0x5FA
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[2].Text = "0x5FA";
            vm.CurrentCanIdConfig.FrameIdOverrides.Should().HaveCount(1, "前置：修正已并入生效配置");

            // Act：写入新基址（InputMonitor 0x600）→ 预览重建
            vm.ApplyCanIdConfig(new HwaCanIdConfig { InputMonitorBaseId = 0x600 });

            // Assert：未修正帧按新基址重算，修正帧保留绝对 ID（修正态由修正表独立叠加显示，
            // 若计算配置未剥离修正，CreateFrameCell 会误判冗余 stored == computed 并清除修正存储）
            var rebuiltRow = vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor");
            rebuiltRow.FrameCells[0].Text.Should().Be("0x600", "未修正帧按新基址 0x600 重算");
            rebuiltRow.FrameCells[1].Text.Should().Be("0x5FF");
            rebuiltRow.FrameCells[2].Text.Should().Be("0x5FA", "修正值为绝对 ID，基址变更后保留");
            rebuiltRow.FrameCells[2].IsManual.Should().BeTrue();
            vm.CurrentCanIdConfig.GetMonitorCanId("InputMonitor", 2).Should().Be(0x5FA);
            vm.CurrentCanIdConfig.GetMonitorCanId("InputMonitor", 0).Should().Be(0x600);
        }

        [Fact]
        public async Task ResetCanIdConfigToDefault_ClearsManualOverrides()
        {
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            var inputRow = vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor");
            inputRow.FrameCells[2].Text = "0x5FA";
            vm.CurrentCanIdConfig.FrameIdOverrides.Should().HaveCount(1, "前置：修正已并入生效配置");

            // Act：恢复默认
            vm.ResetCanIdConfigToDefault();
            var resetRow = vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor");

            // Assert：覆盖清空，单元格回到计算值
            vm.CurrentCanIdConfig.FrameIdOverrides.Should().BeEmpty("重置清空全部帧级修正");
            vm.CurrentCanIdConfig.GetMonitorCanId("InputMonitor", 2).Should().Be(0x5FD, "重置后按默认基址计算");
            resetRow.FrameCells[2].Text.Should().Be("0x5FD");
            resetRow.FrameCells[2].IsManual.Should().BeFalse();
        }

        [Fact]
        public async Task FrameCell_RxEdit_ImmediatelyUpdatesEffectiveConfig()
        {
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            var rxRow = vm.CanIdPreviewRows.Single(r => r.FunctionName == HwaCanIdConfig.RxCalloutFuncName);

            rxRow.FrameCells[1].Text = "0x6AB";   // 接收回调帧 1 手动修正

            vm.CurrentCanIdConfig.GetRxCalloutPduId(1).Should().Be(0x6AB, "接收回调修正帧按手动值");
            vm.CurrentCanIdConfig.GetRxCalloutPduId(0).Should().Be(0x5F0, "未修正帧保持基址计算值");
        }

        // ─────────── 帧ID校验：由帧单元格编辑即时触发（原「帧ID校验」按钮已移除） ───────────

        [Fact]
        public async Task FrameCellEdit_ValidMapping_ReportsPass()
        {
            // Arrange：130 Input + 100 Output → Input 3 / Output 2 / Adc 1 / Rx 2 帧，0x5F8 未被占用
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());

            // Act：编辑一帧为合法且不重复的值 → 编辑即校验
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[0].Text = "0x5F8";

            // Assert
            vm.IsCanIdValidationPassed.Should().BeTrue();
            vm.HasCanIdValidationResult.Should().BeTrue();
            vm.CanIdValidationText.Should().Contain("校验通过").And.Contain("8 帧",
                "3+2+1+2 帧全部参与校验（帧数口径与生成器一致）");
        }

        [Fact]
        public async Task FrameCellEdit_InvalidFormatCell_ReportsFormatError()
        {
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[1].Text = "GG";

            vm.IsCanIdValidationPassed.Should().BeFalse();
            vm.CanIdValidationText.Should().Contain("格式/范围错误").And.Contain("InputMonitor 帧01")
                .And.Contain("0x000 – 0x7FF");
        }

        [Fact]
        public async Task FrameCellEdit_OutOfRangeCell_ReportsRangeError()
        {
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            // 0x800 可解析为十六进制但超出 11-bit 上限 0x7FF → 按格式/范围错误报告
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "AdcMonitor").FrameCells[0].Text = "0x800";

            vm.IsCanIdValidationPassed.Should().BeFalse();
            vm.CanIdValidationText.Should().Contain("格式/范围错误").And.Contain("AdcMonitor 帧00");
        }

        [Fact]
        public async Task FrameCellEdit_DuplicateIds_ReportsDuplicateAcrossFunctions()
        {
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            // InputMonitor 帧0 修正为 0x5F0 → 与接收回调帧0（默认基址 0x5F0）跨函数重复分配
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[0].Text = "0x5F0";

            vm.IsCanIdValidationPassed.Should().BeFalse();
            vm.CanIdValidationText.Should().Contain("重复 ID 0x5F0")
                .And.Contain("InputMonitor 帧00")
                .And.Contain($"{HwaCanIdConfig.RxCalloutFuncName} 帧00");
        }

        [Fact]
        public async Task FrameCellEdit_NextEdit_ReplacesPreviousValidationResult()
        {
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[1].Text = "GG";
            vm.IsCanIdValidationPassed.Should().BeFalse("前置：非法单元格已校验失败");
            string before = vm.CanIdValidationText;

            // Act：修正为合法值 → 编辑即重新校验
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[1].Text = "0x5FE";

            // Assert：结果区呈现最近一次校验状态（编辑即校验下不做历史追加，避免逐键刷屏）
            vm.HasCanIdValidationResult.Should().BeTrue("编辑即校验 → 结果始终存在");
            vm.IsCanIdValidationPassed.Should().BeTrue("修正后重新校验通过");
            vm.CanIdValidationText.Should().NotBe(before, "结果按最近一次校验覆盖");
            vm.CanIdValidationText.Should().Contain("校验通过");
        }

        // ─────────── 校验不通过不再阻止「应用」（无应用步骤），而是阻止保存 ───────────

        [Fact]
        public async Task FrameCellEdit_DuplicateFrameId_BlocksSaveAndKeepsOverride()
        {
            // Arrange：InputMonitor 帧0 修正为 0x5F0 → 与接收回调帧0（默认基址 0x5F0）跨函数重复
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[0].Text = "0x5F0";

            // Assert：校验结果写入面板（含重复报告）；修正已并入生效配置，但保存被门控拦截
            vm.IsCanIdValidationPassed.Should().BeFalse("重复 ID 使校验不通过");
            vm.CanIdValidationText.Should().Contain("重复 ID 0x5F0");
            vm.CanIdValidationFailed.Should().BeTrue("校验失败 → 禁止保存");
            vm.CurrentCanIdConfig.FrameIdOverrides.Should().HaveCount(1, "编辑即生效：修正不受校验结果影响");
            vm.CurrentCanIdConfig.GetMonitorCanId("InputMonitor", 0).Should().Be(0x5F0);
        }

        // ─────────── 校验结果 ListBox 数据源 + 重复帧高亮 ───────────

        [Fact]
        public async Task FrameCellEdit_DuplicateIds_MarksDuplicateCellsHighlighted()
        {
            // Arrange：InputMonitor 帧0 → 0x5F0 与接收回调帧0（默认 0x5F0）跨函数重复
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[0].Text = "0x5F0";

            // Assert：仅参与重复的 2 个单元格被标记高亮，其余全部未标记
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[0]
                .HasValidationIssue.Should().BeTrue("InputMonitor 帧0 参与重复分配 → 高亮");
            vm.CanIdPreviewRows.Single(r => r.FunctionName == HwaCanIdConfig.RxCalloutFuncName).FrameCells[0]
                .HasValidationIssue.Should().BeTrue("接收回调帧0 参与重复分配 → 高亮");
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[1]
                .HasValidationIssue.Should().BeFalse("未参与重复的帧不高亮");
        }

        [Fact]
        public async Task FrameCellEdit_AfterFixDuplicate_ResetsHighlightFlags()
        {
            // Arrange：制造重复 → 编辑即校验 → 高亮已标记
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            var inputRow = vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor");
            inputRow.FrameCells[0].Text = "0x5F0";
            inputRow.FrameCells[0].HasValidationIssue.Should().BeTrue("前置：重复帧已高亮");

            // Act：修复重复（改回计算值 0x5FF）→ 编辑即重新校验
            inputRow.FrameCells[0].Text = "0x5FF";

            // Assert：重复消失 → 高亮全部重置
            vm.IsCanIdValidationPassed.Should().BeTrue();
            vm.CanIdPreviewRows.SelectMany(r => r.FrameCells)
                .Should().OnlyContain(c => !c.HasValidationIssue, "校验通过后全部单元格重置为非高亮");
        }

        [Fact]
        public async Task FrameCellEdit_PopulatesIssuesCollection()
        {
            // Arrange：制造格式错误（Input 帧1 = "GG"）
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[1].Text = "GG";

            // Assert：时间戳行头 + 问题行（一条「格式/范围错误」问题）
            vm.CanIdValidationIssues.Should().HaveCount(2, "时间戳行头 + 一条问题行");
            vm.CanIdValidationIssues[0].Text.Should().StartWith("[", "行头为时间戳");
            vm.CanIdValidationIssues[0].IsPassed.Should().BeFalse("失败块时间戳行头着红");
            vm.CanIdValidationIssues[1].Text.Should().Contain("格式/范围错误").And.Contain("InputMonitor 帧01");
            vm.CanIdValidationIssues[1].IsPassed.Should().BeFalse("失败块报告行着红");

            // Act：修复后再次编辑 → 结果区按当前状态整体重建
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[1].Text = "0x5FE";
            vm.IsCanIdValidationPassed.Should().BeTrue();
            vm.CanIdValidationIssues.Should().HaveCount(2, "结果区随最近一次校验重建，不做历史追加");
            vm.CanIdValidationIssues[0].IsPassed.Should().BeTrue("通过块时间戳行头着绿");
            vm.CanIdValidationIssues[1].Text.Should().Contain("校验通过");
            vm.CanIdValidationIssues[1].IsPassed.Should().BeTrue("通过块报告行着绿");
        }

        [Fact]
        public async Task SaveCommand_FrameValidationFailed_StaysExecutable_GateMovedIntoExecuteSave()
        {
            // Arrange：Generate mock 返回固定代码；经私有 ExecuteGenerate 触发一次生成以填充 GeneratedCode
            _codeGenServiceMock.Setup(s => s.Generate(
                    It.IsAny<IReadOnlyList<EnumMemberModel>>(),
                    It.IsAny<IReadOnlyDictionary<string, DoutConfigModel>>(),
                    It.IsAny<IBusStrategy>(),
                    It.IsAny<string>(),
                    It.IsAny<HwaCanIdConfig>()))
                .Returns("// V1");
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            await InvokeGenerate(vm);

            // ① 尚无校验结果：CanIdValidationFailed=false，保存可用（不因未产生结果而拦截）
            vm.GeneratedCode.Should().Be("// V1", "已生成代码");
            vm.HasCanIdValidationResult.Should().BeFalse("未编辑帧单元格时无校验结果");
            vm.CanIdValidationFailed.Should().BeFalse("无校验结果不视为失败");
            vm.SaveCommand.CanExecute().Should().BeTrue("无校验结果也可保存");

            // ② 制造非法帧 → 编辑即联动校验失败 → CanIdValidationFailed=true，
            //    但保存按钮**不再置灰**：门控已移入 ExecuteSave 的保存前校验
            //   （执行落点与提示语由 ExecuteSave_FramesInvalid_AbortsWithoutDialog 覆盖）
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[1].Text = "GG";
            vm.IsCanIdValidationPassed.Should().BeFalse("编辑即触发校验，无需再点校验按钮");
            vm.CanIdValidationFailed.Should().BeTrue("已校验且存在非法帧");
            vm.SaveCommand.CanExecute().Should().BeTrue("保存按钮不按校验结果置灰，可见即可点并给出原因");

            // ③ 修复 → 编辑即联动校验通过 → 保存放行
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[1].Text = "0x5FE";
            vm.IsCanIdValidationPassed.Should().BeTrue();
            vm.CanIdValidationFailed.Should().BeFalse("校验通过后失败标记清除");
            vm.SaveCommand.CanExecute().Should().BeTrue("校验通过允许保存");
        }

        /// <summary>触发私有 ExecuteGenerateAsync（后台线程生成），等待其完成后使 GeneratedCode 非空
        ///（模拟"未点校验直接生成/保存"）。</summary>
        private static async Task InvokeGenerate(HwaCodeGenerationViewModel vm)
        {
            var method = typeof(HwaCodeGenerationViewModel).GetMethod("ExecuteGenerateAsync",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            await (Task)method.Invoke(vm, null)!;
        }

        [Fact]
        public async Task ExecuteSave_FramesInvalid_AbortsWithoutDialog()
        {
            // Arrange：Generate mock 返回固定代码；制造非法帧（编辑已联动校验失败）
            _codeGenServiceMock.Setup(s => s.Generate(
                    It.IsAny<IReadOnlyList<EnumMemberModel>>(),
                    It.IsAny<IReadOnlyDictionary<string, DoutConfigModel>>(),
                    It.IsAny<IBusStrategy>(),
                    It.IsAny<string>(),
                    It.IsAny<HwaCanIdConfig>()))
                .Returns("// V1");
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            await InvokeGenerate(vm);
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[1].Text = "GG";
            vm.CanIdValidationFailed.Should().BeTrue("前置：编辑即联动校验失败");

            // Act：触发保存（ExecuteSave 内部兜底再校验一次：非法 → 中止，不走到保存对话框）
            InvokeSave(vm);

            // Assert：兜底校验捕获非法帧并中止，状态给出提示
            vm.CanIdValidationFailed.Should().BeTrue("保存前兜底校验捕获非法帧");
            vm.StatusText.Should().Contain("已取消保存", "校验未通过不弹保存对话框");
        }

        /// <summary>带超时轮询等待条件成立（生成已后台化，异步回写完成前不断言；AGENTS 12.2 禁固定 Delay）。</summary>
        private static async Task WaitUntilAsync(Func<bool> condition, string because, int timeoutMs = 2000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (condition()) return;
                await Task.Delay(15);
            }
            condition().Should().BeTrue(because);
        }

        /// <summary>触发私有 ExecuteSave（参数内变量：非法帧分支中止于校验，不触达保存对话框）。</summary>
        private static void InvokeSave(HwaCodeGenerationViewModel vm)
        {
            typeof(HwaCodeGenerationViewModel).GetMethod("ExecuteSave",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, null);
        }

        [Fact]
        public async Task FrameCellEdit_PassValidation_AutoRegeneratesCode()
        {
            // Arrange：mock Generate 返回固定代码；修正一帧合法值（编辑即并入生效配置）
            _codeGenServiceMock.Setup(s => s.Generate(
                    It.IsAny<IReadOnlyList<EnumMemberModel>>(),
                    It.IsAny<IReadOnlyDictionary<string, DoutConfigModel>>(),
                    It.IsAny<IBusStrategy>(),
                    It.IsAny<string>(),
                    It.IsAny<HwaCanIdConfig>()))
                .Returns("// V1");
            // uiThreadVm: true —— 编辑触发的重生成走 DispatcherTimer 防抖，须在 UI 线程构造 VM 才能驱动 Tick
            var vm = await ParseMembersAsync(BuildMultiFrameMembers(), uiThreadVm: true);

            // Act：编辑帧单元格（校验通过 → 并入生效配置 → 防抖后自动重新生成）
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[2].Text = "0x5FA";

            // 生成已后台化（防抖 300ms + Task.Run + UI 回写）：等待回落空闲 + 代码写回后再断言
            //（AGENTS 12.2 带超时轮询，禁固定 Delay）
            await WaitUntilAsync(() => !vm.IsBusy && vm.GeneratedCode == "// V1", "编辑后自动重新生成代码");

            // Assert：校验通过、修正即时生效、代码按新配置自动重新生成一次
            vm.IsCanIdValidationPassed.Should().BeTrue("默认映射 + 单帧合法修正 → 联动校验通过");
            vm.CurrentCanIdConfig.GetMonitorCanId("InputMonitor", 2).Should().Be(0x5FA, "修正已并入生效配置");
            vm.GeneratedCode.Should().Be("// V1", "编辑后自动重新生成代码");
            vm.CanIdValidationText.Should().Contain("校验通过", "预览刷新不清空联动校验结果");
            _codeGenServiceMock.Verify(s => s.Generate(
                It.IsAny<IReadOnlyList<EnumMemberModel>>(),
                It.IsAny<IReadOnlyDictionary<string, DoutConfigModel>>(),
                It.IsAny<IBusStrategy>(),
                It.IsAny<string>(),
                It.IsAny<HwaCanIdConfig>()), Times.Once);
        }

        [Fact]
        public async Task FrameCellEdit_MultipleIssues_SeparatedByNewlineAfterSemicolon()
        {
            // Arrange：制造两类问题（格式错误 + 重复 ID）→ 报告应含分号+换行
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[1].Text = "GG";
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "AdcMonitor").FrameCells[0].Text = "0x5F0";

            // Assert：编辑即校验（结果写入面板 CanIdValidationText），分号后换行
            //（每条问题独立一行，面板结果区 TextBlock 分行显示）
            vm.IsCanIdValidationPassed.Should().BeFalse();
            vm.CanIdValidationText.Should().Contain("；\n", "问题之间以「分号+换行」分隔，供 TextBlock 分行显示");
        }

        // ─────────── 清空头文件：恢复配置链默认（JSON 嵌入式资源） ───────────

        [Fact]
        public async Task ClearFiles_AfterFrameEdit_RestoresConfigChainDefaults()
        {
            // Arrange：Provider 返回非默认配置（InputMonitorBaseId=0x600），模拟 OnNavigatedTo 加载配置链默认
            _canIdConfigProviderMock.Setup(p => p.LoadAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HwaCanIdConfigLoadResult
                {
                    Config = new HwaCanIdConfig { InputMonitorBaseId = 0x600 },
                    Source = HwaCanIdConfigSource.EmbeddedResource,
                    SourceDisplay = "内嵌资源（测试用）",
                });
            var vm = CreateVm();

            // Arrange：加载文件并解析——ExecuteParseAsync 内 Enter 激活 ActivationScope，
            // 使 OnNavigatedTo 的 IsActive 代际校验通过（直接调用无导航时 scope 未激活）
            await DispatcherHelper.InvokeAsync(() => vm.LoadFiles(new[] { _tempHeader }));
            Task? parseTask = null;
            await DispatcherHelper.InvokeAsync(() => { parseTask = InvokeParseAsync(vm); });
            await parseTask!.WaitAsync(TimeSpan.FromSeconds(10));

            // Act：OnNavigatedTo 加载配置链默认（0x600）
            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(null!));
            (await WaitUntilAsync(() => vm.CanIdConfigSourceDisplay == "内嵌资源（测试用）"))
                .Should().BeTrue("配置链默认应在 OnNavigatedTo 后加载");

            // Arrange：编辑一帧 → 修正即时并入生效配置（会话内有效）
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[0].Text = "0x5FA";
            vm.CurrentCanIdConfig.GetMonitorCanId("InputMonitor", 0).Should().Be(0x5FA, "前置：帧修正即时生效");

            // Act：清空头文件
            vm.ClearFilesCommand.Execute();

            // Assert：恢复配置链默认（0x600 基址），修正清空，来源恢复，校验结果清除
            vm.CurrentCanIdConfig.GetMonitorCanId("InputMonitor", 0).Should().Be(0x600, "清空后恢复 JSON 配置链默认基址");
            vm.CurrentCanIdConfig.FrameIdOverrides.Should().BeEmpty("清空头文件清除全部帧级修正");
            vm.CanIdConfigSourceDisplay.Should().Be("内嵌资源（测试用）", "来源展示恢复为配置链默认");
            vm.HasCanIdValidationResult.Should().BeFalse("清空头文件后校验结果一并清除");
        }

        /// <summary>轮询等待条件成立（带超时，避免固定 Task.Delay 假设时序）。</summary>
        private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) return false;
                await Task.Delay(20);
            }
            return true;
        }
    }
}
