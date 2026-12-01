using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Allinone.Services;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Observer;
using Xunit;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Tests.Services;

/// <summary>
/// CanMessageSubject 观察者主题测试。
/// 验证观察者注册/注销、异步通知、异常隔离、Dispose 幂等性。
/// </summary>
public class CanMessageSubjectTests
{
    #region Attach / Detach

    [Fact]
    public async Task ConcurrentSubscriptionChanges_OnlyActiveObserversReceiveNextStatus()
    {
        using var subject = new CanMessageSubject();
        var observers = Enumerable.Range(0, 48).Select(i => CreateObserverMock($"concurrent-{i}")).ToArray();
        var dispatched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var barrier = CreateObserverMock("barrier");
        // 收到第二个状态时，第一个状态在同一 FIFO 中必已完整派发。
        barrier.Setup(o => o.OnChannelStatusChanged(It.IsAny<object>(), It.Is<ChannelStatusInfo>(s => s.ChannelNumber == 1)))
            .Callback(() => dispatched.TrySetResult());
        subject.Attach(barrier.Object);
        Parallel.For(0, observers.Length, i =>
        {
            subject.Attach(observers[i].Object);
            if (i % 2 == 0) subject.Detach(observers[i].Object);
        });
        subject.NotifyChannelStatus(this, new(0, ChannelConnectionState.Connected));
        subject.NotifyChannelStatus(this, new(1, ChannelConnectionState.Connected));
        await dispatched.Task.WaitAsync(TimeSpan.FromSeconds(5));
        for (int i = 0; i < observers.Length; i++)
            observers[i].Verify(o => o.OnChannelStatusChanged(It.IsAny<object>(), It.Is<ChannelStatusInfo>(s => s.ChannelNumber == 0)),
                i % 2 == 0 ? Times.Never() : Times.Once());
    }

