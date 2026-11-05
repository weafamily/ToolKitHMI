using System;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Xaml.Behaviors;
using Allinone.Globals;

namespace Allinone.Behaviors
{
    /// <summary>
    /// ListBox 自动滚动行为：只在“有新日志上屏 / 卡片原地长高”时滚动到最底部。
    ///
    /// 实现要点：
    /// ① 触发源只认<b>内容变化</b>，用待跟随标志（<see cref="_pendingFollow"/>）表示：
    ///    - 集合 Add/Reset（新日志上屏）；
    ///    - ScrollViewer 的 extent 增长（Pending 行按 PendingId 原地补全长高，不产生 CollectionChanged）。
    ///    布局结束（LayoutUpdated）只在“仍有待跟随内容”时补触发，<b>不再因为距底 &gt; 1px 就滚动</b>——
    ///    否则手动拖动滚动条时，虚拟化估高替换、滚动条自身视觉状态刷新等布局噪声都会把用户拉回底部。
    /// ② 用户手动滚动（滚轮/键盘导航/拖拽滚动条）会记录时间戳；紧随其后的 extent 变化视为
    ///    虚拟化估高噪声而不标记待跟随（<see cref="UserScrollSuppressionMs"/>），所以拖动松手后不会弹回底部。
    ///    新日志（集合 Add/Reset）不受该抑制影响：即使停在中上位置，新日志到达仍会拉到底部。
    /// ③ 落点用 ScrollToEnd() 而非 ScrollIntoView：后者对高于视口的卡片只把卡片顶部对齐视口。
    ///    像素虚拟化下未实现条目按“估高”参与 extent，故循环“布局 → ScrollToEnd”
    ///    （最多 8 轮、距底 ≤1px 即停）直到停在真实末尾。
    ///
    /// 节流：固定窗口（100ms）尾沿合并批量通知为至多一次滚动，避免日志风暴下每次追加都强制
    /// 完成一次“文本测量 + 布局 + 行容器回收重建”而占满 UI 线程。
    /// </summary>
    public class ListBoxAutoScrollBehavior : Behavior<ListBox>
    {
        private static readonly TimeSpan ScrollThrottleWindow = TimeSpan.FromMilliseconds(100);

        /// <summary>单次滚动最多“布局 → ScrollToEnd”轮数（估高纠偏可能需要多轮才能收敛）。</summary>
        private const int MaxScrollPasses = 8;

        /// <summary>距底部小于该距离视为“已处于末尾”，不再补滚。</summary>
        private const double AtEndTolerancePx = 1.0;

        /// <summary>用户手动滚动后的抑制窗口：窗口内的 extent 变化视为虚拟化估高噪声，不作为跟随信号。</summary>
        private const long UserScrollSuppressionMs = 600;

        private INotifyCollectionChanged? _notifier;
        private DispatcherThrottle? _throttle;
        private ScrollViewer? _scrollViewer;
        private ScrollBar? _verticalScrollBar;

        /// <summary>存在尚未滚到末尾的新内容（集合新增或卡片长高）。</summary>
        private bool _pendingFollow;

        /// <summary>待跟随内容是否来自集合新增（新日志不受用户滚动抑制影响，必须跟随）。</summary>
        private bool _pendingFromContent;

        /// <summary>最近一次用户手动滚动的时刻（Environment.TickCount64，单调递增）。</summary>
        private long _lastUserScrollAtMs = long.MinValue / 2;

        protected override void OnAttached()
        {
            base.OnAttached();
            // 节流器与数据源无关：即使 ItemsSource 绑定晚于 Loaded，extent 增长路径也能跟随。
            // 优先级用 Loaded（高于 Background/ContextIdle）：日志风暴下布局（Render）持续排队时，
            // ContextIdle 会被长期饿死，自动滚动迟迟不执行。
            _throttle = new DispatcherThrottle(ScrollThrottleWindow, ScrollToEnd, DispatcherPriority.Loaded);
            AssociatedObject.Loaded += OnListBoxLoaded;
            AssociatedObject.LayoutUpdated += OnLayoutUpdated;
            AssociatedObject.PreviewMouseWheel += OnPreviewMouseWheel;
            AssociatedObject.PreviewKeyDown += OnPreviewKeyDown;
        }

        protected override void OnDetaching()
        {
            AssociatedObject.Loaded -= OnListBoxLoaded;
            AssociatedObject.LayoutUpdated -= OnLayoutUpdated;
            AssociatedObject.PreviewMouseWheel -= OnPreviewMouseWheel;
            AssociatedObject.PreviewKeyDown -= OnPreviewKeyDown;
            UnsubscribeFromSource();
            DetachScrollViewer();
            _throttle?.Dispose();
            _throttle = null;
            base.OnDetaching();
        }

        private void OnListBoxLoaded(object sender, RoutedEventArgs e)
        {
            // 模板此时已应用：解析 ScrollViewer、挂接内容增长监听
            GetScrollViewer();
            SubscribeToSource();
        }

        private void SubscribeToSource()
        {
            UnsubscribeFromSource();

            if (AssociatedObject.ItemsSource is INotifyCollectionChanged observable)
            {
                _notifier = observable;
                _notifier.CollectionChanged += OnCollectionChanged;
            }
        }

