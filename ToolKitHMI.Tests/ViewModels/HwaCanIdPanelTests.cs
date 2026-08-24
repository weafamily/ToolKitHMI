using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using ToolKitHMI.Models;
using ToolKitHMI.Services;
using ToolKitHMI.Services.HwaIoGen;
using ToolKitHMI.Tests.TestInfrastructure;
using ToolKitHMI.ViewModels;
using Xunit;

namespace ToolKitHMI.Tests.ViewModels
{
    /// <summary>
    /// HwaCodeGenerationViewModel 右侧 CAN ID 配置面板测试。
    /// 覆盖：面板初始状态（TC-HWA-036）、展开刷新（TC-HWA-037）、重置默认（TC-HWA-046）、
    /// 配置级基址生效与 Apply 保持（TC-HWA-051）、配置携带帧修正 → 预览保留修正并按新基址重算、
    /// 解析完成/清空后面板预览即时同步（回归：面板展开时预览不再滞留旧估算值）、
    /// 帧ID校验（格式/范围错误、跨函数重复分配、通过报告、编辑清除过期结果）。
    /// 基址输入与帧方向 RadioButton 已移除：基址仅经配置链（JSON/默认值）确定，非法输入守卫仅存在于帧单元格层。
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

        private HwaCodeGenerationViewModel CreateVm() =>
            new(_logMock.Object, _codeGenServiceMock.Object, _canIdConfigProviderMock.Object);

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

        private async Task<HwaCodeGenerationViewModel> ParseMembersAsync(List<EnumMemberModel> members)
        {
            _codeGenServiceMock.Setup(s => s.ParseAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HwaParseResult
                {
                    Members = members,
                    DoutConfigByName = new Dictionary<string, DoutConfigModel>(),
                    ParsedFileCount = 1,
                    Errors = new List<string>(),
                });

            var vm = CreateVm();
            vm.IsCanIdPanelVisible = true;
            await DispatcherHelper.InvokeAsync(() => vm.LoadFiles(new[] { _tempHeader }));
            Task? parseTask = null;
            await DispatcherHelper.InvokeAsync(() => { parseTask = InvokeParseAsync(vm); });
            await parseTask!.WaitAsync(TimeSpan.FromSeconds(10));
            return vm;
        }

        // ────────────────────────── TC-HWA-036：初始状态 ──────────────────────────

        [Fact]
        public void Constructor_CanIdPanel_InitialState_MatchesDefaults()
        {
            var vm = CreateVm();

            vm.IsCanIdPanelVisible.Should().BeFalse();
            vm.CanIdErrorText.Should().BeEmpty();
            vm.HasCanIdError.Should().BeFalse();
            vm.CanIdValidationText.Should().BeEmpty("构造后尚未校验");
            vm.HasCanIdValidationResult.Should().BeFalse();
            vm.IsCanIdValidationPassed.Should().BeFalse();
            vm.CanIdPreviewRows.Should().HaveCount(4);
            vm.CanIdPreviewRows[0].FrameCells[0].Text.Should().Be("0x5FF", "InputMonitor 帧0 按默认配置基址计算");
            vm.CanIdPreviewRows[1].FrameCells[0].Text.Should().Be("0x6FF");
            vm.CanIdPreviewRows[2].FrameCells[0].Text.Should().Be("0x7FF");
            vm.CanIdPreviewRows[3].FrameCells[0].Text.Should().Be("0x5F0", "接收回调帧0 = RxCallout 基址");
        }

        // ────────────────────────── TC-HWA-037：面板展开刷新 ──────────────────────────

        [Fact]
        public void IsCanIdPanelVisible_SetTrue_RefreshesPreview4Rows()
        {
            var vm = CreateVm();

            vm.IsCanIdPanelVisible = true;

            vm.IsCanIdPanelVisible.Should().BeTrue();
            vm.CanIdPreviewRows.Should().HaveCount(4);
            vm.CanIdPreviewRows.Select(r => r.FunctionName).Should().Equal(
                "InputMonitor",
                "OutputMonitor",
                "AdcMonitor",
                HwaCanIdConfig.RxCalloutFuncName);
        }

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

