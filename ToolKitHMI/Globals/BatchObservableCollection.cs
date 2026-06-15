using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;

namespace ToolKitHMI.Globals
{
    /// <summary>
    /// 支持批量操作的 ObservableCollection，在批量添加/清除时仅触发一次 CollectionChanged 通知，
    /// 避免频繁更新 UI 导致的卡滞问题。
    /// </summary>
    /// <typeparam name="T">集合元素类型</typeparam>
    public class BatchObservableCollection<T> : ObservableCollection<T>
    {
        private bool _suppressNotification;

        /// <summary>
        /// 批量添加元素，仅在全部添加完成后触发一次通知。
        /// </summary>
        /// <param name="items">要添加的元素集合</param>
        public void AddRange(IEnumerable<T> items)
        {
            // 先转为列表，避免多次枚举及在通知时使用快照
            var list = items.ToList();
            if (list.Count == 0) return;

            _suppressNotification = true;
            foreach (var item in list)
                Items.Add(item);
            _suppressNotification = false;

            // 批量添加完成后，使用 Reset 触发全量刷新通知，
            // 避免 ListCollectionView 不支持范围 Add 操作导致的 NotSupportedException
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }

        /// <summary>
        /// 批量清空元素，仅触发一次 Reset 通知。
        /// </summary>
        public void ClearItemsBatch()
        {
            if (Count == 0) return;

            _suppressNotification = true;
            ClearItems();
            _suppressNotification = false;

            // 清空完成后，一次性触发 Reset 通知
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }

        /// <summary>
        /// 重写基类通知，支持通过 <see cref="_suppressNotification"/> 抑制中间通知。
        /// </summary>
        protected override void OnCollectionChanged(NotifyCollectionChangedEventArgs e)
        {
            if (!_suppressNotification)
                base.OnCollectionChanged(e);
        }
    }
}
