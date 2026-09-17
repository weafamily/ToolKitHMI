using System;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Xaml.Behaviors;
using Allinone.Globals;

namespace Allinone.Behaviors
{
    /// <summary>
    /// ListBox 自动滚动行为：数据源新增条目时自动滚动到最底部，确保最新数据始终可见。
    ///
    /// 与 DataGridAutoScrollBehavior 同一套时序保障：
    /// ① 节流——固定窗口（100ms）尾沿合并批量 Add 为至多一次滚动，避免日志风暴下
    ///    每次 Add 都强制列表完成一次"文本测量 + 布局 + 行容器回收重建"而占满 UI 线程；
    /// ② 智能滚动——仅当用户已处于（或接近）底部时才自动滚动；用户上翻查看历史时不打断其位置
    ///    （新条目照常插入，只是不强制拉回底部）。
    /// </summary>
    public class ListBoxAutoScrollBehavior : Behavior<ListBox>
    {
        private static readonly TimeSpan ScrollThrottleWindow = TimeSpan.FromMilliseconds(100);

        /// <summary>距底部小于该距离（约两行）视为"已处于底部"。</summary>
        private const double NearBottomTolerancePx = 48;

        private INotifyCollectionChanged? _notifier;
        private DispatcherThrottle? _throttle;

        protected override void OnAttached()
        {
            base.OnAttached();
            AssociatedObject.Loaded += OnListBoxLoaded;
        }

        protected override void OnDetaching()
        {
            AssociatedObject.Loaded -= OnListBoxLoaded;
            UnsubscribeFromSource();
            _throttle?.Dispose();
            _throttle = null;
            base.OnDetaching();
        }

        private void OnListBoxLoaded(object sender, RoutedEventArgs e)
        {
            SubscribeToSource();
        }

        private void SubscribeToSource()
        {
            UnsubscribeFromSource();

            if (AssociatedObject.ItemsSource is INotifyCollectionChanged observable)
            {
                _notifier = observable;
                _notifier.CollectionChanged += OnCollectionChanged;
                _throttle ??= new DispatcherThrottle(ScrollThrottleWindow, ScrollToEnd);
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
            // Add：单条/多条日志追加（BatchObservableCollection.AddRange 提交为单次多条目 Add）；
            // Reset：批量清空/裁剪——统一走节流器合并滚动，避免高频强制布局。
            if (e.Action is NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Reset)
            {
                _throttle?.Trigger();
            }
        }

        private void ScrollToEnd()
        {
            if (AssociatedObject.Items.Count == 0)
                return;

            var scrollViewer = FindVisualChild<ScrollViewer>(AssociatedObject);
            if (scrollViewer == null || !IsNearBottom(scrollViewer))
                return; // 用户已上翻查看历史：不打断其位置

            AssociatedObject.ScrollIntoView(AssociatedObject.Items[AssociatedObject.Items.Count - 1]);
        }

        /// <summary>判断滚动条是否已处于（或接近）底部。</summary>
        private static bool IsNearBottom(ScrollViewer scrollViewer)
        {
            if (scrollViewer.ScrollableHeight <= 0)
                return true;

            return scrollViewer.ScrollableHeight - scrollViewer.VerticalOffset < NearBottomTolerancePx;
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