        private void UnsubscribeFromSource()
        {
            if (_notifier != null)
            {
                _notifier.CollectionChanged -= OnCollectionChanged;
                _notifier = null;
            }
        }

        private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action is NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Reset)
            {
                // Loaded 早于模板应用时兜底：首次追加前再解析一次 ScrollViewer（幂等）
                GetScrollViewer();
                _pendingFollow = true;
                _pendingFromContent = true; // 新日志：不受用户滚动抑制影响
                _throttle?.Trigger();
            }
        }

        private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
        {
            if (_scrollViewer == null)
                return;

            // 内容变高（新条目 / Pending 原地补全 / 估高被真实高度替换）。
            // 用户刚手动滚动时，extent 变化多半是虚拟化估高替换，不能据此把用户拉回底部。
            if (e.ExtentHeightChange > 0 && !IsUserScrollRecent())
            {
                _pendingFollow = true;
                _pendingFromContent = false;
                _throttle?.Trigger();
            }
        }

        /// <summary>
        /// 布局结束后的补触发：仅在“仍有待跟随内容”时生效。
        /// 一次 ScrollToEnd 之后最后一张卡片才被实现、真实高度替换估高会让落点短一截，
        /// 这里负责把这次纠偏补上；不再以“距底 &gt; 1px”作为唯一条件，
        /// 避免拖条/视觉状态刷新等纯布局变化触发回弹。
        /// </summary>
        private void OnLayoutUpdated(object? sender, EventArgs e)
        {
            if (!_pendingFollow || _scrollViewer == null)
                return;

            if (_scrollViewer.ScrollableHeight - _scrollViewer.VerticalOffset > AtEndTolerancePx)
                _throttle?.Trigger();
        }

        private void ScrollToEnd()
        {
            if (!_pendingFollow)
                return;

            var scrollViewer = GetScrollViewer();
            if (scrollViewer == null)
                return;

            if (AssociatedObject.Items.Count == 0)
            {
                _pendingFollow = false;
                return;
            }

            // 只有“估高噪声”来源的待跟随会被用户手动滚动抑制；新日志（内容来源）始终跟随。
            if (!_pendingFromContent && IsUserScrollRecent())
            {
                _pendingFollow = false;
                return;
            }

            for (int i = 0; i < MaxScrollPasses; i++)
            {
                AssociatedObject.UpdateLayout();
                scrollViewer.ScrollToEnd();

                if (scrollViewer.ScrollableHeight - scrollViewer.VerticalOffset <= AtEndTolerancePx)
                {
                    _pendingFollow = false;
                    return;
                }
            }

            // 8 轮仍未收敛（极端估高偏差）：保持待跟随，交给后续布局结束再补。
        }

        private ScrollViewer? GetScrollViewer()
        {
            if (_scrollViewer != null)
                return _scrollViewer;

            _scrollViewer = FindVisualChild<ScrollViewer>(AssociatedObject);
            if (_scrollViewer != null)
            {
                _scrollViewer.ScrollChanged += OnScrollChanged;

                // 只取 ScrollViewer 自己的模板部件：卡片里的 TextBox 也带内部滚动条，
                // 直接在 ListBox 视觉树里找会误订阅到卡片内部的滚动条。
                _verticalScrollBar = FindVerticalScrollBar(_scrollViewer);
                if (_verticalScrollBar != null)
                    _verticalScrollBar.Scroll += OnScrollBarScroll;
            }

            return _scrollViewer;
        }

        private void DetachScrollViewer()
        {
            if (_scrollViewer != null)
                _scrollViewer.ScrollChanged -= OnScrollChanged;

            if (_verticalScrollBar != null)
                _verticalScrollBar.Scroll -= OnScrollBarScroll;

            _scrollViewer = null;
            _verticalScrollBar = null;
        }

        // ---------------------------------------------------------- 用户手动滚动信号（仅用于噪声抑制）

        private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e) => MarkUserScroll();

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Up:
                case Key.Down:
                case Key.PageUp:
                case Key.PageDown:
                case Key.Home:
                case Key.End:
                    MarkUserScroll();
                    break;
            }
        }

        private void OnScrollBarScroll(object? sender, ScrollEventArgs e) => MarkUserScroll();

        private void MarkUserScroll() => _lastUserScrollAtMs = Environment.TickCount64;

        private bool IsUserScrollRecent() =>
            Environment.TickCount64 - _lastUserScrollAtMs < UserScrollSuppressionMs;

        // ---------------------------------------------------------- 视觉树查找

        private static ScrollBar? FindVerticalScrollBar(ScrollViewer scrollViewer)
        {
            var named = scrollViewer.Template?.FindName("PART_VerticalScrollBar", scrollViewer) as ScrollBar;
            if (named != null)
                return named;

            return FindVerticalTemplateBar(scrollViewer, scrollViewer);
        }

        private static ScrollBar? FindVerticalTemplateBar(DependencyObject root, ScrollViewer owner)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is ScrollBar bar && bar.Orientation == Orientation.Vertical && bar.TemplatedParent == owner)
                    return bar;

                var found = FindVerticalTemplateBar(child, owner);
                if (found != null)
                    return found;
            }
            return null;
        }

        private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T typed)
                    return typed;

                var descendant = FindVisualChild<T>(child);
                if (descendant != null)
                    return descendant;
            }
            return null;
        }
    }
}