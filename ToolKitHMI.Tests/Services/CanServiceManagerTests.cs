using System;
using System.Collections.Generic;
using FluentAssertions;
using Moq;
using ToolKitHMI.Models;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Common;
using ToolKitHMI.Services.Can.Manager;
using Xunit;

namespace ToolKitHMI.Tests.Services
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
        public async Task SendAsync_QueueFull_OldestQueuedEntryCompletesFalse_WithoutHang()
        {
            // 阻塞发送 mock（感知取消令牌，模拟真实硬件行为）：
            // 消费循环取走 10 条（并发限流在飞）+ 1 条阻塞在限流信号量，其余填满队列。
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.TransmitAsync(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))
                .Returns((CanMessage _, CancellationToken ct) => CreateGateTask(gate, ct));

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            // 10 在飞 + 1 限流阻塞 + 1000 排队 = 满；第 1012 条入队触发显式淘汰
            const int total = 12 + CanSendQueue.MaxCapacity;
            var sendTasks = new Task<bool>[total];
            for (int i = 0; i < total; i++)
                sendTasks[i] = manager.SendAsync(MakeMessage(i));

            // 被淘汰的是"排队区最旧条目"，具体下标取决于消费线程取走数量（0..11 之间），
            // 但必定是前 12 条之一，且必须完成 false——不得悬挂
            var firstCompleted = await Task.WhenAny(sendTasks.Take(12)).WaitAsync(TimeSpan.FromSeconds(5));
            (await firstCompleted).Should().BeFalse();

            // 新条目仍在队列等待消费（未悬挂但未完成）
            sendTasks[total - 1].IsCompleted.Should().BeFalse();

            // 队列积压量：消费线程可能恰好在断言前取走一条（999）→ 轮询等待稳定到上限，
            // 超时则放宽为 ≥ MaxCapacity-1（该测试聚焦"淘汰条目完成 false 不悬挂"，非精确计数）
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (manager.PendingSendCount < CanSendQueue.MaxCapacity && DateTime.UtcNow < deadline)
                await Task.Delay(10);
            manager.PendingSendCount.Should().BeGreaterThanOrEqualTo(CanSendQueue.MaxCapacity - 1);

            // 释放发送门闩：在飞条目完成，队列自然排空
            gate.SetResult(true);
            await Task.Delay(300);
            manager.PendingSendCount.Should().Be(0);
        }

        [Fact]
        public async Task Dispose_WithPendingEntries_CompletesThemAsCanceled()
        {
            // 阻塞发送 mock（感知取消令牌）：在飞条目在 Dispose 取消时以 Canceled 完成
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.TransmitAsync(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))
                .Returns((CanMessage _, CancellationToken ct) => CreateGateTask(gate, ct));

            var manager = new CanServiceManager(_factoryMock.Object, null);

            var sendTasks = new Task<bool>[20];
            for (int i = 0; i < sendTasks.Length; i++)
                sendTasks[i] = manager.SendAsync(MakeMessage(i));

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

        /// <summary>构造"等待门闩或取消令牌"的发送任务（模拟感知取消的真实硬件服务）。</summary>
        private static Task<bool> CreateGateTask(
            TaskCompletionSource<bool> gate, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            ct.Register(() => tcs.TrySetCanceled());
            gate.Task.ContinueWith(t => tcs.TrySetResult(true), TaskContinuationOptions.ExecuteSynchronously);
            return tcs.Task;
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
            (await manager.GetBusLoadAsync(0)).Should().Be(-1.0);
            manager.GetConnectionSnapshot().IsAvailable.Should().BeFalse();
        }

        [Fact]
        public async Task ConnectChannel_StartReceiveFails_RollsBackConnection()
        {
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.ConnectAsync(It.IsAny<CanChannelConfig>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);
            _serviceMock.Setup(s => s.StartReceiveAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("接收启动失败"));

            using var manager = new CanServiceManager(_factoryMock.Object, null);
            var result = await manager.ConnectChannelDetailedAsync(
                new CanChannelConfig(channelNumber: 0, baudrate: 500000));

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Contain("启动接收失败");
            _serviceMock.Verify(s => s.DisconnectAsync(0, It.IsAny<CancellationToken>()),
                Times.Once, "启动接收失败后必须回滚已建立的连接");
        }

        [Fact]
        public async Task Dispose_WhileConnectInFlight_WaitsForDrain()
        {
            var connectGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.ConnectAsync(It.IsAny<CanChannelConfig>(), It.IsAny<CancellationToken>()))
                .Returns(connectGate.Task);

            var manager = new CanServiceManager(_factoryMock.Object, null);
            var connect = manager.ConnectChannelDetailedAsync(new CanChannelConfig(channelNumber: 0, baudrate: 500000));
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
            // Disconnect 持 Gate（mock DisconnectAsync 挂门闩）→ Switch 必须等待其完成
            var disconnectGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.GetConnectedChannel()).Returns(0);
            _serviceMock.Setup(s => s.DisconnectAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Returns(disconnectGate.Task);
            var tosunFactoryCalls = 0;
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.TOSUN))
                .Returns((CanHardwareType _) =>
                {
                    Interlocked.Increment(ref tosunFactoryCalls);
                    return _serviceMock.Object;
                });

            using var manager = new CanServiceManager(_factoryMock.Object, null);
            var disconnect = manager.DisconnectChannelAsync(0);
            await Task.Delay(100);

            var switchTask = manager.SwitchHardwareAsync(CanHardwareType.TOSUN);
            await Task.Delay(100);
            tosunFactoryCalls.Should().Be(0, "Switch 必须等待 Disconnect 释放 Gate 后才能继续（串行化）");

            disconnectGate.SetResult(true);
            await disconnect.WaitAsync(TimeSpan.FromSeconds(5));
            await switchTask.WaitAsync(TimeSpan.FromSeconds(5));
            tosunFactoryCalls.Should().Be(1);
        }

        private static CanMessage MakeMessage(int id) =>
            new(timestampUs: 0, channel: 0, id: (uint)id, data: new byte[] { 0x01 },
                direction: CanDirectionType.Tx, frameType: CanFrameType.STD);
    }
}
