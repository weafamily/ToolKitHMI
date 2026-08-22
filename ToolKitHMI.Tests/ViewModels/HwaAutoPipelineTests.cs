using System;
using System.Collections.Generic;
using System.IO;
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
    /// HwaCodeGenerationViewModel 文件输入自动链路测试（解析枚举/生成代码按钮移除后的回归）。
    /// 覆盖：拖拽合法文件自动解析+生成（TC-HWA-062）、无效路径不触发（TC-HWA-063）、
    /// 重复拖入不重复触发（TC-HWA-064）、忙态禁用输入控件（TC-HWA-065）、
    /// 勾选变化防抖自动重新生成（TC-HWA-066）、解析异常不生成（TC-HWA-067）。
    /// </summary>
    [Collection("WpfDispatcher")]
    public class HwaAutoPipelineTests : IDisposable
    {
        private readonly Mock<ILogService> _logMock = new(MockBehavior.Loose);
        private readonly Mock<IHwaCodeGenService> _codeGenServiceMock = new(MockBehavior.Loose);
        private readonly Mock<IHwaCanIdConfigProvider> _canIdConfigProviderMock = new(MockBehavior.Loose);
        private readonly string _tempDir;
        private readonly string _tempHeader;
        /// <summary>Generate mock 调用计数（SetupGenerateCounting 闭包递增，测试断言读取）</summary>
        private int _generateCalls;

        public HwaAutoPipelineTests()
        {
            _canIdConfigProviderMock
                .Setup(p => p.LoadAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HwaCanIdConfigLoadResult
                {
                    Config = HwaCanIdConfig.Default,
                    Source = HwaCanIdConfigSource.FallbackHardcode,
                    SourceDisplay = "硬编码兜底（测试用）",
                });
            _tempDir = Path.Combine(Path.GetTempPath(), "HwaAutoPipeline_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _tempHeader = Path.Combine(_tempDir, "hwa_inputs_cfg.h");
            File.WriteAllText(_tempHeader, "typedef enum { MEM_A, MEM_B } INPUTS_ENUM;");
        }

        public void Dispose()
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }

        private HwaCodeGenerationViewModel CreateVm() =>
            new(_logMock.Object, _codeGenServiceMock.Object, _canIdConfigProviderMock.Object);

        /// <summary>Setup ParseAsync 返回 2 个默认勾选成员（IsSelected 初始 true）。</summary>
        private void SetupParseSuccess()
        {
            _codeGenServiceMock
                .Setup(s => s.ParseAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HwaParseResult
                {
                    Members = new List<EnumMemberModel>
                    {
                        new() { MemberName = "MEM_A", GlobalIndex = 0, Category = MemberCategory.Input },
                        new() { MemberName = "MEM_B", GlobalIndex = 1, Category = MemberCategory.Input },
                    },
                    DoutConfigByName = new Dictionary<string, DoutConfigModel>(),
                    ParsedFileCount = 1,
                    Errors = new List<string>(),
                });
        }

        /// <summary>Setup Generate 按调用次数返回 "// V1"、// V2"…（验证自动/防抖重生成链路）。
        /// 计数经实例字段 <see cref="_generateCalls"/> 递增，测试断言读 Volatile.Read。</summary>
        private void SetupGenerateCounting()
        {
            _codeGenServiceMock
                .Setup(s => s.Generate(
                    It.IsAny<IReadOnlyList<EnumMemberModel>>(),
                    It.IsAny<IReadOnlyDictionary<string, DoutConfigModel>>(),
                    It.IsAny<IBusStrategy>(),
                    It.IsAny<string>(),
                    It.IsAny<HwaCanIdConfig?>()))
                .Returns(() => $"// V{Interlocked.Increment(ref _generateCalls)}");
        }

        /// <summary>在 UI 线程构造 VM——DispatcherTimer（防抖）绑定构造线程的 Dispatcher，
        /// 测试线程构造会绑到无消息泵的测试线程导致 Tick 永不触发。</summary>
        private Task<HwaCodeGenerationViewModel> CreateVmOnUiAsync() =>
            DispatcherHelper.InvokeAsync(CreateVm);

        /// <summary>轮询等待条件成立（AGENTS 12.2：禁止固定 Task.Delay 假设时序）；
        /// 每次 pump Dispatcher 队列驱动 IsBusy 延迟回调与防抖 Tick。</summary>
        private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (condition()) return true;
                await DispatcherHelper.InvokeAsync(() => { });
                await Task.Delay(50);
            }
            return condition();
        }

        [Fact]
        public async Task DropFilesCommand_ValidFile_AutoParsesAndGeneratesCode()
        {
            // Arrange
            SetupParseSuccess();
            SetupGenerateCounting();
            var vm = await CreateVmOnUiAsync();

            // Act：拖入合法 .h → LoadFiles 成功 → 自动解析+生成链路
            await DispatcherHelper.InvokeAsync(() => vm.DropFilesCommand.Execute(new[] { _tempHeader }));

            // Assert：成员填充 + 代码自动生成（无任何手动按钮）
            (await WaitUntilAsync(() => vm.GeneratedCode.Length > 0))
                .Should().BeTrue("拖入合法文件后应自动完成解析+生成");
            vm.HasEnums.Should().BeTrue();
            vm.GeneratedCode.Should().Be("// V1");
            Volatile.Read(ref _generateCalls).Should().Be(1, "自动链路恰好生成一次");
            _codeGenServiceMock.Verify(s => s.ParseAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task DropFilesCommand_InvalidPath_SkipsAutoPipeline()
        {
            // Arrange：路径不存在的文件
            var vm = await CreateVmOnUiAsync();

            // Act
            string ghost = Path.Combine(_tempDir, "ghost.h");
            await DispatcherHelper.InvokeAsync(() => vm.DropFilesCommand.Execute(new[] { ghost }));

            // Assert：LoadFiles 拒绝 → 不触发解析
            vm.StatusText.Should().Contain("未发现有效");
            _codeGenServiceMock.Verify(s => s.ParseAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<CancellationToken>()), Times.Never, "无效文件输入不得触发自动解析");
        }

        [Fact]
        public async Task DropFilesCommand_DuplicateFile_SecondDropSkipsPipeline()
        {
            // Arrange
            SetupParseSuccess();
            SetupGenerateCounting();
            var vm = await CreateVmOnUiAsync();

            // Act：第一次拖入并等待自动链路完成
            await DispatcherHelper.InvokeAsync(() => vm.DropFilesCommand.Execute(new[] { _tempHeader }));
            (await WaitUntilAsync(() => vm.HasEnums)).Should().BeTrue();

            // Act：第二次拖入同一文件
            await DispatcherHelper.InvokeAsync(() => vm.DropFilesCommand.Execute(new[] { _tempHeader }));

            // Assert：全部重复 → 不触发第二次解析
            vm.StatusText.Should().Contain("无需重复添加");
            _codeGenServiceMock.Verify(s => s.ParseAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<CancellationToken>()), Times.Once, "重复文件不得重复触发自动解析");
        }

        [Fact]
        public async Task IsBusy_DuringAsyncOperation_DisablesInputControls()
        {
            // Arrange
            var vm = await CreateVmOnUiAsync();
            vm.IsInputEnabled.Should().BeTrue("初始非忙态输入控件可用");

            // Act / Assert：忙态期间 CanFd / CanId 面板开关禁用（IsInputEnabled 联动）
            await DispatcherHelper.InvokeAsync(() => vm.IsBusy = true);
            vm.IsInputEnabled.Should().BeFalse("异步解析/生成期间输入控件必须禁用");

            await DispatcherHelper.InvokeAsync(() => vm.IsBusy = false);
            vm.IsInputEnabled.Should().BeTrue("忙态结束输入控件恢复可用");
        }

        [Fact]
        public async Task MemberSelectionChanged_AfterDebounce_RegeneratesCode()
        {
            // Arrange：自动链路完成首次生成
            SetupParseSuccess();
            SetupGenerateCounting();
            var vm = await CreateVmOnUiAsync();
            await DispatcherHelper.InvokeAsync(() => vm.DropFilesCommand.Execute(new[] { _tempHeader }));
            (await WaitUntilAsync(() => vm.GeneratedCode == "// V1")).Should().BeTrue();
            Volatile.Read(ref _generateCalls).Should().Be(1);

            // Act：取消勾选首个成员 → 防抖 300ms 后自动重新生成（无手动生成按钮）
            await DispatcherHelper.InvokeAsync(() => vm.EnumMembers[0].IsSelected = false);

            // Assert：按最新勾选重新生成
            (await WaitUntilAsync(() => vm.GeneratedCode == "// V2", timeoutMs: 8000))
                .Should().BeTrue("勾选变化后防抖应自动重新生成代码");
        }

        [Fact]
        public async Task AutoPipeline_ParseThrows_GeneratedCodeStaysEmpty()
        {
            // Arrange：解析服务抛非致命异常
            _codeGenServiceMock
                .Setup(s => s.ParseAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("解析器内部错误"));
            SetupGenerateCounting();
            var vm = await CreateVmOnUiAsync();

            // Act
            await DispatcherHelper.InvokeAsync(() => vm.DropFilesCommand.Execute(new[] { _tempHeader }));

            // Assert：解析失败 → 状态提示 + 不生成代码
            (await WaitUntilAsync(() => vm.StatusText.Contains("解析失败")))
                .Should().BeTrue("解析异常应转换为状态提示");
            vm.GeneratedCode.Should().BeEmpty("解析失败后不得生成代码");
            vm.HasEnums.Should().BeFalse();
        }
    }
}
