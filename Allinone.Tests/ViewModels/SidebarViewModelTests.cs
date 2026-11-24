using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using Prism.Navigation;
using Prism.Navigation.Regions;
using Allinone.Constants;
using Allinone.Models;
using Allinone.Services.Logging.Abstractions;
using Allinone.ViewModels;
using Xunit;

namespace Allinone.Tests.ViewModels
{
    /// <summary>
    /// SidebarViewModel 回归测试：菜单结构、首次导航时机、导航失败回滚与状态提示。
    /// <para>
    /// 本页不触碰 WPF 控件、文件 IO 与硬件，纯 Mock 即可覆盖（无需 WpfDispatcher 集合）。
    /// </para>
    /// </summary>
    public class SidebarViewModelTests
    {
        /// <summary>记录一次 RequestNavigate 调用的区域、目标视图与导航回调。</summary>
        private sealed record NavigationCall(string Region, Uri Target, Action<NavigationResult> Callback);

        private static (SidebarViewModel Vm, Mock<IRegionManager> RegionManager, List<NavigationCall> Calls)
            CreateViewModel()
        {
            var regionManager = new Mock<IRegionManager>(MockBehavior.Loose);
            var calls = new List<NavigationCall>();

            // Prism 的 string 重载是扩展方法，最终落到 IRegionManager.RequestNavigate(string, Uri, Action<NavigationResult>, INavigationParameters)
            regionManager
                .Setup(m => m.RequestNavigate(
                    It.IsAny<string>(),
                    It.IsAny<Uri>(),
                    It.IsAny<Action<NavigationResult>>(),
                    It.IsAny<INavigationParameters>()))
                .Callback<string, Uri, Action<NavigationResult>, INavigationParameters>(
                    (region, target, callback, _) =>
                        calls.Add(new NavigationCall(region, target, callback)));

            var log = new Mock<ILogService>(MockBehavior.Loose);
            var vm = new SidebarViewModel(regionManager.Object, log.Object);

            return (vm, regionManager, calls);
        }

        /// <summary>构造一个可控的导航结果（Prism 9：Success / Exception）。</summary>
        private static NavigationResult CreateResult(bool success, Exception? exception = null) =>
            exception == null ? new NavigationResult(success) : new NavigationResult(exception);

        private static MenuItemModel FindItem(SidebarViewModel vm, string title) =>
            vm.MenuItems.SelectMany(group => group.Children).Single(item => item.Title == title);

        private static NavigationContext CreateContext() =>
            new(new Mock<IRegionNavigationService>().Object, new Uri("test", UriKind.Relative));

        // ──────────────────────────────────────────────────────────────── 菜单结构

        [Fact]
        public void Constructor_BuildsThreeGroupsAndNineItems_WithoutNavigating()
        {
            var (vm, _, calls) = CreateViewModel();

            calls.Should().BeEmpty("首次导航应由 InitializeCommand 在视图加载后触发");

            vm.MenuItems.Should().HaveCount(3);
            vm.MenuItems.Select(group => group.Title).Should().Equal(
                "通信工具", "输入采集输出控制", "开发工具箱");

            var children = vm.MenuItems.SelectMany(group => group.Children).ToList();
            children.Should().HaveCount(9);
            children.Select(item => item.Title).Should().Equal(
                "CAN调试", "UDS诊断", "INPUT", "OUTPUT", "ANALOG",
                "解析源代码导出JSON文件", "生成IO测试代码", "EPRM接口自动Mapping", "RTE接口映射检查");
            children.Select(item => item.TargetView).Should().Equal(
                "CanToolView", "UdsToolView", "InputDataView", "OutputDataView", "AnalogDataView",
                "HwaJsonGenerationView", "HwaCodeGenerationView", "EprmSignalMappingView", "CddSignalMappingView");

            vm.MenuItems.Should().OnlyContain(group => group.IsGroup && group.IsExpanded && group.TargetView == null);
            children.Should().OnlyContain(item => !item.IsGroup && item.TargetView != null);
            children.Should().OnlyContain(item => item.IconKind == MenuIconType.Image);
        }

        // ──────────────────────────────────────────────────────────────── 初始化与选中

