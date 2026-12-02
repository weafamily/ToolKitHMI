using System;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Channels;
using FluentAssertions;
using Moq;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Hardware;
using Allinone.Services.Can.Manager;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// VirtualCanService 基线测试（Phase 0）。
    /// <para>
    /// 目的：在没有 Kvaser/TOSUN 硬件的环境下，锁定 CAN 驱动层以下契约：
    /// 1. 连接/断开与通道表语义；
    /// 2. 同会话虚拟总线的一端发送、另一端观察者收到 Rx 帧（发送方不回显）；
    /// 3. 接收启停、观察者异常隔离、通道 Faulted 通知；
    /// 4. 诊断查询（总线负载 / 错误帧）的可注入性；
    /// 5. Manager 门面 → 硬件服务 → 观察者的完整转发链路与发送队列完成契约。
    /// </para>
    /// 会话标识按用例随机生成，避免并行执行时相互串台。
    /// </summary>
    public class VirtualCanServiceTests
    {
        private const int TimeoutMs = 3000;

        private static string NewSession() => "test-" + Guid.NewGuid().ToString("N");

        private static CanChannelConfig Cfg(int channel) => new(channel, 500_000);

        private static CanMessage Msg(int channel, uint id, params byte[] data)
            => new(timestampUs: 0, channel: channel, id: id,
                data: data.Length == 0 ? new byte[] { 0x00 } : data,
                direction: CanDirectionType.Tx, frameFormat: CanFrameFormat.CAN);

        private static Mock<ICanServiceFactory> FactoryFor(ICanService service)
        {
            var mock = new Mock<ICanServiceFactory>(MockBehavior.Loose);
            mock.Setup(f => f.GetOrCreate(It.IsAny<CanHardwareType>())).Returns(service);
            return mock;
        }

        // ──────────────────────────── 服务层 ────────────────────────────

        [Fact]
        public async Task Connect_WhenCalled_TracksChannelAndEnumeratesVirtualChannels()
        {
            using var service = new VirtualCanService(NewSession());

            (await service.ConnectAsync(Cfg(1))).Should().BeTrue();

            service.GetConnectedChannel().Should().Be(1);
            service.GetAvailableChannels().Should().HaveCount(VirtualCanService.DefaultChannelCount);
            service.GetBaudrateInfos(isCanFd: false).Should().NotBeEmpty();
        }

        [Fact]
        public async Task Transmit_ToPeerOnSameSession_DeliversRxFrameOnReceiverChannel()
        {
            var session = NewSession();
            using var sender = new VirtualCanService(session);
            using var receiver = new VirtualCanService(session);
            var observer = new CapturingObserver();

            receiver.AttachObserver(observer);
            (await receiver.ConnectAsync(Cfg(0))).Should().BeTrue();
            await receiver.StartReceiveAsync(0);
            (await sender.ConnectAsync(Cfg(0))).Should().BeTrue();

            (await sender.TransmitAsync(Msg(0, 0x123, 0x11, 0x22))).Should().BeTrue();

            var rx = await observer.NextMessageAsync(TimeoutMs);
            rx.Id.Should().Be(0x123);
            rx.Channel.Should().Be(0);
            rx.Direction.Should().Be(CanDirectionType.Rx);
            rx.Data.ToArray().Should().Equal(0x11, 0x22);
            rx.SystemTimestampUs.Should().BeGreaterThan(0, "接收落地应带系统墙钟时间（阶段 2A）");
        }

        [Fact]
        public async Task Transmit_EchoesTxFrameBackToSenderObserver()
        {
            var session = NewSession();
            using var sender = new VirtualCanService(session);
            using var receiver = new VirtualCanService(session);
            var senderObserver = new CapturingObserver();
            var receiverObserver = new CapturingObserver();

            sender.AttachObserver(senderObserver);
            receiver.AttachObserver(receiverObserver);
            (await sender.ConnectAsync(Cfg(0))).Should().BeTrue();
            (await receiver.ConnectAsync(Cfg(0))).Should().BeTrue();
            await sender.StartReceiveAsync(0);
            await receiver.StartReceiveAsync(0);

            (await sender.TransmitAsync(Msg(0, 0x200, 0x01))).Should().BeTrue();
            (await receiverObserver.NextMessageAsync(TimeoutMs)).Direction.Should()
                .Be(CanDirectionType.Rx, "对端仍以 Rx 方向接收");

            // 发送方收到自己的回显：方向为 Tx，携带真实发送时刻（UI 不再乐观插入）
            var tx = await senderObserver.NextMessageAsync(TimeoutMs);
            tx.Id.Should().Be(0x200);
            tx.Direction.Should().Be(CanDirectionType.Tx);
        }

        [Fact]
        public async Task TransmitDetailed_WithAckRequest_ReturnsBusAck()
        {
            var session = NewSession();
            using var service = new VirtualCanService(session);

            (await service.ConnectAsync(Cfg(0))).Should().BeTrue();

            var message = new CanMessage(0, 0, 0x301, new byte[] { 0x01 }, CanDirectionType.Tx);
            var result = await service.TransmitDetailedAsync(message, CanSendOptions.RequireAck(100));

            result.Success.Should().BeTrue();
            result.Delivery.Should().Be(CanTxDelivery.BusAck, "虚拟总线无真实 ACK 竞争，成功即视为已送达");
        }

        [Fact]
        public async Task Transmit_ZeroLengthFrame_EchoedWithEmptyData()
        {
            var session = NewSession();
            using var sender = new VirtualCanService(session);
            var observer = new CapturingObserver();

            sender.AttachObserver(observer);
            (await sender.ConnectAsync(Cfg(0))).Should().BeTrue();
            await sender.StartReceiveAsync(0);

            var message = new CanMessage(0, 0, 0x300, Array.Empty<byte>(), CanDirectionType.Tx);
            (await sender.TransmitAsync(message)).Should().BeTrue();

            var tx = await observer.NextMessageAsync(TimeoutMs);
            tx.Id.Should().Be(0x300);
            tx.DataLength.Should().Be(0, "DLC=0 空帧必须原样回显");
        }

        [Fact]
        public async Task Transmit_WhenChannelNotConnected_ThrowsCanServiceException()
        {
            using var service = new VirtualCanService(NewSession());

            await Assert.ThrowsAsync<CanServiceException>(
                () => service.TransmitAsync(Msg(0, 0x123, 0x01)));
        }

        [Fact]
        public async Task Transmit_RemoteFrame_IsDeliveredWithRequestedDlc()
        {
            var session = NewSession();
            using var sender = new VirtualCanService(session);
            using var receiver = new VirtualCanService(session);
            var receiverObserver = new CapturingObserver();
            var senderObserver = new CapturingObserver();

            receiver.AttachObserver(receiverObserver);
            sender.AttachObserver(senderObserver);
            (await receiver.ConnectAsync(Cfg(0))).Should().BeTrue();
            (await sender.ConnectAsync(Cfg(0))).Should().BeTrue();
            await receiver.StartReceiveAsync(0);
            await sender.StartReceiveAsync(0);

            sender.Capabilities.Supports(CanCapabilities.RemoteFrame).Should().BeTrue(
                "虚拟后端已实现远程帧透传，能力位必须声明");

            var remote = new CanMessage(
                timestampUs: 0, channel: 0, id: 0x123, data: Array.Empty<byte>(),
                direction: CanDirectionType.Tx, isRemoteFrame: true, dlc: 8);

            (await sender.TransmitAsync(remote)).Should().BeTrue();

            var rx = await receiverObserver.NextMessageAsync(TimeoutMs);
            rx.Id.Should().Be(0x123);
            rx.IsRemoteFrame.Should().BeTrue();
            rx.DataLength.Should().Be(0, "远程帧不携带数据段");
            rx.Dlc.Should().Be(8, "远程帧 DLC 表示请求的数据长度");

            var echo = await senderObserver.NextMessageAsync(TimeoutMs);
            echo.Direction.Should().Be(CanDirectionType.Tx);
            echo.IsRemoteFrame.Should().BeTrue("TX 回显必须保留远程帧标志");
            echo.Dlc.Should().Be(8, "TX 回显必须保留请求 DLC");
        }

        [Fact]
        public async Task StopReceive_AfterStarted_StopsDelivery()
        {
            var session = NewSession();
            using var sender = new VirtualCanService(session);
            using var receiver = new VirtualCanService(session);
            var observer = new CapturingObserver();

            receiver.AttachObserver(observer);
            (await receiver.ConnectAsync(Cfg(0))).Should().BeTrue();
            (await sender.ConnectAsync(Cfg(0))).Should().BeTrue();

            await receiver.StartReceiveAsync(0);
            (await sender.TransmitAsync(Msg(0, 0x301, 0x01))).Should().BeTrue();
            (await observer.NextMessageAsync(TimeoutMs)).Id.Should().Be(0x301);

            await receiver.StopReceiveAsync(0);
            receiver.IsReceiving(0).Should().BeFalse();

            (await sender.TransmitAsync(Msg(0, 0x302, 0x02))).Should().BeTrue();
            await Task.Delay(300);
            observer.TryReadMessage(out _).Should().BeFalse();
        }

        [Fact]
        public async Task Observers_AreIsolated_WhenOneObserverThrows()
        {
            var session = NewSession();
            using var sender = new VirtualCanService(session);
            using var receiver = new VirtualCanService(session);
            var throwing = new ThrowingObserver();
            var capturing = new CapturingObserver();

            receiver.AttachObserver(throwing);
            receiver.AttachObserver(capturing);
            (await receiver.ConnectAsync(Cfg(0))).Should().BeTrue();
            await receiver.StartReceiveAsync(0);
            (await sender.ConnectAsync(Cfg(0))).Should().BeTrue();

            (await sender.TransmitAsync(Msg(0, 0x400, 0x0A))).Should().BeTrue();

            // 前一个观察者抛异常不影响后一个
            (await capturing.NextMessageAsync(TimeoutMs)).Id.Should().Be(0x400);
        }

        [Fact]
        public async Task SimulateChannelFault_NotifiesFaultedAndClearsConnection()
        {
            using var service = new VirtualCanService(NewSession());
            var observer = new CapturingObserver();
            service.AttachObserver(observer);

            (await service.ConnectAsync(Cfg(0))).Should().BeTrue();
            service.GetConnectedChannel().Should().Be(0);

            service.SimulateChannelFault(0, "设备拔出");

            // 状态流为 FIFO：先 ConnectAsync 广播的 Connected，再 Faulted
            (await observer.NextStatusAsync(TimeoutMs)).State.Should().Be(ChannelConnectionState.Connected);
            var status = await observer.NextStatusAsync(TimeoutMs);
            status.ChannelNumber.Should().Be(0);
            status.State.Should().Be(ChannelConnectionState.Faulted);
            status.ErrorMessage.Should().Be("设备拔出");
            service.GetConnectedChannel().Should().Be(-1);

            await Assert.ThrowsAsync<CanServiceException>(
                () => service.TransmitAsync(Msg(0, 0x501, 0x01)));
        }

        [Fact]
        public async Task BusLoadAndErrorFrameCount_ReturnInjectedValues()
        {
            using var service = new VirtualCanService(NewSession());
            (await service.ConnectAsync(Cfg(0))).Should().BeTrue();

            service.SetBusLoad(37.5);
            service.InjectErrorFrames(3);

            (await service.GetBusLoadAsync(0)).Should().BeApproximately(37.5, 0.01);
            (await service.GetErrorFrameCountAsync(0)).Should().Be(3);
        }

        /// <summary>
        /// 高负载注入：负载率必须裁剪到物理范围 0~100，避免 UI 展示非法值；
        /// 100% 满载值必须可原样查回（用于高负载场景回归）。
        /// </summary>
        [Theory]
        [InlineData(-12.5, 0.0)]
        [InlineData(0.0, 0.0)]
        [InlineData(88.8, 88.8)]
        [InlineData(100.0, 100.0)]
        [InlineData(160.0, 100.0)]
        public async Task SetBusLoad_ClampsToPhysicalRange(double injected, double expected)
        {
            using var service = new VirtualCanService(NewSession());
            (await service.ConnectAsync(Cfg(0))).Should().BeTrue();

            service.SetBusLoad(injected);

            (await service.GetBusLoadAsync(0)).Should().BeApproximately(expected, 0.05);
        }

        [Fact]
        public async Task SetBusLoad_NaN_FallsBackToZero()
        {
            using var service = new VirtualCanService(NewSession());
            (await service.ConnectAsync(Cfg(0))).Should().BeTrue();

            service.SetBusLoad(double.NaN);

            (await service.GetBusLoadAsync(0)).Should().Be(0,
                "NaN 不能进入统计展示，按 0 降级");
        }

        /// <summary>
        /// 热插拔：设备拔出（Faulted）后回插，同一通道重新连接必须成功且收发链路恢复，
        /// 不能残留“已故障/未连接”状态导致后续发送永久失败。
        /// </summary>
        [Fact]
        public async Task SimulateChannelFault_ThenReconnect_RestoresTransmission()
        {
            var session = NewSession();
            using var sender = new VirtualCanService(session);
            using var receiver = new VirtualCanService(session);
            var observer = new CapturingObserver();
            var senderObserver = new CapturingObserver();

            receiver.AttachObserver(observer);
            sender.AttachObserver(senderObserver);
            (await receiver.ConnectAsync(Cfg(0))).Should().BeTrue();
            await receiver.StartReceiveAsync(0);
            (await sender.ConnectAsync(Cfg(0))).Should().BeTrue();

            sender.SimulateChannelFault(0, "设备拔出");
            // 故障清理在生命周期门内异步执行：先等待 Faulted 通知，避免竞态断言
            (await senderObserver.NextStatusAsync(TimeoutMs)).State
                .Should().Be(ChannelConnectionState.Connected);
            (await senderObserver.NextStatusAsync(TimeoutMs)).State
                .Should().Be(ChannelConnectionState.Faulted);
            sender.GetConnectedChannel().Should().Be(-1);

            // 热插拔回插：重新连接后应恢复可用
            (await sender.ConnectAsync(Cfg(0))).Should().BeTrue();
            sender.GetConnectedChannel().Should().Be(0);

            (await sender.TransmitAsync(Msg(0, 0x710, 0x33))).Should().BeTrue(
                "重连后发送必须恢复，不得因上一次故障残留而拒绝");
            (await observer.NextMessageAsync(TimeoutMs)).Id.Should().Be(0x710,
                "重连后对端仍应收到报文");
        }

        [Fact]
        public async Task Dispose_IsIdempotent_AndLeavesSession()
        {
            var session = NewSession();
            using var peer = new VirtualCanService(session);
            var service = new VirtualCanService(session);

            (await service.ConnectAsync(Cfg(0))).Should().BeTrue();

            service.Dispose();
            service.Dispose();

            service.IsDisposed.Should().BeTrue();
            peer.IsDisposed.Should().BeFalse();

            // 已释放实例不再参与广播：对端发送不应抛异常
            (await peer.ConnectAsync(Cfg(0))).Should().BeTrue();
            (await peer.TransmitAsync(Msg(0, 0x601, 0x01))).Should().BeTrue();
        }

        [Fact]
        public async Task Transmit_AcrossDifferentSessions_IsNotDelivered()
        {
            using var sender = new VirtualCanService(NewSession());
            using var isolatedReceiver = new VirtualCanService(NewSession());
            var observer = new CapturingObserver();

            isolatedReceiver.AttachObserver(observer);
            (await isolatedReceiver.ConnectAsync(Cfg(0))).Should().BeTrue();
            await isolatedReceiver.StartReceiveAsync(0);
            (await sender.ConnectAsync(Cfg(0))).Should().BeTrue();

            (await sender.TransmitAsync(Msg(0, 0x700, 0x01))).Should().BeTrue();
            await Task.Delay(300);

            observer.TryReadMessage(out _).Should().BeFalse();
        }

        // ──────────────────────────── 虚拟对端演示流量 ────────────────────────────

        [Fact]
        public async Task DemoTraffic_WhenReceiving_DeliversDemoRxFramesPeriodically()
        {
            using var service = new VirtualCanService(NewSession(), 2, null, enableDemoTraffic: true);
            var observer = new CapturingObserver();
            service.AttachObserver(observer);

            (await service.ConnectAsync(Cfg(0))).Should().BeTrue();
            await service.StartReceiveAsync(0);

            var ids = new List<uint>();
            for (int i = 0; i < 3; i++)
            {
                var message = await observer.NextMessageAsync(TimeoutMs);
                message.Direction.Should().Be(CanDirectionType.Rx);
                message.Channel.Should().Be(0);
                message.Data.ToArray().Should().NotBeEmpty();
                ids.Add(message.Id);
            }

            ids.Should().Contain(0x100u);
            ids.Should().Contain(0x200u);
            ids.Distinct().Should().HaveCountGreaterThan(1);
        }

        [Fact]
        public async Task DemoTraffic_WhenNotReceiving_DoesNotEmit()
        {
            using var service = new VirtualCanService(NewSession(), 2, null, enableDemoTraffic: true);
            var observer = new CapturingObserver();
            service.AttachObserver(observer);

            // 仅连接、不启动接收：演示流量应完全静默
            (await service.ConnectAsync(Cfg(0))).Should().BeTrue();
            await Task.Delay(400);

            observer.TryReadMessage(out _).Should().BeFalse();
        }

        [Fact]
        public async Task DemoTraffic_WhenDisabled_DoesNotEmit()
        {
            using var service = new VirtualCanService(NewSession());
            var observer = new CapturingObserver();
            service.AttachObserver(observer);

            (await service.ConnectAsync(Cfg(0))).Should().BeTrue();
            await service.StartReceiveAsync(0);
            await Task.Delay(400);

            observer.TryReadMessage(out _).Should().BeFalse();
        }

        // ──────────────────────────── Manager 门面基线 ────────────────────────────

        [Fact]
        public async Task Manager_ConnectSend_CompletesAndForwardsPeerFrameToObserver()
        {
            var session = NewSession();
            using var serviceA = new VirtualCanService(session);
            using var serviceB = new VirtualCanService(session);
            var factoryA = FactoryFor(serviceA);
            var factoryB = FactoryFor(serviceB);
            using var managerA = new CanServiceManager(factoryA.Object, null);
            using var managerB = new CanServiceManager(factoryB.Object, null);

            var observer = new CapturingObserver();
            managerB.AttachObserver(observer);

            (await managerA.ConnectChannelAsync(Cfg(0))).Should().BeTrue();
            (await managerB.ConnectChannelAsync(Cfg(0))).Should().BeTrue();

            // 发送队列完成契约：返回 true 表示硬件发送成功
            (await managerA.SendAsync(Msg(0, 0x7AA, 0xDE, 0xAD))).Should().BeTrue();

            // Manager 门面 → 硬件 Subject → 内部转发 → Manager Subject → 观察者
            var rx = await observer.NextMessageAsync(TimeoutMs);
            rx.Id.Should().Be(0x7AA);
            rx.Data.ToArray().Should().Equal(0xDE, 0xAD);
            rx.Direction.Should().Be(CanDirectionType.Rx);

            managerA.GetConnectionSnapshot().IsConnected.Should().BeTrue();
            managerA.PendingSendCount.Should().Be(0);
        }

        [Fact]
        public async Task Manager_WhenPeerBackendUnavailable_SendReportsFailureWithoutHanging()
        {
            var session = NewSession();
            using var service = new VirtualCanService(session);
            var factory = FactoryFor(service);
            using var manager = new CanServiceManager(factory.Object, null);

            (await manager.ConnectChannelAsync(Cfg(0))).Should().BeTrue();

            // 断开后发送：基类在发送入口抛出"通道未连接"，Manager 将其转为条目异常完成，不悬挂
            await manager.DisconnectChannelAsync(0);
            await Assert.ThrowsAsync<CanServiceException>(
                () => manager.SendAsync(Msg(0, 0x7BB, 0x01)));
        }

        // ──────────────────────────── 测试替身 ────────────────────────────

        private sealed class CapturingObserver : ICanMessageObserver
        {
            private readonly Channel<CanMessage> _messages = Channel.CreateUnbounded<CanMessage>();
            private readonly Channel<ChannelStatusInfo> _statuses = Channel.CreateUnbounded<ChannelStatusInfo>();

            public CapturingObserver(string? observerId = null)
                => ObserverId = observerId ?? Guid.NewGuid().ToString("N");

            public string ObserverId { get; }

            public void OnMessageReceived(object sender, CanMessage message)
                => _messages.Writer.TryWrite(message);

            public void OnChannelStatusChanged(object sender, ChannelStatusInfo status)
                => _statuses.Writer.TryWrite(status);

            public bool TryReadMessage(out CanMessage? message)
                => _messages.Reader.TryRead(out message);

            public async Task<CanMessage> NextMessageAsync(int timeoutMs = TimeoutMs)
            {
                using var cts = new CancellationTokenSource(timeoutMs);
                return await _messages.Reader.ReadAsync(cts.Token);
            }

            public async Task<ChannelStatusInfo> NextStatusAsync(int timeoutMs = TimeoutMs)
            {
                using var cts = new CancellationTokenSource(timeoutMs);
                return await _statuses.Reader.ReadAsync(cts.Token);
            }
        }

        private sealed class ThrowingObserver : ICanMessageObserver
        {
            public string ObserverId => "throwing-observer";

            public void OnMessageReceived(object sender, CanMessage message)
                => throw new InvalidOperationException("观察者故意抛异常");

            public void OnChannelStatusChanged(object sender, ChannelStatusInfo status)
                => throw new InvalidOperationException("观察者故意抛异常");
        }
    }
}
