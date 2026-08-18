using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using ToolKitHMI.Services.Uds.Core;
using ToolKitHMI.Services.Uds.Interfaces;
using Xunit;

namespace ToolKitHMI.Tests.Services
{
    /// <summary>
    /// UdsProtocolStack 生命周期测试（P0-4 修复）。
    /// 验证 Dispose 与在途请求并发时的行为：在途请求正常返回结果而非抛 ObjectDisposedException；
    /// Dispose 幂等；Dispose 后调用入口抛 ObjectDisposedException。
    /// </summary>
    public class UdsProtocolStackTests
    {
        private readonly Mock<ICanControllerAdapter> _adapterMock = new(MockBehavior.Loose);
        private TaskCompletionSource<byte[]> _responseGate = null!;

        private UdsProtocolStack CreateStack()
        {
            _adapterMock.Reset();
            _adapterMock.SetupGet(a => a.TxId).Returns(0x7E0);
            _adapterMock.SetupGet(a => a.RxId).Returns(0x7E8);
            _adapterMock.Setup(a => a.SendAsync(It.IsAny<uint>(), It.IsAny<byte[]>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);
            _responseGate = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Returns(_responseGate.Task);
            return new UdsProtocolStack(_adapterMock.Object);
        }

        [Fact]
        public async Task Dispose_WhileRequestInFlight_RequestReturnsResult_WithoutObjectDisposedException()
        {
            var stack = CreateStack();
            (await stack.OpenAsync(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // 请求在飞：ReceiveAsync 挂起（持执行锁等待 ECU 响应）
            var requestTask = stack.ExecuteAsync(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 });
            await Task.Delay(100);

            // 后台 Dispose：等待在途请求排空（2s 超时，尽力而为）后继续清理
            var disposeTask = Task.Run(() => stack.Dispose());
            await Task.Delay(2500);
            disposeTask.IsCompleted.Should().BeTrue("Dispose 应在排空超时后完成");

            // 放行响应：在途请求的句柄释放发生在锁已关闭之后
            //（旧实现：finally Release 抛 ObjectDisposedException；新实现：幂等返回结果）
            // 合法 SF：pci=0x04（4 字节净荷），P1-11 ④ 后非 ISO-TP 原始字节响应会被拒绝
            _responseGate.SetResult(new byte[] { 0x04, 0x62, 0xF1, 0x90, 0x01 });

            var result = await requestTask.WaitAsync(TimeSpan.FromSeconds(5));
            result.Should().NotBeNull();
            result.Success.Should().BeTrue("在途请求应正常返回结果而非抛出 ObjectDisposedException");
        }

        [Fact]
        public void Dispose_IsIdempotent()
        {
            var stack = CreateStack();
            stack.Dispose();
            stack.Dispose();
        }

        [Fact]
        public async Task ExecuteAsync_AfterDispose_ThrowsObjectDisposedException()
        {
            var stack = CreateStack();
            (await stack.OpenAsync(0, 0x7E0, 0x7E8)).Should().BeTrue();
            stack.Dispose();

            var act = async () => await stack.ExecuteAsync(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 });
            await act.Should().ThrowAsync<ObjectDisposedException>();
        }

        [Fact]
        public async Task ExecuteAsync_SequentialRequests_AreSerialized()
        {
            var stack = CreateStack();
            (await stack.OpenAsync(0, 0x7E0, 0x7E8)).Should().BeTrue();

            var responseQueue = new System.Collections.Generic.Queue<byte[]>();
            // 合法 SF 响应（pci=0x04 + 4 字节净荷），P1-11 ④ 后非 ISO-TP 字节会被拒绝
            responseQueue.Enqueue(new byte[] { 0x04, 0x62, 0xF1, 0x90, 0x01 });
            responseQueue.Enqueue(new byte[] { 0x04, 0x62, 0xF1, 0x90, 0x02 });
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => responseQueue.Dequeue());

            var first = await stack.ExecuteAsync(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 });
            var second = await stack.ExecuteAsync(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 });

            first.Success.Should().BeTrue();
            second.Success.Should().BeTrue();
            stack.Dispose();
        }
    }
}
