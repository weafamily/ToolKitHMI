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
    }
}
