using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Allinone.Services;
using Allinone.Services.Excel;
using Allinone.Services.Excel.Common;
using Allinone.Tests.TestInfrastructure;
using Allinone.ViewModels;
using Xunit;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Tests.ViewModels
{
    /// <summary>
    /// EprmSignalMappingViewModel 解析竞态回归测试（P0-8 修复）。
    /// 核心场景：快速重触发解析（旧解析被新解析取代）时——
    /// 1. 旧解析的迟到结果必须被代际身份校验丢弃（不得覆盖新解析）；
    /// 2. 旧解析的取消不得污染新解析的 StatusText；
    /// 3. 新解析结果正确应用且 IsBusy 正确复位。
    /// </summary>
    [Collection("WpfDispatcher")]
    public class EprmSignalMappingViewModelTests : IDisposable
    {
        private readonly Mock<IE2SignalPipelineService> _pipelineMock = new(MockBehavior.Strict);
        private readonly Mock<IExcelService> _excelServiceMock = new(MockBehavior.Loose);
        private readonly Mock<ICddE2CodeGeneratorService> _cddMock = new(MockBehavior.Loose);
        private readonly Mock<ILogService> _logMock = new(MockBehavior.Loose);
        private readonly string _tempFile;
        private readonly string _tempFile2;

        public EprmSignalMappingViewModelTests()
        {
            _tempFile = Path.Combine(Path.GetTempPath(), $"tkhmi_parse_{Guid.NewGuid():N}.xlsx");
            File.WriteAllBytes(_tempFile, new byte[16]);
            _tempFile2 = Path.Combine(Path.GetTempPath(), $"tkhmi_parse_{Guid.NewGuid():N}.xlsx");
            File.WriteAllBytes(_tempFile2, new byte[16]);
        }

        public void Dispose()
        {
            try { File.Delete(_tempFile); } catch { }
            try { File.Delete(_tempFile2); } catch { }
        }

        private EprmSignalMappingViewModel CreateViewModel() =>
            new(_pipelineMock.Object, _excelServiceMock.Object, _cddMock.Object, _logMock.Object);

        /// <summary>反射启动私有 AsyncFilterEprmSignalsCore 并返回其 Task（不等待完成）。</summary>
        private static Task InvokeParseCoreAsync(EprmSignalMappingViewModel vm)
        {
            var method = typeof(EprmSignalMappingViewModel).GetMethod("AsyncFilterEprmSignalsCore",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            return (Task)method.Invoke(vm, null)!;
        }

        [Fact]
        public async Task Parse_RapidRestart_OldResultDoesNotOverwriteNewResult()
        {
            // 两个解析各自挂起在 AsyncProcess（门闩），模拟大文件解析期间用户快速重触发
            var gateA = new TaskCompletionSource<E2PipelineResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var gateB = new TaskCompletionSource<E2PipelineResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var callCount = 0;
            _pipelineMock
                .Setup(p => p.AsyncProcess(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .Returns(() => ++callCount == 1 ? gateA.Task : gateB.Task);

            // 在 UI 线程创建 VM（CollectionViewSource.GetDefaultView 绑定 UI 线程）+ 设置文件路径
            EprmSignalMappingViewModel? vm = null;
            await DispatcherHelper.InvokeAsync(() =>
            {
                vm = CreateViewModel();
                vm.FilePath = _tempFile;
            });

            // 在 UI 线程启动两个解析（AsyncFilterEprmSignalsCore 的 await 续体捕获 DispatcherSynchronizationContext，
            // 回到 UI 线程修改 SignalRecords，符合 CollectionView 线程亲和性）
            Task? parseA = null;
            Task? parseB = null;
            await DispatcherHelper.InvokeAsync(() =>
            {
                parseA = InvokeParseCoreAsync(vm!);
                parseB = InvokeParseCoreAsync(vm!);
            });

            // 放行 A 的迟到结果：必须被代际身份校验丢弃
            gateA.SetResult(new E2PipelineResult
            {
                SignalRecords = { new SignalRecord { InterfaceName = "STALE_A" } }
            });
            await parseA!.WaitAsync(TimeSpan.FromSeconds(5));

            vm!.SignalRecords.Should().BeEmpty("旧解析的迟到结果必须被丢弃");
            vm.StatusText.Should().NotBe("Parse cancelled", "旧解析的取消不得污染新解析状态");
            vm.IsBusy.Should().BeTrue("新解析 B 仍在进行中");

            // 放行 B 的新结果：正确应用
            gateB.SetResult(new E2PipelineResult
            {
                SignalRecords = { new SignalRecord { InterfaceName = "FRESH_B" } },
                TotalRecordCount = 1
            });
            await parseB!.WaitAsync(TimeSpan.FromSeconds(5));

            vm!.SignalRecords.Select(r => r.InterfaceName).Should().Contain("FRESH_B");
            vm.SignalRecords.Select(r => r.InterfaceName).Should().NotContain("STALE_A");
            vm.StatusText.Should().Contain("Parse complete");
            vm.IsBusy.Should().BeFalse();
        }

        [Fact]
        public async Task Parse_WhenCurrentParseCancelledByDestroy_DoesNotThrow()
        {
            var gate = new TaskCompletionSource<E2PipelineResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pipelineMock
                .Setup(p => p.AsyncProcess(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .Returns(gate.Task);

            // 在 UI 线程创建 VM + 设置文件路径
            EprmSignalMappingViewModel? vm = null;
            await DispatcherHelper.InvokeAsync(() =>
            {
                vm = CreateViewModel();
                vm.FilePath = _tempFile;
            });

            var parse = InvokeParseCoreAsync(vm!);
            await Task.Delay(50);

            // Destroy 取消当前解析（模拟导航离开）
            await DispatcherHelper.InvokeAsync(() => vm!.Destroy());
            gate.SetResult(new E2PipelineResult());
            await parse.WaitAsync(TimeSpan.FromSeconds(5));
        }

        // ═══════════════════════════════════════════════════════════
        //  P1-8：管道结果失效语义（输入文件变更 → 旧结果失效）
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task FilePathChange_InvalidatesPipelineResult_ExportDisabled()
        {
            // 解析成功 → 可导出
            _pipelineMock
                .Setup(p => p.AsyncProcess(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new E2PipelineResult
                {
                    SignalRecords = { new SignalRecord { InterfaceName = "SIG_A" } },
                    TotalRecordCount = 1
                });

            EprmSignalMappingViewModel? vm = null;
            await DispatcherHelper.InvokeAsync(() =>
            {
                vm = CreateViewModel();
                vm.FilePath = _tempFile;
            });

            // 在 UI 线程启动解析（await 续体回 UI 线程修改 SignalRecords，符合 CollectionView 线程亲和性）
            Task? parse = null;
            await DispatcherHelper.InvokeAsync(() => { parse = InvokeParseCoreAsync(vm!); });
            await parse!.WaitAsync(TimeSpan.FromSeconds(5));
            vm!.IsExportEnabled.Should().BeTrue("解析成功后应可导出");
            vm.SignalRecords.Should().HaveCount(1);

            // 输入文件变更 → 旧管道结果必须失效（不得导出旧文件数据）
            await DispatcherHelper.InvokeAsync(() => vm.FilePath = _tempFile2);

            vm.IsExportEnabled.Should().BeFalse("输入文件变更后旧管道结果失效，导出必须禁用");
        }

        [Fact]
        public async Task FilePathChange_ThenReParse_RestoresExport()
        {
            _pipelineMock
                .Setup(p => p.AsyncProcess(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new E2PipelineResult
                {
                    SignalRecords = { new SignalRecord { InterfaceName = "SIG_B" } },
                    TotalRecordCount = 1
                });

            EprmSignalMappingViewModel? vm = null;
            await DispatcherHelper.InvokeAsync(() =>
            {
                vm = CreateViewModel();
                vm.FilePath = _tempFile;
            });

            // 在 UI 线程启动解析（await 续体回 UI 线程修改 SignalRecords）
            Task? parse = null;
            await DispatcherHelper.InvokeAsync(() => { parse = InvokeParseCoreAsync(vm!); });
            await parse!.WaitAsync(TimeSpan.FromSeconds(5));
            vm!.IsExportEnabled.Should().BeTrue();

            // 换为另一个存在的文件（旧管道结果失效）
            await DispatcherHelper.InvokeAsync(() => vm.FilePath = _tempFile2);
            vm.IsExportEnabled.Should().BeFalse();

            // 重新解析（UI 线程启动）→ 恢复导出能力
            await DispatcherHelper.InvokeAsync(() => { parse = InvokeParseCoreAsync(vm!); });
            await parse!.WaitAsync(TimeSpan.FromSeconds(5));
            vm.IsExportEnabled.Should().BeTrue("重新解析后应恢复导出能力");
            vm.SignalRecords.Select(r => r.InterfaceName).Should().Contain("SIG_B");
        }

        // ═══════════════════════════════════════════════════════════
        //  P2-15：SaveCCodeCommand 使能刷新 + 批量填充
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task SaveCCodeCommand_CanExecute_FollowsGeneratedBytes()
        {
            // P2-15：谓词改读 IsSaveCCodeEnabled（属性通知）——生成 C 代码后按钮必须可执行
            _cddMock.Setup(c => c.AsyncGenerateBytes(It.IsAny<string>()))
                .ReturnsAsync(new CddE2CodeGenBytes { Success = true, Content = new byte[] { 0x01, 0x02 } });

            EprmSignalMappingViewModel? vm = null;
            await DispatcherHelper.InvokeAsync(() =>
            {
                vm = CreateViewModel();
                vm.CddE2ExcelPath = _tempFile;
            });

            vm!.SaveCCodeCommand.CanExecute().Should().BeFalse("未生成代码时不可保存");

            // 触发生成（反射调 AsyncGenerateCCode 包装器）
            var genMethod = typeof(EprmSignalMappingViewModel).GetMethod("AsyncGenerateCCode",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            await DispatcherHelper.InvokeAsync(() => genMethod.Invoke(vm, null));

            // IsSaveCCodeEnabled 变更通知 → 命令 CanExecute 自动刷新
            vm.SaveCCodeCommand.CanExecute().Should().BeTrue("生成代码后保存命令必须可执行（P2-15）");
        }

        [Fact]
        public async Task SignalRecords_BatchFill_CountsCorrect()
        {
            // P2-15：批量 AddRange 填充后 RecordCountText 正确（单次重算）
            _pipelineMock
                .Setup(p => p.AsyncProcess(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new E2PipelineResult
                {
                    SignalRecords =
                    {
                        new SignalRecord { IsPaired = true, GroupName = "G1", Category = SignalCategory.CddE2 },
                        new SignalRecord { IsPaired = false, Category = SignalCategory.CddE2 },
                        new SignalRecord { IsPaired = false, Category = SignalCategory.CddIo }
                    },
                    TotalRecordCount = 3
                });

            EprmSignalMappingViewModel? vm = null;
            await DispatcherHelper.InvokeAsync(() =>
            {
                vm = CreateViewModel();
                vm.FilePath = _tempFile;
            });

            Task? parse = null;
            await DispatcherHelper.InvokeAsync(() => { parse = InvokeParseCoreAsync(vm!); });
            await parse!.WaitAsync(TimeSpan.FromSeconds(5));

            vm!.SignalRecords.Should().HaveCount(3);
            vm.RecordCountText.Should().Contain("1 paired");
            vm.RecordCountText.Should().Contain("1 cfg");
            vm.RecordCountText.Should().Contain("1 io");
        }
    }
}
