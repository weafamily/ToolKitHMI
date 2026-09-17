using System;
using System.Collections.Generic;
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
    /// HwaCodeGenerationViewModel 命令异常隔离测试（P0 修复回归）。
    /// 验证：命令回调/属性 setter 中的非致命异常转换为状态提示（不逃逸 UI 线程），
    /// 致命异常（OOM 等）经异常过滤器放行给全局防线（AGENTS 5.2/14.3）。
    /// </summary>
    [Collection("WpfDispatcher")]
    public class HwaCommandExceptionIsolationTests
    {
        private readonly Mock<ILogService> _logMock = new(MockBehavior.Loose);
        private readonly Mock<IHwaCodeGenService> _codeGenServiceMock = new(MockBehavior.Loose);
        private readonly Mock<IHwaCanIdConfigProvider> _canIdConfigProviderMock = new(MockBehavior.Loose);

        public HwaCommandExceptionIsolationTests()
        {
            _canIdConfigProviderMock
                .Setup(p => p.LoadAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HwaCanIdConfigLoadResult
                {
                    Config = HwaCanIdConfig.Default,
                    Source = HwaCanIdConfigSource.FallbackHardcode,
                    SourceDisplay = "硬编码兜底（测试用）",
                });
        }

        private HwaCodeGenerationViewModel CreateVm() =>
            new(_logMock.Object, _codeGenServiceMock.Object, _canIdConfigProviderMock.Object);

        private static Task InvokeParseAsync(HwaCodeGenerationViewModel vm)
        {
            var method = typeof(HwaCodeGenerationViewModel).GetMethod("ExecuteParseAsync",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            return (Task)method.Invoke(vm, null)!;
        }

        /// <summary>反射触发私有 ExecuteGenerate（生成命令已移除，生成由自动链路/防抖调用）。
        /// 解包 TargetInvocationException 重抛内部异常，保留原始类型与堆栈供断言。</summary>
        private static void InvokeExecuteGenerate(HwaCodeGenerationViewModel vm)
        {
            var method = typeof(HwaCodeGenerationViewModel).GetMethod("ExecuteGenerate",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            try { method.Invoke(vm, null); }
            catch (TargetInvocationException tie) when (tie.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
            }
        }

        private static void FillOneSelectedMember(HwaCodeGenerationViewModel vm)
        {
            vm.EnumMembers.Add(new EnumMemberModel
            {
                MemberName = "MEM_A", GlobalIndex = 0, Category = MemberCategory.Input, IsSelected = true
            });
            vm.HasEnums = true;
        }

        // ═══════════════════════════════════════════════════════════
        //  ExecuteGenerate：非致命 → 状态提示；致命 → 放行
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void ExecuteGenerate_ServiceThrowsNonFatal_StatusTextShowsError_NoEscape()
        {
            var vm = CreateVm();
            FillOneSelectedMember(vm);
            _codeGenServiceMock
                .Setup(s => s.Generate(
                    It.IsAny<IReadOnlyList<EnumMemberModel>>(),
                    It.IsAny<IReadOnlyDictionary<string, DoutConfigModel>>(),
                    It.IsAny<IBusStrategy>(),
                    It.IsAny<string>(),
                    It.IsAny<HwaCanIdConfig?>()))
                .Throws(new InvalidOperationException("生成器内部状态错误"));

            // Act：生成回调内异常必须被隔离，不得逃逸（AGENTS 14.3）
            var act = () => InvokeExecuteGenerate(vm);

            act.Should().NotThrow("非致命异常应转换为状态提示而非逃逸到 UI 线程");
            vm.StatusText.Should().Contain("代码生成失败").And.Contain("生成器内部状态错误");
            vm.GeneratedCode.Should().BeEmpty("生成失败后不得残留半成品代码");
        }

        [Fact]
        public void ExecuteGenerate_ServiceThrowsFatal_ExceptionEscapesToGlobalHandler()
        {
            var vm = CreateVm();
            FillOneSelectedMember(vm);
            _codeGenServiceMock
                .Setup(s => s.Generate(
                    It.IsAny<IReadOnlyList<EnumMemberModel>>(),
                    It.IsAny<IReadOnlyDictionary<string, DoutConfigModel>>(),
                    It.IsAny<IBusStrategy>(),
                    It.IsAny<string>(),
                    It.IsAny<HwaCanIdConfig?>()))
                .Throws(new OutOfMemoryException());

            // Act：致命异常必须放行（让进程崩溃，避免不一致状态继续运行）
            var act = () => InvokeExecuteGenerate(vm);

            act.Should().Throw<OutOfMemoryException>(
                "致命异常不得被命令层吞没，必须交由全局防线处理");
        }

        // ═══════════════════════════════════════════════════════════
        //  ExecuteParseAsync：非致命 → 状态提示；致命 → 放行
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task ExecuteParseAsync_ServiceThrowsNonFatal_StatusTextShowsError_NoEscape()
        {
            var vm = CreateVm();
            vm.HasFile = true;
            _codeGenServiceMock
                .Setup(s => s.ParseAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<bool>()))
                .ThrowsAsync(new InvalidOperationException("解析器正则失败"));

            Task? parseTask = null;
            await DispatcherHelper.InvokeAsync(() => { parseTask = InvokeParseAsync(vm); });

            // Act + Assert：非致命解析异常不得让任务 faulted 逃逸
            await parseTask!.WaitAsync(TimeSpan.FromSeconds(10));

            vm.StatusText.Should().Contain("解析失败").And.Contain("解析器正则失败");
            vm.IsBusy.Should().BeFalse("finally 复位必须执行");
        }

        [Fact]
        public async Task ExecuteParseAsync_ServiceThrowsFatal_TaskFaultsWithFatalException()
        {
            var vm = CreateVm();
            vm.HasFile = true;
            _codeGenServiceMock
                .Setup(s => s.ParseAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<bool>()))
                .ThrowsAsync(new OutOfMemoryException());

            Task? parseTask = null;
            await DispatcherHelper.InvokeAsync(() => { parseTask = InvokeParseAsync(vm); });

            // Act + Assert：致命异常必须从解析任务冒泡（async void 路径交全局防线）
            var act = () => parseTask!.WaitAsync(TimeSpan.FromSeconds(10));

            await act.Should().ThrowAsync<OutOfMemoryException>(
                "致命异常不得被 catch (Exception) 吞没");
            vm.IsBusy.Should().BeFalse("致命放行路径的 finally 仍须复位 IsBusy");
        }

        // ═══════════════════════════════════════════════════════════
        //  IsCanFd setter：非致命 → 状态提示；致命 → 放行
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void IsCanFd_UpdateCodePreviewsThrowsNonFatal_StatusTextShowsError_NoEscape()
        {
            var vm = CreateVm();
            _codeGenServiceMock
                .Setup(s => s.UpdateCodePreviews(
                    It.IsAny<IReadOnlyList<EnumMemberModel>>(),
                    It.IsAny<IBusStrategy>()))
                .Throws(new InvalidOperationException("预览刷新失败"));

            // Act：TwoWay 绑定驱动的 setter 异常必须被隔离（防逃逸到绑定引擎）。
            // IsCanFd 默认已勾选为 true，切 false 才触发状态变更 → 走进 setter 体调用 UpdateCodePreviews
            var act = () => vm.IsCanFd = false;

            act.Should().NotThrow("非致命异常应转换为状态提示而非逃逸到绑定引擎");
            vm.StatusText.Should().Contain("总线模式切换失败").And.Contain("预览刷新失败");
        }

        [Fact]
        public void IsCanFd_UpdateCodePreviewsThrowsFatal_ExceptionEscapesToGlobalHandler()
        {
            var vm = CreateVm();
            _codeGenServiceMock
                .Setup(s => s.UpdateCodePreviews(
                    It.IsAny<IReadOnlyList<EnumMemberModel>>(),
                    It.IsAny<IBusStrategy>()))
                .Throws(new OutOfMemoryException());

            // Act：致命异常必须放行（默认已为 true，切 false 触发 setter 体）
            var act = () => vm.IsCanFd = false;

            act.Should().Throw<OutOfMemoryException>(
                "致命异常不得被 setter 的 catch 吞没");
        }
    }
}