        [Fact]
        public void InitializeCommand_SelectsFirstItemAndNavigates_OnlyOnce()
        {
            var (vm, _, calls) = CreateViewModel();

            vm.InitializeCommand.Execute(null);
            vm.InitializeCommand.Execute(null);   // 幂等：重复触发不产生第二次导航

            calls.Should().HaveCount(1);
            calls[0].Region.Should().Be(RegionNames.ContentRegion);
            calls[0].Target.OriginalString.Should().Be("CanToolView");

            vm.SelectedItem.Should().NotBeNull();
            vm.SelectedItem!.Title.Should().Be("CAN调试");
            vm.SelectedItem.IsSelected.Should().BeTrue();
        }

        [Fact]
        public void SelectItemCommand_UpdatesSingleHighlightAndNavigates()
        {
            var (vm, _, calls) = CreateViewModel();
            vm.InitializeCommand.Execute(null);

            var analog = FindItem(vm, "ANALOG");
            vm.SelectItemCommand.Execute(analog);

            calls.Should().HaveCount(2);
            calls[^1].Target.OriginalString.Should().Be("AnalogDataView");

            vm.MenuItems.SelectMany(group => group.Children)
                .Count(item => item.IsSelected).Should().Be(1);
            analog.IsSelected.Should().BeTrue();
            FindItem(vm, "CAN调试").IsSelected.Should().BeFalse();
        }

        [Fact]
        public void SelectItemCommand_SameItemTwice_DoesNotNavigateAgain()
        {
            var (vm, _, calls) = CreateViewModel();
            vm.InitializeCommand.Execute(null);

            var analog = FindItem(vm, "ANALOG");
            vm.SelectItemCommand.Execute(analog);
            vm.SelectItemCommand.Execute(analog);

            calls.Should().HaveCount(2, "重复点击同一项应被引用相等判断去重");
        }

        [Fact]
        public void SelectItemCommand_GroupOrNullOrEmptyTarget_IsIgnored()
        {
            var (vm, _, calls) = CreateViewModel();

            vm.SelectItemCommand.Execute(vm.MenuItems[0]);   // 分组
            vm.SelectItemCommand.Execute(null);

            calls.Should().BeEmpty();
            vm.SelectedItem.Should().BeNull();
        }

        // ──────────────────────────────────────────────────────────────── 导航失败处理

        [Fact]
        public void NavigationSuccess_IncrementsOpenCount_OnlyAfterSuccess()
        {
            var (vm, _, calls) = CreateViewModel();
            vm.InitializeCommand.Execute(null);

            var can = FindItem(vm, "CAN调试");
            can.OpenCount.Should().Be(0, "导航回调返回前不累计，避免失败也计数");

            calls[^1].Callback(CreateResult(true));
            can.OpenCount.Should().Be(1);

            // 失败回滚不计入
            var analog = FindItem(vm, "ANALOG");
            vm.SelectItemCommand.Execute(analog);
            calls[^1].Callback(CreateResult(false, new InvalidOperationException("失败")));
            analog.OpenCount.Should().Be(0);

            // 同一页面再次成功打开继续累加
            vm.SelectItemCommand.Execute(analog);
            calls[^1].Callback(CreateResult(true));
            analog.OpenCount.Should().Be(1);

            vm.SelectItemCommand.Execute(FindItem(vm, "INPUT"));
            calls[^1].Callback(CreateResult(true));

            vm.SelectItemCommand.Execute(analog);
            calls[^1].Callback(CreateResult(true));
            analog.OpenCount.Should().Be(2);
        }

        [Fact]
        public void NavigationFailure_RollsBackSelectionAndExposesError()
        {
            var (vm, _, calls) = CreateViewModel();
            vm.InitializeCommand.Execute(null);

            var analog = FindItem(vm, "ANALOG");
            vm.SelectItemCommand.Execute(analog);
            calls.Should().HaveCount(2);

            calls[^1].Callback(CreateResult(false, new InvalidOperationException("Region 不存在")));

            vm.SelectedItem.Should().Be(FindItem(vm, "CAN调试"), "失败应回滚到上一选中项");
            FindItem(vm, "CAN调试").IsSelected.Should().BeTrue();
            analog.IsSelected.Should().BeFalse();
            vm.HasNavigationError.Should().BeTrue();
            vm.NavigationError.Should().Contain("ANALOG").And.Contain("Region 不存在");
        }

