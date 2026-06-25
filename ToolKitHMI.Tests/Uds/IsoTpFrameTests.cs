using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Services.Uds.Core;
using ToolKitHMI.Services.Uds.Interfaces;
using ToolKitHMI.Tests.Mocks;
using Xunit;

namespace ToolKitHMI.Tests.Uds
{
    /// <summary>
    /// ISO 15765-2 传输层帧编码/解码测试。
    /// 覆盖标准 CAN (8字节) 与 CAN FD (12~64字节) 的 SF/FF/FC/CF 处理。
    /// </summary>
    public class IsoTpFrameTests : IDisposable
    {
        private readonly MockCanControllerAdapter _adapter;
        private readonly UdsTransportLayer _transport;

        public IsoTpFrameTests()
        {
            _adapter = new MockCanControllerAdapter();
            _transport = new UdsTransportLayer(_adapter);
        }

        public void Dispose()
        {
            _transport.Dispose();
            _adapter.Dispose();
        }

        /// <summary>同时打开 adapter 和 transport（transport.Open 不调用 adapter.Open）</summary>
        private void OpenTransport(uint txId, uint rxId, bool useCanFd)
        {
            _adapter.Open(0, txId, rxId, useCanFd);
            _transport.Open(0, txId, rxId, useCanFd);
        }

        /// <summary>等待适配器发送了指定数量的帧</summary>
        private async Task WaitForSentFrames(int expectedCount, int timeoutMs = 2000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (_adapter.SentFrameCount < expectedCount && DateTime.UtcNow < deadline)
                await Task.Delay(10);
            Assert.True(_adapter.SentFrameCount >= expectedCount,
                $"期望发送 {expectedCount} 帧，实际 {_adapter.SentFrameCount} 帧");
        }

        // ============================================================
        //   标准 CAN 单帧 (SF) 测试
        // ============================================================

        [Fact]
        public async Task StandardCan_SingleFrame_3Bytes_PadsTo8()
        {
            // 22 F1 89 (3字节 UDS 请求) → SF PCI=0x03 + 数据，填充到 8 字节
            OpenTransport(0x7E0, 0x7E8, useCanFd: false);

            var udsData = new byte[] { 0x22, 0xF1, 0x89 };
            await _transport.SendFramesWithoutWaitAsync(udsData, CancellationToken.None);

            Assert.Single(_adapter.SentFrames);
            var frame = _adapter.SentFrames[0];
            Assert.Equal(8, frame.Length); // 必须填充到 8 字节
            Assert.Equal(0x03, frame[0]);  // SF PCI = 0x03 (长度 3)
            Assert.Equal(0x22, frame[1]);  // SID
            Assert.Equal(0xF1, frame[2]);  // DID 高
            Assert.Equal(0x89, frame[3]);  // DID 低
            // 填充字节必须为 0
            Assert.Equal(0, frame[4]);
            Assert.Equal(0, frame[7]);
        }

        [Fact]
        public async Task StandardCan_SingleFrame_7Bytes_MaxPayload()
        {
            // 7 字节 UDS 数据 = SF 最大单帧负载
            OpenTransport(0x7E0, 0x7E8, useCanFd: false);

            var udsData = new byte[] { 0x22, 0xF1, 0x89, 0x01, 0x02, 0x03, 0x04 };
            await _transport.SendFramesWithoutWaitAsync(udsData, CancellationToken.None);

            var frame = _adapter.SentFrames[0];
            Assert.Equal(8, frame.Length);
            Assert.Equal(0x07, frame[0]); // SF PCI = 0x07 (长度 7)
            Assert.Equal(0x22, frame[1]);
        }

        [Fact]
        public async Task StandardCan_SingleFrame_Receive_3Bytes()
        {
            // ECU 回复 3 字节 UDS 响应: 62 F1 89 → SF 帧 03 62 F1 89 00 00 00 00
            OpenTransport(0x7E0, 0x7E8, useCanFd: false);

            var mockResponse = new byte[] { 0x03, 0x62, 0xF1, 0x89, 0x00, 0x00, 0x00, 0x00 };

            // 启动接收任务，然后注入响应
            var recvTask = _transport.SendAndWaitAsync(new byte[] { 0x22, 0xF1, 0x89 }, 1000);
            await Task.Delay(50); // 等待接收器注册
            _adapter.SimulateReceive(0x7E8, mockResponse);

            var result = await recvTask;
            Assert.Equal(3, result.Length);
            Assert.Equal(0x62, result[0]); // 正响应 SID
            Assert.Equal(0xF1, result[1]);
            Assert.Equal(0x89, result[2]);
        }

