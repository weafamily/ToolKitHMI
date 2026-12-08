using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Uds.Adapter;
using Allinone.Services.Uds.Abstractions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// CanControllerAdapter 跨请求响应污染回归测试（P1-11 ①）。
    /// 场景：请求 A 超时（receiver 残留队列）→ 请求 B 开始 → A 的迟到帧到达——
    /// 旧实现级联投递给 B（响应污染）；新实现丢弃迟到帧，B 只收到自己的帧。
    /// </summary>
    public class CanControllerAdapterTests
    {
        private const uint RxId = 0x7E8;

        private static CanMessage MakeMessage(uint id, byte[] data) =>
            new(timestampUs: 0, channel: 0, id: id, data: data,
                direction: CanDirectionType.Rx, frameFormat: CanFrameFormat.CAN);

        [Fact]
        public async Task LateFrame_FromTimedOutRequest_NotDeliveredToNextReceiver()
        {
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            var adapter = new CanControllerAdapter(canMock.Object);
            adapter.Open(0, 0x7E0, RxId);

            try
            {
                // 请求 A：短超时 → 超时后 receiver 残留队列（IsCancelled=true）
                var taskA = adapter.AsyncReceive(RxId, 50, CancellationToken.None);
                await Assert.ThrowsAsync<TimeoutException>(() => taskA);
                await Task.Delay(50); // 确保超时回调完成置位

                // 请求 B：挂起等待自己的帧
                var taskB = adapter.AsyncReceive(RxId, 5000, CancellationToken.None);

                // 投递 A 的迟到帧 → 必须被丢弃（P1-11 ①），B 不得收到
                ((ICanMessageObserver)adapter).OnMessageReceived(this,
                    MakeMessage(RxId, new byte[] { 0x10, 0x00, 0x62, 0xF1, 0x90, 0x01, 0x02, 0x03 }));
                await Task.Delay(100);
                taskB.IsCompleted.Should().BeFalse("迟到帧不得投递给下一个请求（P1-11 ①）");

                // 投递 B 的真帧 → B 正常完成
                var fresh = new byte[] { 0x06, 0x62, 0xF1, 0x90, 0x01, 0x02, 0x03 };
                ((ICanMessageObserver)adapter).OnMessageReceived(this, MakeMessage(RxId, fresh));
                var data = await taskB.WaitAsync(TimeSpan.FromSeconds(5));
                data.Should().Equal(fresh);
            }
            finally
            {
                adapter.Close();
            }
        }

        [Fact]
        public async Task LateFrame_NotCachedForNextRequest()
        {
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            var adapter = new CanControllerAdapter(canMock.Object);
            adapter.Open(0, 0x7E0, RxId);

            try
            {
                // 请求 A 超时残留
                var taskA = adapter.AsyncReceive(RxId, 50, CancellationToken.None);
                await Assert.ThrowsAsync<TimeoutException>(() => taskA);
                await Task.Delay(50);

                // 迟到帧到达（无有效等待者）→ 必须丢弃且不得进入帧缓存
                ((ICanMessageObserver)adapter).OnMessageReceived(this,
                    MakeMessage(RxId, new byte[] { 0x02, 0x62, 0xF1 }));
                await Task.Delay(100);

                // 请求 B：若迟到帧被缓存，B 会立即拿到它（错误）；正确行为是 B 等待自己的帧
                var taskB = adapter.AsyncReceive(RxId, 300, CancellationToken.None);
                var completed = await Task.WhenAny(taskB, Task.Delay(150));
                completed.Should().NotBeSameAs(taskB, "B 应等待自己的帧，而非立即拿到缓存");
                taskB.IsCompleted.Should().BeFalse("迟到帧不得进入帧缓存被下一请求消费");

                // 清理：投递真帧让 B 完成
                var fresh = new byte[] { 0x02, 0x62, 0xF1 };
                ((ICanMessageObserver)adapter).OnMessageReceived(this, MakeMessage(RxId, fresh));
                var data = await taskB.WaitAsync(TimeSpan.FromSeconds(5));
                data.Should().Equal(fresh);
            }
            finally
            {
                adapter.Close();
            }
        }

        [Fact]
        public async Task BeginReceive_FrameArrivesBeforeWait_DeliveredInsteadOfDropped()
        {
            // 回归（响应早到竞态）：发送前注册的等待者必须能接收「注册后、WaitAsync 前」到达的帧。
            // 旧实现在发送完成后才注册，早到帧因无等待者被直接丢弃（日志 ⚠ 且不进帧缓存）。
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            var adapter = new CanControllerAdapter(canMock.Object);
            adapter.Open(0, 0x7E0, RxId);

            try
            {
                using var handle = adapter.BeginReceive(RxId, CancellationToken.None);

                // 模拟 ECU 极快响应：帧在发送完成（即 WaitAsync 之前）就到达
                var early = new byte[] { 0x06, 0x50, 0x03, 0x00, 0x32, 0x01, 0xF4, 0x00 };
                ((ICanMessageObserver)adapter).OnMessageReceived(this, MakeMessage(RxId, early));

                var data = await handle.AsyncWait(50, CancellationToken.None);
                data.Should().Equal(early, "预注册的等待者应收到早到帧，而非被丢弃后耗尽超时");
            }
            finally
            {
                adapter.Close();
            }
        }

        [Theory]
        [InlineData(0x18DA10F1u, true)]   // 29 位扩展帧
        [InlineData(0x7E0u, false)]       // 11 位标准帧
        [InlineData(0x100u, true)]        // 低 ID 扩展帧：显式标志优先,与 ID 数值无关
        public async Task SendAsync_PropagatesExtendedFlagToCanMessage(uint canId, bool isExtended)
        {
            // 回归：驱动层已改为按 CanMessage.IsExtended 选帧格式，
            // 适配器若漏传该标志，29 位 ID 帧会被当标准帧下发。
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            CanMessage? captured = null;
            CanSendOptions capturedOptions = default;
            canMock.Setup(m => m.AsyncSendFrame(It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()))
                .Callback<CanMessage, CanSendOptions, CancellationToken>((msg, options, _) =>
                {
                    captured = msg;
                    capturedOptions = options;
                })
                .ReturnsAsync(CanSendResult.Ok(delivery: CanTxDelivery.BusAck));

            var adapter = new CanControllerAdapter(canMock.Object);
            adapter.Open(0, 0x7E0, RxId);

            try
            {
                await adapter.AsyncSend(canId, new byte[] { 0x02, 0x10, 0x03 }, isExtended);

                captured.Should().NotBeNull();
                captured!.Id.Should().Be(canId);
                captured.IsExtended.Should().Be(isExtended);
                // P1-5：UDS 请求必须走高优先级保留通道，避免被周期帧洪峰淘汰
                capturedOptions.Priority.Should().Be(CanSendPriority.High);
                // P2-3：诊断请求请求总线 ACK，驱动支持时才能区分"已上总线"与"仅入队"
                capturedOptions.WaitForAck.Should().BeTrue();
                adapter.LastTxDelivery.Should().Be(CanTxDelivery.BusAck);
            }
            finally
            {
                adapter.Close();
            }
        }

        [Fact]
        public async Task SendAsync_UsesNonRetryableTimeoutSemantics()
        {
            // R-03：诊断请求非幂等，超时语义不明确时不得让驱动自动重发，避免同一请求重复上总线。
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            CanMessage? captured = null;
            canMock.Setup(m => m.AsyncSendFrame(It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()))
                .Callback<CanMessage, CanSendOptions, CancellationToken>((msg, _, _) => captured = msg)
                .ReturnsAsync(CanSendResult.Ok());

            var adapter = new CanControllerAdapter(canMock.Object);
            adapter.Open(0, 0x7E0, RxId);

            try
            {
                await adapter.AsyncSend(0x7E0, new byte[] { 0x02, 0x10, 0x03 }, isExtended: false);

                captured.Should().NotBeNull();
                captured!.AllowTimeoutRetry.Should().BeFalse();
            }
            finally
            {
                adapter.Close();
            }
        }

        [Theory]
        [InlineData(CanSendStatus.NotConnected, "未连接")]
        [InlineData(CanSendStatus.QueueFull, "队列已满")]
        [InlineData(CanSendStatus.BusOff, "BusOff")]
        public async Task SendAsync_FailureClassification_IsPreservedInException(
            CanSendStatus status, string expectedFragment)
        {
            // P2-3：失败原因不能被压扁成同一条笼统消息
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            canMock.Setup(m => m.AsyncSendFrame(It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(CanSendResult.Fail(status, "driver-detail"));

            var adapter = new CanControllerAdapter(canMock.Object);
            adapter.Open(0, 0x7E0, RxId);

            try
            {
                var act = () => adapter.AsyncSend(0x7E0, new byte[] { 0x02, 0x10, 0x03 }, isExtended: false);

                var ex = await act.Should().ThrowAsync<CanServiceException>();
                ex.Which.Message.Should().Contain(expectedFragment);
                ex.Which.Message.Should().Contain("driver-detail");
                ex.Which.SendStatus.Should().Be(status);
                adapter.LastTxDelivery.Should().Be(CanTxDelivery.None);
            }
            finally
            {
                adapter.Close();
            }
        }

        [Fact]
        public async Task BeginReceive_DoesNotStartTimeout_UntilWaitAsync()
        {
            // 回归：注册阶段不得起算响应超时——否则发送耗时（N_AsMs）会吃掉 ECU 的响应时间
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            var adapter = new CanControllerAdapter(canMock.Object);
            adapter.Open(0, 0x7E0, RxId);

            try
            {
                using var handle = adapter.BeginReceive(RxId, CancellationToken.None);

                // 注册后静置远超后续超时值：若注册即计时，等待者此时已被判超时并取消
                await Task.Delay(120);

                var fresh = new byte[] { 0x02, 0x62, 0xF1 };
                ((ICanMessageObserver)adapter).OnMessageReceived(this, MakeMessage(RxId, fresh));

                var data = await handle.AsyncWait(50, CancellationToken.None);
                data.Should().Equal(fresh, "超时计时应自 WaitAsync 起算，注册阶段的等待不消耗响应超时");
            }
            finally
            {
                adapter.Close();
            }
        }

        [Fact]
        public async Task BeginReceive_DisposedWithoutWait_DoesNotSwallowNextFrame()
        {
            // 反向用例：注册后未等待即释放（发送失败/取消）——等待者须被标记取消，
            // 不得残留吞掉后续请求的响应帧，也不得把帧缓存给下一个请求
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            var adapter = new CanControllerAdapter(canMock.Object);
            adapter.Open(0, 0x7E0, RxId);

            try
            {
                adapter.BeginReceive(RxId, CancellationToken.None).Dispose();

                // 释放后到达的帧应被丢弃（等待者已取消），不得被缓存
                var stale = new byte[] { 0x02, 0x62, 0xF1 };
                ((ICanMessageObserver)adapter).OnMessageReceived(this, MakeMessage(RxId, stale));
                await Task.Delay(100);

                var task = adapter.AsyncReceive(RxId, 300, CancellationToken.None);
                var completed = await Task.WhenAny(task, Task.Delay(150));
                completed.Should().NotBeSameAs(task, "被释放的等待者不得缓存帧供下一请求消费");

                // 清理：投递真帧让等待完成
                var fresh = new byte[] { 0x03, 0x62, 0xF1, 0x90 };
                ((ICanMessageObserver)adapter).OnMessageReceived(this, MakeMessage(RxId, fresh));
                (await task.WaitAsync(TimeSpan.FromSeconds(5))).Should().Equal(fresh);
            }
            finally
            {
                adapter.Close();
            }
        }

        [Fact]
        public void OnChannelStatusChanged_Disconnected_RaisesErrorOccurredWithChannelErrorKind()
        {
            // 回归：通道断开属总线生命周期事件——ErrorOccurred 须标注 ChannelError，
            // 供呈现层路由（仅记文件日志，不写诊断日志 DataGrid）
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            var adapter = new CanControllerAdapter(canMock.Object);
            adapter.Open(0, 0x7E0, RxId);

            try
            {
                string? raisedMsg = null;
                UdsErrorKind raisedKind = default;
                adapter.ErrorOccurred += (msg, _, kind) => { raisedMsg = msg; raisedKind = kind; };

                ((ICanMessageObserver)adapter).OnChannelStatusChanged(this,
                    new ChannelStatusInfo(0, ChannelConnectionState.Disconnected));

                raisedMsg.Should().NotBeNull("通道断开应触发 ErrorOccurred");
                raisedMsg.Should().Contain("CAN 通道断开");
                raisedKind.Should().Be(UdsErrorKind.ChannelError,
                    "断开是总线生命周期事件而非诊断执行结果");
            }
            finally
            {
                adapter.Close();
            }
        }

        [Fact]
        public void OnChannelStatusChanged_Faulted_RaisesErrorOccurredWithChannelErrorKind()
        {
            // BUS-OFF/Faulted 同属通道生命周期事件，标注 ChannelError
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            var adapter = new CanControllerAdapter(canMock.Object);
            adapter.Open(0, 0x7E0, RxId);

            try
            {
                string? raisedMsg = null;
                UdsErrorKind raisedKind = default;
                adapter.ErrorOccurred += (msg, _, kind) => { raisedMsg = msg; raisedKind = kind; };

                ((ICanMessageObserver)adapter).OnChannelStatusChanged(this,
                    new ChannelStatusInfo(0, ChannelConnectionState.Faulted, "BUS-OFF"));

                raisedMsg.Should().NotBeNull("通道故障应触发 ErrorOccurred");
                raisedMsg.Should().Contain("CAN 通道故障");
                raisedKind.Should().Be(UdsErrorKind.ChannelError);
            }
            finally
            {
                adapter.Close();
            }
        }

        [Fact]
        public void OnChannelStatusChanged_Connected_DoesNotRaiseErrorOccurred()
        {
            // 反向用例：正常连接状态变化不构成错误事件
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            var adapter = new CanControllerAdapter(canMock.Object);
            adapter.Open(0, 0x7E0, RxId);

            try
            {
                var raised = false;
                adapter.ErrorOccurred += (_, _, _) => raised = true;

                ((ICanMessageObserver)adapter).OnChannelStatusChanged(this,
                    new ChannelStatusInfo(0, ChannelConnectionState.Connected));

                raised.Should().BeFalse("正常连接状态变化不得触发错误事件");
            }
            finally
            {
                adapter.Close();
            }
        }
    }
}