        // ────────────────────────── TC-HWA-051：配置级基址生效与 Apply 保持 ──────────────────────────

        [Fact]
        public void ApplyCanIdOnly_AfterConfigRxBaseChange_KeepsConfigBaseWithoutError()
        {
            var vm = CreateVm();

            // 基址变更仅经配置链（基址输入已移除）：应用 RxCallout 基址 0x600 的配置后再仅本次生效
            vm.ApplyCanIdConfig(new HwaCanIdConfig { RxCalloutBaseId = 0x600 });
            vm.ApplyCanIdOnlyCommand.Execute();

            vm.CurrentCanIdConfig.RxCalloutBaseId.Should().Be(0x600, "Apply 保持配置级基址");
            vm.CurrentCanIdConfig.InputMonitorBaseId.Should().Be(0x5FF, "未修改的基址保持默认");
            vm.CurrentCanIdConfig.OutputMonitorBaseId.Should().Be(0x6FF);
            vm.CurrentCanIdConfig.AdcMonitorBaseId.Should().Be(0x7FF);
            vm.HasCanIdError.Should().BeFalse();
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

        // ─────────── 帧映射手动修正：单元格编辑 → 仅本次生效按修正值生成 ───────────

        [Fact]
        public async Task ApplyCanIdOnly_AfterManualFrameEdit_CurrentConfigUsesCorrectedId()
        {
            // Arrange：Input 3 帧（帧2 计算值 0x5FD）
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            var inputRow = vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor");

            // Act：手动修正帧 2 → 0x5FA → 仅本次生效
            inputRow.FrameCells[2].Text = "0x5FA";
            vm.ApplyCanIdOnlyCommand.Execute();

            // Assert：生效配置按修正值返回帧 ID，其余帧保持计算值
            vm.HasCanIdError.Should().BeFalse();
            vm.CurrentCanIdConfig.GetMonitorCanId("InputMonitor", 2).Should().Be(0x5FA, "修正帧按手动值");
            vm.CurrentCanIdConfig.GetMonitorCanId("InputMonitor", 0).Should().Be(0x5FF, "未修正帧保持计算值");
            vm.CurrentCanIdConfig.GetMonitorCanId("InputMonitor", 1).Should().Be(0x5FE);
            vm.CurrentCanIdConfig.FrameIdOverrides.Should().ContainKey(
                HwaCanIdConfig.BuildFrameOverrideKey("InputMonitor", 2), "修正值进入覆盖表");
        }

        [Fact]
        public async Task FrameCell_EditToInvalidText_SetsErrorThenFixRestoresApply()
        {
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            var cell = vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[2];

            // Act 1：输入非法文本
            cell.Text = "GG";

            // Assert 1：错误置位 + Apply 禁用（CanIdErrorText 观察）
            vm.HasCanIdError.Should().BeTrue();
            vm.CanIdErrorText.Should().Contain("InputMonitor 帧02");
            vm.ApplyCanIdOnlyCommand.CanExecute().Should().BeFalse("单元格非法时 Apply 禁用");

            // Act 2：改回合法值
            cell.Text = "0x5FA";

            // Assert 2：错误清除 + Apply 恢复
            vm.HasCanIdError.Should().BeFalse();
            vm.ApplyCanIdOnlyCommand.CanExecute().Should().BeTrue();
            cell.IsManual.Should().BeTrue("0x5FA ≠ 计算值 0x5FD → 手动修正态");
        }

        [Fact]
        public async Task FrameCell_EditBackToComputed_RemovesOverride()
        {
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            var cell = vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[2];

            cell.Text = "0x5FA";   // 修正
            vm.ApplyCanIdOnlyCommand.Execute();
            vm.CurrentCanIdConfig.FrameIdOverrides.Should().HaveCount(1, "前置：修正已应用");

            // Act：改回计算值
            cell.Text = "0x5FD";
            vm.ApplyCanIdOnlyCommand.Execute();

            // Assert：覆盖移除，配置按计算值
            cell.IsManual.Should().BeFalse("改回计算值 → 非手动修正态");
            vm.CurrentCanIdConfig.FrameIdOverrides.Should().BeEmpty("改回计算值 → 覆盖移除");
            vm.CurrentCanIdConfig.GetMonitorCanId("InputMonitor", 2).Should().Be(0x5FD);
        }

        [Fact]
        public async Task ApplyCanIdConfig_WithNewBaseAndOverrides_KeepsOverridesAndRecomputesOthers()
        {
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());

            // Act：应用携带帧修正的新配置（InputMonitor 基址 0x600 + 帧2 修正 0x5FA）
            vm.ApplyCanIdConfig(new HwaCanIdConfig { InputMonitorBaseId = 0x600 }
                .WithFrameIdOverrides(new Dictionary<string, int>
                {
                    [HwaCanIdConfig.BuildFrameOverrideKey("InputMonitor", 2)] = 0x5FA,
                }));
            var rebuiltRow = vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor");

            // Assert：未修正帧按新基址重算，修正帧保留手动值
            rebuiltRow.FrameCells[0].Text.Should().Be("0x600", "未修正帧按新基址 0x600 重算");
            rebuiltRow.FrameCells[1].Text.Should().Be("0x5FF");
            rebuiltRow.FrameCells[2].Text.Should().Be("0x5FA", "修正值为绝对 ID，基址变更后保留");
            rebuiltRow.FrameCells[2].IsManual.Should().BeTrue();

            // 生效配置：修正帧按修正值，未修正帧按新基址
            vm.CurrentCanIdConfig.GetMonitorCanId("InputMonitor", 2).Should().Be(0x5FA);
            vm.CurrentCanIdConfig.GetMonitorCanId("InputMonitor", 0).Should().Be(0x600);
        }