        // ============================================================
        //   CAN FD 单帧 (SF) 测试
        // ============================================================

        [Fact]
        public async Task CanFd_SingleFrame_3Bytes_NoPadding()
        {
            // CAN FD 模式下 3 字节数据不填充，PCI 直接等于长度
            OpenTransport(0x7E0, 0x7E8, useCanFd: true);

            var udsData = new byte[] { 0x22, 0xF1, 0x89 };
            await _transport.SendFramesWithoutWaitAsync(0x7E0, udsData, CancellationToken.None);

            var frame = _adapter.SentFrames[0];
            Assert.Equal(4, frame.Length); // PCI(1) + 数据(3)，不填充
            Assert.Equal(0x03, frame[0]);  // CAN FD SF PCI = 长度
            Assert.Equal(0x22, frame[1]);
        }

        [Fact]
        public async Task CanFd_SingleFrame_62Bytes_MaxPayload()
        {
            // CAN FD SF 最大 62 字节数据
            OpenTransport(0x7E0, 0x7E8, useCanFd: true);

            var udsData = new byte[62];
            udsData[0] = 0x22;
            for (int i = 1; i < 62; i++) udsData[i] = (byte)i;

            await _transport.SendFramesWithoutWaitAsync(0x7E0, udsData, CancellationToken.None);

            var frame = _adapter.SentFrames[0];
            Assert.Equal(63, frame.Length); // PCI(1) + 数据(62)
            Assert.Equal(62, frame[0]);     // PCI = 62
            Assert.Equal(0x22, frame[1]);
        }

        // ============================================================
        //   标准 CAN 多帧 (FF + FC + CF) 测试
        // ============================================================

        [Fact]
        public async Task StandardCan_MultiFrame_15Bytes_Send()
        {
            // 15 字节 UDS 数据 → FF(6字节) + FC + 2×CF(7字节)
            OpenTransport(0x7E0, 0x7E8, useCanFd: false);

            var udsData = new byte[15];
            udsData[0] = 0x22;
            for (int i = 1; i < 15; i++) udsData[i] = (byte)i;

            // 启动发送（会等待 FC）
            var sendTask = _transport.SendFramesWithoutWaitAsync(udsData, CancellationToken.None);
            await WaitForSentFrames(1);

            // 验证 FF 帧
            var ff = _adapter.SentFrames[0];
            Assert.Equal(8, ff.Length);
            Assert.Equal(0x10, (ff[0] & 0xF0)); // FF PCI 高4位 = 1
            var totalLen = ((ff[0] & 0x0F) << 8) | ff[1];
            Assert.Equal(15, totalLen);

            // 模拟 ECU 发送 FC (CTS, BS=0, STmin=0)
            _adapter.SimulateReceive(0x7E8, new byte[] { 0x30, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });
            await sendTask;

            // 验证 CF 帧
            Assert.True(_adapter.SentFrameCount >= 3); // FF + 2×CF
            var cf1 = _adapter.SentFrames[1];
            Assert.Equal(0x21, cf1[0]); // CF PCI = 0x21 (seq=1)
            var cf2 = _adapter.SentFrames[2];
            Assert.Equal(0x22, cf2[0]); // CF PCI = 0x22 (seq=2)
        }

        [Fact]
        public async Task StandardCan_MultiFrame_Receive_Reassembly()
        {
            // ECU 回复 15 字节多帧: FF + CF×2
            OpenTransport(0x7E0, 0x7E8, useCanFd: false);

            var expectedData = new byte[15];
            expectedData[0] = 0x62;
            for (int i = 1; i < 15; i++) expectedData[i] = (byte)i;

            // FF: 10 0F 62 01 02 03 04 05
            var ff = new byte[] { 0x10, 0x0F, 0x62, 0x01, 0x02, 0x03, 0x04, 0x05 };
            // CF1: 21 06 07 08 09 0A 0B 0C
            var cf1 = new byte[] { 0x21, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C };
            // CF2: 22 0D 0E 00 00 00 00 00
            var cf2 = new byte[] { 0x22, 0x0D, 0x0E, 0x00, 0x00, 0x00, 0x00, 0x00 };

            var recvTask = _transport.SendAndWaitAsync(new byte[] { 0x22, 0xF1, 0x89 }, 2000);
            await WaitForSentFrames(1); // 等待请求帧 SF 发送

            // 注入 FF
            _adapter.SimulateReceive(0x7E8, ff);
            await WaitForSentFrames(2); // 等待 FC 发送

            // 验证 tester 发送了 FC（第2帧，第1帧是请求SF）
            var fcSent = _adapter.SentFrames[1];
            Assert.Equal(0x30, fcSent[0]); // FC CTS

            // 注入 CF
            _adapter.SimulateReceive(0x7E8, cf1);
            await Task.Delay(50);
            _adapter.SimulateReceive(0x7E8, cf2);

            var result = await recvTask;
            Assert.Equal(15, result.Length);
            Assert.Equal(expectedData, result);
        }

