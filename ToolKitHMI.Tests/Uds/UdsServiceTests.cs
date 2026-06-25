using System;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Services.Uds.Core;
using ToolKitHMI.Services.Uds;
using ToolKitHMI.Tests.Mocks;
using Xunit;

namespace ToolKitHMI.Tests.Uds
{
    /// <summary>
    /// ISO 14229 UDS 服务层测试。
    /// 验证正响应/负响应解析、NRC 描述、会话切换、安全访问流程。
    /// </summary>
    public class UdsServiceTests : IDisposable
    {
        private readonly MockCanControllerAdapter _adapter;
        private readonly UdsProtocolStack _stack;

        public UdsServiceTests()
        {
            _adapter = new MockCanControllerAdapter();
            _stack = new UdsProtocolStack(_adapter);
            _stack.OpenAsync(0, 0x7E0, 0x7E8, useCanFd: false, bitRateSwitch: false).Wait();
        }

        public void Dispose()
        {
            _stack.Dispose();
            _adapter.Dispose();
        }

        /// <summary>等待适配器发送了指定数量的帧，然后注入响应</summary>
        private async Task WaitForSentAndRespond(int expectedFrameCount, byte[] responseFrame, int timeoutMs = 2000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (_adapter.SentFrameCount < expectedFrameCount && DateTime.UtcNow < deadline)
                await Task.Delay(10);
            _adapter.SimulateReceive(0x7E8, responseFrame);
        }

        // ============================================================
        //   0x10 SessionControl 测试
        // ============================================================

        [Fact]
        public async Task SessionControl_DefaultSession_PositiveResponse()
        {
            var respTask = _stack.ExecuteAsync(0x10, subFunction: 0x01);
            await WaitForSentAndRespond(1, new byte[] { 0x02, 0x50, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00 });

            var result = await respTask;
            Assert.True(result.Success);
            Assert.Equal(0x10, result.Sid); // Sid = 请求 SID
        }

        [Fact]
        public async Task SessionControl_ExtendedSession_PositiveResponse()
        {
            var respTask = _stack.ExecuteAsync(0x10, subFunction: 0x03);
            await WaitForSentAndRespond(1, new byte[] { 0x02, 0x50, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00 });

            var result = await respTask;
            Assert.True(result.Success);
            Assert.Equal(0x10, result.Sid);
        }

        // ============================================================
        //   0x22 ReadDataByIdentifier 测试
        // ============================================================

        [Fact]
        public async Task ReadDataByIdentifier_PositiveResponse()
        {
            var respTask = _stack.ExecuteAsync(0x22, dataIdentifier: new byte[] { 0xF1, 0x89 });
            await WaitForSentAndRespond(1, new byte[] { 0x05, 0x62, 0xF1, 0x89, 0x12, 0x34, 0x00, 0x00 });

            var result = await respTask;
            Assert.True(result.Success);
            Assert.Equal(0x22, result.Sid); // Sid = 请求 SID
            // ResponseData = 完整响应数据（包含响应 SID 0x62）
            Assert.Equal(5, result.ResponseData.Length);
            Assert.Equal(0x62, result.ResponseData[0]); // 响应 SID
            Assert.Equal(0xF1, result.ResponseData[1]);
            Assert.Equal(0x89, result.ResponseData[2]);
            Assert.Equal(0x12, result.ResponseData[3]);
            Assert.Equal(0x34, result.ResponseData[4]);
        }

        [Fact]
        public async Task ReadDataByIdentifier_NegativeResponse_ConditionsNotCorrect()
        {
            var respTask = _stack.ExecuteAsync(0x22, dataIdentifier: new byte[] { 0xF1, 0x89 });
            await WaitForSentAndRespond(1, new byte[] { 0x03, 0x7F, 0x22, 0x22, 0x00, 0x00, 0x00, 0x00 });

            var result = await respTask;
            Assert.False(result.Success);
            Assert.Equal(0x22, result.Sid); // Sid = 请求 SID
            Assert.Equal((byte)0x22, result.NrcCode);
        }

        [Fact]
        public async Task ReadDataByIdentifier_NegativeResponse_RequestOutOfRange()
        {
            var respTask = _stack.ExecuteAsync(0x22, dataIdentifier: new byte[] { 0xF1, 0x99 });
            await WaitForSentAndRespond(1, new byte[] { 0x03, 0x7F, 0x22, 0x31, 0x00, 0x00, 0x00, 0x00 });

            var result = await respTask;
            Assert.False(result.Success);
            Assert.Equal((byte)0x31, result.NrcCode);
        }

        // ============================================================
        //   0x3E TesterPresent 测试
        // ============================================================

