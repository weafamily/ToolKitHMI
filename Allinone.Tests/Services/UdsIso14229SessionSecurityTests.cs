using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Allinone.Models.Uds;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Core;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Security;
using Xunit;
using Allinone.Services.Uds.Common;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// ISO 14229 合规测试 — 阶段 2 · 会话/安全序列（设计文档 §5.4）。
    ///
    /// 栈级端到端序列：通过 mock 适配器喂 ISO-TP SF 响应帧，驱动 <see cref="UdsProtocolStack"/> 的
    /// <c>ChangeSessionAsync</c> / <c>RequestSecurityAccessAsync</c> / <c>ExecuteAsync</c>。
    /// 会话状态机单测（TransitionTo/Auth/S3/Snapshot）已由 <see cref="UdsSessionStateMachineTests"/>
    /// 覆盖，此处只做栈级端到端。RequestSecurityAccess 的"短种子失败/level 不匹配"路径已由
    /// <see cref="UdsProtocolStackTests"/>:271-314 覆盖，此处不重复。
    ///
    /// 与设计文档差异（按实际行为断言，附 文件:行号）：
    ///   · 会话校验仅日志不拦截（UdsRequestPipeline.cs:81-131）——SES-01 断言 0x2E 在 Default 照常发送；
    ///   · 责任链无安全校验处理器（UdsRequestPipeline.cs:144-159 仅 参数→定时→会话 三关）——
    ///     密钥被拒后客户端不拦截受保护服务，SEC-03 仅断言 LockSecurity 快照，依赖 ECU NRC；
    ///   · 0x27 偶数子功能：生产仅校验 SendKey 必须携带密钥（SecurityAccessHandler.cs:52-57），
    ///     不校验"偶数等级禁止"——SEC-04 与阶段 1 跳过的 ENC-0x27-N01 互引（见设计 §10）。
    /// </summary>
    public class UdsIso14229SessionSecurityTests
    {
        private readonly Mock<ICanControllerAdapter> _adapterMock = new(MockBehavior.Loose);
        private int _sendCount;
        private readonly List<byte[]> _sentFrames = new();

        /// <summary>构造协议栈（未打开），SendAsync 计数并捕获发送帧（经典 CAN，FdFrame=false）。</summary>
        private UdsProtocolStack CreateStack()
        {
            _adapterMock.Reset();
            _adapterMock.SetupGet(a => a.TxId).Returns(0x7E0);
            _adapterMock.SetupGet(a => a.RxId).Returns(0x7E8);
            _adapterMock.Setup(a => a.SendAsync(It.IsAny<uint>(), It.IsAny<byte[]>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask)
                .Callback<uint, byte[], bool, bool, bool, CancellationToken>((_, data, _, _, _, _) =>
                {
                    _sendCount++;
                    _sentFrames.Add((byte[])data.Clone());
                });
            // 桥接 BeginReceive → 各用例的 ReceiveAsync 桩（协议栈已改为发送前注册接收者）
            _adapterMock.StubDeferredReceive();
            return new UdsProtocolStack(_adapterMock.Object, log: null);
        }

        /// <summary>按经典 CAN 配置打开协议栈（FdFrame=false，发送帧为无填充经典 SF）。</summary>
        private async Task<UdsProtocolStack> OpenStackAsync()
        {
            var stack = CreateStack();
            var config = new UdsConnectionConfig
            {
                RequestCanId = "0x7E0",
                ResponseCanId = "0x7E8",
                FunctionCanId = "0x7DF",
                FdFrame = false,
                FdBrs = false
            };
            (await stack.OpenAsync(0, config)).Should().BeTrue();
            return stack;
        }

        /// <summary>已发送帧的应用层载荷（经典 CAN 下单帧为完整请求净荷）。</summary>
        private List<byte[]> SentPayloads() =>
            _sentFrames.Select(f => IsoTpFrameParser.Parse(
                f, false, IsoTpFrameParser.SidScope.Request).Data).ToList();

        /// <summary>构造经典 CAN 单帧原始字节（PCI=len + 净荷），用于 mock 响应。</summary>
        private static byte[] Sf(params byte[] payload) =>
            IsoTpFrameEncoder.EncodeSingleFrame(payload, fdFrame: false).frame;

        // ═══════════════════════════════════════════════════════════
        //  SES：会话序列
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task ISO14229_SES_01_DefaultSession_WriteData_NotIntercepted_SendsAndSucceeds()
        {
            var stack = await OpenStackAsync();
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Sf(0x6E, 0xF1, 0x90));

            var result = await stack.ExecuteAsync(0x2E,
                dataIdentifier: new byte[] { 0xF1, 0x90 }, dataPayload: new byte[] { 0xAA, 0xBB, 0xCC });

            result.Success.Should().BeTrue("SessionCheckHandler 仅日志不拦截，Default 会话下 0x2E 应照常发送并成功");
            _sendCount.Should().Be(1, "0x2E 请求应正常发送一次");
            result.RequestData.Should().Equal(new byte[] { 0x2E, 0xF1, 0x90, 0xAA, 0xBB, 0xCC });
            stack.SessionInfo.CurrentSession.Should().Be(SessionType.Default);
            stack.Dispose();
        }

        [Fact]
        public async Task ISO14229_SES_02_ChangeSessionToExtended_SyncsSession_ThenWriteExecutes()
        {
            var stack = await OpenStackAsync();
            var responses = new Queue<byte[]>();
            responses.Enqueue(Sf(0x50, 0x03));           // 10 03 → 50 03
            responses.Enqueue(Sf(0x6E, 0xF1, 0x90));     // 2E → 6E F1 90
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => responses.Dequeue());

            UdsSessionInfo? sessionSnapshot = null;
            stack.SessionChanged += (_, info) => sessionSnapshot = info;

            var changeResult = await stack.ChangeSessionAsync(SessionType.Extended);

            changeResult.Success.Should().BeTrue();
            stack.SessionInfo.CurrentSession.Should().Be(SessionType.Extended);
            sessionSnapshot.Should().NotBeNull("SessionChanged 应发布会话快照");
            sessionSnapshot!.CurrentSession.Should().Be(SessionType.Extended);

            var writeResult = await stack.ExecuteAsync(0x2E,
                dataIdentifier: new byte[] { 0xF1, 0x90 }, dataPayload: new byte[] { 0xAA });
            writeResult.Success.Should().BeTrue("Extended 会话下 0x2E 应正常执行");
            _sendCount.Should().Be(2, "10 03 + 2E 共两次发送");
            stack.Dispose();
        }

        [Fact]
        public async Task ISO14229_SES_03_ChangeSessionToDefault_RestoresDefault()
        {
            var stack = await OpenStackAsync();
            var responses = new Queue<byte[]>();
            responses.Enqueue(Sf(0x50, 0x03));   // 10 03 → Extended
            responses.Enqueue(Sf(0x50, 0x01));   // 10 01 → Default
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => responses.Dequeue());

            (await stack.ChangeSessionAsync(SessionType.Extended)).Success.Should().BeTrue();
            stack.SessionInfo.CurrentSession.Should().Be(SessionType.Extended);

            var result = await stack.ChangeSessionAsync(SessionType.Default);

            result.Success.Should().BeTrue();
            stack.SessionInfo.CurrentSession.Should().Be(SessionType.Default, "Phase 5.1 应同步回 Default");
            stack.Dispose();
        }

        [Fact]
        public async Task ISO14229_SES_04_ChangeSession_ResponseSidMismatch_ReturnsValidationError()
        {
            var stack = await OpenStackAsync();
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Sf(0x62, 0xF1, 0x90, 0x01));   // 非 0x50 正响应

            var result = await stack.ChangeSessionAsync(SessionType.Extended);

            result.Success.Should().BeFalse();
            result.ValidationError.Should().Contain("响应 SID 不匹配");
            stack.SessionInfo.CurrentSession.Should().Be(SessionType.Default, "会话切换失败不应改变会话状态");
            stack.Dispose();
        }

        [Fact]
        public async Task ISO14229_SES_05_SameSessionSessionControl_ResetsSecurityMirror()
        {
            var stack = await OpenStackAsync();
            var responses = new Queue<byte[]>();
            responses.Enqueue(Sf(0x50, 0x03));                          // 10 03 → Extended
            responses.Enqueue(Sf(0x67, 0x01, 0x12, 0x34, 0x56, 0x78));  // 27 01 → seed
            responses.Enqueue(Sf(0x67, 0x02));                          // 27 02 → Level1 解锁
            responses.Enqueue(Sf(0x50, 0x03));                          // 已在 Extended 再发 10 03
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => responses.Dequeue());

            (await stack.ChangeSessionAsync(SessionType.Extended)).Success.Should().BeTrue();
            (await stack.RequestSecurityAccessAsync(
                    SecurityAccessLevelType.RequestSeedLevel1, OemType.AVATR))
                .Success.Should().BeTrue();
            stack.SessionInfo.SecurityLevel.Should().Be(1);

            UdsSessionInfo? lastSnapshot = null;
            stack.SessionChanged += (_, info) => lastSnapshot = info;

            // 同会话再发 10 03：ECU 仍会重置安全访问（现场表现为后续 22 报 7F 22 33）
            (await stack.ChangeSessionAsync(SessionType.Extended)).Success.Should().BeTrue();

            stack.SessionInfo.CurrentSession.Should().Be(SessionType.Extended, "同会话 10 03 不改变会话类型");
            stack.SessionInfo.SecurityLevel.Should().Be(0, "ECU 对任何 10 正响应都会重置安全访问，测试端镜像必须同步");
            stack.SessionInfo.SecurityLevelDisplay.Should().Be("未解锁");
            lastSnapshot.Should().NotBeNull("同会话刷新安全状态也必须发布会话快照事件");
            lastSnapshot!.SecurityLevel.Should().Be(0);
            stack.Dispose();
        }

        // ═══════════════════════════════════════════════════════════
        //  SEC：安全访问序列
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task ISO14229_SEC_01_RequestSecurityAccess_FullSequence_SeedThenKey_Succeeds()
        {
            var stack = await OpenStackAsync();
            byte[] seed = { 0x12, 0x34, 0x56, 0x78 };
            var responses = new Queue<byte[]>();
            responses.Enqueue(Sf(0x67, 0x01, 0x12, 0x34, 0x56, 0x78));   // 67 01 <seed>
            responses.Enqueue(Sf(0x67, 0x02));                          // 67 02
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => responses.Dequeue());

            var result = await stack.RequestSecurityAccessAsync(
                SecurityAccessLevelType.RequestSeedLevel1, OemType.AVATR);

            result.Success.Should().BeTrue();
            _sendCount.Should().Be(2, "请求种子 27 01 + 发送密钥 27 02 共两次发送");

            var payloads = SentPayloads();
            payloads[0].Should().Equal(new byte[] { 0x27, 0x01 });
            byte[] expectedKey = new AVATRSecurityAlgorithm().CalculateKey(
                seed, SecurityAccessLevelType.RequestSeedLevel1);
            payloads[1].Should().Equal(new byte[] { 0x27, 0x02 }.Concat(expectedKey).ToArray(),
                "第二帧应携带由安全算法计算出的密钥");

            stack.SessionInfo.SecurityLevel.Should().Be(1);
            stack.Dispose();
        }

        [Fact]
        public async Task ISO14229_SEC_02_AllZeroSeed_SkipsKeyExchange_SucceedsWithSingleSend()
        {
            var stack = await OpenStackAsync();
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Sf(0x67, 0x01, 0x00, 0x00, 0x00, 0x00));   // 全零种子

            var result = await stack.RequestSecurityAccessAsync(
                SecurityAccessLevelType.RequestSeedLevel1, OemType.AVATR);

            result.Success.Should().BeTrue();
            result.Message.Should().Contain("已解锁");
            _sendCount.Should().Be(1, "全零种子应跳过密钥计算与发送，仅发送 27 01");
            stack.SessionInfo.SecurityLevel.Should().Be(1);
            stack.Dispose();
        }

        [Fact]
        public async Task ISO14229_SEC_03_KeyRejected_LocksSecurity()
        {
            var stack = await OpenStackAsync();
            var responses = new Queue<byte[]>();
            responses.Enqueue(Sf(0x67, 0x01, 0x12, 0x34, 0x56, 0x78));   // 67 01 <seed>
            responses.Enqueue(Sf(0x7F, 0x27, 0x35));                    // 7F 27 35 invalidKey
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => responses.Dequeue());

            var result = await stack.RequestSecurityAccessAsync(
                SecurityAccessLevelType.RequestSeedLevel1, OemType.AVATR);

            result.Success.Should().BeFalse();
            result.NrcCode.Should().Be(0x35);
            stack.SessionInfo.SecurityLevel.Should().Be(0, "密钥被拒后必须锁定安全状态");
            _sendCount.Should().Be(2, "请求种子 + 发送密钥 共两次发送");
            // 注：设计 §5.4 "后续受保护服务被拒"依赖客户端安全校验，但责任链当前无安全校验处理器
            // （UdsRequestPipeline.cs:144-159），故锁定后客户端不拦截，依赖 ECU NRC 反馈——此处不写假测试。
            stack.Dispose();
        }

        [Fact]
        public async Task ISO14229_SEC_05_SeedToKey_Atomic_ConcurrentRequestWaitsUntilKeySent()
        {
            // 2c 回归：Seed 与 Key 曾是两次独立的执行门事务，中间释放门——
            // 并发请求可插入 27 01 与 27 02 之间，打断 ECU 安全握手。
            var stack = await OpenStackAsync();
            var responses = new Queue<byte[]>(new[]
            {
                Sf(0x67, 0x01, 0x12, 0x34, 0x56, 0x78), // 27 01 → seed
                Sf(0x67, 0x02),                          // 27 02 → 解锁
                Sf(0x62, 0xF1, 0x90, 0x01)               // 并发 0x22 响应
            });

            int receiveCalls = 0;
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Returns(async () =>
                {
                    int call = Interlocked.Increment(ref receiveCalls);
                    if (call == 1)
                        await Task.Delay(150); // 给并发请求足够时间排队到执行门
                    return responses.Dequeue();
                });

            var seedSent = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _adapterMock.Setup(a => a.SendAsync(
                    It.IsAny<uint>(), It.IsAny<byte[]>(), It.IsAny<bool>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask)
                .Callback<uint, byte[], bool, bool, bool, CancellationToken>((_, data, _, _, _, _) =>
                {
                    _sendCount++;
                    _sentFrames.Add((byte[])data.Clone());
                    var payload = IsoTpFrameParser.Parse(
                        data, false, IsoTpFrameParser.SidScope.Request).Data;
                    if (payload.Length >= 2 && payload[0] == 0x27 && payload[1] == 0x01)
                        seedSent.TrySetResult(true);
                });

            var securityTask = stack.RequestSecurityAccessAsync(
                SecurityAccessLevelType.RequestSeedLevel1, OemType.AVATR);
            await seedSent.Task; // 27 01 已上总线（执行门已被握手事务持有，种子响应尚未返回）

            // 从测试自身执行流发起并发请求（不属于握手事务，必须正常排队）
            var concurrent = Task.Run(() => stack.ExecuteAsync(
                0x22, dataIdentifier: new byte[] { 0xF1, 0x90 }));

            var securityResult = await securityTask;
            securityResult.Success.Should().BeTrue();
            (await concurrent).Success.Should().BeTrue();

            SentPayloads().Select(p => p[0]).Should().Equal(new byte[] { 0x27, 0x27, 0x22 },
                "并发请求必须在 SendKey 之后执行，不得插入 Seed 与 Key 之间");
            SentPayloads()[1][1].Should().Be(0x02, "第二个请求必须是 27 02 SendKey");
            stack.Dispose();
        }

        [Fact]
        public async Task ISO14229_SEC_06_TesterPresentSkippedDuringSecurityHandshake()
        {
            // 2c：TesterPresent 周期 tick 绕过执行门，握手期间必须跳过本拍，
            // 否则 0x3E 可能插入 27 01 与 27 02 之间。
            var stack = await OpenStackAsync();
            var seedResponse = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var seedSent = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            int receiveCalls = 0;
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Returns(async () => Interlocked.Increment(ref receiveCalls) == 1
                    ? await seedResponse.Task
                    : Sf(0x67, 0x02));

            _adapterMock.Setup(a => a.SendAsync(
                    It.IsAny<uint>(), It.IsAny<byte[]>(), It.IsAny<bool>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask)
                .Callback<uint, byte[], bool, bool, bool, CancellationToken>((_, data, _, _, _, _) =>
                {
                    _sendCount++;
                    _sentFrames.Add((byte[])data.Clone());
                    var payload = IsoTpFrameParser.Parse(
                        data, false, IsoTpFrameParser.SidScope.Request).Data;
                    if (payload.Length >= 2 && payload[0] == 0x27 && payload[1] == 0x01)
                        seedSent.TrySetResult(true);
                });

            var securityTask = stack.RequestSecurityAccessAsync(
                SecurityAccessLevelType.RequestSeedLevel1, OemType.AVATR);
            await seedSent.Task;

            int sendsBeforeTick = _sendCount;
            var tick = (Task)typeof(UdsProtocolStack)
                .GetMethod("TesterPresentTickAsync", System.Reflection.BindingFlags.Instance |
                                                      System.Reflection.BindingFlags.NonPublic)!
                .Invoke(stack, new object[] { CancellationToken.None })!;
            await tick;

            _sendCount.Should().Be(sendsBeforeTick,
                "Seed→Key 握手期间 TesterPresent 必须跳过，不得发送 0x3E");

            seedResponse.SetResult(Sf(0x67, 0x01, 0x12, 0x34, 0x56, 0x78));
            (await securityTask).Success.Should().BeTrue("跳过 keepalive 不影响握手本身");
            stack.Dispose();
        }

        [Fact]
        public async Task ISO14229_SEC_04_EvenSubFunction_WithoutKey_ReturnsValidationError_ZeroSend()
        {
            // 与阶段 1 跳过的 ENC-0x27-N01 互引（设计 §10）：生产仅校验 SendKey 必须携带密钥
            // （SecurityAccessHandler.cs:52-57），不校验"偶数等级禁止"——此处只做栈级零发送断言。
            var stack = await OpenStackAsync();

            var result = await stack.ExecuteAsync(0x27, subFunction: (byte)0x02);

            result.Success.Should().BeFalse();
            result.ValidationError.Should().Contain("必须提供密钥数据");
            _sendCount.Should().Be(0, "SendKey 无密钥应在 Phase 3 校验失败，零发送");
            stack.Dispose();
        }
    }
}
