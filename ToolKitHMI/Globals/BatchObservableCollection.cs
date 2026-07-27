using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace ToolKitHMI.Globals
{
    /// <summary>
    /// 支持批量操作的 ObservableCollection，在批量添加/清除时仅触发一次 CollectionChanged 通知，
    /// 避免频繁更新 UI 导致的卡滞问题。
    /// 线程安全：所有修改操作自动调度到 UI 线程，防止跨线程操作导致的异常。
    /// </summary>
    /// <typeparam name="T">集合元素类型</typeparam>
    public class BatchObservableCollection<T> : ObservableCollection<T>
    {
        // M-13 修复：使用计数器替代 bool，支持嵌套批量操作
        private int _suppressCount;
        private readonly object _lock = new();

        private Dispatcher? _dispatcher;

        /// <summary>
        /// 获取与集合关联的 Dispatcher（用于跨线程安全更新）。
        /// 延迟初始化：首次访问时从 Application.Current 获取，避免在非 UI 线程构造时失败。
        /// </summary>
        private Dispatcher? Dispatcher
        {
            get
            {
                if (_dispatcher != null) return _dispatcher;
                try
                {
                    _dispatcher = Application.Current?.Dispatcher;
                }
                catch { _dispatcher = null; }
                return _dispatcher;
            }
        }

        /// <summary>
        /// 判断当前是否在 UI 线程上执行。
        /// </summary>
        private bool CheckAccess()
        {
            var disp = Dispatcher;
            return disp == null || disp.CheckAccess();
        }

        /// <summary>
        /// 批量添加元素，仅在全部添加完成后触发一次通知。
        /// 自动调度到 UI 线程执行，确保线程安全。
        /// </summary>
        /// <param name="items">要添加的元素集合</param>
        public void AddRange(IEnumerable<T> items)
        {
            var list = items.ToList();
            if (list.Count == 0) return;

            if (CheckAccess())
            {
                AddRangeInternal(list);
            }
            else
            {
                var disp = Dispatcher;
                if (disp == null) return;
                disp.Invoke(() => AddRangeInternal(list), DispatcherPriority.Background);
            }
        }

        private void AddRangeInternal(List<T> list)
        {
            Interlocked.Increment(ref _suppressCount);
            try
            {
                foreach (var item in list)
                    Items.Add(item);
            }
            finally
            {
                Interlocked.Decrement(ref _suppressCount);
            }

            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }

        /// <summary>
        /// 批量清空元素，仅触发一次 Reset 通知。
        /// 自动调度到 UI 线程执行，确保线程安全。
        /// </summary>
        public void ClearItemsBatch()
        {
            if (Count == 0) return;

            if (CheckAccess())
            {
                ClearItemsBatchInternal();
            }
            else
            {
                var disp = Dispatcher;
                if (disp == null) return;
                disp.Invoke(ClearItemsBatchInternal, DispatcherPriority.Background);
            }
        }

        private void ClearItemsBatchInternal()
        {
            Interlocked.Increment(ref _suppressCount);
            try
            {
                ClearItems();
            }
            finally
            {
                Interlocked.Decrement(ref _suppressCount);
            }

            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }

        /// <summary>
        /// 批量移除前 count 个元素，仅触发一次 Reset 通知。
        /// 避免 RemoveAt(0) 循环逐条移除产生 N 次 CollectionChanged 通知风暴。
        /// 自动调度到 UI 线程执行，确保线程安全。
        /// </summary>
        /// <param name="count">要移除的元素数量（从头部开始）</param>
        public void RemoveRangeBatch(int count)
        {
            if (count <= 0 || Count == 0) return;

            if (CheckAccess())
            {
                RemoveRangeBatchInternal(count);
            }
            else
            {
                var disp = Dispatcher;
                if (disp == null) return;
                disp.Invoke(() => RemoveRangeBatchInternal(count), DispatcherPriority.Background);
            }
        }

        private void RemoveRangeBatchInternal(int count)
        {
            if (count >= Count)
            {
                ClearItemsBatchInternal();
                return;
            }

            Interlocked.Increment(ref _suppressCount);
            try
            {
                for (int i = 0; i < count; i++)
                    Items.RemoveAt(0);
            }
            finally
            {
                Interlocked.Decrement(ref _suppressCount);
            }

            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }

        /// <summary>
        /// 重写基类通知，支持通过 <see cref="_suppressCount"/> 抑制中间通知。
        /// M-13 修复：使用计数器支持嵌套批量操作。
        /// </summary>
        protected override void OnCollectionChanged(NotifyCollectionChangedEventArgs e)
        {
            if (_suppressCount == 0)
                base.OnCollectionChanged(e);
        }

        protected override void InsertItem(int index, T item)
        {
            if (CheckAccess())
            {
                base.InsertItem(index, item);
            }
            else
            {
                var disp = Dispatcher;
                if (disp == null) return;
                disp.Invoke(() => base.InsertItem(index, item));
            }
        }

        protected override void RemoveItem(int index)
        {
            if (CheckAccess())
            {
                base.RemoveItem(index);
            }
            else
            {
                var disp = Dispatcher;
                if (disp == null) return;
                disp.Invoke(() => base.RemoveItem(index));
            }
        }

        protected override void SetItem(int index, T item)
        {
            if (CheckAccess())
            {
                base.SetItem(index, item);
            }
            else
            {
                var disp = Dispatcher;
                if (disp == null) return;
                disp.Invoke(() => base.SetItem(index, item));
            }
        }

        protected override void ClearItems()
        {
            if (CheckAccess())
            {
                base.ClearItems();
            }
            else
            {
                var disp = Dispatcher;
                if (disp == null) return;
                disp.Invoke(base.ClearItems);
            }
        }

        protected override void MoveItem(int oldIndex, int newIndex)
        {
            if (CheckAccess())
            {
                base.MoveItem(oldIndex, newIndex);
            }
            else
            {
                var disp = Dispatcher;
                if (disp == null) return;
                disp.Invoke(() => base.MoveItem(oldIndex, newIndex));
            }
        }
    }
}