        // ============================================================
        //   CAN FD 多帧测试
        // ============================================================

        [Fact]
        public async Task CanFd_MultiFrame_70Bytes_Send()
        {
            // 70 字节 UDS 数据 → FF(62字节) + FC + CF(8字节)
            OpenTransport(0x7E0, 0x7E8, useCanFd: true);

            var udsData = new byte[70];
            udsData[0] = 0x22;
            for (int i = 1; i < 70; i++) udsData[i] = (byte)(i & 0xFF);

            var sendTask = _transport.SendFramesWithoutWaitAsync(udsData, CancellationToken.None);
            await WaitForSentFrames(1);

            // 验证 FF
            var ff = _adapter.SentFrames[0];
            Assert.Equal(64, ff.Length); // CAN FD 帧大小
            Assert.Equal(0x10, (ff[0] & 0xF0));
            var totalLen = ((ff[0] & 0x0F) << 8) | ff[1];
            Assert.Equal(70, totalLen);

            // 发送 FC
            _adapter.SimulateReceive(0x7E8, new byte[] { 0x30, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });
            await sendTask;

            // 验证 CF
            Assert.True(_adapter.SentFrameCount >= 2);
            var cf = _adapter.SentFrames[1];
            Assert.Equal(0x21, cf[0]); // CF seq=1
        }

        // ============================================================
        //   流控帧 (FC) 处理测试
        // ============================================================

        [Fact]
        public async Task StandardCan_FC_Wait_ThrowsException()
        {
            OpenTransport(0x7E0, 0x7E8, useCanFd: false);

            var udsData = new byte[15];
            var sendTask = _transport.SendFramesWithoutWaitAsync(udsData, CancellationToken.None);
            await Task.Delay(50);

            // ECU 发送 FC.WAIT (flowStatus=1)
            _adapter.SimulateReceive(0x7E8, new byte[] { 0x31, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });

            await Assert.ThrowsAnyAsync<Exception>(() => sendTask);
        }

        [Fact]
        public async Task StandardCan_FC_Overflow_ThrowsException()
        {
            OpenTransport(0x7E0, 0x7E8, useCanFd: false);

            var udsData = new byte[15];
            var sendTask = _transport.SendFramesWithoutWaitAsync(udsData, CancellationToken.None);
            await Task.Delay(50);

            // ECU 发送 FC.OVFLW (flowStatus=2)
            _adapter.SimulateReceive(0x7E8, new byte[] { 0x32, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });

            await Assert.ThrowsAnyAsync<Exception>(() => sendTask);
        }

        // ============================================================
        //   边界测试
        // ============================================================

        [Fact]
        public async Task StandardCan_8Bytes_TriggersMultiFrame()
        {
            // 8 字节 = 标准 CAN SF 上限 +1 → 必须用多帧
            OpenTransport(0x7E0, 0x7E8, useCanFd: false);

            var udsData = new byte[8];
            udsData[0] = 0x22;

            var sendTask = _transport.SendFramesWithoutWaitAsync(udsData, CancellationToken.None);
            await Task.Delay(50);

            // 第一帧必须是 FF
            var ff = _adapter.SentFrames[0];
            Assert.Equal(0x10, (ff[0] & 0xF0)); // FF
            var totalLen = ((ff[0] & 0x0F) << 8) | ff[1];
            Assert.Equal(8, totalLen);

            // 发送 FC 完成传输
            _adapter.SimulateReceive(0x7E8, new byte[] { 0x30, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });
            await sendTask;
        }

        [Fact]
        public async Task CanFd_63Bytes_TriggersMultiFrame()
        {
            // 63 字节 = CAN FD SF 上限 +1 → 必须用多帧
            OpenTransport(0x7E0, 0x7E8, useCanFd: true);

            var udsData = new byte[63];
            udsData[0] = 0x22;

            var sendTask = _transport.SendFramesWithoutWaitAsync(udsData, CancellationToken.None);
            await Task.Delay(50);

            var ff = _adapter.SentFrames[0];
            Assert.Equal(64, ff.Length);
            Assert.Equal(0x10, (ff[0] & 0xF0));
            var totalLen = ((ff[0] & 0x0F) << 8) | ff[1];
            Assert.Equal(63, totalLen);

            _adapter.SimulateReceive(0x7E8, new byte[] { 0x30, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });
            await sendTask;
        }
    }
}
