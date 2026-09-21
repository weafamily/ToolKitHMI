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
    /// DataGrid 自动滚动行为：数据源新增条目时自动滚动到最底部，确保最新数据始终可见。
    ///
    /// 性能修复（2026-08-20）：
    /// ① 节流——原实现每条 CollectionChanged(Add) 都在 Loaded 优先级立即 BeginInvoke 一次
    ///    ScrollIntoView，批量日志风暴下每次滚动都强制 DataGrid 完成一次"文本测量 + 布局 +
    ///    行容器回收重建"，UI 线程被持续占满。现改 <see cref="DispatcherThrottle"/> 固定窗口
    ///    （100ms）尾沿节流：窗口内连续 Add 合并为至多一次滚动；Reset（批量提交）同样触发。
    /// ② 智能滚动——仅当用户已处于（或接近）底部时才自动滚动；用户上翻查看历史日志时
    ///    不打断其位置（新条目照常插入，只是不强制拉回底部）。
    /// </summary>
    public class DataGridAutoScrollBehavior : Behavior<DataGrid>
    {
        private static readonly TimeSpan ScrollThrottleWindow = TimeSpan.FromMilliseconds(100);

        /// <summary>距底部小于该距离（约两行）视为"已处于底部"。</summary>
        private const double NearBottomTolerancePx = 48;

        private INotifyCollectionChanged? _notifier;
        private DispatcherThrottle? _throttle;

        protected override void OnAttached()
        {
            base.OnAttached();
            AssociatedObject.Loaded += OnDataGridLoaded;
        }

        protected override void OnDetaching()
        {
            AssociatedObject.Loaded -= OnDataGridLoaded;
            UnsubscribeFromSource();
            _throttle?.Dispose();
            _throttle = null;
            base.OnDetaching();
        }

        private void OnDataGridLoaded(object sender, RoutedEventArgs e)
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
            // Add：单条/多条目日志（BatchObservableCollection.AddRange 提交为逐条 Add）；
            // Reset：整体替换/清空（ReplaceAll/ClearItemsBatch）——
            // 统一走节流器合并滚动，避免高频强制布局。
            // 头部裁剪（RemoveRangeBatch）已改为增量 Remove 通知（H-1），不触发滚动跟随：
            // 每次裁剪前必有一条新日志 Add 触发跟随，无需为裁剪单独滚动。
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
