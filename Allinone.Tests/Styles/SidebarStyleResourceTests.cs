using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Allinone.Models;
using Allinone.Tests.TestInfrastructure;
using FluentAssertions;
using Prism.Mvvm;
using Xunit;

namespace Allinone.Tests.Styles
{
    /// <summary>
    /// SidebarStyles.xaml 的资源类型契约与关键样式行为回归。
    /// <para>
    /// P2 整改后，颜色/尺寸/间距/字体全部收敛到样式字典，View 不再内联魔法值；
    /// 展开/折叠态图标共用同一套 <c>SidebarIconTemplate</c>。
    /// 本测试防止资源键类型与目标属性类型不一致（StaticResource 不做类型转换），
    /// 并验证宽度/选中态确实由样式 DataTrigger 驱动。
    /// </para>
    /// </summary>
    [Collection("WpfDispatcher")]
    public class SidebarStyleResourceTests
    {
        private const string StylesUri =
            "pack://application:,,,/Allinone;component/Styles/SidebarStyles.xaml";

        public static TheoryData<string> ThicknessKeys => new()
        {
            "SidebarItemPadding",
            "SidebarCollapsedItemPadding",
            "SidebarGroupHeaderPadding",
            "SidebarHeaderPadding",
            "SidebarLogoMargin",
            "SidebarDividerMargin",
            "SidebarMenuMargin",
            "SidebarItemTitleMargin",
            "SidebarIconBadgeMargin",
            "SidebarErrorMargin",
            "SidebarScrollThumbMargin",
        };

        public static TheoryData<string> DoubleKeys => new()
        {
            "SidebarExpandedWidth",
            "SidebarCollapsedWidth",
            "SidebarExpandedIconSize",
            "SidebarCollapsedIconSize",
            "SidebarExpandedIconFontSize",
            "SidebarCollapsedIconFontSize",
            "SidebarHamburgerButtonSize",
            "SidebarHamburgerIconFontSize",
            "SidebarLogoFontSize",
            "SidebarGroupTitleFontSize",
            "SidebarItemTitleFontSize",
            "SidebarErrorFontSize",
            "SidebarSelectionBarWidth",
            "SidebarGroupActiveBarWidth",
            "SidebarIconBadgeSize",
            "SidebarGroupArrowWidth",
            "SidebarGroupArrowHeight",
            "SidebarGroupArrowStrokeThickness",
            "SidebarDividerHeight",
            "SidebarScrollBarWidth",
        };

        [Theory]
        [MemberData(nameof(ThicknessKeys))]
        public async Task ThicknessTypedKeys_AreThickness(string key)
        {
            var styles = await LoadAsync();

            styles[key].Should().BeOfType<Thickness>(
                $"{key} 被 Thickness 类型属性消费，StaticResource 不做类型转换");
        }

        [Theory]
        [MemberData(nameof(DoubleKeys))]
        public async Task DoubleTypedKeys_AreDouble(string key)
        {
            var styles = await LoadAsync();

            styles[key].Should().BeOfType<double>();
        }

        [Fact]
        public async Task BrushKeys_AreFrozenSolidColorBrushes()
        {
            var styles = await LoadAsync();

            string[] keys =
            {
                "SidebarBg",
                "SidebarItemHover",
                "SidebarItemSelected",
                "SidebarItemFg",
                "SidebarItemFgSelected",
                "SidebarIconFg",
                "SidebarAccent",
                "SidebarIndicator",
                "SidebarErrorFg",
            };

            foreach (var key in keys)
            {
                var brush = styles[key].Should().BeOfType<SolidColorBrush>().Subject;
                brush.IsFrozen.Should().BeTrue($"{key} 使用 po:Freeze=\"True\"，可被渲染线程直接复用");
            }
        }

        [Fact]
        public async Task SharedIconTemplates_Exist()
        {
            var styles = await LoadAsync();

            string[] keys =
            {
                "SidebarIconTemplate",
                "SidebarFontIconTemplate",
                "SidebarGeometryIconTemplate",
                "SidebarImageIconTemplate",
            };

            foreach (var key in keys)
                styles[key].Should().BeOfType<DataTemplate>();
        }

        [Fact]
        public async Task RootBorderStyle_SwitchesWidthAndBackgroundByIsSidebarExpanded()
        {
            await DispatcherHelper.InvokeAsync(() =>
            {
                var styles = Load();
                var style = (Style)styles["SidebarRootBorderStyle"];
                var background = (SolidColorBrush)styles["SidebarBg"];
                var state = new FakeSidebarState { IsSidebarExpanded = false };

                var border = new Border { DataContext = state, Style = style };

                border.Width.Should().Be(56.0);
                border.Background.Should().BeSameAs(background);

                state.IsSidebarExpanded = true;

                border.Width.Should().Be(220.0);
            });
        }

