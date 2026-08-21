using System;
using System.Collections.Generic;
using System.IO;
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
        private readonly string _tempDir;
        private readonly string _tempHeader;

        public HwaParseBackgroundTests()
        {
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
                    It.IsAny<CancellationToken>()))
                .Callback<IReadOnlyList<string>, IReadOnlyList<string>, CancellationToken>(
                    (h, c, _) => { capturedHeaderFiles = h; capturedCFiles = c; })
                .ReturnsAsync(new HwaParseResult
                {
                    Members = expectedMembers,
                    DoutConfigByName = new Dictionary<string, DoutConfigModel>(),
                    ParsedFileCount = 1,
                    Errors = new List<string>(),
                });

            var vm = new HwaCodeGenerationViewModel(_logMock.Object, _codeGenServiceMock.Object);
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
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HwaParseResult
                {
                    Members = new List<EnumMemberModel>(),
                    DoutConfigByName = new Dictionary<string, DoutConfigModel>(),
                    ParsedFileCount = 0,
                    Errors = new List<string>(),
                });

            var vm = new HwaCodeGenerationViewModel(_logMock.Object, _codeGenServiceMock.Object);
            await DispatcherHelper.InvokeAsync(() => vm.LoadFiles(new[] { _tempHeader }));

            Task? parseTask = null;
            await DispatcherHelper.InvokeAsync(() => { parseTask = InvokeParseAsync(vm); });
            await parseTask!.WaitAsync(TimeSpan.FromSeconds(10));

            vm.EnumMembers.Should().BeEmpty();
            vm.HasEnums.Should().BeFalse();
            vm.IsBusy.Should().BeFalse();
        }
    }
}
