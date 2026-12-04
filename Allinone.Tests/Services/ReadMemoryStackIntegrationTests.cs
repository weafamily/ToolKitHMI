using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Common;
using Allinone.Services.Uds.Core;
using FluentAssertions;
using Moq;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 0x23 全链路集成测试（假适配器，无硬件）：
    /// 10 03 切换扩展会话 → 23 14 FB 00 00 00 10 → 校验发出帧与 63 + 16B 响应解析。
    /// 物理 CAN ID 采用 VIU 配置 0x725 / 0x7A5。
    /// </summary>
    public class ReadMemoryStackIntegrationTests
    {
        [Fact]
        public async Task ExtendedSession_Then0x23_SendsExpectedFrame_AndParsesMemoryData()
        {
            var adapter = new Mock<ICanControllerAdapter>(MockBehavior.Loose);
            adapter.SetupGet(a => a.TxId).Returns(0x725);
            adapter.SetupGet(a => a.RxId).Returns(0x7A5);

            var sentFrames = new List<byte[]>();
            adapter.Setup(a => a.AsyncSend(It.IsAny<uint>(), It.IsAny<byte[]>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Callback<uint, byte[], bool, bool, bool, CancellationToken>((_, data, _, _, _, _) =>
                {
                    lock (sentFrames) sentFrames.Add(data.ToArray());
                })
                .Returns(Task.CompletedTask);
            adapter.StubDeferredReceive();

            var responses = new Queue<byte[]>();
            // 10 03 正响应：50 03 00 32 01 F4（P2 = 50ms，P2* = 5000ms）
            responses.Enqueue(new byte[] { 0x05, 0x50, 0x03, 0x00, 0x32, 0x01, 0xF4 });

            // 0x23 正响应：CAN FD SF escape（00 11）+ 63 + 16 字节数据，补 0xCC 到 DLC 20
            var memory = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
            var response = new byte[20];
            response[0] = 0x00;
            response[1] = 0x11;
            response[2] = 0x63;
            Array.Copy(memory, 0, response, 3, memory.Length);
            for (int i = 3 + memory.Length; i < response.Length; i++) response[i] = 0xCC;
            responses.Enqueue(response);

            adapter.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Returns(() => Task.FromResult(responses.Dequeue()));

            using var stack = new UdsProtocolStack(adapter.Object);
            var config = new UdsConnectionConfig
            {
                RequestCanId = "0x725",
                ResponseCanId = "0x7A5",
                FunctionCanId = "0x7DF",
                FdFrame = true,
                FdBrs = false
            };
            (await stack.AsyncOpen(0, config)).Should().BeTrue();

            var sessionResult = await stack.AsyncExecute(0x10, subFunction: 0x03);
            sessionResult.Success.Should().BeTrue("0x23 前置条件要求 Extended 会话");
            stack.SessionInfo.CurrentSession.Should().Be(SessionType.Extended);

            var result = await stack.AsyncExecute(0x23,
                dataIdentifier: new byte[] { 0xFB, 0x00, 0x00, 0x00 },
                dataPayload: new byte[] { 0x10 });

            result.Success.Should().BeTrue(result.ErrorMessage);
            result.RequestData.Should().Equal(new byte[] { 0x23, 0x14, 0xFB, 0x00, 0x00, 0x00, 0x10 });
            result.ResponseData.Skip(1).Should().Equal(memory, "0x63 后直接为内存数据");

            lock (sentFrames)
            {
                sentFrames.Should().Contain(f => f.SequenceEqual(
                        new byte[] { 0x07, 0x23, 0x14, 0xFB, 0x00, 0x00, 0x00, 0x10 }),
                    "ISO-TP 单帧 PCI(0x07) + 7 字节 UDS 请求");
            }
        }
    }
}
