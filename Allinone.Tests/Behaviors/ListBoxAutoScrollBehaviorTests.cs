using System;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using FluentAssertions;
using Microsoft.Xaml.Behaviors;
using Allinone.Behaviors;
using Allinone.Tests.TestInfrastructure;
using Xunit;

namespace Allinone.Tests.Behaviors
{
    /// <summary>
    /// <see cref="ListBoxAutoScrollBehavior"/> 单元测试：
    /// 新条目上屏 / 卡片原地长高（不产生 CollectionChanged）/ 滚动条停在中上或顶部时追加，
    /// 最终都必须停在真实末尾；并验证“高于视口的条目”按底部对齐（ScrollToEnd 语义，而非 ScrollIntoView 的顶对齐）。
    /// WPF 控件具线程亲和性：创建/操作/断言全部经 DispatcherHelper 在 UI 线程内完成，
    /// 滚动由 100ms 节流异步执行，故断言前轮询等待收敛。
    /// </summary>
    [Collection("WpfDispatcher")]
    public class ListBoxAutoScrollBehaviorTests
    {
        private const double ItemHeight = 100;
        private const double ListViewportHeight = 300;

        /// <summary>8 条 100px 条目 - 300px 视口 ≈ 500px 可滚动高度。</summary>
        private const double MinScrollableForEightItems = 450;

        /// <summary>11 条 100px 条目 - 300px 视口 ≈ 800px 可滚动高度。</summary>
        private const double MinScrollableForElevenItems = 700;

        /// <summary>测试宿主：离屏窗口 + 像素虚拟化 ListBox + 已挂接的行为。</summary>
        private sealed class Harness
        {
            public required Window Window { get; init; }
            public required ListBox ListBox { get; init; }
            public required ScrollViewer ScrollViewer { get; init; }
            public required ObservableCollection<Border> Items { get; init; }
            public required ListBoxAutoScrollBehavior Behavior { get; init; }
        }

        private static async Task<Harness> CreateHarnessAsync()
        {
            return await DispatcherHelper.InvokeAsync(() =>
            {
                var items = new ObservableCollection<Border>();
                var listBox = new ListBox
                {
                    Width = 400,
                    Height = ListViewportHeight,
                    ItemsSource = items,
                    BorderThickness = new Thickness(0),
                };
                // 与 UdsToolView 一致的虚拟化配置：附加属性必须写在 ListBox（宿主）上
                VirtualizingPanel.SetIsVirtualizing(listBox, true);
                VirtualizingPanel.SetVirtualizationMode(listBox, VirtualizationMode.Recycling);
                VirtualizingPanel.SetScrollUnit(listBox, ScrollUnit.Pixel);
                ScrollViewer.SetVerticalScrollBarVisibility(listBox, ScrollBarVisibility.Auto);
                ScrollViewer.SetHorizontalScrollBarVisibility(listBox, ScrollBarVisibility.Disabled);

                var behavior = new ListBoxAutoScrollBehavior();
                Interaction.GetBehaviors(listBox).Add(behavior);

                var window = new Window
                {
                    Width = 460,
                    Height = 360,
                    Left = -3000,
                    Top = -3000,
                    WindowStyle = WindowStyle.None,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Content = listBox,
                };
                window.Show();
                listBox.UpdateLayout();

                var scrollViewer = FindScrollViewer(listBox);
                if (scrollViewer == null)
                    throw new InvalidOperationException("ListBox 模板未生成 ScrollViewer，测试宿主初始化失败");

                return new Harness
                {
                    Window = window,
                    ListBox = listBox,
                    ScrollViewer = scrollViewer,
                    Items = items,
                    Behavior = behavior,
                };
            });
        }

        private static Task CloseAsync(Harness harness)
            => DispatcherHelper.InvokeAsync(() => harness.Window.Close());

        private static Task AddItemsAsync(Harness harness, int count, double height = ItemHeight)
            => DispatcherHelper.InvokeAsync(() =>
            {
                for (int i = 0; i < count; i++)
                {
                    var index = harness.Items.Count + 1;
                    harness.Items.Add(new Border
                    {
                        Height = height,
                        Child = new TextBlock { Text = $"#{index}" },
                    });
                }
            });

        private static Task<double> GetGapAsync(Harness harness)
            => DispatcherHelper.InvokeAsync(() =>
                harness.ScrollViewer.ScrollableHeight - harness.ScrollViewer.VerticalOffset);

        /// <summary>
        /// 滚动经节流（100ms 窗口）+ 布局结束补触发异步收敛，故轮询等待直到：
        /// 可滚动高度达到预期最小值（排除“条目尚未布局、extent=0 时距底天然为 0”的假收敛）
        /// 且距底 ≤1px。
        /// </summary>
        private static async Task WaitUntilAtEndAsync(Harness harness, double minScrollableHeight, int timeoutMs = 5000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                var state = await DispatcherHelper.InvokeAsync(() =>
                    (Scrollable: harness.ScrollViewer.ScrollableHeight,
                     Gap: harness.ScrollViewer.ScrollableHeight - harness.ScrollViewer.VerticalOffset));

                if (state.Scrollable >= minScrollableHeight - 1.0 && state.Gap <= 1.0)
                    return;

                await Task.Delay(40);
            }
        }

