using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Common;
using ToolKitHMI.Services.Uds.Adapter;
using ToolKitHMI.Services.Uds.Interfaces;
using Xunit;

namespace ToolKitHMI.Tests.Services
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
                direction: CanDirectionType.Rx, frameType: CanFrameType.STD);

        [Fact]
        public async Task LateFrame_FromTimedOutRequest_NotDeliveredToNextReceiver()
        {
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            var adapter = new CanControllerAdapter(canMock.Object);
            adapter.Open(0, 0x7E0, RxId);

            try
            {
                // 请求 A：短超时 → 超时后 receiver 残留队列（IsCancelled=true）
                var taskA = adapter.ReceiveAsync(RxId, 50, CancellationToken.None);
                await Assert.ThrowsAsync<TimeoutException>(() => taskA);
                await Task.Delay(50); // 确保超时回调完成置位

                // 请求 B：挂起等待自己的帧
                var taskB = adapter.ReceiveAsync(RxId, 5000, CancellationToken.None);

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
                var taskA = adapter.ReceiveAsync(RxId, 50, CancellationToken.None);
                await Assert.ThrowsAsync<TimeoutException>(() => taskA);
                await Task.Delay(50);

                // 迟到帧到达（无有效等待者）→ 必须丢弃且不得进入帧缓存
                ((ICanMessageObserver)adapter).OnMessageReceived(this,
                    MakeMessage(RxId, new byte[] { 0x02, 0x62, 0xF1 }));
                await Task.Delay(100);

                // 请求 B：若迟到帧被缓存，B 会立即拿到它（错误）；正确行为是 B 等待自己的帧
                var taskB = adapter.ReceiveAsync(RxId, 300, CancellationToken.None);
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
