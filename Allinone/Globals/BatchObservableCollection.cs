using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Allinone.Services.Logging;

namespace Allinone.Globals
{
    /// <summary>
    /// 支持批量操作的 ObservableCollection。
    /// 通知策略：批量变形（添加/头部裁剪）对内静默完成、对外<b>逐条</b>发出增量
    /// Add/Remove 通知（WPF ListCollectionView 不支持范围通知，而 Reset 会让 DataGrid
    /// 丢弃全部行容器重建、重置滚动与选中态）；仅整体替换/清空使用单次 Reset。
    /// 线程安全：所有修改操作自动调度到 UI 线程，防止跨线程操作导致的异常。
    /// </summary>
    /// <typeparam name="T">集合元素类型</typeparam>
    public class BatchObservableCollection<T> : ObservableCollection<T>
    {
        // M-13 修复：使用计数器替代 bool，支持嵌套批量操作
        private int _suppressCount;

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
                catch (Exception ex)
                {
                    // 非容忍语境（AGENTS §5.2）：无 UI 上下文/应用关闭期访问 Application.Dispatcher 失败时
                    // 降级为无 Dispatcher（操作直接执行）；致命异常重新抛出，其余经静态兜底日志记录
                    if (FatalExceptionClassifier.IsFatal(ex)) throw;
                    try { LogService.DefaultInstance?.Error(ex, "[BatchObservableCollection] 获取 Dispatcher 失败"); }
                    catch (Exception) { } // 日志兜底（AGENTS §5.2.1-4）
                    _dispatcher = null;
                }
                return _dispatcher;
            }
        }

        /// <summary>
        /// 判断当前是否在 UI 线程上执行。
        /// P1-22：无 Application（无 UI 上下文）时直接执行并记录提示——
        /// 无绑定场景直接修改安全；有绑定但无 Application 的罕见场景可诊断。
        /// </summary>
        private bool CheckAccess()
        {
            var disp = Dispatcher;
            if (disp == null)
            {
                // 规则 6.4：无 DI 构造通道的基础设施类经 LogService.DefaultInstance 静态兜底统一走 ILogService
                try
                {
                    LogService.DefaultInstance?.Debug(
                        "[BatchObservableCollection] 无 Application/Dispatcher 上下文——操作直接执行（跨线程修改需自行保证线程安全）");
                }
                catch (Exception) { } // 日志兜底（AGENTS §5.2.1-4）
                return true;
            }
            return disp.CheckAccess();
        }

        /// <summary>
        /// P1-22：跨线程修改统一异步调度到 UI 线程（BeginInvoke）。
        /// 原同步 Dispatcher.Invoke 在"UI 线程等待后台任务、后台任务调集合"场景互相等待死锁；
        /// BeginInvoke 不阻塞调用线程（根治死锁），同优先级 FIFO 保持操作顺序；
        /// lambda 内 try/catch 隔离（fire-and-forget 异常可诊断，不产生未观察异常）。
        /// </summary>
        private void InvokeOnUiThread(Action action)
        {
            var disp = Dispatcher;
            if (disp == null)
            {
                // 无 UI 上下文：直接执行（与 CheckAccess 的 null 分支一致）
                try { action(); }
                catch (Exception ex)
                {
                    // 规则 6.4：统一走 ILogService（静态兜底），Error 含完整堆栈（6.3）
                    try { LogService.DefaultInstance?.Error(ex, "[BatchObservableCollection] 无上下文直接执行异常"); }
                    catch (Exception) { } // 日志兜底（AGENTS §5.2.1-4）
                }
                return;
            }

            disp.BeginInvoke(new Action(() =>
            {
                try { action(); }
                catch (Exception ex)
                {
                    try { LogService.DefaultInstance?.Error(ex, "[BatchObservableCollection] UI 线程操作异常"); }
                    catch (Exception) { } // 日志兜底（AGENTS §5.2.1-4）
                }
            }), DispatcherPriority.Background);
        }

        /// <summary>
        /// 批量添加元素，仅在全部添加完成后触发通知。
        /// <para>
        /// 通知语义（2026-08-20 优化）：条目静默插入后<b>逐条触发 Add 通知（带正确索引）</b>。
        /// 相比 Reset：DataGrid 不重建已实现行容器（旧行不动，无跳转/闪烁）；
        /// 相比多条目范围 Add：WPF ListCollectionView 不支持范围通知
        /// （ValidateCollectionChangedEventArgs 抛 NotSupportedException），逐条 Add 是框架支持且
        /// 布局合并代价最低的方式——同一 Dispatcher 回调内的连续 Add 会在单帧内完成布局。
        /// 自动调度到 UI 线程执行，确保线程安全（P1-22：异步调度，不阻塞调用线程）。
        /// </para>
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
                InvokeOnUiThread(() => AddRangeInternal(list));
            }
        }

        private void AddRangeInternal(List<T> list)
        {
            int startIndex = Count;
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

            // 逐条 Add 通知（含索引）：ListCollectionView 兼容；DataGrid 仅为新增行生成容器；
            // 同一调用内连续通知在单帧内合并布局，配合上层的定频冲刷与滚动节流实现平滑跟随。
            for (int i = 0; i < list.Count; i++)
            {
                OnCollectionChanged(new NotifyCollectionChangedEventArgs(
                    NotifyCollectionChangedAction.Add, list[i], startIndex + i));
            }
        }

        /// <summary>
        /// 批量清空元素，仅触发一次 Reset 通知。
        /// 自动调度到 UI 线程执行，确保线程安全（P1-22：异步调度，不阻塞调用线程）。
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
                InvokeOnUiThread(ClearItemsBatchInternal);
            }
        }

        /// <summary>
        /// 原子替换：清空旧元素 + 添加新元素，仅触发一次 Reset 通知。
        /// 相比 Clear + AddRange 两步操作（先闪空白再填充），ReplaceAll 在单次布局中完成
        /// 全量替换——DataGrid 仅重建一次行容器，无中间空白闪烁。
        /// 自动调度到 UI 线程执行，确保线程安全（P1-22：异步调度，不阻塞调用线程）。
        /// </summary>
        /// <param name="items">要替换的新元素集合</param>
        public void ReplaceAll(IEnumerable<T> items)
        {
            var list = items.ToList();

            if (CheckAccess())
            {
                ReplaceAllInternal(list);
            }
            else
            {
                InvokeOnUiThread(() => ReplaceAllInternal(list));
            }
        }

        private void ReplaceAllInternal(List<T> list)
        {
            Interlocked.Increment(ref _suppressCount);
            try
            {
                // 直接操作内部列表——不触发任何 item 级通知
                Items.Clear();
                foreach (var item in list)
                    Items.Add(item);
            }
            finally
            {
                Interlocked.Decrement(ref _suppressCount);
            }

            // 单次批量通知：Count + Item[] + Reset → DataGrid 单次重建
            OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Count"));
            OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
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
        /// 批量移除前 count 个元素（日志/报文列表超上限时的头部裁剪）。
        /// <para>
        /// 通知语义（H-1 修复）：条目内部移除后<b>逐条触发 Remove 通知（索引恒为 0，携带被移除项）</b>，
        /// 与 <see cref="AddRange"/> 的逐条 Add 通知对称。相比 Reset：DataGrid 不丢弃已实现行容器
        /// 重建（Reset 会令虚拟化失效、滚动位置与选中态被重置）——日志饱和后每新增一行都要裁剪一次，
        /// 逐行 Reset 是 UI 卡顿的主因；相比多条目范围 Remove：WPF ListCollectionView 不支持范围通知
        /// （ValidateCollectionChangedEventArgs 抛 NotSupportedException）。逐条通知语义与
        /// ObservableCollection.RemoveItem 一致（先改内部列表、再发 Remove 通知）。
        /// 自动调度到 UI 线程执行，确保线程安全（P1-22：异步调度，不阻塞调用线程）。
        /// </para>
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
                InvokeOnUiThread(() => RemoveRangeBatchInternal(count));
            }
        }

        private void RemoveRangeBatchInternal(int count)
        {
            if (count >= Count)
            {
                ClearItemsBatchInternal();
                return;
            }

            // H-1：逐条增量移除——Items.RemoveAt 直接作用于内部列表（不经过 RemoveItem 重写、
            // 无自动通知），随后手工补发与 ObservableCollection.RemoveItem 等价的 Remove 通知
            // （携被移除项、索引恒为 0：每次都移除当时的首项）。监听方（DataGrid）按增量移除
            // 处理，不重建行容器，也无需 _suppressCount 抑制中间通知。
            for (int i = 0; i < count; i++)
            {
                var removed = Items[0];
                Items.RemoveAt(0);
                OnCollectionChanged(new NotifyCollectionChangedEventArgs(
                    NotifyCollectionChangedAction.Remove, removed, 0));
            }

            // 与 ObservableCollection.RemoveItem 对齐的派生属性通知：批量结束后发一次即可
            OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Count"));
            OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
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
                InvokeOnUiThread(() => base.InsertItem(index, item));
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
                InvokeOnUiThread(() => base.RemoveItem(index));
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
                InvokeOnUiThread(() => base.SetItem(index, item));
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
                InvokeOnUiThread(base.ClearItems);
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
                InvokeOnUiThread(() => base.MoveItem(oldIndex, newIndex));
            }
        }
    }
}
