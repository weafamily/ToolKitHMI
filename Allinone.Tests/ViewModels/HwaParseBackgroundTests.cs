using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Allinone.Models;
using Allinone.Models.Hwa;
using Allinone.Services;
using Allinone.Services.HwaIoGen;
using Allinone.Tests.TestInfrastructure;
using Allinone.ViewModels;
using Xunit;
using Allinone.Services.Logging.Abstractions;
using Allinone.Globals;

namespace Allinone.Tests.ViewModels
{
    /// <summary>
    /// HWA 代码页解析委托测试（P1-18 重构后）。
    /// 验证：ViewModel 正确委托 IHwaCodeGenService.ParseAsync 解析文件，
    /// 并将返回的 HwaParseResult.Members 填充到 ObservableCollection；
    /// HasEnums/状态文本随结果正确更新。
    /// </summary>
    [Collection("WpfDispatcher")]
    public class HwaParseBackgroundTests : IDisposable
    {
        private readonly Mock<ILogService> _logMock = new(MockBehavior.Loose);
        private readonly Mock<IHwaCodeGenService> _codeGenServiceMock = new(MockBehavior.Loose);
        private readonly Mock<IHwaCanIdConfigProvider> _canIdConfigProviderMock = new(MockBehavior.Loose);
        private readonly string _tempDir;
        private readonly string _tempHeader;

        public HwaParseBackgroundTests()
        {
            _canIdConfigProviderMock
                .Setup(p => p.LoadAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HwaCanIdConfigLoadResult
                {
                    Config = HwaCanIdConfig.Default,
                    Source = HwaCanIdConfigSource.FallbackHardcode,
                    SourceDisplay = "硬编码兜底（测试用）",
                });
            _tempDir = Path.Combine(Path.GetTempPath(), "HwaParse_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _tempHeader = Path.Combine(_tempDir, "hwa_inputs_cfg.h");
            File.WriteAllText(_tempHeader, "typedef enum { MEM_A, MEM_B } INPUTS_ENUM;");
        }

        public void Dispose()
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }

        private static Task InvokeParseAsync(HwaCodeGenerationViewModel vm)
        {
            var method = typeof(HwaCodeGenerationViewModel).GetMethod("ExecuteParseAsync",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            return (Task)method.Invoke(vm, null)!;
        }

        [Fact]
        public async Task ExecuteParseAsync_DelegatesToService_AndFillsMembers()
        {
            var expectedMembers = new List<EnumMemberModel>
            {
                new() { MemberName = "MEM_A", GlobalIndex = 0, Category = MemberCategory.Input },
                new() { MemberName = "MEM_B", GlobalIndex = 1, Category = MemberCategory.Input }
            };

            IReadOnlyList<string>? capturedHeaderFiles = null;
            IReadOnlyList<string>? capturedCFiles = null;

            _codeGenServiceMock.Setup(s => s.ParseAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<bool>()))
                .Callback<IReadOnlyList<string>, IReadOnlyList<string>, CancellationToken, bool, bool>(
                    (h, c, _, _, _) => { capturedHeaderFiles = h; capturedCFiles = c; })
                .ReturnsAsync(new HwaParseResult
                {
                    Members = expectedMembers,
                    DoutConfigByName = new Dictionary<string, DoutConfigModel>(),
                    ParsedFileCount = 1,
                    Errors = new List<string>(),
                });

            var vm = new HwaCodeGenerationViewModel(_logMock.Object, _codeGenServiceMock.Object, _canIdConfigProviderMock.Object);
            await DispatcherHelper.InvokeAsync(() => vm.LoadFiles(new[] { _tempHeader }));

            // 在 UI 线程启动解析
            Task? parseTask = null;
            await DispatcherHelper.InvokeAsync(() => { parseTask = InvokeParseAsync(vm); });
            await parseTask!.WaitAsync(TimeSpan.FromSeconds(10));

            // 验证：VM 将文件路径正确传递给服务
            capturedHeaderFiles.Should().ContainSingle().Which.Should().Be(_tempHeader);
            capturedCFiles.Should().BeEmpty("未加载 .c 文件");

            // 验证：结果成员填充到 ObservableCollection
            vm.EnumMembers.Should().HaveCount(2);
            vm.HasEnums.Should().BeTrue();
            vm.IsBusy.Should().BeFalse("解析完成后 IsBusy 应回到 false");
        }

