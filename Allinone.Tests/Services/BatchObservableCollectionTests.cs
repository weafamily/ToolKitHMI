using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using Allinone.Globals;
using Allinone.Tests.TestInfrastructure;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// BatchObservableCollection 跨线程调度测试（P1-22）。
    /// 验证：后台线程操作集合为异步调度（不阻塞调用线程）——根治
    /// "UI 线程等待后台任务、后台任务同步 Invoke 等 UI"死锁；
    /// UI 线程直接操作路径回归。
    /// </summary>
    [Collection("WpfDispatcher")]
    public class BatchObservableCollectionTests
    {
        [Fact]
        public async Task AddRange_FromBackgroundThread_DoesNotDeadlock_WhenUiWaitsForBackgroundTask()
        {
            var collection = new BatchObservableCollection<int>();

            // 死锁回归场景：UI 线程等待后台任务完成，而后台任务向集合 AddRange。
            // 原实现：后台 AddRange 同步 Dispatcher.Invoke 等 UI 线程 → UI 等后台 → 死锁；
            // P1-22：BeginInvoke 异步调度 → 后台任务不阻塞 → UI await 正常完成。
            var backgroundTask = Task.Run(() =>
            {
                for (int i = 0; i < 100; i++)
                    collection.AddRange(new[] { i });
                return true;
            });

            // 模拟 UI 线程等待该后台任务（3s 超时：死锁时这里会超时失败）
            (await backgroundTask.WaitAsync(TimeSpan.FromSeconds(3))).Should().BeTrue(
                "后台 AddRange 不得阻塞（P1-22：异步调度，根治死锁）");

            // 异步调度后集合最终就绪（轮询等待 UI 队列排空）
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (collection.Count < 100 && DateTime.UtcNow < deadline)
                await Task.Delay(20);
            collection.Count.Should().Be(100, "异步调度后集合应最终包含全部元素");
        }

        [Fact]
        public async Task RemoveRangeBatch_FromBackgroundThread_AppliesEventually()
        {
            var collection = new BatchObservableCollection<int>();
            await DispatcherHelper.InvokeAsync(() =>
            {
                for (int i = 0; i < 10; i++) collection.Add(i);
            });
            collection.Should().HaveCount(10);

            // 后台线程触发批量裁剪（异步调度）
            await Task.Run(() => collection.RemoveRangeBatch(4));

            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (collection.Count > 6 && DateTime.UtcNow < deadline)
                await Task.Delay(20);
            collection.Should().HaveCount(6, "异步调度的批量移除应最终生效");
        }

        [Fact]
        public async Task AddRange_OnUiThread_AppliesSynchronously_Regression()
        {
            var collection = new BatchObservableCollection<int>();
            await DispatcherHelper.InvokeAsync(() =>
            {
                collection.AddRange(new[] { 1, 2, 3 });
                collection.AddRange(new[] { 4, 5 });
            });

            collection.Should().HaveCount(5, "UI 线程直接操作应同步生效（同步路径回归）");
        }

        [Fact]
        public async Task AddRange_RaisesPerItemAddEvents_WithCorrectIndices_NoReset()
        {
            var collection = new BatchObservableCollection<int>();
            await DispatcherHelper.InvokeAsync(() =>
            {
                int addEvents = 0;
                int resetEvents = 0;
                var addedValues = new List<int>();
                var addedIndexes = new List<int>();
                collection.CollectionChanged += (_, e) =>
                {
                    if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add)
                    {
                        addEvents++;
                        addedValues.Add((int)e.NewItems![0]!);
                        addedIndexes.Add(e.NewStartingIndex);
                    }
                    if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                        resetEvents++;
                };

                collection.AddRange(new[] { 10, 20, 30 });

                addEvents.Should().Be(3, "批量添加应逐条 Add 通知（WPF ListCollectionView 兼容）");
                addedValues.Should().Equal(10, 20, 30);
                addedIndexes.Should().Equal(new[] { 0, 1, 2 }, "逐条通知应携带正确索引");
                resetEvents.Should().Be(0, "不得触发 Reset（避免 DataGrid 全量重建跳转）");
            });
        }

        [Fact]
        public async Task RemoveRangeBatch_RaisesPerItemRemoveEvents_AtHeadIndex_NoReset()
        {
            var collection = new BatchObservableCollection<int>();
            await DispatcherHelper.InvokeAsync(() => collection.AddRange(new[] { 1, 2, 3, 4, 5 }));

            int removeEvents = 0;
            int resetEvents = 0;
            var removedValues = new List<int>();
            var removedIndexes = new List<int>();

            await DispatcherHelper.InvokeAsync(() =>
            {
                collection.CollectionChanged += (_, e) =>
                {
                    if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Remove)
                    {
                        removeEvents++;
                        removedValues.Add((int)e.OldItems![0]!);
                        removedIndexes.Add(e.OldStartingIndex);
                    }
                    if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                        resetEvents++;
                };

                collection.RemoveRangeBatch(2);
            });

            removeEvents.Should().Be(2, "头部裁剪应逐条 Remove 通知（H-1：增量移除）");
            removedValues.Should().Equal(new[] { 1, 2 }, "应移除头部元素");
            removedIndexes.Should().Equal(new[] { 0, 0 }, "头部裁剪的移除索引恒为 0（每次移除当时的首项）");
            resetEvents.Should().Be(0, "不得触发 Reset——否则 DataGrid 丢弃行容器全量重建，日志饱和后逐行卡顿");
            collection.Should().Equal(new[] { 3, 4, 5 }, "剩余元素应为原尾部元素");
        }

        [Fact]
        public async Task RemoveRangeBatch_CountNotLessThanCount_ClearsWithSingleReset()
        {
            var collection = new BatchObservableCollection<int>();
            await DispatcherHelper.InvokeAsync(() => collection.AddRange(new[] { 1, 2, 3 }));

            int resetEvents = 0;
            int removeEvents = 0;
            await DispatcherHelper.InvokeAsync(() =>
            {
                collection.CollectionChanged += (_, e) =>
                {
                    if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                        resetEvents++;
                    if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Remove)
                        removeEvents++;
                };

                collection.RemoveRangeBatch(3);
            });

            collection.Should().BeEmpty("count >= Count 时应整体清空");
            resetEvents.Should().Be(1, "整体清空保持单次 Reset 语义（DataGrid 单次重建）");
            removeEvents.Should().Be(0, "整体清空路径不产生逐条 Remove 通知");
        }

        [Fact]
        public async Task ReplaceAll_OnUiThread_ReplacesContentWithSingleReset()
        {
            var collection = new BatchObservableCollection<int>();
            await DispatcherHelper.InvokeAsync(() => collection.AddRange(new[] { 1, 2, 3 }));

            int resetEvents = 0;
            int addEvents = 0;
            await DispatcherHelper.InvokeAsync(() =>
            {
                ((System.Collections.Specialized.INotifyCollectionChanged)collection).CollectionChanged += (_, e) =>
                {
                    if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                        resetEvents++;
                    if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add)
                        addEvents++;
                };

                collection.ReplaceAll(new[] { 10, 20, 30, 40 });
            });

            collection.Should().HaveCount(4, "替换后应包含新元素");
            collection.Should().Equal(new[] { 10, 20, 30, 40 }, "旧元素应被完全替换");
            resetEvents.Should().Be(1, "替换应仅触发一次 Reset（单次重建）");
            addEvents.Should().Be(0, "不得触发逐条 Add（避免 DataGrid 逐行创建闪烁）");
        }

        [Fact]
        public async Task ReplaceAll_WithEmptyList_ClearsExistingWithSingleReset()
        {
            var collection = new BatchObservableCollection<int>();
            await DispatcherHelper.InvokeAsync(() => collection.AddRange(new[] { 1, 2, 3 }));

            int resetEvents = 0;
            await DispatcherHelper.InvokeAsync(() =>
            {
                ((System.Collections.Specialized.INotifyCollectionChanged)collection).CollectionChanged += (_, e) =>
                {
                    if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                        resetEvents++;
                };

                collection.ReplaceAll(Array.Empty<int>());
            });

            collection.Should().BeEmpty("空列表替换应清空集合");
            resetEvents.Should().Be(1, "清空替换应触发一次 Reset");
        }
    }
}