        [Fact]
        public void NavigationFailure_AfterUserMovedOn_DoesNotRollback()
        {
            var (vm, _, calls) = CreateViewModel();
            vm.InitializeCommand.Execute(null);

            var analog = FindItem(vm, "ANALOG");
            var input = FindItem(vm, "INPUT");
            vm.SelectItemCommand.Execute(analog);   // 调用[1]
            vm.SelectItemCommand.Execute(input);    // 调用[2]

            // 模拟旧的 ANALOG 导航在用户已点击 INPUT 之后才失败返回
            calls[1].Callback(CreateResult(false, new InvalidOperationException("超时")));

            vm.SelectedItem.Should().Be(input);
            input.IsSelected.Should().BeTrue();
            analog.IsSelected.Should().BeFalse();
            vm.HasNavigationError.Should().BeFalse("旧回调不得覆盖用户最新的选择");
        }

        [Fact]
        public void NavigationSuccess_ClearsPreviousError()
        {
            var (vm, _, calls) = CreateViewModel();
            vm.InitializeCommand.Execute(null);

            var analog = FindItem(vm, "ANALOG");
            vm.SelectItemCommand.Execute(analog);
            calls[^1].Callback(CreateResult(false, new InvalidOperationException("失败")));

            vm.HasNavigationError.Should().BeTrue();

            var output = FindItem(vm, "OUTPUT");
            vm.SelectItemCommand.Execute(output);

            vm.NavigationError.Should().BeEmpty();
            vm.HasNavigationError.Should().BeFalse();

            calls[^1].Callback(CreateResult(true));
            vm.SelectedItem.Should().Be(output);
        }

        [Fact]
        public void NavigationFailure_RaisesPropertyChangedForErrorProperties()
        {
            var (vm, _, calls) = CreateViewModel();
            vm.InitializeCommand.Execute(null);

            var changed = new List<string?>();
            vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

            var analog = FindItem(vm, "ANALOG");
            vm.SelectItemCommand.Execute(analog);
            calls[^1].Callback(CreateResult(false, null));

            changed.Should().Contain(nameof(SidebarViewModel.NavigationError));
            changed.Should().Contain(nameof(SidebarViewModel.HasNavigationError));
            vm.NavigationError.Should().Contain("未知原因");
        }

        // ──────────────────────────────────────────────────────────────── 展开/折叠

        [Fact]
        public void ToggleSidebarCommand_TogglesExpandedState()
        {
            var (vm, _, _) = CreateViewModel();
            vm.IsSidebarExpanded.Should().BeFalse();

            vm.ToggleSidebarCommand.Execute(null);
            vm.IsSidebarExpanded.Should().BeTrue();

            vm.ToggleSidebarCommand.Execute(null);
            vm.IsSidebarExpanded.Should().BeFalse();
        }

        [Fact]
        public void ToggleGroupCommand_OnlyTogglesGroups()
        {
            var (vm, _, _) = CreateViewModel();
            var group = vm.MenuItems[0];
            var item = group.Children[0];

            vm.ToggleGroupCommand.Execute(group);
            group.IsExpanded.Should().BeFalse();

            vm.ToggleGroupCommand.Execute(item);
            item.IsExpanded.Should().BeTrue("子项不是分组，命令应忽略");

            vm.ToggleGroupCommand.Execute(null);
            group.IsExpanded.Should().BeFalse();
        }

        // ──────────────────────────────────────────────────────────────── 契约与生命周期

        [Fact]
        public void Constructor_NullDependencies_ThrowArgumentNullException()
        {
            Action nullRegionManager = () => new SidebarViewModel(null!, Mock.Of<ILogService>());
            Action nullLog = () => new SidebarViewModel(Mock.Of<IRegionManager>(), null!);

            nullRegionManager.Should().Throw<ArgumentNullException>().WithParameterName("regionManager");
            nullLog.Should().Throw<ArgumentNullException>().WithParameterName("log");
        }

        [Fact]
        public void LifecycleContract_IsNavigationTargetAndKeepAliveAreTrue()
        {
            var (vm, _, _) = CreateViewModel();

            vm.KeepAlive.Should().BeTrue();
            vm.IsNavigationTarget(CreateContext()).Should().BeTrue();
        }

        [Fact]
        public void Destroy_IsIdempotent()
        {
            var (vm, _, _) = CreateViewModel();

            vm.Destroy();
            vm.Destroy();

            vm.SelectedItem.Should().BeNull();
            vm.MenuItems.Should().HaveCount(3);
        }
    }
}
