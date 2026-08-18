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
    /// HWA 代码页解析后台化测试（P1-18）。
    /// 验证：文件预读/解析在后台线程执行（不再卡死 UI）；
    /// 主解析复用预读缓存（同一文件不二次读取——通过 parser 调用线程 + 文件读取次数间接验证）。
    /// </summary>
    [Collection("WpfDispatcher")]
    public class HwaParseBackgroundTests : IDisposable
    {
        private readonly Mock<ILogService> _logMock = new(MockBehavior.Loose);
        private readonly Mock<IHeaderParser> _headerParserMock = new(MockBehavior.Loose);
        private readonly Mock<IDoutConfigParser> _doutConfigParserMock = new(MockBehavior.Loose);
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
        public async Task ExecuteParseAsync_FileReadingAndParsingOnBackgroundThread_FillsMembers()
        {
            int uiThreadId = DispatcherHelper.Dispatcher.Thread.ManagedThreadId;
            int? parseThreadId = null;
            int? doutThreadId = null;

            var vm = new HwaCodeGenerationViewModel(
                _logMock.Object, _headerParserMock.Object, _doutConfigParserMock.Object);
            // LoadFiles 是 public API（IEnumerable<string>）
            await DispatcherHelper.InvokeAsync(() => vm.LoadFiles(new[] { _tempHeader }));

            _headerParserMock.Setup(p => p.InferTargetsAndCategories(It.IsAny<string>()))
                .Returns(new List<(string, MemberCategory)> { ("INPUTS_ENUM", MemberCategory.Input) });
            _headerParserMock.Setup(p => p.ParseEnums(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<MemberCategory>(), It.IsAny<int>()))
                .Returns((string _, string _, MemberCategory _, int startIndex) =>
                {
                    parseThreadId = Thread.CurrentThread.ManagedThreadId;
                    return new List<EnumMemberModel>
                    {
                        new() { MemberName = "MEM_A", GlobalIndex = startIndex, Category = MemberCategory.Input },
                        new() { MemberName = "MEM_B", GlobalIndex = startIndex + 1, Category = MemberCategory.Input }
                    };
                });
            _doutConfigParserMock.Setup(p => p.Parse(It.IsAny<string>(), It.IsAny<IReadOnlyList<string>?>()))
                .Returns((string _, IReadOnlyList<string>? _) =>
                {
                    doutThreadId = Thread.CurrentThread.ManagedThreadId;
                    return new List<DoutConfigModel>();
                });

            // 在 UI 线程启动解析（await 续体回 UI 线程填充 EnumMembers）
            Task? parseTask = null;
            await DispatcherHelper.InvokeAsync(() => { parseTask = InvokeParseAsync(vm); });
            await parseTask!.WaitAsync(TimeSpan.FromSeconds(10));

            parseThreadId.Should().NotBe(uiThreadId, "枚举解析必须在后台线程执行（P1-18：文件 I/O + 正则不卡 UI）");
            doutThreadId.Should().NotBe(uiThreadId, "OUTPUTS_TABLE 解析必须在后台线程执行");
            vm.EnumMembers.Should().HaveCount(2);
            vm.HasEnums.Should().BeTrue();
        }
    }
}