        [Fact]
        public async Task TesterPresent_SuppressResponse_BuildsCorrectRequest()
        {
            // 3E 80 (抑制正响应) — 不需要会话切换
            var respTask = _stack.ExecuteAsync(0x3E, subFunction: 0x80);
            await WaitForSentAndRespond(1, new byte[] { 0x02, 0x7E, 0x80, 0x00, 0x00, 0x00, 0x00, 0x00 });

            var sent = _adapter.SentFrames;
            Assert.True(sent.Length >= 1);
            var frame = sent[0];
            Assert.Equal(0x02, frame[0]); // SF PCI = 2
            Assert.Equal(0x3E, frame[1]); // SID
            Assert.Equal(0x80, frame[2]); // SubFunction (抑制位)
        }

        // ============================================================
        //   0x27 SecurityAccess 测试
        // ============================================================

        [Fact]
        public async Task SecurityAccess_RequestSeed_BuildsCorrectRequest()
        {
            // 0x27 需要 Extended 会话 → 先发 10 03 → 50 03 → 再发 27 01 → 67 01 [seed] → 27 02 [key] → 67 02
            var respTask = _stack.RequestSecurityAccessAsync(
                SecurityAccessLevelType.RequestSeedLevel1,
                OemType.General);

            // 第1帧: 会话切换 10 03 → 50 03
            await WaitForSentAndRespond(1, new byte[] { 0x02, 0x50, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00 });
            // 第2帧: 请求种子 27 01 → 67 01 [seed]
            await WaitForSentAndRespond(2, new byte[] { 0x06, 0x67, 0x01, 0x11, 0x22, 0x33, 0x44, 0x00 });
            // 第3帧: 发送密钥 27 02 → 67 02
            await WaitForSentAndRespond(3, new byte[] { 0x02, 0x67, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00 });

            var result = await respTask;
            Assert.True(result.Success);
        }

        [Fact]
        public async Task SecurityAccess_InvalidKey_NegativeResponse()
        {
            var respTask = _stack.RequestSecurityAccessAsync(
                SecurityAccessLevelType.RequestSeedLevel1,
                OemType.General);

            // 会话切换
            await WaitForSentAndRespond(1, new byte[] { 0x02, 0x50, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00 });
            // 请求种子
            await WaitForSentAndRespond(2, new byte[] { 0x06, 0x67, 0x01, 0x11, 0x22, 0x33, 0x44, 0x00 });
            // 拒绝密钥 7F 27 35
            await WaitForSentAndRespond(3, new byte[] { 0x03, 0x7F, 0x27, 0x35, 0x00, 0x00, 0x00, 0x00 });

            var result = await respTask;
            Assert.False(result.Success);
            Assert.Equal((byte)0x35, result.NrcCode); // invalidKey
        }

        [Fact]
        public async Task SecurityAccess_ExceededNumberOfAttempts()
        {
            var respTask = _stack.RequestSecurityAccessAsync(
                SecurityAccessLevelType.RequestSeedLevel1,
                OemType.General);

            // 会话切换
            await WaitForSentAndRespond(1, new byte[] { 0x02, 0x50, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00 });
            // 请求种子被拒绝 7F 27 36
            await WaitForSentAndRespond(2, new byte[] { 0x03, 0x7F, 0x27, 0x36, 0x00, 0x00, 0x00, 0x00 });

            var result = await respTask;
            Assert.False(result.Success);
            Assert.Equal((byte)0x36, result.NrcCode); // exceededNumberOfAttempts
        }

        // ============================================================
        //   0x11 ECUReset 测试
        // ============================================================

        [Fact]
        public async Task ECUReset_HardReset_PositiveResponse()
        {
            // 0x11 需要 Extended 会话
            var respTask = _stack.ExecuteAsync(0x11, subFunction: 0x01);

            await WaitForSentAndRespond(1, new byte[] { 0x02, 0x50, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00 });
            await WaitForSentAndRespond(2, new byte[] { 0x02, 0x51, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00 });

            var result = await respTask;
            Assert.True(result.Success);
            Assert.Equal(0x11, result.Sid); // Sid = 请求 SID
        }

        // ============================================================
        //   CAN ID 范围校验
        // ============================================================

        [Fact]
        public async Task OpenAsync_InvalidCanId_ThrowsArgumentException()
        {
            var adapter = new MockCanControllerAdapter();
            var stack = new UdsProtocolStack(adapter);

            await Assert.ThrowsAsync<ArgumentException>(() =>
                stack.OpenAsync(0, 0x20000000, 0x7E8));
            await Assert.ThrowsAsync<ArgumentException>(() =>
                stack.OpenAsync(0, 0x7E0, 0x20000000));
        }

        [Fact]
        public async Task OpenAsync_ValidCanId_Succeeds()
        {
            var adapter = new MockCanControllerAdapter();
            var stack = new UdsProtocolStack(adapter);

            var r1 = await stack.OpenAsync(0, 0x7E0, 0x7E8);
            Assert.True(r1);
            Assert.True(stack.IsOpen);

            await stack.CloseAsync();
            Assert.False(stack.IsOpen);

            var r2 = await stack.OpenAsync(0, 0x1FFFFFFF, 0x18DAF110);
            Assert.True(r2);
            Assert.True(stack.IsOpen);
        }
    }
}
