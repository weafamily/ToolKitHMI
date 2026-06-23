using System;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Xaml.Behaviors;

namespace ToolKitHMI.Behaviors
{
    /// <summary>
    /// DataGrid 自动滚动行为：当数据源添加新条目时，
    /// 垂直滚动条自动滚动到最底部，确保最新数据始终可见。
    ///
    /// 使用方式：
    /// <![CDATA[
    /// <DataGrid ItemsSource="{Binding DiagnosticLog}">
    ///     <i:Interaction.Behaviors>
    ///         <behaviors:DataGridAutoScrollBehavior />
    ///     </i:Interaction.Behaviors>
    /// </DataGrid>
    /// ]]>
    /// </summary>
    public class DataGridAutoScrollBehavior : Behavior<DataGrid>
    {
        private INotifyCollectionChanged? _notifier;

        protected override void OnAttached()
        {
            base.OnAttached();
            AssociatedObject.Loaded += OnDataGridLoaded;
        }

        protected override void OnDetaching()
        {
            AssociatedObject.Loaded -= OnDataGridLoaded;
            UnsubscribeFromSource();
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
            if (e.Action == NotifyCollectionChangedAction.Add && AssociatedObject.Items.Count > 0)
            {
                // 延迟一帧确保 DataGrid 布局已完成新行渲染
                AssociatedObject.Dispatcher.BeginInvoke(new Action(() =>
                {
                    var lastIndex = AssociatedObject.Items.Count - 1;
                    AssociatedObject.ScrollIntoView(AssociatedObject.Items[lastIndex]);
                }), System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }
    }
}
