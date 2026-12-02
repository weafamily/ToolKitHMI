using System;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Hardware;
using Allinone.Services.Can.Manager;
using Allinone.Services.Logging.Abstractions;
using FluentAssertions;
using Moq;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// P2-2：BusOff 自动恢复（策略默认值、驱动原地重启成功、重试耗尽上报 Faulted）。
    /// </summary>
    public class CanBusRecoveryTests
    {
        private static (VirtualCanService Service, CanServiceManager Manager) CreateManager(
            out Mock<ICanServiceFactory> factoryMock)
        {
            var virtualService = new VirtualCanService("busoff-recovery");
            factoryMock = new Mock<ICanServiceFactory>(MockBehavior.Loose);
            factoryMock.Setup(f => f.GetOrCreate(It.IsAny<CanHardwareType>())).Returns(virtualService);

            var log = new Mock<ILogService>(MockBehavior.Loose);
            var manager = new CanServiceManager(factoryMock.Object, log.Object,
                TimeSpan.FromMilliseconds(5)); // 诊断缓存 TTL 调小，避免测试等待 1s
            manager.BusRecoveryOptions = new CanBusRecoveryOptions(
                MaxAttempts: 2,
                InitialDelayMs: 10,
                MaxDelayMs: 20,
                PollIntervalMs: 10);
            return (virtualService, manager);
        }

        [Fact]
        public void Options_Default_EnablesFiveAttempts()
        {
            var options = CanBusRecoveryOptions.Default;

            options.MaxAttempts.Should().Be(5);
            options.InitialDelayMs.Should().Be(200);
            options.MaxDelayMs.Should().Be(5000);
            options.PollIntervalMs.Should().Be(20, "BusOff 检出不能被 1s 级采样周期拖慢");
            options.RefreshIntervalMs.Should().Be(200,
                "强制刷新必须节流，避免 20ms 轮询下持续打满原生统计调用（P0-2）");
        }

        [Fact]
        public async Task BusOffPoll_RefreshIsThrottled_NotForcedEveryPoll()
        {
            // P0-2 回归：BusOff 采样每次都可能按 PollIntervalMs 读取，但强制刷新驱动缓存
            // 必须按 RefreshIntervalMs 节流；否则 20ms 轮询会对每通道每秒触发数十次原生调用。
            var driver = new Mock<ICanService>();
            driver.SetupGet(d => d.Capabilities).Returns(CanCapabilities.BusState);
            driver.Setup(d => d.ConnectAsync(It.IsAny<CanChannelConfig>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);
            driver.Setup(d => d.DisconnectAsync(0, It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);
            driver.Setup(d => d.GetBusStateAsync(0, It.IsAny<CancellationToken>()))
                .ReturnsAsync(CanBusState.ErrorActive);
            driver.Setup(d => d.RefreshDiagnosticsAsync(0, It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            var factory = new Mock<ICanServiceFactory>(MockBehavior.Loose);
            factory.Setup(f => f.GetOrCreate(It.IsAny<CanHardwareType>())).Returns(driver.Object);

            using var manager = new CanServiceManager(factory.Object, null, TimeSpan.FromMinutes(1));
            manager.BusRecoveryOptions = new CanBusRecoveryOptions(
                MaxAttempts: 2,
                InitialDelayMs: 10,
                MaxDelayMs: 20,
                PollIntervalMs: 10,
                RefreshIntervalMs: 10_000); // 10s 节流：测试窗口内只允许首次强制刷新

            (await manager.ConnectChannelAsync(new CanChannelConfig(0, 500000))).Should().BeTrue();

            await Task.Delay(400);

            driver.Verify(
                d => d.GetBusStateAsync(0, It.IsAny<CancellationToken>()),
                Times.AtLeast(5),
                "采样本身仍按 PollIntervalMs 持续进行");
            driver.Verify(
                d => d.RefreshDiagnosticsAsync(0, It.IsAny<CancellationToken>()),
                Times.AtMost(2),
                "10s 节流下 400ms 内不允许每次轮询都强制刷新驱动缓存");
        }

        [Fact]
        public async Task BusOff_WithProductionCacheTtl_RecoversWithinOneSecond()
        {
            var service = new VirtualCanService("busoff-production-ttl");
            var factoryMock = new Mock<ICanServiceFactory>(MockBehavior.Loose);
            factoryMock.Setup(f => f.GetOrCreate(It.IsAny<CanHardwareType>())).Returns(service);

            // 生产默认诊断缓存 TTL（1s）：恢复采样必须绕过缓存，否则检出会被拖到秒级
            using var manager = new CanServiceManager(factoryMock.Object, null);
            (await manager.ConnectChannelAsync(new CanChannelConfig(0, 500000))).Should().BeTrue();

            var recovered = new TaskCompletionSource<CanBusRecoveryEvent>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            manager.BusRecoveryStateChanged += (_, e) =>
            {
                if (e.Status == CanBusRecoveryStatus.Recovered) recovered.TrySetResult(e);
            };

            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            service.SetBusState(CanBusState.BusOff);

            await recovered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromMilliseconds(1000),
                "默认配置下 BusOff 必须在 1s 内检出并恢复");
            (await service.GetBusStateAsync(0)).Should().Be(CanBusState.ErrorActive);
        }

        [Fact]
        public async Task BusOff_Recovers_WhenDriverSupportsInPlaceRestart()
        {
            var (service, manager) = CreateManager(out _);
            using (manager)
            {
                (await manager.ConnectChannelAsync(new CanChannelConfig(0, 500000)))
                    .Should().BeTrue();

                var recovered = new TaskCompletionSource<CanBusRecoveryEvent>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                manager.BusRecoveryStateChanged += (_, e) =>
                {
                    if (e.Status == CanBusRecoveryStatus.Recovered) recovered.TrySetResult(e);
                };

                service.SetBusState(CanBusState.BusOff);

                var completed = await Task.WhenAny(recovered.Task, Task.Delay(5000));
                completed.Should().BeSameAs(recovered.Task, "BusOff 应在有限重试内恢复");

                var info = await recovered.Task;
                info.Channel.Should().Be(0);
                info.Attempt.Should().Be(1, "首发成功即恢复");

                (await service.GetBusStateAsync(0)).Should().NotBe(CanBusState.BusOff,
                    "原地重启后控制器应回到 ErrorActive");
            }
        }

        [Fact]
        public async Task BusOff_BothChannelsRecoverIndependently()
        {
            var (service, manager) = CreateManager(out _);
            using (service)
            using (manager)
            {
                var signals = new[] { new TaskCompletionSource(), new TaskCompletionSource() };
                manager.BusRecoveryStateChanged += (_, e) =>
                {
                    if (e.Status == CanBusRecoveryStatus.Recovered) signals[e.Channel].TrySetResult();
                };
                for (int ch = 0; ch < 2; ch++)
                    (await manager.ConnectChannelAsync(new CanChannelConfig(ch, 500000))).Should().BeTrue();
                service.SetBusState(CanBusState.BusOff, 0);
                service.SetBusState(CanBusState.BusOff, 1);
                await Task.WhenAll(signals.Select(s => s.Task)).WaitAsync(TimeSpan.FromSeconds(5));
                (await service.GetBusStateAsync(0)).Should().Be(CanBusState.ErrorActive);
                (await service.GetBusStateAsync(1)).Should().Be(CanBusState.ErrorActive);
            }
        }

        [Fact]
        public async Task FailedFallback_DisconnectedUnknown_StillExhaustsRetryBudget()
        {
            var driver = new Mock<ICanService>();
            int connects = 0;
            bool connected = false;
            driver.SetupGet(d => d.Capabilities).Returns(CanCapabilities.BusState);
            driver.Setup(d => d.ConnectAsync(It.IsAny<CanChannelConfig>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => connected = ++connects == 1);
            driver.Setup(d => d.DisconnectAsync(0, It.IsAny<CancellationToken>()))
                .Callback(() => connected = false).Returns(Task.CompletedTask);
            driver.Setup(d => d.GetBusStateAsync(0, It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => connected ? CanBusState.BusOff : CanBusState.Unknown);
            var factory = new Mock<ICanServiceFactory>();
            factory.Setup(f => f.GetOrCreate(It.IsAny<CanHardwareType>())).Returns(driver.Object);
            using var manager = new CanServiceManager(factory.Object, null, TimeSpan.FromMilliseconds(1));
            manager.BusRecoveryOptions = new(2, 10, 20, 10);
            var exhausted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            manager.BusRecoveryStateChanged += (_, e) =>
            {
                if (e.Status == CanBusRecoveryStatus.Exhausted) exhausted.TrySetResult();
            };
            (await manager.ConnectChannelAsync(new CanChannelConfig(0, 500000))).Should().BeTrue();
            await exhausted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            connects.Should().Be(3, "初次连接之后只允许两次失败重连");
        }

        [Fact]
        public async Task BusOff_ReconnectWithSameConfig_DiscardsOldRecovery()
        {
            var (service, manager) = CreateManager(out _);
            using (manager)
            using (var resume = new ManualResetEventSlim())
            {
                var config = new CanChannelConfig(0, 500000);
                var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var recovered = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                int scheduled = 0;
                manager.BusRecoveryStateChanged += (_, e) =>
                {
                    if (e.Status == CanBusRecoveryStatus.Recovering && ++scheduled == 1)
                    {
                        pending.TrySetResult();
                        resume.Wait(TimeSpan.FromSeconds(5));
                    }
                    if (e.Status == CanBusRecoveryStatus.Recovered) recovered.TrySetResult(scheduled);
                };

                (await manager.ConnectChannelAsync(config)).Should().BeTrue();
                service.SetBusState(CanBusState.BusOff);
                await pending.Task.WaitAsync(TimeSpan.FromSeconds(5));
                try
                {
                    await manager.DisconnectChannelAsync(0);
                    (await manager.ConnectChannelAsync(config)).Should().BeTrue();
                    service.SetBusState(CanBusState.BusOff);
                }
                finally { resume.Set(); }

                (await recovered.Task.WaitAsync(TimeSpan.FromSeconds(5))).Should().Be(2,
                    "同一配置重连后只能由新会话自己的恢复任务重启总线");
            }
        }

        [Fact]
        public async Task BusOff_WhenRestartKeepsFailing_ExhaustsAndReportsFaulted()
        {
            var (service, manager) = CreateManager(out _);
            using (manager)
            {
                (await manager.ConnectChannelAsync(new CanChannelConfig(0, 500000)))
                    .Should().BeTrue();

                var exhausted = new TaskCompletionSource<CanBusRecoveryEvent>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                manager.BusRecoveryStateChanged += (_, e) =>
                {
                    if (e.Status == CanBusRecoveryStatus.Exhausted) exhausted.TrySetResult(e);
                };

                service.FailBusRecovery = true;
                service.SetBusState(CanBusState.BusOff);

                var completed = await Task.WhenAny(exhausted.Task, Task.Delay(5000));
                completed.Should().BeSameAs(exhausted.Task, "连续恢复失败应上报 Exhausted");

                var info = await exhausted.Task;
                info.Attempt.Should().Be(2, "MaxAttempts=2 时用尽两次后停止");
                info.Detail.Should().Contain("停止自动恢复");
            }
        }
        [Fact]
        public async Task BusOffPoll_ForceRefresh_CallsDriverRefreshToBypassItsSampleCache()
        {
            // P0-1：Manager 的 forceRefresh 必须真正传到驱动；
            // 仅绕过 Manager 自己的缓存不足以绕过 Kvaser 内部 1s 采样缓存。
            var driver = new Mock<ICanService>();
            driver.SetupGet(d => d.Capabilities).Returns(CanCapabilities.BusState);
            driver.Setup(d => d.ConnectAsync(It.IsAny<CanChannelConfig>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);
            driver.Setup(d => d.DisconnectAsync(0, It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);
            driver.Setup(d => d.GetBusStateAsync(0, It.IsAny<CancellationToken>()))
                .ReturnsAsync(CanBusState.BusOff);
            driver.Setup(d => d.RefreshDiagnosticsAsync(0, It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            var factory = new Mock<ICanServiceFactory>(MockBehavior.Loose);
            factory.Setup(f => f.GetOrCreate(It.IsAny<CanHardwareType>())).Returns(driver.Object);

            // 故意使用 1 分钟 TTL：只有驱动侧强制刷新才能让 BusOff 在几十毫秒内被发现。
            using var manager = new CanServiceManager(factory.Object, null, TimeSpan.FromMinutes(1));
            manager.BusRecoveryOptions = new(2, 10, 20, 10);

            var recovering = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            manager.BusRecoveryStateChanged += (_, e) =>
            {
                if (e.Status == CanBusRecoveryStatus.Recovering) recovering.TrySetResult();
            };

            (await manager.ConnectChannelAsync(new CanChannelConfig(0, 500000))).Should().BeTrue();

            await recovering.Task.WaitAsync(TimeSpan.FromSeconds(3));

            driver.Verify(
                d => d.RefreshDiagnosticsAsync(0, It.IsAny<CancellationToken>()),
                Times.AtLeastOnce,
                "BusOff 轮询必须先强制驱动刷新，再读取状态");
        }

        [Fact]
        public void PerChannelErrorFrameCounter_IsolatesChannelsAndReset()
        {
            var counter = new PerChannelErrorFrameCounter();

            counter.Increment(0);
            counter.Increment(0);
            counter.Increment(1);

            counter.Read(0).Should().Be(2);
            counter.Read(1).Should().Be(1);

            counter.Reset(0);

            counter.Read(0).Should().Be(0);
            counter.Read(1).Should().Be(1, "重置 CH0 不得影响 CH1");
        }

        [Fact]
        public void StateTransitions_EmitBusOffAndRestartOnly()
        {
            CanBusStateTransitions.Detect(CanBusState.Unknown, CanBusState.BusOff)
                .Should().BeNull("首次观测不产生事件");
            CanBusStateTransitions.Detect(CanBusState.ErrorActive, CanBusState.BusOff)
                .Should().Be(CanBusErrorKind.BusOff);
            CanBusStateTransitions.Detect(CanBusState.BusOff, CanBusState.ErrorActive)
                .Should().Be(CanBusErrorKind.Restart);
            CanBusStateTransitions.Detect(CanBusState.ErrorActive, CanBusState.ErrorWarning)
                .Should().BeNull("P0 只上报 BusOff/恢复");
            CanBusStateTransitions.Detect(CanBusState.BusOff, CanBusState.BusOff)
                .Should().BeNull();
            CanBusStateTransitions.Detect(CanBusState.BusOff, CanBusState.Unknown)
                .Should().BeNull("未知状态不做恢复判定");
        }
    }
}
