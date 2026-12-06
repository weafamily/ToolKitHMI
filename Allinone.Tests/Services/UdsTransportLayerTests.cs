using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Common;
using Allinone.Services.Uds.Core;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// UdsTransportLayer 响应早到竞态回归测试。
    /// 场景：ECU 响应快于「发送完成 → 注册等待者」——传输层必须做到注册（BeginReceive）
    /// 严格早于发送，而响应超时自发送完成后（AsyncWait）起算，且发送失败路径释放句柄。
    /// </summary>
    public class UdsTransportLayerTests
    {
        private const uint TxId = 0x7E0;
        private const uint RxId = 0x7E8;

        /// <summary>物理寻址单帧请求（0x22 F1 90）。</summary>
        private static byte[] Request() => new byte[] { 0x22, 0xF1, 0x90 };

        /// <summary>合法 ISO-TP 单帧响应（pci=0x03 + 3 字节净荷）。</summary>
        private static byte[] SingleFrameResponse() => new byte[] { 0x03, 0x7F, 0x22, 0x31 };

        /// <summary>构造可记录调用顺序的适配器桩与接收句柄桩。</summary>
        private static (Mock<ICanControllerAdapter> Adapter, Mock<ICanReceiveHandle> Handle, List<string> Calls)
            BuildAdapter(Func<Task>? send = null)
        {
            var calls = new List<string>();
            var handle = new Mock<ICanReceiveHandle>(MockBehavior.Loose);
            var adapter = new Mock<ICanControllerAdapter>(MockBehavior.Loose);

            adapter.SetupGet(a => a.TxId).Returns(TxId);
            adapter.SetupGet(a => a.RxId).Returns(RxId);
            adapter.Setup(a => a.BeginReceive(It.IsAny<uint>(), It.IsAny<CancellationToken>()))
                .Callback(() => calls.Add("BeginReceive"))
                .Returns(handle.Object);
            adapter.Setup(a => a.AsyncSend(It.IsAny<uint>(), It.IsAny<byte[]>(), It.IsAny<bool>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Callback(() => calls.Add("AsyncSend"))
                .Returns(() => send?.Invoke() ?? Task.CompletedTask);
            handle.Setup(h => h.AsyncWait(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Callback(() => calls.Add("AsyncWait"))
                .ReturnsAsync(SingleFrameResponse());

            return (adapter, handle, calls);
        }

        private static UdsTransportLayer BuildTransport(ICanControllerAdapter adapter)
        {
            var transport = new UdsTransportLayer(adapter);
            transport.Open(0, TxId, RxId, fdFrame: false, bitRateSwitch: false);
            return transport;
        }

        [Fact]
        public async Task SendAndAsyncWait_RegistersReceiverBeforeSend_ThenStartsTimeoutAfterSend()
        {
            var (adapter, _, calls) = BuildAdapter();
            var transport = BuildTransport(adapter.Object);

            var result = await transport.AsyncSendAndWait(Request(), 50);

            calls.Should().Equal(new[] { "BeginReceive", "AsyncSend", "AsyncWait" },
                "接收等待者须先注册（消除早到窗口）→ 再发送 → 最后才起算响应超时");
            result.ResponseData.Should().Equal(new byte[] { 0x7F, 0x22, 0x31 });
        }

        [Fact]
        public async Task SendAndAsyncWait_MultiFrameRequest_DoesNotPreRegister_KeepsFcExchangeOrdering()
        {
            // 多帧请求：ECU 的 FC 帧与响应帧共用 _rxId——若预注册响应等待者，FC 帧会被它抢走
            // 导致状态机的 FC 等待超时。故该路径保持「先发送（含 FF→FC→CF 交换）后注册」，
            // 响应早到由适配器帧缓存兜底（FC 等待已建立该 CAN ID 的队列条目）。
            var (adapter, handle, calls) = BuildAdapter();
            var responses = new Queue<byte[]>(new[]
            {
                new byte[] { 0x30, 0x00, 0x00, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA }, // FC: CTS, BS=0, STmin=0
                SingleFrameResponse()
            });
            adapter.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Callback(() => calls.Add("AsyncReceive"))
                .ReturnsAsync(() => responses.Dequeue());
            var transport = BuildTransport(adapter.Object);

            // 经典 CAN 下 >7 字节 → 多帧请求（FF + 1 个 CF）
            var result = await transport.AsyncSendAndWait(
                new byte[] { 0x2E, 0xF1, 0x90, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07 }, 50);

            calls.Should().Equal(new[] { "AsyncSend", "AsyncReceive", "AsyncSend", "AsyncReceive" },
                "多帧请求须先完成 FF→FC→CF 交换再等待响应");
            handle.Verify(h => h.AsyncWait(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never(),
                "多帧请求不得预注册响应等待者（会抢走 ECU 的 FC 帧）");
            result.ResponseData.Should().Equal(new byte[] { 0x7F, 0x22, 0x31 });
        }

        [Fact]
        public async Task SendAndAsyncWait_SendFails_DisposesHandle_AndNeverWaits()
        {
            var (adapter, handle, _) = BuildAdapter(
                send: () => Task.FromException(new InvalidOperationException("硬件发送失败")));
            var transport = BuildTransport(adapter.Object);

            var act = async () => await transport.AsyncSendAndWait(Request(), 50);

            await act.Should().ThrowAsync<InvalidOperationException>();
            handle.Verify(h => h.Dispose(), Times.AtLeastOnce(),
                "发送失败路径必须释放接收句柄，避免残留等待者吞掉后续响应帧");
            handle.Verify(h => h.AsyncWait(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never(),
                "发送失败不得进入响应等待");
        }

        [Fact]
        public async Task SendAndAsyncWait_ResponseTimeout_ReRegistersPerRetry()
        {
            var (adapter, handle, calls) = BuildAdapter();
            handle.Setup(h => h.AsyncWait(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException("接收超时"));
            var transport = BuildTransport(adapter.Object);

            var act = async () => await transport.AsyncSendAndWait(Request(), 50);

            await act.Should().ThrowAsync<UdsTransportTimeoutException>();
            calls.Count(c => c == "BeginReceive").Should().Be(UdsTiming.MaxRetries + 1,
                "每轮重试都须重新注册等待者（上一轮的等待者已随重试被清理）");
        }

        [Fact]
        public async Task SendFramesWithoutAsyncWait_FunctionalAddressing_NoFixedPostSendDelay()
        {
            // 回归：功能寻址「只发不等」路径曾在发送后固定 Task.Delay(N_AsMs=25ms)，
            // 若包装层再叠一层则每次调用白等约 50ms。N_As 是发送确认超时上限，不是发送后必须的睡眠。
            var (adapter, _, _) = BuildAdapter();
            var transport = BuildTransport(adapter.Object);

            const int sends = 20;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < sends; i++)
                await transport.AsyncSendFramesWithoutWait(0x7DF, Request(), CancellationToken.None);
            sw.Stop();

            adapter.Verify(a => a.AsyncSend(0x7DF, It.IsAny<byte[]>(), It.IsAny<bool>(),
                It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Exactly(sends));
            // 旧实现：20 × 25ms（叠加路径约 50ms）= 500ms~1000ms；修复后仅剩调用开销
            sw.Elapsed.Should().BeLessThan(TimeSpan.FromMilliseconds(250),
                "发送后不得插入固定 N_As(25ms) 延时，否则每次功能寻址都被无谓拖慢");
        }

        [Fact]
        public async Task SendAndAsyncWait_MultiFrameResponse_UsesOpenConfigForFlowControlAndNCr()
        {
            // 回归：CreateStateMachine 曾只传 FdFrame/FdBrs，把 Open 时传入的
            // BlockSize/STmin/N_Cr 全部丢弃（静默回落默认值）。
            var config = new UdsConnectionConfig
            {
                FdFrame = false,
                FdBrs = false,
                BlockSize = 8,
                STminMs = 20,
                N_CrTimeoutMs = 123
            };

            var (adapter, _, _) = BuildAdapter();

            // 每次 BeginReceive 返回独立句柄：第 1 次等待取回 FF（响应首帧），
            // 第 2 次等待取回 CF（状态机发送 FC 后的 N_Cr 窗口）。
            var receiveTimeouts = new List<int>();
            int waitIndex = 0;
            adapter.Setup(a => a.BeginReceive(It.IsAny<uint>(), It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    var h = new Mock<ICanReceiveHandle>(MockBehavior.Loose);
                    h.Setup(x => x.AsyncWait(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                        .Returns((int timeoutMs, CancellationToken _) =>
                        {
                            int index = waitIndex++;
                            if (index == 1)
                                receiveTimeouts.Add(timeoutMs);
                            return Task.FromResult(index == 0
                                ? BuildClassicFirstFrameRaw(13)
                                : BuildClassicConsecutiveFrameRaw(seqNum: 1));
                        });
                    return h.Object;
                });

            var sentFrames = new List<byte[]>();
            adapter.Setup(a => a.AsyncSend(It.IsAny<uint>(), It.IsAny<byte[]>(), It.IsAny<bool>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Callback<uint, byte[], bool, bool, bool, CancellationToken>(
                    (_, data, _, _, _, _) => sentFrames.Add(data))
                .Returns(Task.CompletedTask);

            var transport = new UdsTransportLayer(adapter.Object);
            transport.Open(0, TxId, RxId, config);

            var result = await transport.AsyncSendAndWait(Request(), 50);

            result.ResponseData.Should().HaveCount(13);
            var fc = sentFrames.Single(f => f[0] == 0x30);
            fc[1].Should().Be(8, "FC.BlockSize 应来自 Open 时的连接配置");
            fc[2].Should().Be(20, "FC.STmin 应来自 Open 时的连接配置");
            receiveTimeouts.Should().OnlyContain(t => t == 123,
                "CF 等待应使用连接配置的 N_Cr，而不是调用方 P2* 超时");
        }

        /// <summary>经典 CAN 首帧（8 字节），携带 totalLen 指定的多帧总长度。</summary>
        private static byte[] BuildClassicFirstFrameRaw(int totalLen)
        {
            var raw = new byte[8];
            raw[0] = (byte)(0x10 | ((totalLen >> 8) & 0x0F));
            raw[1] = (byte)(totalLen & 0xFF);
            for (int i = 2; i < 8; i++)
                raw[i] = (byte)(0xA0 + i);
            return raw;
        }

        /// <summary>经典 CAN 连续帧（8 字节），携带 7 字节数据。</summary>
        private static byte[] BuildClassicConsecutiveFrameRaw(byte seqNum)
        {
            var raw = new byte[8];
            raw[0] = (byte)(0x20 | (seqNum & 0x0F));
            for (int i = 1; i < 8; i++)
                raw[i] = (byte)(0xB0 + i);
            return raw;
        }
    }
}