using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Allinone.Models.Uds;
using Allinone.Services;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Core;
using Allinone.Services.Uds.Interfaces;
using Xunit;

namespace Allinone.Tests.Services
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

        private UdsProtocolStack CreateStack(ILogService? log = null)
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
            return new UdsProtocolStack(_adapterMock.Object, log);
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

        // ═══════════════════════════════════════════════════════════
        //  P1-12 ①：SessionChanged 锁外发布 + 订阅者异常隔离
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task SessionChanged_PublishedOutsideExecutionLock_SubscriberCanReenter()
        {
            var stack = CreateStack();
            (await stack.OpenAsync(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // 0x10 03（Extended）正响应 + 重入用的 0x22 响应
            var responseQueue = new Queue<byte[]>();
            responseQueue.Enqueue(new byte[] { 0x02, 0x50, 0x03 });
            responseQueue.Enqueue(new byte[] { 0x04, 0x62, 0xF1, 0x90, 0x01 });
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => responseQueue.Dequeue());

            int publishCount = 0;
            stack.SessionChanged += (_, _) =>
            {
                Interlocked.Increment(ref publishCount);
                // 订阅者同步重入：若事件在持锁时发布（回归）→ SemaphoreSlim 不可重入 → 死锁；
                // 锁外发布 → 重入请求正常完成
                var reenter = stack.ExecuteAsync(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 })
                    .GetAwaiter().GetResult();
                reenter.Success.Should().BeTrue();
            };

            // 0x10 成功 → Phase 5.1 锁内 TransitionTo → 延迟发布 → 锁外调用订阅者
            var result = await stack.ExecuteAsync(0x10, subFunction: (byte)SessionType.Extended)
                .WaitAsync(TimeSpan.FromSeconds(5));
            result.Success.Should().BeTrue();
            publishCount.Should().BeGreaterThanOrEqualTo(1);
            stack.Dispose();
        }

        [Fact]
        public async Task SessionChanged_SubscriberThrows_DoesNotPolluteRequestResult()
        {
            var stack = CreateStack();
            (await stack.OpenAsync(0, 0x7E0, 0x7E8)).Should().BeTrue();

            var responseQueue = new Queue<byte[]>();
            responseQueue.Enqueue(new byte[] { 0x02, 0x50, 0x03 });
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => responseQueue.Dequeue());

            // 订阅者抛异常：必须被隔离，不得污染请求结果
            stack.SessionChanged += (_, _) => throw new InvalidOperationException("订阅者故障");

            var result = await stack.ExecuteAsync(0x10, subFunction: (byte)SessionType.Extended);

            result.Success.Should().BeTrue("订阅者异常不得使请求误判失败");
            stack.Dispose();
        }

        // ═══════════════════════════════════════════════════════════
        //  P1-23：StackError / DiagnosticEvent 订阅者异常隔离
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task ExecuteAsync_StackErrorSubscriberThrows_ReturnsFailureResult_WithoutEscaping()
        {
            var stack = CreateStack();
            (await stack.OpenAsync(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // 触发错误路径：传输层发送异常（重试耗尽后抛出 → ExecuteAsync catch → OnStackError）
            _adapterMock.Setup(a => a.SendAsync(It.IsAny<uint>(), It.IsAny<byte[]>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("模拟硬件发送失败"));

            // StackError 订阅者抛异常：必须被隔离，不得替换原始错误、不得逃逸请求方法
            stack.StackError += (_, _) => throw new InvalidOperationException("订阅者故障");

            var result = await stack.ExecuteAsync(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 })
                .WaitAsync(TimeSpan.FromSeconds(10));

            result.Should().NotBeNull();
            result.Success.Should().BeFalse("请求应返回失败结果而非抛出订阅者异常");
            result.TransportError.Should().NotBeNullOrWhiteSpace();
            stack.Dispose();
        }

        [Fact]
        public async Task ExecuteAsync_DiagnosticEventSubscriberThrows_RequestStillSucceeds()
        {
            var stack = CreateStack();
            (await stack.OpenAsync(0, 0x7E0, 0x7E8)).Should().BeTrue();

            var responseQueue = new Queue<byte[]>();
            responseQueue.Enqueue(new byte[] { 0x02, 0x50, 0x03 });
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => responseQueue.Dequeue());

            // DiagnosticEvent 订阅者抛异常：不得中断主流程
            stack.DiagnosticEvent += (_, _) => throw new InvalidOperationException("订阅者故障");

            var result = await stack.ExecuteAsync(0x10, subFunction: (byte)SessionType.Extended);

            result.Success.Should().BeTrue("DiagnosticEvent 订阅者异常不得使请求失败");
            stack.Dispose();
        }

        // ═══════════════════════════════════════════════════════════
        //  P1-12 ③：0x78 重试预算（ResponsePendingRetryPolicy）
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task ExecuteAsync_Nrc78_ExceedsRetryBudget_ReturnsTimeoutFailure_WithoutHang()
        {
            var stack = CreateStack();
            (await stack.OpenAsync(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // ECU 持续回 0x78：SF [0x03, 0x7F, 0x22, 0x78]（3 字节净荷：7F 22 78）
            var pendingResponse = new byte[] { 0x03, 0x7F, 0x22, 0x78 };
            int receiveCount = 0;
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => { Interlocked.Increment(ref receiveCount); return pendingResponse; });

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var result = await stack.ExecuteAsync(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 })
                .WaitAsync(TimeSpan.FromSeconds(10));

            result.Success.Should().BeFalse();
            result.TransportError.Should().Contain("0x78");
            // 固定策略 MaxRetries=3：第 4 次 0x78 判定超限，不再继续等待（不悬挂）
            receiveCount.Should().Be(4);
            sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3));
            stack.Dispose();
        }

        [Fact]
        public async Task ExecuteAsync_Nrc78_Cancellation_ReturnsPromptly()
        {
            var stack = CreateStack();
            (await stack.OpenAsync(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // 第一次响应 0x78，之后挂起等待最终响应
            var pendingResponse = new byte[] { 0x03, 0x7F, 0x22, 0x78 };
            var hangGate = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            int call = 0;
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Returns((uint _, int _, CancellationToken ct) =>
                {
                    if (Interlocked.Increment(ref call) == 1) return Task.FromResult(pendingResponse);
                    // 后续等待挂起，但响应取消令牌——0x78 等待必须可取消
                    var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                    ct.Register(() => tcs.TrySetCanceled(ct));
                    return tcs.Task;
                });

            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var result = await stack.ExecuteAsync(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 }, ct: cts.Token)
                .WaitAsync(TimeSpan.FromSeconds(5));

            result.Success.Should().BeFalse();
            sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3), "0x78 等待中取消应快速返回（释放执行锁）");
            stack.Dispose();
        }

        // ═══════════════════════════════════════════════════════════
        //  P1-12 ②：安全算法异常不逃逸（SecurityKeyResult）
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task RequestSecurityAccess_ShortNonZeroSeed_ReturnsFailure_AndLocksSecurity()
        {
            var stack = CreateStack();
            (await stack.OpenAsync(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // 0x27 01 种子响应：SF [0x03, 0x67, 0x01, 0x01]——1 字节非零种子 {0x01}
            // （AVATR 算法 BytesToUInt 要求 ≥4 字节 → ArgumentException → 管理边界转 Fail）
            var responseQueue = new Queue<byte[]>();
            responseQueue.Enqueue(new byte[] { 0x03, 0x67, 0x01, 0x01 });
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => responseQueue.Dequeue());

            var result = await stack.RequestSecurityAccessAsync(
                SecurityAccessLevelType.RequestSeedLevel1, OemType.AVATR);

            result.Success.Should().BeFalse("1 字节非零种子导致算法计算失败，应返回 Fail 结果而非异常逃逸");
            result.ValidationError.Should().Contain("安全密钥计算失败");
            // 失败路径必须锁定安全状态（状态一致）
            stack.SessionInfo.SecurityLevel.Should().Be(0);
            stack.Dispose();
        }

        [Fact]
        public async Task RequestSecurityAccess_SeedResponseLevelMismatch_ReturnsFailure_AndLocksSecurity()
        {
            // P2-10：种子响应 level 与请求不匹配（请求 Level1=0x01，响应 67 03 ...）——
            // 必须视为响应异常（Fail + Locked），不得误当"已解锁"跳过密钥验证
            var stack = CreateStack();
            (await stack.OpenAsync(0, 0x7E0, 0x7E8)).Should().BeTrue();

            var responseQueue = new Queue<byte[]>();
            responseQueue.Enqueue(new byte[] { 0x05, 0x67, 0x03, 0x12, 0x34, 0x56 }); // level 3 与请求不符
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => responseQueue.Dequeue());

            var result = await stack.RequestSecurityAccessAsync(
                SecurityAccessLevelType.RequestSeedLevel1, OemType.AVATR);

            result.Success.Should().BeFalse("level 不匹配必须视为响应异常");
            result.ValidationError.Should().Contain("level 与请求不匹配");
            // 不得把异常响应当"已解锁"——安全状态保持 Locked
            stack.SessionInfo.SecurityLevel.Should().Be(0);
            stack.Dispose();
        }

        [Fact]
        public async Task RequestSecurityAccess_RequestSeedTimeout_NoRetryAndRestoresEcuState()
        {
            // 用户要求：安全访问 RequestSeed 失败（如 P2 超时）时——
            //  1) 不重试同一个 RequestSeed（传输层仅发送一次，避免重复请求干扰 ECU 安全状态机）；
            //  2) 一次失败即放弃，并恢复 ECU 状态（重新发送 0x10 会话控制，ISO 14229-1：
            //     会话切换重置安全访问状态，清除半开 Seed 握手）。
            var stack = CreateStack();
            (await stack.OpenAsync(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // 捕获总线上的全部发送帧；RequestSeed 与恢复 0x10 均会触发 SendAsync
            var sentFrames = new List<byte[]>();
            _adapterMock.Setup(a => a.SendAsync(It.IsAny<uint>(), It.IsAny<byte[]>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Callback<uint, byte[], bool, bool, bool, CancellationToken>((_, data, _, _, _, _) => sentFrames.Add(data))
                .Returns(Task.CompletedTask);
            // RequestSeed 无响应（P2 超时）——ReceiveAsync 直接抛 TimeoutException
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException("响应超时 (50ms)"));

            var result = await stack.RequestSecurityAccessAsync(
                SecurityAccessLevelType.RequestSeedLevel1, OemType.AVATR);

            result.Success.Should().BeFalse("RequestSeed 超时必须返回失败（不重试）");
            // 客户端安全状态保持锁定（状态一致）
            stack.SessionInfo.SecurityLevel.Should().Be(0);

            static bool Contains(byte[] frame, byte a, byte b)
            {
                for (int i = 0; i + 1 < frame.Length; i++)
                    if (frame[i] == a && frame[i + 1] == b) return true;
                return false;
            }

            // 1) RequestSeed（0x27 0x01）仅发送一次——不得被传输层重发
            var seedFrames = sentFrames.Where(f => Contains(f, 0x27, 0x01)).ToList();
            seedFrames.Should().HaveCount(1, "RequestSeed 不得被传输层重发（避免干扰 ECU 安全状态机）");

            // 2) 失败后尝试恢复 ECU 状态：至少发送一次 0x10 会话控制
            var restoreFrames = sentFrames.Where(f => Contains(f, 0x10, 0x01) || Contains(f, 0x10, 0x03)).ToList();
            restoreFrames.Should().HaveCountGreaterThanOrEqualTo(1,
                "失败后必须尝试恢复 ECU 会话状态（重发 0x10）");

            stack.Dispose();
        }

        [Fact]
        public async Task EcuReset_0x11_PositiveDiagnosticEventFiresBeforeResetDelay()
        {
            // 用户报障：发送 0x11 0x01 复位后，诊断行要等 HardResetDelayMs(2s) 才上屏。
            // 修复：OnDiagnosticEvent 必须在复位延迟之前发布——诊断行即时上屏，
            // 延迟仅用于串行化后续请求。验证事件在 P3 复位延迟完成前触发。
            var stack = CreateStack();
            (await stack.OpenAsync(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // 0x11 0x01 正响应：SF [0x02, 0x51, 0x01]
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new byte[] { 0x02, 0x51, 0x01 });

            var eventFiredAt = DateTime.MinValue;
            stack.DiagnosticEvent += (_, _) => { eventFiredAt = DateTime.Now; };

            var start = DateTime.Now;
            var result = await stack.ExecuteAsync(0x11, subFunction: 0x01)
                .WaitAsync(TimeSpan.FromSeconds(5));

            result.Success.Should().BeTrue("0x11 0x01 正响应应成功");
            eventFiredAt.Should().NotBe(DateTime.MinValue, "必须发布诊断事件");
            // 事件应在复位延迟（2000ms）完成前触发——证明不再被延迟阻塞
            (eventFiredAt - start).Should().BeLessThan(
                TimeSpan.FromMilliseconds(UdsTiming.HardResetDelayMs),
                "诊断行应在复位等待延迟之前上屏，而非等满 2 秒");

            stack.Dispose();
        }

        [Fact]
        public async Task ExecuteAsync_QueuedAndCancelled_ReturnsFailureResult_NotThrows()
        {
            // P2-18：排队阶段取消（AcquireAsync 抛 OCE）与传输阶段取消语义统一——
            // 返回失败结果而非裸抛 OCE
            var stack = CreateStack();
            (await stack.OpenAsync(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // 第一个请求持锁挂起（等待响应）
            var responseGate = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Returns(responseGate.Task);
            var first = stack.ExecuteAsync(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 });
            await Task.Delay(100);

            // 第二个请求排队等待执行权 → 取消 → 必须返回失败结果（不抛 OCE）
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
            var second = await stack.ExecuteAsync(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 }, ct: cts.Token)
                .WaitAsync(TimeSpan.FromSeconds(5));

            second.Success.Should().BeFalse("排队取消应返回失败结果而非抛 OCE（P2-18 语义统一）");
            second.TransportError.Should().Contain("取消");

            // 清理：放行第一个请求
            responseGate.SetResult(new byte[] { 0x04, 0x62, 0xF1, 0x90, 0x01 });
            (await first.WaitAsync(TimeSpan.FromSeconds(5))).Success.Should().BeTrue();
            stack.Dispose();
        }

        // ═══════════════════════════════════════════════════════════
        //  P1-13：TesterPresent 启停竞态（PeriodicLoopRunner 封装）
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task TesterPresent_StopWaitsForLoopExit_TickCountStopsGrowing()
        {
            var stack = CreateStack();
            (await stack.OpenAsync(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // 计数每次 0x3E 发送（tick）
            int tickCount = 0;
            _adapterMock.Setup(a => a.SendAsync(It.IsAny<uint>(), It.IsAny<byte[]>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask)
                .Callback(() => Interlocked.Increment(ref tickCount));

            await stack.StartTesterPresentAsync(TimeSpan.FromMilliseconds(20));
            await Task.Delay(200);
            tickCount.Should().BeGreaterThan(0, "循环应在运行并发送 0x3E");

            // Stop 返回时循环必须已退出——计数不再增长
            await stack.StopTesterPresentAsync();
            int afterStop = tickCount;
            await Task.Delay(200);
            tickCount.Should().Be(afterStop, "Stop 等待循环退出后，不应再有 tick 发送");
            stack.Dispose();
        }

        [Fact]
        public async Task TesterPresent_RapidStartStop_NoResidualLoop()
        {
            var stack = CreateStack();
            (await stack.OpenAsync(0, 0x7E0, 0x7E8)).Should().BeTrue();

            int tickCount = 0;
            _adapterMock.Setup(a => a.SendAsync(It.IsAny<uint>(), It.IsAny<byte[]>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask)
                .Callback(() => Interlocked.Increment(ref tickCount));

            // Start→Start→Stop 快速切换：Start 幂等停旧 + Stop 等待退出，不得残留双循环
            await stack.StartTesterPresentAsync(TimeSpan.FromMilliseconds(20));
            await stack.StartTesterPresentAsync(TimeSpan.FromMilliseconds(20));
            await Task.Delay(100);
            await stack.StopTesterPresentAsync();

            int afterStop = tickCount;
            await Task.Delay(200);
            tickCount.Should().Be(afterStop, "快速启停后不得有残留循环继续发送");
            stack.Dispose();
        }

        [Fact]
        public async Task TesterPresent_Dispose_NoErrorLogStorm_AndNoTicksAfterDispose()
        {
            // 注入 mock 日志：Dispose 后循环不得再调用已关闭的传输层（不得产生 Error 日志风暴）
            int errorCount = 0;
            var logMock = new Mock<ILogService>(MockBehavior.Loose);
            logMock.Setup(l => l.Error(It.IsAny<Exception>(), It.IsAny<string?>(),
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()))
                .Callback(() => Interlocked.Increment(ref errorCount));
            logMock.Setup(l => l.Error(It.IsAny<string>(), It.IsAny<string>(),
                    It.IsAny<string>(), It.IsAny<int>()))
                .Callback(() => Interlocked.Increment(ref errorCount));

            var stack = CreateStack(logMock.Object);
            (await stack.OpenAsync(0, 0x7E0, 0x7E8)).Should().BeTrue();

            int tickCount = 0;
            _adapterMock.Setup(a => a.SendAsync(It.IsAny<uint>(), It.IsAny<byte[]>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask)
                .Callback(() => Interlocked.Increment(ref tickCount));

            await stack.StartTesterPresentAsync(TimeSpan.FromMilliseconds(20));
            await Task.Delay(100);
            tickCount.Should().BeGreaterThan(0);

            // Dispose：先停循环（等待退出）再关传输层——之后不得再有 tick 与 Error
            stack.Dispose();
            int ticksAfterDispose = tickCount;
            int errorsAfterDispose = errorCount;
            await Task.Delay(300);
            tickCount.Should().Be(ticksAfterDispose, "Dispose 后循环必须已退出，不得再发送");
            errorCount.Should().Be(errorsAfterDispose, "Dispose 后不得产生 Error 日志（循环不得调用已关闭传输层）");
        }

        [Fact]
        public async Task TesterPresent_ExternalCancellation_StopsLoop()
        {
            var stack = CreateStack();
            (await stack.OpenAsync(0, 0x7E0, 0x7E8)).Should().BeTrue();

            using var cts = new CancellationTokenSource();
            await stack.StartTesterPresentAsync(TimeSpan.FromMilliseconds(20), cts.Token);
            await Task.Delay(100);
            stack.IsTesterPresentRunning.Should().BeTrue("启动后运行中");

            // 外部 ct 取消 → 联动停止循环
            cts.Cancel();
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (stack.IsTesterPresentRunning && DateTime.UtcNow < deadline)
                await Task.Delay(20);
            stack.IsTesterPresentRunning.Should().BeFalse("外部 ct 取消后循环应停止");
            stack.Dispose();
        }
        [Fact]
        public async Task ExecuteAsync_CancellationDuringTransport_ReturnsCancelledResult_WithoutStackError()
        {
            // 批量执行点停止：在途请求在传输等待中被 ct 取消——
            // 预期控制流：返回结果对象（TransportError 含"取消"），不触发 StackError 事件
            var stack = CreateStack();
            (await stack.OpenAsync(0, 0x7E0, 0x7E8)).Should().BeTrue();

            int stackErrorCount = 0;
            stack.StackError += (_, _) => stackErrorCount++;

            using var cts = new CancellationTokenSource();

            // ReceiveAsync 挂起（模拟等待 ECU 响应中），收到取消时抛 OperationCanceledException
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Returns<uint, int, CancellationToken>((_, _, token) => Task.FromException<byte[]>(
                    new OperationCanceledException(token)));

            // 用户点击停止：令牌取消后才发起请求，传输等待中被中断
            cts.Cancel();
            var result = await stack.ExecuteAsync(0x2F, subFunction: 0x03,
                dataIdentifier: new byte[] { 0x1C, 0x25 }, ct: cts.Token);

            result.Should().NotBeNull();
            result.Success.Should().BeFalse();
            result.Sid.Should().Be(0x2F);
            result.TransportError.Should().Contain("取消");
            stackErrorCount.Should().Be(0, "用户主动取消是预期控制流，不得触发 StackError（错误面板误报根因）");
            stack.Dispose();
        }

        [Fact]
        public async Task OnDiagnosticEvent_DirectionDlc_MeasuredFromFrameLogs()
        {
            // DLC 实测回归：请求/响应 DLC 取自帧日志中实际收发帧的长度求和，
            // 而非按净荷长度推测（CAN FD 推测会漏掉物理层填充到 8 字节的规则）
            var stack = CreateStack();
            (await stack.OpenAsync(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // 经典 CAN SF 响应：04 62 F1 90 01（PCI=04 声明 4B 净荷）
            _adapterMock.Setup(a => a.ReceiveAsync(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new byte[] { 0x04, 0x62, 0xF1, 0x90, 0x01 });

            UdsLogEntry? entry = null;
            stack.DiagnosticEvent += (_, e) => entry = e;

            var result = await stack.ExecuteAsync(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 });
            result.Success.Should().BeTrue();

            entry.Should().NotBeNull("成功请求应发布 DiagnosticEvent");
            // 请求 SF 帧实测 4B（03 22 F1 90）；响应 SF 帧实测 5B（04 62 F1 90 01）
            entry!.Direction.Should().Be("7E0(dlc=4)→7E8(dlc=5)");
            // 请求列含 SF PCI 长度声明（02/03 恢复长度信息）
            entry.RequestData.Should().Be("03 22 F1 90");
            stack.Dispose();
        }
    }
}
