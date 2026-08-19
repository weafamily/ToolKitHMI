using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using ToolKitHMI.Globals;
using ToolKitHMI.Tests.TestInfrastructure;
using Xunit;

namespace ToolKitHMI.Tests.Services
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
    }
}