    [Fact]
    public void Attach_NullObserver_ThrowsArgumentNullException()
    {
        var subject = new CanMessageSubject();
        var act = () => subject.Attach(null!);
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Attach_ValidObserver_RegistersObserver()
    {
        var subject = new CanMessageSubject();
        var observer = CreateObserverMock("test-001");

        subject.Attach(observer.Object);

        subject.ObserverCount.Should().Be(1);
    }

    [Fact]
    public void Attach_DuplicateId_OverwritesPrevious()
    {
        var subject = new CanMessageSubject();
        var observer1 = CreateObserverMock("dup-id");
        var observer2 = CreateObserverMock("dup-id");

        subject.Attach(observer1.Object);
        subject.Attach(observer2.Object);

        subject.ObserverCount.Should().Be(1);
    }

    [Fact]
    public void Detach_RegisteredObserver_RemovesObserver()
    {
        var subject = new CanMessageSubject();
        var observer = CreateObserverMock("test-001");
        subject.Attach(observer.Object);

        subject.Detach(observer.Object);

        subject.ObserverCount.Should().Be(0);
    }

    [Fact]
    public void Detach_UnregisteredObserver_DoesNotThrow()
    {
        var subject = new CanMessageSubject();
        var observer = CreateObserverMock("test-001");

        var act = () => subject.Detach(observer.Object);
        act.Should().NotThrow();
    }

    [Fact]
    public void Detach_NullObserver_DoesNotThrow()
    {
        var subject = new CanMessageSubject();
        var act = () => subject.Detach((ICanMessageObserver)null!);
        act.Should().NotThrow();
    }

    [Fact]
    public void Detach_ByObserverId_RemovesObserver()
    {
        var subject = new CanMessageSubject();
        var observer = CreateObserverMock("test-001");
        subject.Attach(observer.Object);

        subject.Detach("test-001");

        subject.ObserverCount.Should().Be(0);
    }

    [Fact]
    public void Detach_ByNullOrEmptyObserverId_DoesNotThrow()
    {
        var subject = new CanMessageSubject();
        subject.Detach((string)null!);
        subject.Detach("");
        subject.ObserverCount.Should().Be(0);
    }

    [Fact]
    public void Clear_RemovesAllObservers()
    {
        var subject = new CanMessageSubject();
        subject.Attach(CreateObserverMock("a").Object);
        subject.Attach(CreateObserverMock("b").Object);
        subject.Attach(CreateObserverMock("c").Object);

        subject.Clear();

        subject.ObserverCount.Should().Be(0);
    }

    #endregion

    #region NotifyMessageReceived

    [Fact]
    public async Task NotifyMessageReceived_NoObservers_DoesNothing()
    {
        var subject = new CanMessageSubject();
        var msg = CreateCanMessage(0x400);

        var act = () => subject.NotifyMessageReceived(this, msg);
        act.Should().NotThrow();

        await Task.Delay(50); // 给 ThreadPool 调度时间
    }

    [Fact]
    public async Task NotifyMessageRegistered_WithObserver_CallsOnMessageReceived()
    {
        var subject = new CanMessageSubject();
        var observer = CreateObserverMock("test-001");
        subject.Attach(observer.Object);

        var msg = CreateCanMessage(0x400);
        subject.NotifyMessageReceived(this, msg);

        // ThreadPool 异步调度,等待回调执行
        await WaitForAsyncCall(() => observer.Verify(o => o.OnMessageReceived(this, msg), Times.Once));
    }

    [Fact]
    public async Task NotifyMessageReceived_MultipleObservers_AllCalled()
    {
        var subject = new CanMessageSubject();
        var obs1 = CreateObserverMock("obs-1");
        var obs2 = CreateObserverMock("obs-2");
        var obs3 = CreateObserverMock("obs-3");
        subject.Attach(obs1.Object);
        subject.Attach(obs2.Object);
        subject.Attach(obs3.Object);

        var msg = CreateCanMessage(0x100);
        subject.NotifyMessageReceived(this, msg);

        await WaitForAsyncCall(() =>
        {
            obs1.Verify(o => o.OnMessageReceived(this, msg), Times.Once);
            obs2.Verify(o => o.OnMessageReceived(this, msg), Times.Once);
            obs3.Verify(o => o.OnMessageReceived(this, msg), Times.Once);
        });
    }

    [Fact]
    public async Task NotifyMessageReceived_ObserverThrows_OtherObserversStillCalled()
    {
        // 验证异常隔离:单个观察者异常不应中断其他观察者
        var subject = new CanMessageSubject(new Mock<ILogService>().Object);
        var throwingObserver = new Mock<ICanMessageObserver>();
        throwingObserver.SetupGet(o => o.ObserverId).Returns("throwing");
        throwingObserver.Setup(o => o.OnMessageReceived(It.IsAny<object>(), It.IsAny<CanMessage>()))
            .Throws(new InvalidOperationException("测试异常"));

        var normalObserver = CreateObserverMock("normal");
        subject.Attach(throwingObserver.Object);
        subject.Attach(normalObserver.Object);

        var msg = CreateCanMessage(0x200);
        subject.NotifyMessageReceived(this, msg);

        await WaitForAsyncCall(() => normalObserver.Verify(o => o.OnMessageReceived(this, msg), Times.Once));
    }

    [Fact]
    public async Task SlowObserver_DoesNotBlockOtherObservers()
    {
        using var subject = new CanMessageSubject();
        using var release = new ManualResetEventSlim(false);

        var slow = new Mock<ICanMessageObserver>();
        slow.SetupGet(o => o.ObserverId).Returns("slow-blocking");
        slow.Setup(o => o.OnMessageReceived(It.IsAny<object>(), It.IsAny<CanMessage>()))
            .Callback(() => release.Wait(TimeSpan.FromSeconds(10)));

        int fastCount = 0;
        var fastReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fast = new Mock<ICanMessageObserver>();
        fast.SetupGet(o => o.ObserverId).Returns("fast-moving");
        fast.Setup(o => o.OnMessageReceived(It.IsAny<object>(), It.IsAny<CanMessage>()))
            .Callback(() =>
            {
                if (Interlocked.Increment(ref fastCount) == 200)
                    fastReached.TrySetResult();
            });

        subject.Attach(slow.Object);
        subject.Attach(fast.Object);

        var msg = CreateCanMessage(0x530);
        for (int i = 0; i < 200; i++)
            subject.NotifyMessageReceived(this, msg);

        // 慢观察者阻塞期间，快观察者仍应在 5s 内收完全部 200 帧
        await fastReached.Task.WaitAsync(TimeSpan.FromSeconds(5));
        fastCount.Should().Be(200);
        slow.Verify(o => o.OnMessageReceived(It.IsAny<object>(), It.IsAny<CanMessage>()), Times.AtMost(1),
            "慢观察者应停留在首条回调上，未被快观察者的派发推着前进");

        release.Set();
        await subject.DisposeAsync();
    }

    [Fact]
    public async Task Overflow_OnlyDropsForSlowObserver()
    {
        using var subject = new CanMessageSubject();
        using var release = new ManualResetEventSlim(false);

        var slow = new Mock<ICanMessageObserver>();
        slow.SetupGet(o => o.ObserverId).Returns("slow-overflow");
        slow.Setup(o => o.OnMessageReceived(It.IsAny<object>(), It.IsAny<CanMessage>()))
            .Callback(() => release.Wait(TimeSpan.FromSeconds(10)));

        const int total = 4200; // 超过单观察者 4096 配额
        int fastCount = 0;
        var fastReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fast = new Mock<ICanMessageObserver>();
        fast.SetupGet(o => o.ObserverId).Returns("fast-overflow");
        fast.Setup(o => o.OnMessageReceived(It.IsAny<object>(), It.IsAny<CanMessage>()))
            .Callback(() =>
            {
                if (Interlocked.Increment(ref fastCount) == total)
                    fastReached.TrySetResult();
            });

        subject.Attach(slow.Object);
        subject.Attach(fast.Object);

        var msg = CreateCanMessage(0x540);
        for (int i = 0; i < total; i++)
        {
            subject.NotifyMessageReceived(this, msg);
            // 分批让快观察者排空，确保"快观察者不丢帧"由隔离保证而非消费速度
            if (i % 256 == 255)
                await Task.Delay(2);
        }

        await fastReached.Task.WaitAsync(TimeSpan.FromSeconds(10));

        subject.GetDroppedCount("slow-overflow").Should().BeGreaterThan(0,
            "慢观察者超过自身配额后必须显式丢弃并计数");
        subject.GetDroppedCount("fast-overflow").Should().Be(0,
            "快观察者不应因慢观察者队列满而丢帧");
        fastCount.Should().Be(total);
        subject.DroppedCount.Should().Be(subject.GetDroppedCount("slow-overflow"),
            "全局丢弃数应全部归因于慢观察者");

        release.Set();
        await subject.DisposeAsync();
    }

    [Fact]
    public async Task NotifyChannelStatus_WithObserver_CallsOnChannelStatusChanged()
    {
        var subject = new CanMessageSubject();
        var observer = CreateObserverMock("test-001", setupStatus: true);
        subject.Attach(observer.Object);

        var status = new ChannelStatusInfo(0, ChannelConnectionState.Connected, "");
        subject.NotifyChannelStatus(this, status);

        await WaitForAsyncCall(() => observer.Verify(o => o.OnChannelStatusChanged(this, status), Times.Once));
    }

    [Fact]
    public async Task NotifyChannelStatus_ObserverThrows_OtherObserversStillCalled()
    {
        // 通道状态变化（ChannelStateChanged 语义）同样必须逐观察者隔离
        var subject = new CanMessageSubject(new Mock<ILogService>().Object);
        var throwingObserver = new Mock<ICanMessageObserver>();
        throwingObserver.SetupGet(o => o.ObserverId).Returns("throwing-status");
        throwingObserver.Setup(o => o.OnChannelStatusChanged(It.IsAny<object>(), It.IsAny<ChannelStatusInfo>()))
            .Throws(new InvalidOperationException("测试异常"));

        var normalObserver = CreateObserverMock("normal-status", setupStatus: true);
        subject.Attach(throwingObserver.Object);
        subject.Attach(normalObserver.Object);

        var status = new ChannelStatusInfo(0, ChannelConnectionState.Faulted, "boom");
        subject.NotifyChannelStatus(this, status);

        await WaitForAsyncCall(() => normalObserver.Verify(o => o.OnChannelStatusChanged(this, status), Times.Once));
    }

    #endregion

    #region Dispose

    [Fact]
    public void Dispose_CalledOnce_ClearsObservers()
    {
        var subject = new CanMessageSubject();
        subject.Attach(CreateObserverMock("a").Object);
        subject.Attach(CreateObserverMock("b").Object);

        subject.Dispose();

        subject.ObserverCount.Should().Be(0);
    }

    [Fact]
    public void Dispose_CalledMultipleTimes_DoesNotThrow()
    {
        var subject = new CanMessageSubject();
        subject.Dispose();
        var act = () => subject.Dispose();
        act.Should().NotThrow();
    }

    [Fact]
    public void Attach_AfterDispose_ThrowsObjectDisposedException()
    {
        var subject = new CanMessageSubject();
        subject.Dispose();

        var observer = CreateObserverMock("after-dispose");
        var act = () => subject.Attach(observer.Object);
        act.Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public async Task NotifyMessageReceived_AfterDispose_DoesNotThrow()
    {
        // Notify 在 Dispose 后仍允许(in-flight 消息处理),但不接收新观察者
        var subject = new CanMessageSubject();
        var observer = CreateObserverMock("pre-dispose");
        subject.Attach(observer.Object);
        subject.Dispose();

        var msg = CreateCanMessage(0x300);
        var act = () => subject.NotifyMessageReceived(this, msg);
        act.Should().NotThrow();

        // 观察者仍可能被通知(in-flight 处理)
        await Task.Delay(50);
    }

    #endregion

    #region 背压与丢弃计数

    [Fact]
    public void DispatchQueueFull_IncrementsDroppedCount()
    {
        using var subject = new CanMessageSubject();
        using var release = new ManualResetEventSlim(false);

        // 慢观察者：消费线程取到首条后阻塞，派发队列很快被填满
        var slowObserver = new Mock<ICanMessageObserver>();
        slowObserver.SetupGet(o => o.ObserverId).Returns("slow");
        slowObserver.Setup(o => o.OnMessageReceived(It.IsAny<object>(), It.IsAny<CanMessage>()))
            .Callback(() => release.Wait(TimeSpan.FromSeconds(10)));
        subject.Attach(slowObserver.Object);

        var msg = CreateCanMessage(0x500);
        for (int i = 0; i < 20000; i++)
            subject.NotifyMessageReceived(this, msg);

        subject.DroppedCount.Should().BeGreaterThan(0,
            "派发队列（4096）满后必须显式计数，不能只打一条无法量化的告警");

        release.Set();
    }

    [Fact]
    public async Task DispatchQueueFull_TracksDroppedCountPerObserver()
    {
        var subject = new CanMessageSubject();
        using var release = new ManualResetEventSlim(false);

        // 两个慢观察者共享同一阻塞点：消费线程阻塞后派发队列迅速填满
        var slowA = new Mock<ICanMessageObserver>();
        slowA.SetupGet(o => o.ObserverId).Returns("slow-a");
        slowA.Setup(o => o.OnMessageReceived(It.IsAny<object>(), It.IsAny<CanMessage>()))
            .Callback(() => release.Wait(TimeSpan.FromSeconds(10)));

        var slowB = new Mock<ICanMessageObserver>();
        slowB.SetupGet(o => o.ObserverId).Returns("slow-b");
        slowB.Setup(o => o.OnMessageReceived(It.IsAny<object>(), It.IsAny<CanMessage>()))
            .Callback(() => release.Wait(TimeSpan.FromSeconds(10)));

        subject.Attach(slowA.Object);
        subject.Attach(slowB.Object);

        var msg = CreateCanMessage(0x510);
        for (int i = 0; i < 20000; i++)
            subject.NotifyMessageReceived(this, msg);

        subject.GetDroppedCount("slow-a").Should().BeGreaterThan(0,
            "丢弃必须按观察者归类，才能定位是哪个消费者拖慢派发");
        subject.GetDroppedCount("slow-b").Should().BeGreaterThan(0);

        var counters = subject.GetDroppedCounters();
        counters.Should().ContainKeys("slow-a", "slow-b");
        counters.Values.Sum().Should().Be(subject.DroppedCount,
            "各观察者丢弃计数之和必须等于全局丢弃数（同一次入队失败两处都累加）");

        release.Set();
        await subject.DisposeAsync();
    }

    [Fact]
    public async Task DisposeAsync_StopsDispatchAndIsIdempotent()
    {
        var subject = new CanMessageSubject();
        var observer = CreateObserverMock("async-dispose");
        subject.Attach(observer.Object);
        subject.NotifyMessageReceived(this, CreateCanMessage(0x520));

        await subject.DisposeAsync();

        subject.ObserverCount.Should().Be(0, "异步释放后观察者应被清空");
        var act = async () => await subject.DisposeAsync();
        await act.Should().NotThrowAsync("DisposeAsync 必须幂等");
    }

    #endregion

    #region 辅助方法

    private static Mock<ICanMessageObserver> CreateObserverMock(string id, bool setupStatus = false)
    {
        var mock = new Mock<ICanMessageObserver>();
        mock.SetupGet(o => o.ObserverId).Returns(id);
        if (setupStatus)
        {
            mock.Setup(o => o.OnChannelStatusChanged(It.IsAny<object>(), It.IsAny<ChannelStatusInfo>()));
        }
        return mock;
    }

    private static CanMessage CreateCanMessage(uint id) =>
        new(0, 0, id, new byte[] { 0x01, 0x02 }, CanDirectionType.Rx, CanFrameFormat.CAN, false, false);

    /// <summary>
    /// 等待异步调用完成,带超时。
    /// ThreadPool 调度的回调可能需要短暂时间才能执行。
    /// </summary>
    private static async Task WaitForAsyncCall(Action verifyAction, int timeoutMs = 500)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                verifyAction();
                return; // 验证成功
            }
            catch (MockException)
            {
                // 验证未通过,等待下一轮重试
                await Task.Delay(20);
            }
        }
        // 最后一次验证(失败抛出)
        verifyAction();
    }

    #endregion
}
