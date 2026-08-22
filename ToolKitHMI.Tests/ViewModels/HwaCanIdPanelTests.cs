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
    /// 接收回调基址生效（TC-HWA-051）、非法输入守卫（TC-HWA-052）、
    /// 解析完成/清空后面板预览即时同步（回归：面板展开时预览不再滞留旧估算值）。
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
            vm.CanIdInputText.Should().Be("0x5FF");
            vm.CanIdOutputText.Should().Be("0x6FF");
            vm.CanIdAdcText.Should().Be("0x7FF");
            vm.CanIdRxText.Should().Be("0x5F0");
            vm.CanIdErrorText.Should().BeEmpty();
            vm.HasCanIdError.Should().BeFalse();
            vm.CanIdPreviewRows.Should().HaveCount(4);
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
            vm.CanIdInputText.Should().Be("0x5FF");
            vm.CanIdOutputText.Should().Be("0x6FF");
            vm.CanIdAdcText.Should().Be("0x7FF");
            vm.CanIdRxText.Should().Be("0x5F0");
        }

        // ────────────────────────── TC-HWA-051：接收回调基址生效 ──────────────────────────

        [Fact]
        public void ApplyCanIdOnly_AfterCanIdRxTextChanged_CurrentConfigUsesRxBase()
        {
            var vm = CreateVm();

            vm.CanIdRxText = "0x600";
            vm.ApplyCanIdOnlyCommand.Execute();

            vm.CurrentCanIdConfig.RxCalloutBaseId.Should().Be(0x600);
            vm.CurrentCanIdConfig.InputMonitorBaseId.Should().Be(0x5FF, "未修改的基址保持默认");
            vm.CurrentCanIdConfig.OutputMonitorBaseId.Should().Be(0x6FF);
            vm.CurrentCanIdConfig.AdcMonitorBaseId.Should().Be(0x7FF);
            vm.HasCanIdError.Should().BeFalse();
        }

        // ────────────────────────── TC-HWA-052：非法输入守卫 ──────────────────────────

        [Fact]
        public void CanIdRxText_InvalidHex_ShowsErrorAndDisablesApply()
        {
            var vm = CreateVm();

            vm.CanIdRxText = "GG";

            vm.HasCanIdError.Should().BeTrue();
            vm.CanIdErrorText.Should().Contain("接收回调基址格式无效");
            vm.ApplyCanIdOnlyCommand.CanExecute().Should().BeFalse("非法输入时 Apply 按钮禁用");
            vm.ApplyCanIdSaveCommand.CanExecute().Should().BeFalse();
            vm.CanIdPreviewRows.Should().HaveCount(1, "非法输入时预览替换为错误占位行");
            vm.CanIdPreviewRows[0].IsLastRow.Should().BeTrue("唯一行即最后一行，不渲染底部分隔线");
            vm.CanIdPreviewRows[0].FrameCells.Should().HaveCount(1)
                .And.Contain("接收回调基址格式无效（期望 0x000 – 0x7FF）", "错误占位行 FrameCells 为具体错误文本单元格");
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
            inputRow.DisplayName.Should().Be("InputMonitor（3 帧）", "标题行带帧数目统计");
            inputRow.FrameCells.Should().HaveCount(3);
            inputRow.FrameCells.Should().Contain("帧02=0x5FD", "定宽单元格格式（两位零填充），解析完成即刷新");
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "OutputMonitor")
                .FrameCells.Should().Contain("帧01=0x6FE");
            vm.CanIdPreviewRows.Single(r => r.FunctionName == HwaCanIdConfig.RxCalloutFuncName)
                .FrameCells.Should().Contain("帧01=0x5F1", "100 Output 成员 → 2 接收帧");
            vm.CanIdPreviewRows.Count(r => r.IsLastRow).Should().Be(1, "仅最后一行（接收回调）无底部分隔线");
            vm.CanIdPreviewRows.Last().IsLastRow.Should().BeTrue();
        }

        [Fact]
        public async Task ClearFilesCommand_AfterParse_CanIdPreviewFallsBackToSingleFrame()
        {
            var vm = await ParseMembersAsync(BuildMultiFrameMembers());
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor")
                .FrameCells.Should().Contain("帧02=0x5FD", "前置：解析后多帧预览");

            // Act：清空文件（命令在生产中由 UI 按钮触发，镜像其线程模型：
            // ClearItemsBatch 仅在集合访问线程同步执行，非该线程时异步调度后返回）
            await DispatcherHelper.InvokeAsync(() => vm.ClearFilesCommand.Execute());

            // Assert：成员清空 → 预览回落单帧默认
            vm.EnumMembers.Should().BeEmpty();
            vm.CanIdPreviewRows.Single(r => r.FunctionName == "InputMonitor")
                .FrameCells.Should().Equal(new[] { "帧00=0x5FF" }, "清空后帧数估算回落 1 帧");
            vm.CanIdPreviewRows.Single(r => r.FunctionName == HwaCanIdConfig.RxCalloutFuncName)
                .FrameCells.Should().Equal(new[] { "帧00=0x5F0" });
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
            adcRow.FrameCells[8].Should().Be("帧08=0x7F7");

            vm.IsCanFd = true;   // 总线切换 → 预览联动刷新（集合重建，重新取行）

            adcRow = vm.CanIdPreviewRows.Single(r => r.FunctionName == "AdcMonitor");
            adcRow.FrameCount.Should().Be(2, "CANFD 66 槽 → 2 帧，与生成器一致");
            adcRow.FrameCells.Should().Equal(new[] { "帧00=0x7FF", "帧01=0x7FE" },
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
            inputRow.FrameCells.Should().Contain("帧07=0x5F8", "前 8 帧照常显示");
            inputRow.FrameCells.Should().Contain("帧09=0x5F6", "第 9、10 帧不再被截断（修复前 maxPerFunc=8 丢弃）");
        }
    }
}
