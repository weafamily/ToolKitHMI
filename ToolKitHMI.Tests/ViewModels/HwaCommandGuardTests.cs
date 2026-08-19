using FluentAssertions;
using Moq;
using ToolKitHMI.Services;
using ToolKitHMI.Services.HwaIoGen;
using ToolKitHMI.ViewModels;
using Xunit;

namespace ToolKitHMI.Tests.ViewModels
{
    /// <summary>
    /// HWA 两页命令守卫测试（P1-9）。
    /// 验证：解析中（IsBusy=true）Browse/Drop 换文件命令被禁用——
    /// 防止"解析中换文件"竞态（解析续体把旧文件结果灌入新文件 UI）。
    /// </summary>
    public class HwaCommandGuardTests
    {
        private readonly Mock<ILogService> _logMock = new(MockBehavior.Loose);
        private readonly Mock<IHeaderParser> _headerParserMock = new(MockBehavior.Loose);
        private readonly Mock<IDoutConfigParser> _doutConfigParserMock = new(MockBehavior.Loose);
        private readonly Mock<IIoSourceParser> _ioSourceParserMock = new(MockBehavior.Loose);

        // ═══════════════════════════════════════════════════════════
        //  P2-5：构造函数参数非空校验（AGENTS 2.4）
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void CodeGeneration_Constructor_NullHeaderParser_Throws()
        {
            var act = () => new HwaCodeGenerationViewModel(
                _logMock.Object, null!, _doutConfigParserMock.Object);
            act.Should().Throw<ArgumentNullException>().WithParameterName("headerParser");
        }

        [Fact]
        public void JsonGeneration_Constructor_NullIoSourceParser_Throws()
        {
            var act = () => new HwaJsonGenerationViewModel(_logMock.Object, null!);
            act.Should().Throw<ArgumentNullException>().WithParameterName("ioSourceParser");
        }

        [Fact]
        public void CodeGeneration_BrowseFile_DisabledWhileBusy_EnabledWhenIdle()
        {
            var vm = new HwaCodeGenerationViewModel(
                _logMock.Object, _headerParserMock.Object, _doutConfigParserMock.Object);

            // 空闲：可浏览换文件
            vm.IsBusy = false;
            vm.BrowseFileCommand.CanExecute().Should().BeTrue("空闲时可浏览文件");

            // 解析中：必须禁用（防"解析中换文件"竞态）
            vm.IsBusy = true;
            vm.BrowseFileCommand.CanExecute().Should().BeFalse("解析中不得浏览换文件");

            // 恢复
            vm.IsBusy = false;
            vm.BrowseFileCommand.CanExecute().Should().BeTrue();
        }

        [Fact]
        public void JsonGeneration_BrowseFile_DisabledWhileBusy()
        {
            var vm = new HwaJsonGenerationViewModel(_logMock.Object, _ioSourceParserMock.Object);

            vm.IsBusy = false;
            vm.BrowseFileCommand.CanExecute().Should().BeTrue("空闲时可浏览文件");

            vm.IsBusy = true;
            vm.BrowseFileCommand.CanExecute().Should().BeFalse("解析中不得浏览换文件");
        }

        [Fact]
        public void JsonGeneration_DropFiles_DisabledWhileBusy()
        {
            var vm = new HwaJsonGenerationViewModel(_logMock.Object, _ioSourceParserMock.Object);

            vm.IsBusy = false;
            vm.DropFilesCommand.CanExecute(Array.Empty<string>()).Should().BeTrue("空闲时可拖拽文件");

            vm.IsBusy = true;
            vm.DropFilesCommand.CanExecute(Array.Empty<string>()).Should().BeFalse("解析中不得拖拽换文件");
        }

        [Fact]
        public void CodeGeneration_DropFiles_DisabledWhileBusy_Regression()
        {
            // M-14 既有守卫回归：拖拽在解析中保持禁用
            var vm = new HwaCodeGenerationViewModel(
                _logMock.Object, _headerParserMock.Object, _doutConfigParserMock.Object);

            vm.IsBusy = true;
            vm.DropFilesCommand.CanExecute(Array.Empty<string>()).Should().BeFalse("解析中不得拖拽换文件");
        }
    }
}