        // ─────────── 回归：Apply 后预览刷新不得清除手动修正态（计算配置须剥离已生效修正） ───────────

        [Fact]
        public async Task RefreshCanIdPreview_AfterApply_KeepsManualCellState()
        {
            // Arrange：Input 3 帧（帧2 计算值 0x5FD），修正帧 2 → 0x5FA 并应用
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[2].Text = "0x5FA";
            vm.ApplyCanIdOnlyCommand.Execute();
            vm.CurrentCanIdConfig.FrameIdOverrides.Should().HaveCount(1, "前置：修正已应用");

            // Act：重开面板触发 RefreshCanIdPreview（计算配置剥离已生效修正后重建单元格）
            vm.IsCanIdPanelVisible = false;
            vm.IsCanIdPanelVisible = true;

            // Assert：修正态保留——若计算配置未剥离已生效修正，
            // CreateFrameCell 会误判冗余（stored == computed）并清除修正存储
            var cell = vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[2];
            cell.Text.Should().Be("0x5FA");
            cell.IsManual.Should().BeTrue("计算值 0x5FD ≠ 修正值 0x5FA → 手动修正态");
            vm.CurrentCanIdConfig.GetMonitorCanId("InputMonitor", 2).Should().Be(0x5FA, "生效配置不受预览刷新影响");
        }