        [Fact]
        public async Task ExecuteParseAsync_EmptyResult_SetsStatusAndNoEnums()
        {
            _codeGenServiceMock.Setup(s => s.ParseAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<bool>()))
                .ReturnsAsync(new HwaParseResult
                {
                    Members = new List<EnumMemberModel>(),
                    DoutConfigByName = new Dictionary<string, DoutConfigModel>(),
                    ParsedFileCount = 0,
                    Errors = new List<string>(),
                });

            var vm = new HwaCodeGenerationViewModel(_logMock.Object, _codeGenServiceMock.Object, _canIdConfigProviderMock.Object);
            await DispatcherHelper.InvokeAsync(() => vm.LoadFiles(new[] { _tempHeader }));

            Task? parseTask = null;
            await DispatcherHelper.InvokeAsync(() => { parseTask = InvokeParseAsync(vm); });
            await parseTask!.WaitAsync(TimeSpan.FromSeconds(10));

            vm.EnumMembers.Should().BeEmpty();
            vm.HasEnums.Should().BeFalse();
            vm.IsBusy.Should().BeFalse();
        }

        [Fact]
        public async Task LoadFiles_SecondDrag_AppendsToExisting_NotReplaces()
        {
            // 第二个临时 .h 文件
            var tempHeader2 = Path.Combine(_tempDir, "hwa_outputs_cfg.h");
            File.WriteAllText(tempHeader2, "typedef enum { OUT_A } OUTPUTS_ENUM;");

            IReadOnlyList<string>? capturedHeaders = null;
            _codeGenServiceMock.Setup(s => s.ParseAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<bool>()))
                .Callback<IReadOnlyList<string>, IReadOnlyList<string>, CancellationToken, bool, bool>(
                    (h, _, _, _, _) => capturedHeaders = h)
                .ReturnsAsync(new HwaParseResult());

            var vm = new HwaCodeGenerationViewModel(_logMock.Object, _codeGenServiceMock.Object, _canIdConfigProviderMock.Object);

            // 第一次拖拽：加载 file1
            await DispatcherHelper.InvokeAsync(() => vm.LoadFiles(new[] { _tempHeader }));
            vm.StatusText.Should().Contain("累计 1 个文件", "首次加载 1 个文件");

            // 第二次拖拽：加载 file2（应追加，不替换）
            await DispatcherHelper.InvokeAsync(() => vm.LoadFiles(new[] { tempHeader2 }));
            vm.StatusText.Should().Contain("累计 2 个文件", "第二次拖拽应追加而非替换");

            // 解析时 Service 应收到 2 个文件
            Task? parseTask = null;
            await DispatcherHelper.InvokeAsync(() => { parseTask = InvokeParseAsync(vm); });
            await parseTask!.WaitAsync(TimeSpan.FromSeconds(10));