        /// <summary>
        /// 模拟用户手动滚动：在 ListBox 自己的垂直滚动条上抛出 Scroll 事件（行为据此记录用户滚动时刻，
        /// 用于抑制拖条期间的估高/视觉布局噪声），随后把偏移量移到目标位置。
        /// </summary>
        private static double SimulateUserScroll(Harness harness, double offset)
        {
            var scrollBar = harness.ScrollViewer.Template?
                .FindName("PART_VerticalScrollBar", harness.ScrollViewer) as ScrollBar;
            scrollBar.Should().NotBeNull("ListBox 模板应包含 PART_VerticalScrollBar");

            var args = new ScrollEventArgs(ScrollEventType.ThumbTrack, offset)
            {
                RoutedEvent = ScrollBar.ScrollEvent,
            };
            scrollBar!.RaiseEvent(args);
            harness.ScrollViewer.ScrollToVerticalOffset(offset);
            harness.ListBox.UpdateLayout();
            return harness.ScrollViewer.VerticalOffset;
        }

        private static ScrollViewer? FindScrollViewer(DependencyObject root)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is ScrollViewer scrollViewer)
                    return scrollViewer;

                var found = FindScrollViewer(child);
                if (found != null)
                    return found;
            }
            return null;
        }

        [Fact]
        public async Task AddItems_ScrollsToEnd()
        {
            var harness = await CreateHarnessAsync();
            try
            {
                await AddItemsAsync(harness, 8);
                await WaitUntilAtEndAsync(harness, MinScrollableForEightItems);

                var gap = await GetGapAsync(harness);
                gap.Should().BeLessThanOrEqualTo(1.0, "新条目上屏后列表应停在末尾");
            }
            finally
            {
                await CloseAsync(harness);
            }
        }

        [Fact]
        public async Task AddItems_WhileScrolledToMiddle_ScrollsToEnd()
        {
            var harness = await CreateHarnessAsync();
            try
            {
                await AddItemsAsync(harness, 8);
                await WaitUntilAtEndAsync(harness, MinScrollableForEightItems);

                // 模拟用户把滚动条拖到中上位置（约 40%）
                await DispatcherHelper.InvokeAsync(() =>
                {
                    harness.ScrollViewer.ScrollToVerticalOffset(harness.ScrollViewer.ScrollableHeight * 0.4);
                    harness.ListBox.UpdateLayout();
                });

                await AddItemsAsync(harness, 3);
                await WaitUntilAtEndAsync(harness, MinScrollableForElevenItems);

                var gap = await GetGapAsync(harness);
                gap.Should().BeLessThanOrEqualTo(1.0, "滚动条在中上位置时新日志到达也应自动到底部");
            }
            finally
            {
                await CloseAsync(harness);
            }
        }

        [Fact]
        public async Task AddItems_WhileScrolledToTop_ScrollsToEnd()
        {
            var harness = await CreateHarnessAsync();
            try
            {
                await AddItemsAsync(harness, 8);
                await WaitUntilAtEndAsync(harness, MinScrollableForEightItems);

                await DispatcherHelper.InvokeAsync(() =>
                {
                    harness.ScrollViewer.ScrollToVerticalOffset(0);
                    harness.ListBox.UpdateLayout();
                });

                await AddItemsAsync(harness, 3);
                await WaitUntilAtEndAsync(harness, MinScrollableForElevenItems);

                var gap = await GetGapAsync(harness);
                gap.Should().BeLessThanOrEqualTo(1.0, "滚动条在顶部时新日志到达也应自动到底部");
            }
            finally
            {
                await CloseAsync(harness);
            }
        }

        [Fact]
        public async Task LastItemGrowsAfterSettling_KeepsAtEnd()
        {
            var harness = await CreateHarnessAsync();
            try
            {
                await AddItemsAsync(harness, 8);
                await WaitUntilAtEndAsync(harness, MinScrollableForEightItems);

                // Pending 行原地补全：卡片长高但集合不变（不产生 CollectionChanged），只能靠 extent 增长触达
                await DispatcherHelper.InvokeAsync(() =>
                    harness.Items[harness.Items.Count - 1].Height = 420);

                await WaitUntilAtEndAsync(harness, MinScrollableForElevenItems);

                var gap = await GetGapAsync(harness);
                gap.Should().BeLessThanOrEqualTo(1.0, "卡片原地长高后仍应停在新的真实末尾");
            }
            finally
            {
                await CloseAsync(harness);
            }
        }

        [Fact]
        public async Task ItemTallerThanViewport_IsBottomAligned()
        {
            var harness = await CreateHarnessAsync();
            try
            {
                // 单条高于视口的卡片：ScrollToEnd 应露出卡片底部；ScrollIntoView 只会把顶部对齐
                await AddItemsAsync(harness, 1, height: 500);
                await WaitUntilAtEndAsync(harness, 150);

                var gap = await GetGapAsync(harness);
                gap.Should().BeLessThanOrEqualTo(1.0);

                var layout = await DispatcherHelper.InvokeAsync(() =>
                {
                    var container = (ListBoxItem)harness.ListBox.ItemContainerGenerator
                        .ContainerFromIndex(harness.Items.Count - 1);
                    var origin = container.TransformToAncestor(harness.ListBox).Transform(new Point(0, 0));
                    return (Bottom: origin.Y + container.ActualHeight, Viewport: harness.ListBox.ActualHeight);
                });

                layout.Bottom.Should().BeApproximately(layout.Viewport, 1.0,
                    "高于视口的卡片应底部对齐，而不是顶部对齐");
            }
            finally
            {
                await CloseAsync(harness);
            }
        }

        [Fact]
        public async Task Detach_ThenAddItems_DoesNotAutoScroll()
        {
            var harness = await CreateHarnessAsync();
            try
            {
                await AddItemsAsync(harness, 6);
                await WaitUntilAtEndAsync(harness, 250);
                await Task.Delay(300); // 越过节流窗口，确保无在途滚动

                await DispatcherHelper.InvokeAsync(() =>
                    Interaction.GetBehaviors(harness.ListBox).Remove(harness.Behavior));

                var offsetBefore = await DispatcherHelper.InvokeAsync(() => harness.ScrollViewer.VerticalOffset);

                await AddItemsAsync(harness, 4);
                await Task.Delay(500); // 若行为仍在监听，此时应已滚到底

                var offsetAfter = await DispatcherHelper.InvokeAsync(() => harness.ScrollViewer.VerticalOffset);
                var gap = await GetGapAsync(harness);

                offsetAfter.Should().BeApproximately(offsetBefore, 1.0, "分离后不应再自动滚动");
                gap.Should().BeGreaterThan(1.0, "新增条目应扩大可滚动高度而不改变偏移量");
            }
            finally
            {
                await CloseAsync(harness);
            }
        }

        [Fact]
        public async Task UserScrollToMiddle_LayoutNoise_DoesNotSnapToBottom()
        {
            var harness = await CreateHarnessAsync();
            try
            {
                await AddItemsAsync(harness, 8);
                await WaitUntilAtEndAsync(harness, MinScrollableForEightItems);
                await Task.Delay(300); // 越过追加产生的节流窗口

                var middleOffset = await DispatcherHelper.InvokeAsync(() =>
                    SimulateUserScroll(harness, harness.ScrollViewer.ScrollableHeight * 0.4));

                // 持续制造布局噪声：模拟拖条期间的滚动条视觉刷新与虚拟化估高替换
                for (int i = 0; i < 8; i++)
                {
                    await DispatcherHelper.InvokeAsync(() => harness.ListBox.UpdateLayout());
                    await Task.Delay(100);
                }

                var state = await DispatcherHelper.InvokeAsync(() =>
                    (Offset: harness.ScrollViewer.VerticalOffset,
                     Gap: harness.ScrollViewer.ScrollableHeight - harness.ScrollViewer.VerticalOffset));

                state.Offset.Should().BeApproximately(middleOffset, 2.0,
                    "手动拖动后的布局变化不得把滚动条弹回底部");
                state.Gap.Should().BeGreaterThan(1.0, "未新增内容时应停留在用户选择的位置");
            }
            finally
            {
                await CloseAsync(harness);
            }
        }

        [Fact]
        public async Task UserScrollToMiddle_ThenAddItems_ScrollsToEnd()
        {
            var harness = await CreateHarnessAsync();
            try
            {
                await AddItemsAsync(harness, 8);
                await WaitUntilAtEndAsync(harness, MinScrollableForEightItems);
                await Task.Delay(300); // 越过追加产生的节流窗口

                // 用户刚手动滚动到中上位置，紧接着新日志到达：内容来源的跟随不受抑制窗口影响
                await DispatcherHelper.InvokeAsync(() =>
                    SimulateUserScroll(harness, harness.ScrollViewer.ScrollableHeight * 0.4));

                await AddItemsAsync(harness, 3);
                await WaitUntilAtEndAsync(harness, MinScrollableForElevenItems);

                var gap = await GetGapAsync(harness);
                gap.Should().BeLessThanOrEqualTo(1.0, "新日志到达时即使刚手动滚动过也应拉到底部");
            }
            finally
            {
                await CloseAsync(harness);
            }
        }
    }
}
