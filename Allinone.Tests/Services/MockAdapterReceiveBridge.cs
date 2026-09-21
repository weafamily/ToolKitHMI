using System.Threading;
using System.Threading.Tasks;
using Moq;
using Allinone.Services.Uds.Abstractions;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// ICanControllerAdapter 测试桩桥接 — 把 <see cref="ICanControllerAdapter.BeginReceive"/>
    /// 桥接到既有 <see cref="ICanControllerAdapter.ReceiveAsync"/> 桩，使协议栈测试无需逐个改造。
    ///
    /// 说明：桥接句柄在 WaitAsync 时才调用 ReceiveAsync（等价于改造前的「先发送后注册」顺序）——
    /// 协议栈测试验证的是请求/响应逻辑，不模拟 ECU 早到帧；早到帧竞态与注册顺序分别由
    /// CanControllerAdapterTests、UdsTransportLayerTests 专项覆盖。
    /// </summary>
    internal static class MockAdapterReceiveBridge
    {
        /// <summary>
        /// 配置 BeginReceive 返回桥接句柄：WaitAsync 转调该 mock 自身已配置的 ReceiveAsync 桩。
        /// 调用后各测试既有的 ReceiveAsync 桩（含 SetupSequence、ReturnsAsync 工厂）均继续生效。
        /// </summary>
        /// <param name="adapterMock">被桥接的适配器 mock；须在此之后配置 ReceiveAsync 桩</param>
        public static void StubDeferredReceive(this Mock<ICanControllerAdapter> adapterMock)
        {
            adapterMock
                .Setup(a => a.BeginReceive(It.IsAny<uint>(), It.IsAny<CancellationToken>()))
                .Returns((uint canId, CancellationToken _) => new DelegatingReceiveHandle(adapterMock.Object, canId));
        }

        /// <summary>把 WaitAsync 委托给被测 mock 的 ReceiveAsync 桩的接收句柄</summary>
        private sealed class DelegatingReceiveHandle : ICanReceiveHandle
        {
            private readonly ICanControllerAdapter _adapter;
            private readonly uint _canId;

            public DelegatingReceiveHandle(ICanControllerAdapter adapter, uint canId)
            {
                _adapter = adapter;
                _canId = canId;
            }

            public Task<byte[]> WaitAsync(int timeoutMs, CancellationToken ct = default) =>
                _adapter.ReceiveAsync(_canId, timeoutMs, ct);

            public void Dispose()
            {
                // 桥接句柄不持有适配器内部等待者，无需释放
            }
        }
    }
}