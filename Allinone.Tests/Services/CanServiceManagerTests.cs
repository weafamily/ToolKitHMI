using System;
using System.Collections.Generic;
using System.Reflection;
using FluentAssertions;
using Moq;
using Allinone.Models;
using Allinone.Models.Can;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Manager;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// CanServiceManager.GetConnectionSnapshot 单元测试（P0-1 修复）。
    /// 验证快照 API 对内部降级状态的封装：
    /// 1. 构造期驱动初始化失败（_currentService == null）→ Unavailable 快照，不抛异常；
    /// 2. 正常连接 → 返回通道号与通道名；
    /// 3. 查询抛异常 → 返回安全默认值，不向调用方外泄异常。
    /// </summary>
    public class CanServiceManagerTests
    {
        private readonly Mock<ICanServiceFactory> _factoryMock = new(MockBehavior.Strict);
        private readonly Mock<ICanService> _serviceMock = new(MockBehavior.Loose);

        public CanServiceManagerTests()
        {
            _serviceMock.SetupGet(s => s.IsDisposed).Returns(false);
            _serviceMock.Setup(s => s.GetConnectedChannels()).Returns(Array.Empty<int>());
        }

        [Fact]
        public void BusError_ThrowingSubscriber_DoesNotEscapeOrBlockManagerSubscribers()
        {
            // 先附加 ICanBusErrorSource，再访问 Object（Moq 要求接口在 Object 初始化前附加）
            var source = _serviceMock.As<ICanBusErrorSource>();
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));

            using var manager = new CanServiceManager(_factoryMock.Object, null);
            bool secondCalled = false;
            manager.BusError += (_, _) => throw new InvalidOperationException("ui subscriber boom");
            manager.BusError += (_, _) => secondCalled = true;

            var error = new CanBusError(0, 0, CanBusErrorKind.ErrorFrame, 0x1);
            var act = () => source.Raise(s => s.BusError += null, _serviceMock.Object, error);

            act.Should().NotThrow();
            secondCalled.Should().BeTrue();
        }

        [Fact]
        public void BusRecoveryStateChanged_ThrowingSubscriber_DoesNotBlockOthers()
        {
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));

            using var manager = new CanServiceManager(_factoryMock.Object, null);
            bool secondCalled = false;
            manager.BusRecoveryStateChanged += (_, _) => throw new InvalidOperationException("ui subscriber boom");
            manager.BusRecoveryStateChanged += (_, _) => secondCalled = true;

            // 事件由 BusOff 恢复循环内部触发，这里直接调用私有触发方法验证派发隔离。
            var raise = typeof(CanServiceManager).GetMethod(
                "RaiseBusRecoveryEvent", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var act = () => raise.Invoke(manager, new object[]
            {
                new CanBusRecoveryEvent(0, CanBusRecoveryStatus.Recovering, 1, "test"),
            });

            act.Should().NotThrow();
            secondCalled.Should().BeTrue();
        }

        [Fact]
        public void GetConnectionSnapshot_WhenFactoryInitializationFailed_ReturnsUnavailable()
        {
            // 模拟驱动加载失败：工厂抛异常 → Manager 构造期降级为 _currentService = null
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER))
                .Throws(new InvalidOperationException("驱动加载失败"));

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            var snapshot = manager.GetConnectionSnapshot();

            snapshot.IsAvailable.Should().BeFalse();
            snapshot.IsConnected.Should().BeFalse();
            snapshot.Channel.Should().Be(-1);
            snapshot.ChannelName.Should().Be("—");
            snapshot.DriverType.Should().Be(CanHardwareType.KVASER);
        }

        [Fact]
        public void GetConnectionSnapshot_WhenConnected_ReturnsChannelAndName()
        {
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.GetConnectedChannel()).Returns(2);
            _serviceMock.Setup(s => s.GetAvailableChannels())
                .Returns(new List<CanChannelInfo> { new() { ChannelValue = 2, ChannelName = "CH2" } });

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            var snapshot = manager.GetConnectionSnapshot();

            snapshot.IsAvailable.Should().BeTrue();
            snapshot.IsConnected.Should().BeTrue();
            snapshot.Channel.Should().Be(2);
            snapshot.ChannelName.Should().Be("CH2");
        }

        [Fact]
        public void GetConnectionSnapshot_WhenQueryThrows_ReturnsSafeDefault()
        {
            // 服务存在但状态查询抛异常（如驱动句柄异常）→ 返回安全默认值而非外泄异常
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.GetConnectedChannel())
                .Throws(new InvalidOperationException("服务未初始化"));

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            var snapshot = manager.GetConnectionSnapshot();

            snapshot.IsAvailable.Should().BeTrue();   // 服务本身可用，仅查询失败
            snapshot.IsConnected.Should().BeFalse();
            snapshot.Channel.Should().Be(-1);
            snapshot.ChannelName.Should().Be("—");
        }

        [Fact]
        public void GetConnectionSnapshot_WhenDisconnected_ReturnsSafeDefault()
        {
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.GetConnectedChannel()).Returns(-1);

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            var snapshot = manager.GetConnectionSnapshot();

            snapshot.IsAvailable.Should().BeTrue();
            snapshot.IsConnected.Should().BeFalse();
            snapshot.Channel.Should().Be(-1);
            snapshot.ChannelName.Should().Be("—");
        }

        // ──────────────────────────── P0-3：发送队列 TCS 悬挂 ────────────────────────────

        [Fact]
        public async Task AsyncSend_QueueFull_OldestQueuedEntryCompletesFalse_WithoutHang()
        {
            // 阻塞发送 mock（感知取消令牌，模拟真实硬件行为）：
            // 消费循环持有 10 条在飞（限流信号量满）+ 1 条阻塞在信号量等待，其余填满队列。
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.AsyncTransmitDetailed(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))
                .Returns((CanMessage _, CancellationToken ct) => CreateGateTask(gate, ct));

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            await ConnectForSendAsync(manager);
            const int total = 12 + CanSendQueue.MaxCapacity;
            var sendTasks = new Task<bool>[total];

            // ── 阶段 1（饱和优先，消除竞态）：先入队 11 条，轮询等待消费者全部取走——
            // 10 条在飞持满限流信号量 + 1 条阻塞在信号量等待，消费者进入饱和态。
            // 原实现一次性入队 1012 条：填队与消费并发推进，淘汰数量随线程调度漂移
            // （稳态积压 989..1000 不等），固定断言 ≥999 在慢消费调度下偶发失败。
            const int saturation = 11;
            for (int i = 0; i < saturation; i++)
                sendTasks[i] = manager.AsyncSend(MakeMessage(i));
            await WaitUntilAsync(() => manager.PendingSendCount == 0, TimeSpan.FromSeconds(5));
            manager.PendingSendCount.Should().Be(0, "消费者应取走全部 11 条（10 在飞 + 1 限流阻塞）进入饱和态");

            // ── 阶段 2：饱和态下填满队列 + 第 1012 条触发显式淘汰（消费者已阻塞，数量确定）
            for (int i = saturation; i < total; i++)
                sendTasks[i] = manager.AsyncSend(MakeMessage(i));

            // 被淘汰的是"排队区最旧条目"= 第 12 条（前 11 条已被消费者持有），
            // 必定完成 false——不得悬挂
            var firstCompleted = await Task.WhenAny(sendTasks.Take(12)).WaitAsync(TimeSpan.FromSeconds(5));
            (await firstCompleted).Should().BeFalse();

            // 新条目仍在队列等待消费（未悬挂但未完成）
            sendTasks[total - 1].IsCompleted.Should().BeFalse();

            // 消费者饱和后队列稳定在容量上限（确定性：恰好淘汰 1 条）
            manager.PendingSendCount.Should().Be(CanSendQueue.MaxCapacity);

            // ── 释放发送门闩：在飞条目完成，队列自然排空。
            // 轮询等待排空与全部条目完成（AGENTS 12.2：禁止固定 Task.Delay 假设时序，
            // 全量测试并行负载下 ~1000 条排空可能超过固定 300ms）
            gate.SetResult(true);
            await WaitUntilAsync(() => manager.PendingSendCount == 0
                && sendTasks.All(t => t.IsCompleted), TimeSpan.FromSeconds(5));

            manager.PendingSendCount.Should().Be(0);
            var results = await Task.WhenAll(sendTasks).WaitAsync(TimeSpan.FromSeconds(5));
            results.Count(r => !r).Should().Be(1, "仅被淘汰的第 12 条返回 false，其余全部发送成功");
            results[11].Should().BeFalse("淘汰的必须是排队区最旧条目（第 12 条）");
        }

        // ──────────────────────────── P1-4：同通道发送有序 ────────────────────────────

        [Fact]
        public async Task SendAsync_SameChannel_SerializesInEnqueueOrder()
        {
            var sync = new object();
            int concurrent = 0, maxConcurrent = 0;
            var sent = new List<uint>();

            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.AsyncTransmitDetailed(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))
                .Returns<CanMessage, CancellationToken>(async (message, ct) =>
                {
                    lock (sync)
                    {
                        concurrent++;
                        if (concurrent > maxConcurrent) maxConcurrent = concurrent;
                    }
                    try
                    {
                        await Task.Delay(1, ct);
                        lock (sync) sent.Add(message.Id);
                        return TransmitResult.Ok();
                    }
                    finally
                    {
                        lock (sync) concurrent--;
                    }
                });

            using var manager = new CanServiceManager(_factoryMock.Object, null);
            await ConnectForSendAsync(manager);

            const int total = 40;
            var sends = Enumerable.Range(0, total).Select(i => manager.AsyncSend(MakeMessage(i))).ToArray();
            var results = await Task.WhenAll(sends).WaitAsync(TimeSpan.FromSeconds(10));

            results.Should().OnlyContain(r => r);
            maxConcurrent.Should().Be(1, "同一通道必须串行发送，不得出现在飞并发");
            sent.Should().Equal(Enumerable.Range(0, total).Select(i => (uint)i),
                "发送顺序必须与入队顺序一致");
        }

        [Fact]
        public async Task SendAsync_DifferentChannels_StillRunInParallel()
        {
            var sync = new object();
            int concurrent = 0, maxConcurrent = 0;
            var bothEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.AsyncTransmitDetailed(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))
                .Returns<CanMessage, CancellationToken>(async (_, ct) =>
                {
                    lock (sync)
                    {
                        concurrent++;
                        if (concurrent > maxConcurrent) maxConcurrent = concurrent;
                        if (concurrent >= 2) bothEntered.TrySetResult();
                    }
                    try
                    {
                        await bothEntered.Task.WaitAsync(ct);
                        return TransmitResult.Ok();
                    }
                    finally
                    {
                        lock (sync) concurrent--;
                    }
                });

            using var manager = new CanServiceManager(_factoryMock.Object, null);
            _serviceMock.Setup(s => s.AsyncConnect(It.IsAny<CanChannelConfig>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);
            (await manager.AsyncConnectChannel(new CanChannelConfig(0, 500000))).Should().BeTrue();
            (await manager.AsyncConnectChannel(new CanChannelConfig(1, 500000))).Should().BeTrue();

            var first = manager.AsyncSend(MakeMessage(1, 0));
            var second = manager.AsyncSend(MakeMessage(2, 1));

            await bothEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            (await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5)))
                .Should().OnlyContain(r => r);
            maxConcurrent.Should().BeGreaterThanOrEqualTo(2, "不同通道必须能够并行发送");
        }

        [Fact]
        public async Task CloseSnapshot_FailureRetryAndReconnect_AreScopedToGeneration()
        {
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            var error = new CanServiceException("canClose failed", -12);
            _serviceMock.SetupSequence(s => s.AsyncDisconnect(0, It.IsAny<CancellationToken>()))
                .ThrowsAsync(error).Returns(Task.CompletedTask).Returns(Task.CompletedTask);
            using var manager = new CanServiceManager(_factoryMock.Object);
            await ConnectForSendAsync(manager);
            var wait = TimeSpan.FromSeconds(3);
            var failed = await manager.AsyncCloseChannel(0, wait);
            failed.Stage.Should().Be(CanCloseStage.Failed);
            failed.Error.Should().BeSameAs(error);
            manager.GetCloseStatus(0).Should().Be(failed);
            var retry = await manager.AsyncCloseChannel(0, wait);
            retry.Stage.Should().Be(CanCloseStage.Closed);
            retry.Generation.Should().Be(failed.Generation);
            await ConnectForSendAsync(manager);
            manager.GetCloseStatus(0).Should().BeNull();
            var next = await manager.AsyncCloseChannel(0, wait);
            next.Generation.Should().BeGreaterThan(retry.Generation);
            next.Stage.Should().Be(CanCloseStage.Closed);
        }

        [Fact]
        public async Task Shutdown_DrainsSubmittedWriteAndRetriesOnlyUnconfirmedChannel()
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var write = new TaskCompletionSource<TransmitResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var channels = new List<int> { 0, 1 };
            var attempts = new List<int>();
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.GetConnectedChannels()).Returns(() => channels.ToArray());
            _serviceMock.Setup(s => s.AsyncTransmitDetailed(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))
                .Returns(() => { entered.TrySetResult(); return write.Task; });
            _serviceMock.Setup(s => s.AsyncDisconnect(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Returns<int, CancellationToken>((ch, _) =>
                {
                    attempts.Add(ch);
                    if (attempts.Count == 1) return Task.FromException(new CanServiceException("close failed"));
                    channels.Remove(ch);
                    return Task.CompletedTask;
                });
            var manager = new CanServiceManager(_factoryMock.Object, null);
            await ConnectForSendAsync(manager);
            var sending = manager.AsyncSend(MakeMessage(1));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var shutdown = manager.DisposeAsync().AsTask();
            manager.DisposeAsync().AsTask().Should().BeSameAs(shutdown);
            shutdown.IsCompleted.Should().BeFalse();
            attempts.Should().BeEmpty();
            write.SetResult(TransmitResult.Ok());
            (await sending).Should().BeTrue();
            await Assert.ThrowsAsync<AggregateException>(() => shutdown.WaitAsync(TimeSpan.FromSeconds(3)));
            await manager.DisposeAsync();
            attempts.Should().Equal(0, 1, 0);
        }

        [Fact]
        public async Task Shutdown_RetryAfterCanceledDetach_DoesNotRepeatHardwareOperations()
        {
            var cyclic = _serviceMock.As<ICyclicTx>();
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.GetConnectedChannels()).Returns(new[] { 0, 1 });
            _serviceMock.SetupSequence(s => s.DetachObserver(It.IsAny<ICanMessageObserver>()))
                .Throws(new OperationCanceledException()).Pass();

            var manager = new CanServiceManager(_factoryMock.Object, null);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.DisposeAsync().AsTask());
            await manager.DisposeAsync();
            foreach (int channel in new[] { 0, 1 })
            {
                cyclic.Verify(c => c.AsyncStopCyclic(channel), Times.Once);
                _serviceMock.Verify(s => s.AsyncDisconnect(channel, It.IsAny<CancellationToken>()), Times.Once);
            }
            _serviceMock.Verify(s => s.DetachObserver(It.IsAny<ICanMessageObserver>()), Times.Exactly(2));
        }

        [Fact]
        public async Task Shutdown_RetryLastLockDispose_DoesNotCancelDisposedTokenSources()
        {
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            var manager = new CanServiceManager(_factoryMock.Object, null);
            var serviceLock = (ReaderWriterLockSlim)typeof(CanServiceManager).GetField("_serviceLock",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(manager)!;
            using var release = new ManualResetEventSlim();
            var locked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var writer = Task.Run(() =>
            {
                serviceLock.EnterWriteLock();
                try { locked.SetResult(); release.Wait(TimeSpan.FromSeconds(10)); }
                finally { serviceLock.ExitWriteLock(); }
            }, CancellationToken.None);
            await locked.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var reader = Task.Run(() => manager.CurrentHardwareType, CancellationToken.None);
            try
            {
                await WaitUntilAsync(() => serviceLock.WaitingReadCount > 0, TimeSpan.FromSeconds(5));
                // 有等待者时 BCL 拒绝 Dispose；此时前序 CTS 均已真实释放。
                await Assert.ThrowsAsync<SynchronizationLockException>(() =>
                    manager.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
            }
            finally { release.Set(); await Task.WhenAll(writer, reader); }
            await manager.DisposeAsync();
            _serviceMock.Verify(s => s.GetConnectedChannels(), Times.Once);
        }

        [Fact]
        public async Task Dispose_WithPendingEntries_CompletesThemAsCanceled()
        {
            // 阻塞发送 mock（感知取消令牌）：在飞条目在 Dispose 取消时以 Canceled 完成
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.AsyncTransmitDetailed(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))
                .Returns((CanMessage _, CancellationToken ct) => CreateGateTask(gate, ct));

            var manager = new CanServiceManager(_factoryMock.Object, null);

            await ConnectForSendAsync(manager);
            var sendTasks = new Task<bool>[20];
            for (int i = 0; i < sendTasks.Length; i++)
                sendTasks[i] = manager.AsyncSend(MakeMessage(i));

            // 等待积压形成（在飞 10 + 限流阻塞 1，排队 9）
            await Task.Delay(200);
            manager.PendingSendCount.Should().BeGreaterThan(0);

            // Dispose：未决条目必须全部完成（在飞→取消，排队/限流阻塞→取消），不得悬挂
            manager.Dispose();
            await Task.Delay(300);

            foreach (var task in sendTasks)
                task.IsCompleted.Should().BeTrue("Dispose 后所有未决发送必须完成，调用方不得永久挂起");

            gate.SetResult(true); // 释放门闩，避免后台任务滞留
        }

        [Fact]
        public async Task DisposeAsync_WithPendingEntries_CompletesThemAsCanceled()
        {
            // 与同步 Dispose 同语义：在飞/排队条目必须全部完成，且异步等待不阻塞调用线程
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.AsyncTransmitDetailed(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))
                .Returns((CanMessage _, CancellationToken ct) => CreateGateTask(gate, ct));

            var manager = new CanServiceManager(_factoryMock.Object, null);

            await ConnectForSendAsync(manager);
            var sendTasks = new Task<bool>[12];
            for (int i = 0; i < sendTasks.Length; i++)
                sendTasks[i] = manager.AsyncSend(MakeMessage(i));

            await Task.Delay(200);

            await manager.DisposeAsync();
            await Task.Delay(100);

            foreach (var task in sendTasks)
                task.IsCompleted.Should().BeTrue("DisposeAsync 后所有未决发送必须完成，调用方不得永久挂起");

            gate.SetResult(true); // 释放门闩，避免后台任务滞留

            var act = async () => await manager.DisposeAsync();
            await act.Should().NotThrowAsync("DisposeAsync 必须幂等");
        }

        /// <summary>构造"等待门闩或取消令牌"的发送任务（模拟感知取消的真实硬件服务）。</summary>
        private static Task<TransmitResult> CreateGateTask(
            TaskCompletionSource<bool> gate, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource<TransmitResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            ct.Register(() => tcs.TrySetCanceled());
            gate.Task.ContinueWith(t => tcs.TrySetResult(TransmitResult.Ok()),
                TaskContinuationOptions.ExecuteSynchronously);
            return tcs.Task;
        }

        /// <summary>轮询等待条件成立（带超时；AGENTS 12.2 禁止固定 Task.Delay 假设时序）。</summary>
        private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                if (condition()) return;
                await Task.Delay(10);
            }
        }

        // ──────────────────────────── P1-26：并发语义 ────────────────────────────

        [Fact]
        public async Task QueryMethods_WhenServiceUnavailable_ReturnSafeDefaults()
        {
            // 构造失败 → NullCanService 空对象：查询方法全部返回安全默认值（不抛异常）
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER))
                .Throws(new InvalidOperationException("驱动加载失败"));

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            manager.IsAvailable.Should().BeFalse();
            manager.GetBaudrates(false).Should().BeEmpty();
            manager.GetAvailableChannels().Should().BeEmpty();
            manager.GetConnectedChannel().Should().Be(-1);
            (await manager.AsyncGetBusLoad(0)).Should().Be(-1.0);
            (await manager.AsyncGetErrorFrameCount(0)).Should().Be(-1L,
                "驱动不可用时错误帧计数以 -1 表示不支持");
            manager.GetConnectionSnapshot().IsAvailable.Should().BeFalse();
        }

        [Fact]
        public async Task ConnectChannel_StartReceiveFails_RollsBackConnection()
        {
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.AsyncConnect(It.IsAny<CanChannelConfig>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);
            _serviceMock.Setup(s => s.AsyncStartReceive(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new CanServiceException("注册回调失败", 81, "TOSUN", CanErrorDomain.Tosun));

            using var manager = new CanServiceManager(_factoryMock.Object, null);
            var result = await manager.AsyncConnectChannelDetailed(
                new CanChannelConfig(channelNumber: 0, baudrate: 500000));

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Contain("启动接收失败");
            result.ErrorCode.Should().Be(81);
            _serviceMock.Verify(s => s.AsyncDisconnect(0, It.IsAny<CancellationToken>()),
                Times.Once, "启动接收失败后必须回滚已建立的连接");
        }

        [Fact]
        public async Task Dispose_WhileConnectInFlight_WaitsForDrain()
        {
            var connectGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.AsyncConnect(It.IsAny<CanChannelConfig>(), It.IsAny<CancellationToken>()))
                .Returns(connectGate.Task);

            var manager = new CanServiceManager(_factoryMock.Object, null);
            var connect = manager.AsyncConnectChannelDetailed(new CanChannelConfig(channelNumber: 0, baudrate: 500000));
            await Task.Delay(100);

            var disposeTask = Task.Run(() => manager.Dispose());
            await Task.Delay(200);
            disposeTask.IsCompleted.Should().BeFalse("在途 Connect 未完成前 Dispose 必须等待排空（AsyncExecutionGate）");

            connectGate.SetResult(true);
            await connect.WaitAsync(TimeSpan.FromSeconds(5));
            await disposeTask.WaitAsync(TimeSpan.FromSeconds(5));
        }

        [Fact]
        public async Task SwitchHardware_WhileDisconnectInFlight_WaitsForGate()
        {
            // Disconnect 持 Gate（mock AsyncDisconnect 挂门闩）→ Switch 必须等待其完成
            var disconnectGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.GetConnectedChannel()).Returns(() => disconnectGate.Task.IsCompleted ? -1 : 0);
            _serviceMock.Setup(s => s.AsyncDisconnect(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Returns(disconnectGate.Task);
            var tosunFactoryCalls = 0;
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.TOSUN))
                .Returns((CanHardwareType _) =>
                {
                    Interlocked.Increment(ref tosunFactoryCalls);
                    return _serviceMock.Object;
                });

            using var manager = new CanServiceManager(_factoryMock.Object, null);
            var disconnect = manager.AsyncDisconnectChannel(0);
            await Task.Delay(100);

            var switchTask = manager.AsyncSwitchHardware(CanHardwareType.TOSUN);
            await Task.Delay(100);
            tosunFactoryCalls.Should().Be(0, "Switch 必须等待 Disconnect 释放 Gate 后才能继续（串行化）");

            disconnectGate.SetResult(true);
            await disconnect.WaitAsync(TimeSpan.FromSeconds(5));
            await switchTask.WaitAsync(TimeSpan.FromSeconds(5));
            tosunFactoryCalls.Should().Be(1);
        }

        // ──────────────────── 跨类型热插拔：切换激活点强制重枚举 ────────────────────

        [Fact]
        public async Task SwitchHardware_ForcesNewDriverRescan_SoCrossTypeHotPlugIsPickedUp()
        {
            // 复现场景：UI 选中 TOSUN 时插入 Kvaser 设备（WM_DEVICECHANGE 只重扫当前激活的 TOSUN，
            // Kvaser 驱动的设备视图停留在上次激活时刻）→ 再切回 KVASER。
            // 期望：切换必须在激活点强制新驱动重枚举（Kvaser 走 ICanDeviceScanner.RescanChannels，
            // 重建 CANlib 通道表），而不是依赖缓存枚举，否则通道列表为空。
            var kvaserMock = new Mock<ICanService>(MockBehavior.Loose);
            kvaserMock.SetupGet(s => s.IsDisposed).Returns(false);
            kvaserMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            kvaserMock.Setup(s => s.GetConnectedChannel()).Returns(-1);
            kvaserMock.Setup(s => s.GetConnectedChannels()).Returns(Array.Empty<int>());

            var tosunMock = new Mock<ICanService>(MockBehavior.Loose);
            tosunMock.SetupGet(s => s.IsDisposed).Returns(false);
            tosunMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            tosunMock.Setup(s => s.GetConnectedChannel()).Returns(-1);
            tosunMock.Setup(s => s.GetConnectedChannels()).Returns(Array.Empty<int>());
            tosunMock.Setup(s => s.GetAvailableChannels()).Returns(Array.Empty<CanChannelInfo>());

            var kvaserScanner = kvaserMock.As<ICanDeviceScanner>();
            kvaserScanner.Setup(s => s.RescanChannels())
                .Returns(new List<CanChannelInfo> { new() { ChannelValue = 0, ChannelName = "Kvaser CH0" } });

            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(kvaserMock.Object);
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.TOSUN)).Returns(tosunMock.Object);

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            await manager.AsyncSwitchHardware(CanHardwareType.TOSUN);
            kvaserScanner.Invocations.Clear();   // 只观测"切回 Kvaser"这一次

            await manager.AsyncSwitchHardware(CanHardwareType.KVASER);

            // Assert：切换路径必须走 ICanDeviceScanner.RescanChannels（重建 CANlib 通道表），
            // 而非返回构造期定型的缓存枚举；且重扫描结果即为新驱动的可用通道。
            kvaserScanner.Verify(s => s.RescanChannels(), Times.Once,
                "切换到某驱动时必须在激活点强制该驱动重枚举设备，覆盖跨类型热插拔");
            manager.RefreshAvailableChannels().Should().ContainSingle(c => c.ChannelName == "Kvaser CH0");
        }

        // ──────────────────── 阶段 1：发送结果分类 ────────────────────

        [Fact]
        public async Task AsyncSendFrame_PushesHighPrioritySignal_UntilEntryCompletes()
        {
            var gate = new TaskCompletionSource<TransmitResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var positive = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var zeroed = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            var flowMock = _serviceMock.As<ICanTxFlowSignal>();
            flowMock.Setup(s => s.SetHighPriorityPendingCount(It.IsAny<int>()))
                .Callback<int>(count =>
                {
                    if (count > 0) positive.TrySetResult(true);
                    else if (positive.Task.IsCompleted) zeroed.TrySetResult(true);
                });

            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.AsyncTransmitDetailed(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))
                .Returns(gate.Task);

            using var manager = new CanServiceManager(_factoryMock.Object, null);
            await ConnectForSendAsync(manager);
            var sendTask = manager.AsyncSendFrame(MakeMessage(0x126), CanSendOptions.HighPriority);

            await positive.Task.WaitAsync(TimeSpan.FromSeconds(3));
            zeroed.Task.IsCompleted.Should().BeFalse("条目未完成前不得归还让路信号");

            gate.SetResult(TransmitResult.Ok());
            await sendTask;
            await zeroed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        }

        [Fact]
        public async Task AsyncSendFrame_NormalPriority_DoesNotOccupyTxFlowSignal()
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var gate = new TaskCompletionSource<TransmitResult>(TaskCreationOptions.RunContinuationsAsynchronously);

            var flowMock = _serviceMock.As<ICanTxFlowSignal>();
            flowMock.Setup(s => s.SetHighPriorityPendingCount(It.IsAny<int>()));

            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.AsyncTransmitDetailed(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))
                .Returns(() => { entered.TrySetResult(); return gate.Task; });

            using var manager = new CanServiceManager(_factoryMock.Object, null);
            await ConnectForSendAsync(manager);

            var send = manager.AsyncSendFrame(MakeMessage(0x127)); // 默认 Normal
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));

            gate.SetResult(TransmitResult.Ok());
            (await send).IsSuccess.Should().BeTrue();

            flowMock.Verify(s => s.SetHighPriorityPendingCount(It.Is<int>(c => c > 0)), Times.Never,
                "普通发送不得占用让路信号，否则周期报文会被普通流量持续跳拍");
        }

        [Fact]
        public async Task AsyncSendFrame_DriverTimeoutResult_ReturnsRetryableTimeout()
        {
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.AsyncTransmitDetailed(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(TransmitResult.Fail("发送超时", CanSendStatus.Timeout, errorCode: -7));

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            await ConnectForSendAsync(manager);
            var result = await manager.AsyncSendFrame(MakeMessage(0x123));

            result.Status.Should().Be(CanSendStatus.Timeout);
            result.ErrorCode.Should().Be(-7);
            result.IsRetryable.Should().BeTrue("超时属于瞬时失败，阶段 3 的退避重试需要据此判断");
        }

        [Fact]
        public async Task AsyncSendFrame_DriverThrowsTimeoutException_MapsToTimeout()
        {
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.AsyncTransmitDetailed(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new CanServiceException(
                    "发送超时, 错误码=-7", -7, "Kvaser", domain: CanErrorDomain.Kvaser));

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            await ConnectForSendAsync(manager);
            var result = await manager.AsyncSendFrame(MakeMessage(0x124));

            result.Status.Should().Be(CanSendStatus.Timeout,
                "异常路径也必须归类，否则批量重试只能拿到笼统失败");
            result.ErrorCode.Should().Be(-7);
        }

        [Fact]
        public async Task AsyncSendFrame_NotConnectedException_MapsToNotConnectedAndNotRetryable()
        {
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.AsyncTransmitDetailed(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new CanServiceException(
                    "通道 0 未连接",
                    domain: CanErrorDomain.Manager,
                    sendStatus: CanSendStatus.NotConnected));

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            await ConnectForSendAsync(manager);
            var result = await manager.AsyncSendFrame(MakeMessage(0x125));

            result.Status.Should().Be(CanSendStatus.NotConnected);
            result.IsRetryable.Should().BeFalse("未连接不应盲目重试，需先恢复连接");
        }

        [Fact]
        public async Task AsyncSendFrame_TextOnlyException_MapsToDriverError()
        {
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.AsyncTransmitDetailed(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new CanServiceException("发送超时，请检查总线"));

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            await ConnectForSendAsync(manager);
            var result = await manager.AsyncSendFrame(MakeMessage(0x127));

            result.Status.Should().Be(CanSendStatus.DriverError,
                "P0-3 起不再按文本关键词猜错因");
        }

        [Fact]
        public async Task AsyncSendFrame_ExplicitSendStatus_OverridesDomainCode()
        {
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.AsyncTransmitDetailed(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new CanServiceException(
                    "控制器已进入 BusOff", -7, "Kvaser",
                    domain: CanErrorDomain.Kvaser,
                    sendStatus: CanSendStatus.BusOff));

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            await ConnectForSendAsync(manager);
            var result = await manager.AsyncSendFrame(MakeMessage(0x128));

            result.Status.Should().Be(CanSendStatus.BusOff, "调用点显式状态优先于错误码映射");
        }

        [Fact]
        public async Task SendAsync_RemainsBoolCompatible_WithDetailedPath()
        {
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.AsyncTransmitDetailed(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(TransmitResult.Ok());

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            await ConnectForSendAsync(manager);
            (await manager.AsyncSend(MakeMessage(0x126))).Should().BeTrue(
                "旧 bool 接口语义保持不变，内部走详细结果模型");
        }

        // ──────────────────────────── P0-2：发送语义 / ACK ────────────────────────────

        [Fact]
        public async Task AsyncSendFrame_WithAckOptions_DelegatesOptionsAndReturnsBusAck()
        {
            CanSendOptions captured = default;
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.AsyncTransmitDetailed(
                    It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()))
                .Callback<CanMessage, CanSendOptions, CancellationToken>((_, o, _) => captured = o)
                .ReturnsAsync(TransmitResult.Ok(CanTxDelivery.BusAck));

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            await ConnectForSendAsync(manager);
            var result = await manager.AsyncSendFrame(
                MakeMessage(0x130), CanSendOptions.RequireAck(200));

            captured.WaitForAck.Should().BeTrue("ACK 选项必须透传到驱动层");
            captured.AckTimeoutMs.Should().Be(200);
            result.IsSuccess.Should().BeTrue();
            result.Delivery.Should().Be(CanTxDelivery.BusAck);
            result.IsAcknowledged.Should().BeTrue();
        }

        [Fact]
        public async Task AsyncSendFrame_AckTimeoutOutOfRange_IsClamped()
        {
            CanSendOptions captured = default;
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.AsyncTransmitDetailed(
                    It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()))
                .Callback<CanMessage, CanSendOptions, CancellationToken>((_, o, _) => captured = o)
                .ReturnsAsync(TransmitResult.Ok(CanTxDelivery.BusAck));

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            await ConnectForSendAsync(manager);
            await manager.AsyncSendFrame(MakeMessage(0x131), CanSendOptions.RequireAck(0));
            captured.AckTimeoutMs.Should().Be(1000, "非正超时统一回落到 1000ms");

            await manager.AsyncSendFrame(MakeMessage(0x132), CanSendOptions.RequireAck(999_999));
            captured.AckTimeoutMs.Should().Be(60_000, "超时上限为 60000ms");
        }

        [Fact]
        public async Task AsyncSendFrame_DriverReturnsQueued_SucceedsButNotAcknowledged()
        {
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.AsyncTransmitDetailed(
                    It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(TransmitResult.Ok());

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            await ConnectForSendAsync(manager);
            var result = await manager.AsyncSendFrame(MakeMessage(0x133), CanSendOptions.RequireAck(100));

            result.IsSuccess.Should().BeTrue("已入队仍算发送成功");
            result.Delivery.Should().Be(CanTxDelivery.Queued);
            result.IsAcknowledged.Should().BeFalse("未收到总线 ACK 时不得误报已确认");
        }

        [Fact]
        public async Task AsyncSendFrame_WaitAckTimeoutResult_ReturnsTimeout()
        {
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.AsyncTransmitDetailed(
                    It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(TransmitResult.Fail("等待总线 ACK 失败", CanSendStatus.Timeout, -7));

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            await ConnectForSendAsync(manager);
            var result = await manager.AsyncSendFrame(MakeMessage(0x134), CanSendOptions.RequireAck(100));

            result.Status.Should().Be(CanSendStatus.Timeout);
            result.ErrorCode.Should().Be(-7);
            result.IsAcknowledged.Should().BeFalse();
        }

        // ──────────────────── 阶段 2：能力接口多态分派 ────────────────────

        [Fact]
        public void RefreshTosunMappings_NonVendorService_WithMappingCapability_DispatchesByInterface()
        {
            // Moq 要求 As<T>() 必须在访问 Object 之前完成（追加接口需在代理生成前）
            var mapping = _serviceMock.As<ICanChannelMapping>();
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));

            // 任意驱动只要实现能力接口，就应被 Manager 识别，不依赖具体厂商类型
            mapping.SetupGet(m => m.IsMappingLoaded).Returns(true);
            mapping.Setup(m => m.RefreshMappings()).Returns(CanMappingRefreshResult.Success(2));

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            var result = manager.RefreshTosunMappings();

            result.Status.Should().Be(CanMappingRefreshStatus.Success);
            result.ChannelCount.Should().Be(2);
            manager.IsTosunMappingLoaded().Should().BeTrue();
        }

        [Fact]
        public void RefreshTosunMappings_WithoutMappingCapability_ReturnsNotSupported()
        {
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            manager.RefreshTosunMappings().Status.Should().Be(CanMappingRefreshStatus.NotSupported);
            // 降级语义必须保留：不提供映射能力的驱动视为"已加载"，避免误提示用户刷新
            manager.IsTosunMappingLoaded().Should().BeTrue();
        }

        [Fact]
        public async System.Threading.Tasks.Task OpenTosunGuiAsync_WithoutVendorGuiCapability_ReturnsFalse()
        {
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            (await manager.AsyncOpenTosunGui()).Should().BeFalse();
        }

        [Fact]
        public async System.Threading.Tasks.Task OpenTosunGuiAsync_DispatchesByVendorGuiInterface()
        {
            var gui = _serviceMock.As<ICanVendorGui>();
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));

            gui.Setup(g => g.AsyncOpenMappingGui(It.IsAny<System.Threading.CancellationToken>()))
                .ReturnsAsync(true);

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            (await manager.AsyncOpenTosunGui()).Should().BeTrue();
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task AsyncSendFrame_CloseWithBacklog_DrainsWritesAndRejectsOldFrames(bool switchDriver)
        {
            var release = new TaskCompletionSource<TransmitResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var saturated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var next = switchDriver ? new Mock<ICanService>() : _serviceMock;
            int submitted = 0;
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.TOSUN)).Returns(next.Object);
            next.Setup(s => s.AsyncConnect(It.IsAny<CanChannelConfig>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
            _serviceMock.Setup(s => s.GetConnectedChannel()).Returns(-1);
            _serviceMock.Setup(s => s.AsyncTransmitDetailed(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    // P1-4：同通道严格串行，首个写入在飞即视为已达通道饱和；
                    // 其余 9 条仍由全局限流持有，等待通道闸释放。
                    if (Interlocked.Increment(ref submitted) == 1) saturated.TrySetResult();
                    return release.Task;
                });
            using var manager = new CanServiceManager(_factoryMock.Object, null);
            await ConnectForSendAsync(manager);
            using var inFlightCt = new CancellationTokenSource();
            // P1-4：同通道串行，同一时刻只有 1 条写入处于在飞状态；
            // 取消 inFlightCt 只应影响未提交条目，已提交的这条必须完成。
            var writes = new[] { manager.AsyncSendFrame(MakeMessage(0), inFlightCt.Token) };
            await saturated.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using var queuedCt = new CancellationTokenSource();
            var canceled = manager.AsyncSendFrame(MakeMessage(100), queuedCt.Token);
            var stale = manager.AsyncSendFrame(MakeMessage(101));
            queuedCt.Cancel();
            inFlightCt.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled.WaitAsync(TimeSpan.FromSeconds(5)));
            var close = switchDriver ? manager.AsyncSwitchHardware(CanHardwareType.TOSUN) : manager.AsyncDisconnectChannel(0);
            try
            {
                close.IsCompleted.Should().BeFalse("硬件关闭前必须等已提交的写入完成");
                _serviceMock.Verify(s => s.AsyncDisconnect(0, It.IsAny<CancellationToken>()), Times.Never);
            }
            finally { release.TrySetResult(TransmitResult.Ok()); }
            await close.WaitAsync(TimeSpan.FromSeconds(5));
            (await manager.AsyncConnectChannel(new CanChannelConfig(0, 500000))).Should().BeTrue();
            (await Task.WhenAll(writes)).Should().OnlyContain(r => r.IsSuccess);
            (await stale.WaitAsync(TimeSpan.FromSeconds(5))).Status.Should().Be(CanSendStatus.NotConnected);
            submitted.Should().Be(1, "同通道串行：仅首条提交到驱动");
            if (switchDriver)
                next.Verify(s => s.AsyncTransmitDetailed(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task AsyncSendFrame_PreCanceled_DoesNotEnqueue()
        {
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            using var manager = new CanServiceManager(_factoryMock.Object, null);
            await ConnectForSendAsync(manager);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => manager.AsyncSendFrame(MakeMessage(99), new CancellationToken(true)));
            _serviceMock.Verify(s => s.AsyncTransmitDetailed(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task SwitchHardware_ClosesEveryChannelBeforeActivation()
        {
            var channels = Enumerable.Range(0, 12).ToHashSet();
            _serviceMock.Setup(s => s.GetConnectedChannels()).Returns(() => channels.ToArray());
            _serviceMock.Setup(s => s.GetConnectedChannel()).Returns(() => channels.FirstOrDefault(-1));
            _serviceMock.Setup(s => s.AsyncDisconnect(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Callback<int, CancellationToken>((ch, _) => channels.Remove(ch)).Returns(Task.CompletedTask);
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.TOSUN)).Returns(() =>
            {
                channels.Should().BeEmpty();
                return _serviceMock.Object;
            });
            using var manager = new CanServiceManager(_factoryMock.Object, null);
            await manager.AsyncSwitchHardware(CanHardwareType.TOSUN);
            manager.CurrentHardwareType.Should().Be(CanHardwareType.TOSUN);
        }

        [Fact]
        public async Task SwitchHardware_DisconnectFailure_RollsBackSendSessionsOfOldService()
        {
            // P1-4 回归：断开失败时旧服务仍在位，发送会话不得被永久摘除。
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.GetConnectedChannels()).Returns(new[] { 0 });
            _serviceMock.Setup(s => s.AsyncDisconnect(0, It.IsAny<CancellationToken>()))
                .Returns(Task.FromException(new CanServiceException("disconnect failed")));
            _serviceMock.Setup(s => s.AsyncTransmitDetailed(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(TransmitResult.Ok());

            using var manager = new CanServiceManager(_factoryMock.Object, null);
            await ConnectForSendAsync(manager);

            await Assert.ThrowsAsync<CanServiceException>(
                () => manager.AsyncSwitchHardware(CanHardwareType.TOSUN));

            manager.CurrentHardwareType.Should().Be(CanHardwareType.KVASER);
            (await manager.AsyncSend(MakeMessage(1))).Should().BeTrue(
                "断开失败的通道仍在旧服务上连接，发送会话必须随回滚恢复");
        }

        [Fact]
        public async Task SwitchHardware_DisconnectFailure_DoesNotRestoreDisconnectedChannels()
        {
            // 只有断开失败的通道保持连接，已断开成功的通道不得重新开放发送。
            var connected = new HashSet<int> { 0, 1 };
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.GetConnectedChannels()).Returns(() => connected.ToArray());
            _serviceMock.Setup(s => s.AsyncDisconnect(0, It.IsAny<CancellationToken>()))
                .Callback<int, CancellationToken>((ch, _) => connected.Remove(ch))
                .Returns(Task.CompletedTask);
            _serviceMock.Setup(s => s.AsyncDisconnect(1, It.IsAny<CancellationToken>()))
                .Returns(Task.FromException(new CanServiceException("disconnect failed")));
            _serviceMock.Setup(s => s.AsyncTransmitDetailed(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(TransmitResult.Ok());

            using var manager = new CanServiceManager(_factoryMock.Object, null);
            _serviceMock.Setup(s => s.AsyncConnect(It.IsAny<CanChannelConfig>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);
            (await manager.AsyncConnectChannel(new CanChannelConfig(0, 500000))).Should().BeTrue();
            (await manager.AsyncConnectChannel(new CanChannelConfig(1, 500000))).Should().BeTrue();

            await Assert.ThrowsAsync<CanServiceException>(
                () => manager.AsyncSwitchHardware(CanHardwareType.TOSUN));

            (await manager.AsyncSendFrame(MakeMessage(1, channel: 0))).Status
                .Should().Be(CanSendStatus.NotConnected, "通道 0 已断开，不得恢复发送会话");
            (await manager.AsyncSend(MakeMessage(2, channel: 1))).Should().BeTrue(
                "通道 1 断开失败仍连接，发送会话必须恢复");
        }

        private async Task ConnectForSendAsync(CanServiceManager manager)
        {
            _serviceMock.Setup(s => s.AsyncConnect(It.IsAny<CanChannelConfig>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);
            (await manager.AsyncConnectChannel(new CanChannelConfig(0, 500000))).Should().BeTrue();
        }

        private static CanMessage MakeMessage(int id) => MakeMessage(id, channel: 0);

        private static CanMessage MakeMessage(int id, int channel) =>
            new(timestampUs: 0, channel: channel, id: (uint)id, data: new byte[] { 0x01 },
                direction: CanDirectionType.Tx, frameFormat: CanFrameFormat.CAN);
    }
}