        [Fact]
        public async Task ItemButtonStyle_UsesFullWidthBackgroundAndOverlaySelectionBar()
        {
            await DispatcherHelper.InvokeAsync(() =>
            {
                var styles = Load();
                var style = (Style)styles["SidebarItemButtonStyle"];
                var idleBackground = (SolidColorBrush)styles["SidebarTransparent"];
                var selectedBackground = (SolidColorBrush)styles["SidebarItemSelected"];
                var selectionBarWidth = (double)styles["SidebarSelectionBarWidth"];
                var item = new MenuItemModel { Title = "CAN", IsSelected = false };

                var button = new Button { DataContext = item, Style = style };
                button.Measure(new Size(220, 40));
                button.Arrange(new Rect(0, 0, 220, 40));
                button.ApplyTemplate();

                button.BorderThickness.Should().Be(new Thickness(0), "背景需左右满宽，不能再靠边框预留");
                button.Background.Should().BeSameAs(idleBackground);

                var selectionBar = (FrameworkElement)button.Template!.FindName("SelectionBar", button);
                selectionBar.Width.Should().Be(selectionBarWidth);
                selectionBar.Visibility.Should().Be(Visibility.Collapsed);

                item.IsSelected = true;

                button.Background.Should().BeSameAs(selectedBackground);
                selectionBar.Visibility.Should().Be(Visibility.Visible);
            });
        }

        [Fact]
        public async Task GroupHeaderStyle_ShowsActiveBarOnlyWhenChildSelected()
        {
            await DispatcherHelper.InvokeAsync(() =>
            {
                var styles = Load();
                var style = (Style)styles["SidebarGroupHeaderButtonStyle"];
                // 组强调条与子项选中条共用 SidebarSelectionBar（墨绿），非 SidebarAccent（紫）
                var selectionBarBrush = (SolidColorBrush)styles["SidebarSelectionBar"];
                var group = new MenuItemModel { Title = "通信工具", IsGroup = true };
                var can = new MenuItemModel { Title = "CAN", IsSelected = false };
                var uds = new MenuItemModel { Title = "UDS", IsSelected = false };
                group.Children.Add(can);
                group.Children.Add(uds);

                var button = new Button { DataContext = group, Style = style };
                button.Measure(new Size(220, 40));
                button.Arrange(new Rect(0, 0, 220, 40));
                button.ApplyTemplate();

                var activeBars = FindVisualChildren<Border>(button)
                    .Where(border => ReferenceEquals(border.Background, selectionBarBrush))
                    .ToList();

                activeBars.Should().HaveCount(2, "每个子项各有一个潜在强调条，仅选中项显示");
                activeBars.Should().OnlyContain(border => border.Visibility == Visibility.Collapsed);

                can.IsSelected = true;
                button.UpdateLayout();
                activeBars.Count(border => border.Visibility == Visibility.Visible).Should().Be(1);

                can.IsSelected = false;
                button.UpdateLayout();
                activeBars.Should().OnlyContain(border => border.Visibility == Visibility.Collapsed);
            });
        }

        [Fact]
        public async Task IconForegroundStyle_SwitchesForegroundByIsSelected()
        {
            await DispatcherHelper.InvokeAsync(() =>
            {
                var styles = Load();
                var style = (Style)styles["SidebarIconForegroundStyle"];
                var idle = (SolidColorBrush)styles["SidebarIconFg"];
                var selected = (SolidColorBrush)styles["SidebarItemFgSelected"];
                var item = new MenuItemModel { Title = "CAN", IsSelected = false };

                var icon = new TextBlock { DataContext = item, Style = style };

                icon.Foreground.Should().BeSameAs(idle);

                item.IsSelected = true;

                icon.Foreground.Should().BeSameAs(selected);
            });
        }

        /// <summary>同步加载资源字典；调用方须处于 UI 线程。</summary>
        private static ResourceDictionary Load() =>
            new() { Source = new Uri(StylesUri, UriKind.Absolute) };

        /// <summary>深度优先遍历可视树，收集指定类型的子元素。</summary>
        private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root)
            where T : DependencyObject
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match)
                    yield return match;

                foreach (var descendant in FindVisualChildren<T>(child))
                    yield return descendant;
            }
        }

        /// <summary>在 UI 线程加载资源字典。</summary>
        private static Task<ResourceDictionary> LoadAsync() =>
            DispatcherHelper.InvokeAsync(Load);

        /// <summary>仅承载 IsSidebarExpanded 的测试替身，验证样式 DataTrigger。</summary>
        private sealed class FakeSidebarState : BindableBase
        {
            private bool _isSidebarExpanded;

            public bool IsSidebarExpanded
            {
                get => _isSidebarExpanded;
                set => SetProperty(ref _isSidebarExpanded, value);
            }
        }
    }
}