        [Fact]
        public async Task ResetCanIdConfigToDefault_ClearsManualOverrides()
        {
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            var inputRow = vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor");
            inputRow.FrameCells[2].Text = "0x5FA";
            vm.ApplyCanIdOnlyCommand.Execute();
            vm.CurrentCanIdConfig.FrameIdOverrides.Should().HaveCount(1, "前置：修正已应用");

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
        public async Task ApplyCanIdOnly_AfterRxFrameEdit_CurrentConfigUsesCorrectedRxId()
        {
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            var rxRow = vm.CanIdPreviewRows.Single(r => r.FunctionName == HwaCanIdConfig.RxCalloutFuncName);

            rxRow.FrameCells[1].Text = "0x6AB";   // 接收回调帧 1 手动修正
            vm.ApplyCanIdOnlyCommand.Execute();

            vm.HasCanIdError.Should().BeFalse();
            vm.CurrentCanIdConfig.GetRxCalloutPduId(1).Should().Be(0x6AB, "接收回调修正帧按手动值");
            vm.CurrentCanIdConfig.GetRxCalloutPduId(0).Should().Be(0x5F0, "未修正帧保持基址计算值");
        }

        // ────────────────────────── 帧ID校验（ValidateFrameIdsCommand） ──────────────────────────

        [Fact]
        public async Task ValidateFrameIdsCommand_DefaultMappings_ReportsPass()
        {
            // Arrange：130 Input + 100 Output → Input 3 / Output 2 / Adc 1 / Rx 2 帧，默认无重复
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());

            // Act
            vm.ValidateFrameIdsCommand.Execute();

            // Assert
            vm.IsCanIdValidationPassed.Should().BeTrue();
            vm.HasCanIdValidationResult.Should().BeTrue();
            vm.CanIdValidationText.Should().Contain("校验通过").And.Contain("8 帧",
                "3+2+1+2 帧全部参与校验（帧数口径与生成器一致）");
            vm.StatusText.Should().Contain("校验通过");
        }

        [Fact]
        public async Task ValidateFrameIdsCommand_InvalidFormatCell_ReportsFormatError()
        {
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[1].Text = "GG";

            vm.ValidateFrameIdsCommand.Execute();

            vm.IsCanIdValidationPassed.Should().BeFalse();
            vm.CanIdValidationText.Should().Contain("格式/范围错误").And.Contain("InputMonitor 帧01")
                .And.Contain("0x000 – 0x7FF");
        }

        [Fact]
        public async Task ValidateFrameIdsCommand_OutOfRangeCell_ReportsRangeError()
        {
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            // 0x800 可解析为十六进制但超出 11-bit 上限 0x7FF → 按格式/范围错误报告
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "AdcMonitor").FrameCells[0].Text = "0x800";

            vm.ValidateFrameIdsCommand.Execute();

            vm.IsCanIdValidationPassed.Should().BeFalse();
            vm.CanIdValidationText.Should().Contain("格式/范围错误").And.Contain("AdcMonitor 帧00");
        }

        [Fact]
        public async Task ValidateFrameIdsCommand_DuplicateIds_ReportsDuplicateAcrossFunctions()
        {
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            // InputMonitor 帧0 修正为 0x5F0 → 与接收回调帧0（默认基址 0x5F0）跨函数重复分配
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[0].Text = "0x5F0";

            vm.ValidateFrameIdsCommand.Execute();

            vm.IsCanIdValidationPassed.Should().BeFalse();
            vm.CanIdValidationText.Should().Contain("重复 ID 0x5F0")
                .And.Contain("InputMonitor 帧00")
                .And.Contain($"{HwaCanIdConfig.RxCalloutFuncName} 帧00");
        }

        [Fact]
        public async Task ValidateFrameIdsCommand_AfterCellEdit_ClearsStaleValidationResult()
        {
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            vm.ValidateFrameIdsCommand.Execute();
            vm.HasCanIdValidationResult.Should().BeTrue("前置：校验结果已显示");

            // Act：编辑任一单元格（合法值）→ 上次校验结果失效
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor").FrameCells[0].Text = "0x5FA";

            // Assert
            vm.CanIdValidationText.Should().BeEmpty("编辑即失效，防止过期「通过」误导");
            vm.HasCanIdValidationResult.Should().BeFalse();
        }
    }
}