            capturedHeaders.Should().HaveCount(2, "两次拖拽的文件都应传递给 Service");
            capturedHeaders.Should().Contain(_tempHeader);
            capturedHeaders.Should().Contain(tempHeader2);
        }

        [Fact]
        public async Task LoadFiles_DuplicatePath_SkipsDuplicate()
        {
            var vm = new HwaCodeGenerationViewModel(_logMock.Object, _codeGenServiceMock.Object, _canIdConfigProviderMock.Object);

            // 第一次加载
            await DispatcherHelper.InvokeAsync(() => vm.LoadFiles(new[] { _tempHeader }));
            vm.StatusText.Should().Contain("累计 1 个文件");

            // 重复加载同一文件
            await DispatcherHelper.InvokeAsync(() => vm.LoadFiles(new[] { _tempHeader }));
            vm.StatusText.Should().Contain("无需重复添加", "重复文件应被跳过");
        }

        [Fact]
        public async Task ClearFilesCommand_ResetsToInitialState()
        {
            var vm = new HwaCodeGenerationViewModel(_logMock.Object, _codeGenServiceMock.Object, _canIdConfigProviderMock.Object);

            await DispatcherHelper.InvokeAsync(() => vm.LoadFiles(new[] { _tempHeader }));
            vm.HasFile.Should().BeTrue();

            // 清空
            await DispatcherHelper.InvokeAsync(() => vm.ClearFilesCommand.Execute());
            vm.HasFile.Should().BeFalse("清空后 HasFile 应为 false");
            vm.HasEnums.Should().BeFalse();
            vm.EnumMembers.Should().BeEmpty();
            vm.GeneratedCode.Should().BeEmpty();
            vm.DropHintText.Should().Contain("拖拽");
            vm.ClearFilesCommand.CanExecute().Should().BeFalse("无文件时清空按钮应禁用");
        }

        private static Task InvokeGenerateAsync(HwaCodeGenerationViewModel vm)
        {
            var method = typeof(HwaCodeGenerationViewModel).GetMethod("ExecuteGenerateAsync",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            return (Task)method.Invoke(vm, null)!;
        }

        /// <summary>带超时轮询等待条件成立（生成已后台化，异步回写完成前不断言；AGENTS 12.2 禁固定 Delay）。</summary>
        private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 2000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (condition()) return;
                await Task.Delay(15);
            }
            condition().Should().BeTrue("等待后台生成完成超时");
        }

        /// <summary>后台化生成：Generate 在非 UI 线程执行、结果回写 GeneratedCode、IsBusy 回落。</summary>
        [Fact]
        public async Task ExecuteGenerateAsync_BackgroundThread_FillsGeneratedCodeAndResetsBusy()
        {
            int? generatedThreadId = null;
            int invokeThreadId = Thread.CurrentThread.ManagedThreadId;
            _codeGenServiceMock.Setup(s => s.Generate(
                    It.IsAny<IReadOnlyList<EnumMemberModel>>(),
                    It.IsAny<IReadOnlyDictionary<string, DoutConfigModel>>(),
                    It.IsAny<IBusStrategy>(),
                    It.IsAny<string>(),
                    It.IsAny<HwaCanIdConfig?>()))
                .Returns<IReadOnlyList<EnumMemberModel>, IReadOnlyDictionary<string, DoutConfigModel>, IBusStrategy, string, HwaCanIdConfig?>((_, _, _, _, _) =>
                {
                    generatedThreadId = Thread.CurrentThread.ManagedThreadId;
                    return "// GEN /* 后台生成 */";
                });

            var vm = new HwaCodeGenerationViewModel(_logMock.Object, _codeGenServiceMock.Object, _canIdConfigProviderMock.Object);
            await DispatcherHelper.InvokeAsync(() =>
            {
                vm.HasEnums = true;
                vm.EnumMembers.Add(new EnumMemberModel
                { MemberName = "MEM_A", GlobalIndex = 0, Category = MemberCategory.Input, IsSelected = true });
            });

            Task? genTask = null;
            await DispatcherHelper.InvokeAsync(() => { genTask = InvokeGenerateAsync(vm); });
            await genTask!.WaitAsync(TimeSpan.FromSeconds(10));

            vm.GeneratedCode.Should().Be("// GEN /* 后台生成 */", "后台生成结果应回写 GeneratedCode");
            vm.IsBusy.Should().BeFalse("生成完成后 IsBusy 应回落 false");
            generatedThreadId.Should().NotBe(invokeThreadId, "Generate 应在后台线程执行，避免阻塞 UI 线程");
        }

        /// <summary>忙期脏标记：RequestRegeneration 在 IsBusy 时只置脏不立即生成，回落空闲后可正常触发生成。</summary>
        [Fact]
        public async Task RequestRegeneration_WhileBusy_SetsDirtyWithoutGenerating()
        {
            var generateCalls = 0;
            _codeGenServiceMock.Setup(s => s.Generate(
                    It.IsAny<IReadOnlyList<EnumMemberModel>>(),
                    It.IsAny<IReadOnlyDictionary<string, DoutConfigModel>>(),
                    It.IsAny<IBusStrategy>(),
                    It.IsAny<string>(),
                    It.IsAny<HwaCanIdConfig?>()))
                .Callback(() => generateCalls++)
                .Returns("// X");

            var vm = new HwaCodeGenerationViewModel(_logMock.Object, _codeGenServiceMock.Object, _canIdConfigProviderMock.Object);
            await DispatcherHelper.InvokeAsync(() =>
            {
                // 页面激活（等价页面存活，否则 RequestRegeneration 的页面有效性守卫直接返回不置脏）
                var scope = (ActivationScope)typeof(HwaCodeGenerationViewModel)
                    .GetField("_activationScope", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
                scope.Enter();

                vm.HasEnums = true;
                vm.EnumMembers.Add(new EnumMemberModel
                { MemberName = "MEM_A", GlobalIndex = 0, Category = MemberCategory.Input, IsSelected = true });
                vm.IsBusy = true;
                vm.GetType().GetMethod("RequestRegeneration", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(vm, new object[] { /* debounce */ true });
            });

            var dirty = (bool)typeof(HwaCodeGenerationViewModel)
                .GetField("_pendingRegenDirty", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
            dirty.Should().BeTrue("忙期重生成请求应记录为脏标记，避免静默丢弃");
            generateCalls.Should().Be(0, "忙期不得立即触发生成（执行路径接受后台解析中）");

            // 回落空闲后再请求：应正常触发一次后台生成（Task.Run 异步执行，轮询等待计数——AGENTS 12.2）
            await DispatcherHelper.InvokeAsync(() =>
            {
                vm.IsBusy = false;
                vm.GetType().GetMethod("RequestRegeneration", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(vm, new object[] { /* debounce */ false });
            });
            await WaitUntilAsync(() => generateCalls == 1);
            generateCalls.Should().Be(1, "空闲后请求应触发生成");
        }

        /// <summary>
        /// 回归：取消 Input 类别勾选后，切换输入宏展开触发重解析，Input 成员不应被悄悄重新勾选。
        /// 重解析重建成员（默认全勾选）须与类别筛选状态保持一致，SelectedCount 不应回升到全选。
        /// </summary>
        [Fact]
        public async Task MacroToggleAfterInputUncheck_KeepsInputUnselected_CountReconciled()
        {
            // 130 Input + 100 Output 成员（默认全勾选）
            var members = new List<EnumMemberModel>();
            for (int i = 0; i < 130; i++)
                members.Add(new EnumMemberModel { MemberName = $"IN_{i}", GlobalIndex = i, Category = MemberCategory.Input });
            for (int i = 0; i < 100; i++)
                members.Add(new EnumMemberModel { MemberName = $"OUT_{i}", GlobalIndex = 130 + i, Category = MemberCategory.Output });

            // 统计解析次数：首次解析 + 宏展开开关切换触发的重解析
            var parseCalls = 0;
            _codeGenServiceMock.Setup(s => s.ParseAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<bool>()))
                .Callback(() => parseCalls++)
                .ReturnsAsync(new HwaParseResult
                {
                    Members = members,
                    DoutConfigByName = new Dictionary<string, DoutConfigModel>(),
                    ParsedFileCount = 1,
                    Errors = new List<string>(),
                });

            var vm = new HwaCodeGenerationViewModel(_logMock.Object, _codeGenServiceMock.Object, _canIdConfigProviderMock.Object);
            await DispatcherHelper.InvokeAsync(() => vm.LoadFiles(new[] { _tempHeader }));

            Task? parseTask = null;
            await DispatcherHelper.InvokeAsync(() => { parseTask = InvokeParseAsync(vm); });
            await parseTask!.WaitAsync(TimeSpan.FromSeconds(10));
            parseCalls.Should().Be(1, "首次解析应调用一次");

            // 取消 Input 类别勾选：130 Input 全部未勾 → 仅 100 Output 勾选
            await DispatcherHelper.InvokeAsync(() => vm.ShowInput = false);
            vm.SelectedCount.Should().Be(100, "取消 Input 类别勾选后仅 Output 100 项勾选");

            // 切换输入宏展开 → 触发完整重解析（成员重建，默认全勾选）
            await DispatcherHelper.InvokeAsync(() => vm.InputEnumMacroExpandEnabled = false);

            // 轮询等宏展开重解析执行完成（parseCalls 恢复到 2 次；断言前确保重解析确已发生，
            // 避免"空闲 + 同成员数"导致轮询在重解析尚未启动时提前通过）
            await WaitUntilAsync(() => parseCalls == 2 && !vm.IsBusy && vm.EnumMembers.Count == 230 && vm.SelectedCount == 100);

            vm.ShowInput.Should().BeFalse("宏展开开关重解析不应重置类别勾选状态");
            vm.EnumMembers.Count(m => m.Category == MemberCategory.Input && m.IsSelected)
                .Should().Be(0, "隐藏类别 Input 成员不得被悄悄重新勾选");
            vm.EnumMembers.Count(m => m.Category == MemberCategory.Output && m.IsSelected)
                .Should().Be(100, "可见类别 Output 成员保持勾选");
        }
    }
}
