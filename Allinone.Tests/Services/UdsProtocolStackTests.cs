using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Allinone.Models.Uds;
using Allinone.Services;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Core;
using Allinone.Services.Uds.Abstractions;
using Xunit;
using Allinone.Services.Uds.Common;
using Allinone.Services.Logging.Abstractions;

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
            _adapterMock.Setup(a => a.AsyncSend(It.IsAny<uint>(), It.IsAny<byte[]>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);
            // 桥接 BeginReceive → 本类的 AsyncReceive 桩（协议栈已改为发送前注册接收者）
            _adapterMock.StubDeferredReceive();
            _responseGate = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Returns(_responseGate.Task);
            return new UdsProtocolStack(_adapterMock.Object, log);
        }

        /// <summary>
        /// 带超时的轮询等待：异步时序验证不使用固定 Task.Delay 假设时序（测试规范）。
        /// 超时后以断言失败暴露，便于定位未满足的条件。
        /// </summary>
        private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.Elapsed < timeout)
            {
                if (condition()) return;
                await Task.Delay(20);
            }

            condition().Should().BeTrue($"等待条件应在 {timeout.TotalMilliseconds}ms 内满足");
        }

        [Fact]
        public async Task Dispose_WhileRequestInFlight_RequestReturnsResult_WithoutObjectDisposedException()
        {
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // 请求在飞：AsyncReceive 挂起（持执行锁等待 ECU 响应）
            var requestTask = stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 });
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
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();
            stack.Dispose();

            var act = async () => await stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 });
            await act.Should().ThrowAsync<ObjectDisposedException>();
        }

        [Fact]
        public async Task ExecuteAsync_SequentialRequests_AreSerialized()
        {
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            var responseQueue = new System.Collections.Generic.Queue<byte[]>();
            // 合法 SF 响应（pci=0x04 + 4 字节净荷），P1-11 ④ 后非 ISO-TP 字节会被拒绝
            responseQueue.Enqueue(new byte[] { 0x04, 0x62, 0xF1, 0x90, 0x01 });
            responseQueue.Enqueue(new byte[] { 0x04, 0x62, 0xF1, 0x90, 0x02 });
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => responseQueue.Dequeue());

            var first = await stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 });
            var second = await stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 });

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
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // 0x10 03（Extended）正响应 + 重入用的 0x22 响应
            var responseQueue = new Queue<byte[]>();
            responseQueue.Enqueue(new byte[] { 0x02, 0x50, 0x03 });
            responseQueue.Enqueue(new byte[] { 0x04, 0x62, 0xF1, 0x90, 0x01 });
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => responseQueue.Dequeue());

            int publishCount = 0;
            stack.SessionChanged += (_, _) =>
            {
                Interlocked.Increment(ref publishCount);
                // 订阅者同步重入：若事件在持锁时发布（回归）→ SemaphoreSlim 不可重入 → 死锁；
                // 锁外发布 → 重入请求正常完成
                var reenter = stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 })
                    .GetAwaiter().GetResult();
                reenter.Success.Should().BeTrue();
            };

            // 0x10 成功 → Phase 5.1 锁内 TransitionTo → 延迟发布 → 锁外调用订阅者
            var result = await stack.AsyncExecute(0x10, subFunction: (byte)SessionType.Extended)
                .WaitAsync(TimeSpan.FromSeconds(5));
            result.Success.Should().BeTrue();
            publishCount.Should().BeGreaterThanOrEqualTo(1);
            stack.Dispose();
        }

        [Fact]
        public async Task SessionChanged_DelayedPublishIsRequestScoped_PerRequestExactlyOnceInOrder()
        {
            // P1-12 残留窄窗口回归：待发布快照由请求作用域收集器承载（判定与执行流无关）——
            // 每个请求各自发布自己在门内记录的会话变更（不吞并、不重复、不放走），
            // 且任何流都不会替别的持门请求发布（旧共享快照 + 进程级 dirty 标志的缺陷）
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            var responseQueue = new Queue<byte[]>();
            responseQueue.Enqueue(new byte[] { 0x02, 0x50, 0x03 }); // 0x10 03 → Extended
            responseQueue.Enqueue(new byte[] { 0x02, 0x50, 0x01 }); // 0x10 01 → Default
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => responseQueue.Dequeue());

            var published = new List<SessionType?>();
            stack.SessionChanged += (_, info) => published.Add(info.CurrentSession);

            (await stack.AsyncExecute(0x10, subFunction: (byte)SessionType.Extended)).Success.Should().BeTrue();
            (await stack.AsyncExecute(0x10, subFunction: (byte)SessionType.Default)).Success.Should().BeTrue();

            published.Should().Equal(new SessionType?[] { SessionType.Extended, SessionType.Default },
                "每个请求只发布自己门内记录的那一次变更（快照取走即清空，不重复、不放走）");
            stack.Dispose();
        }

        [Fact]
        public async Task SessionChanged_RecordedByDerivedFlowInsideGate_IsDelayedNotLost()
        {
            // 回归（AsyncLocal 子流继承缺陷）：门内由派生执行流（S3 定时器回调）触发的会话变更
            // 必须记入"当前在途请求"的作用域并在放门后发布。
            // 旧实现按执行流局部标记判定"是否门内"：定时器流的标记为空 → 误判"门外"
            // → 在请求持门期间立即发布（订阅者被持门调用）；若该流继承了已写入的标记，
            // 则写入派生流自己的槽，而放门后的发布只读请求流的槽 → 事件静默丢失。
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // 首次接收返回 0x10 正响应（进入 Extended），其后接收挂起到 _responseGate
            _adapterMock.SetupSequence(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(),
                    It.IsAny<CancellationToken>()))
                .Returns(Task.FromResult(new byte[] { 0x02, 0x50, 0x03 }))
                .Returns(_responseGate.Task);

            (await stack.AsyncExecute(0x10, subFunction: (byte)SessionType.Extended)).Success.Should().BeTrue();

            // S3 超时压到远小于定时器周期（500ms）：回退将在在途请求期间由定时器线程触发
            stack.SetS3Timeout(TimeSpan.FromMilliseconds(200));

            var published = new List<SessionType?>();
            stack.SessionChanged += (_, info) => published.Add(info.CurrentSession);

            // 在途请求：持执行门并阻塞在接收
            var inFlight = stack.AsyncExecuteRaw(new byte[] { 0x22, 0xF1, 0x90 }, 0x22);

            // 等定时器线程完成回退：会话状态已变更（SessionInfo 可观察），但事件必须仍在延迟中
            await WaitUntilAsync(() => stack.SessionInfo.CurrentSession == SessionType.Default,
                TimeSpan.FromSeconds(5));
            published.Should().BeEmpty("门内由派生执行流触发的会话变更不得在持门期间发布");

            // 放行响应：请求退出执行门后才允许发布
            _responseGate.SetResult(new byte[] { 0x03, 0x62, 0xF1, 0x90 });
            (await inFlight.WaitAsync(TimeSpan.FromSeconds(5))).Success.Should().BeTrue();

            await WaitUntilAsync(() => published.Count > 0, TimeSpan.FromSeconds(3));
            published.Should().Equal(new SessionType?[] { SessionType.Default },
                "派生执行流记录的会话变更必须在放门后发布，不得丢失");
            stack.Dispose();
        }

        [Fact]
        public async Task SessionChanged_SubscriberThrows_DoesNotPolluteRequestResult()
        {
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            var responseQueue = new Queue<byte[]>();
            responseQueue.Enqueue(new byte[] { 0x02, 0x50, 0x03 });
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => responseQueue.Dequeue());

            // 订阅者抛异常：必须被隔离，不得污染请求结果
            stack.SessionChanged += (_, _) => throw new InvalidOperationException("订阅者故障");

            var result = await stack.AsyncExecute(0x10, subFunction: (byte)SessionType.Extended);

            result.Success.Should().BeTrue("订阅者异常不得使请求误判失败");
            stack.Dispose();
        }

        // ═══════════════════════════════════════════════════════════
        //  P1-23：StackError / DiagnosticEvent 订阅者异常隔离
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task OpenAsync_StackErrorSubscriberThrows_ReturnsFalse_WithoutEscaping()
        {
            var stack = CreateStack();

            // 触发 StackError：适配器打开失败（AsyncOpen catch → OnStackError）
            _adapterMock.Setup(a => a.Open(It.IsAny<int>(), It.IsAny<uint>(), It.IsAny<uint>(),
                    It.IsAny<bool>(), It.IsAny<bool>()))
                .Throws(new InvalidOperationException("模拟打开失败"));

            // StackError 订阅者抛异常：必须被隔离，不得替换原始错误、不得逃逸
            stack.StackError += (_, _) => throw new InvalidOperationException("订阅者故障");

            var opened = await stack.AsyncOpen(0, 0x7E0, 0x7E8)
                .WaitAsync(TimeSpan.FromSeconds(10));

            opened.Should().BeFalse("打开失败应返回 false，而非抛出订阅者异常");
            stack.IsOpen.Should().BeFalse();
            stack.Dispose();
        }

        [Fact]
        public async Task ExecuteAsync_DiagnosticEventSubscriberThrows_RequestStillSucceeds()
        {
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            var responseQueue = new Queue<byte[]>();
            responseQueue.Enqueue(new byte[] { 0x02, 0x50, 0x03 });
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => responseQueue.Dequeue());

            // DiagnosticEvent 订阅者抛异常：不得中断主流程
            stack.DiagnosticEvent += (_, _) => throw new InvalidOperationException("订阅者故障");

            var result = await stack.AsyncExecute(0x10, subFunction: (byte)SessionType.Extended);

            result.Success.Should().BeTrue("DiagnosticEvent 订阅者异常不得使请求失败");
            stack.Dispose();
        }

        // ═══════════════════════════════════════════════════════════
        //  两阶段发布：发送即上屏 Pending 行，最终结果携带同一 PendingId 补全
        //  （长耗时 0x78 等待期间 UI 即时可见请求，响应结束再原行刷新）
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task ExecuteAsync_TwoPhasePublish_PendingThenPositiveWithSamePendingId()
        {
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            var responseQueue = new Queue<byte[]>();
            responseQueue.Enqueue(new byte[] { 0x04, 0x62, 0xF1, 0x90, 0x01 });
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => responseQueue.Dequeue());

            var entries = new List<UdsLogEntry>();
            stack.DiagnosticEvent += (_, e) => entries.Add(e);

            var result = await stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 });

            result.Success.Should().BeTrue();
            entries.Should().HaveCount(2, "两阶段发布：阶段一 Pending + 阶段二最终结果");
            entries[0].Status.Should().Be(UdsResponseStatus.Pending, "请求发送即上屏 Pending 行");
            entries[0].PendingId.Should().BeGreaterThan(0);
            entries[0].RequestData.Should().StartWith("03 22 F1 90",
                "Pending 行请求列须含 ISO-TP PCI 头（SF 长度字节），与完成行显示格式同构");
            entries[0].ResponseData.Should().BeNullOrEmpty("Pending 行响应列应留空等待补全");
            entries[1].Status.Should().Be(UdsResponseStatus.Positive);
            entries[1].PendingId.Should().Be(entries[0].PendingId, "最终结果与 Pending 行同 ID 配对（原行补全）");
            entries[1].ResponseData.Should().Be("04 62 F1 90 01",
                "响应列帧级视图：单帧响应无流控帧，即 RX 帧原始字节（含 SF PCI）");
            entries[1].ResponseDataLength.Should().Be(5, "响应长度按显示帧字节计数");
            entries[1].RequestDataLines.Should().Be("7E0 04 03 22 F1 90",
                "请求列逐帧展示：与响应列同一行格式（CAN ID + 帧长 + 帧数据）");
            entries[1].RequestFrameRows.Should().HaveCount(1);
            entries[1].RequestFrameRows[0].IsTx.Should().BeTrue();
            stack.Dispose();
        }

        [Fact]
        public async Task ExecuteAsync_Nrc78_PublishesProgressPerPendingWithSamePendingId()
        {
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            var responseQueue = new Queue<byte[]>();
            responseQueue.Enqueue(new byte[] { 0x03, 0x7F, 0x22, 0x78 });
            responseQueue.Enqueue(new byte[] { 0x03, 0x7F, 0x22, 0x78 });
            responseQueue.Enqueue(new byte[] { 0x04, 0x62, 0xF1, 0x90, 0x01 });
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => responseQueue.Dequeue());

            var entries = new List<UdsLogEntry>();
            stack.DiagnosticEvent += (_, e) => entries.Add(e);

            var result = await stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 });

            result.Success.Should().BeTrue();
            entries.Should().HaveCount(4, "阶段一 Pending + 两次 0x78 进度 + 阶段二最终结果");
            entries.Take(3).Should().OnlyContain(e => e.Status == UdsResponseStatus.Pending
                && e.PendingId == entries[0].PendingId, "0x78 进度行保持 Pending 且与首行同 ID");
            entries[1].ResponseData.Should().Be("03 7F 22 78", "首个 0x78 帧即时进入响应列");
            entries[2].ResponseData.Should().Be("03 7F 22 78 03 7F 22 78", "进度行累积全部中间响应帧");
            entries[3].Status.Should().Be(UdsResponseStatus.Positive);
            entries[3].PendingId.Should().Be(entries[0].PendingId);
            entries[3].ResponseData.Should().Be("03 7F 22 78 03 7F 22 78 04 62 F1 90 01",
                "最终行响应列完整保留 0x78 段与最终响应段");
            stack.Dispose();
        }

        [Fact]
        public async Task ExecuteAsync_TransportTimeout_CompletesPendingRowWithSamePendingId()
        {
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // 适配器超时（含 0x78 窗口超时同路径）——Pending 行须补全为超时终态
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Returns((uint _, int _, CancellationToken _) => throw new TimeoutException("响应超时 (mock)"));

            var entries = new List<UdsLogEntry>();
            stack.DiagnosticEvent += (_, e) => entries.Add(e);

            var result = await stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 });

            result.Success.Should().BeFalse();
            entries.Should().HaveCount(2);
            entries[0].Status.Should().Be(UdsResponseStatus.Pending);
            entries[1].Status.Should().Be(UdsResponseStatus.Timeout);
            entries[1].PendingId.Should().Be(entries[0].PendingId, "超时终态须补全到既有 Pending 行");
            stack.Dispose();
        }

        [Fact]
        public async Task ExecuteAsync_SuppressPositiveResponse_SingleEventWithoutPendingRow()
        {
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();
            stack.IsFunctionalAddressing = true; // 功能寻址 + 非 0x3E → 抑制正响应，发送即返回

            var entries = new List<UdsLogEntry>();
            stack.DiagnosticEvent += (_, e) => entries.Add(e);

            var result = await stack.AsyncExecute(0x10, subFunction: (byte)SessionType.Extended);

            result.Success.Should().BeTrue();
            entries.Should().ContainSingle("SPR 分支发送即返回，无需两阶段");
            entries[0].Status.Should().NotBe(UdsResponseStatus.Pending);
            entries[0].PendingId.Should().Be(0, "单阶段事件不携带两阶段关联 ID");
            stack.Dispose();
        }

        [Fact]
        public async Task ExecuteAsync_PreSendFailure_SingleEventWithoutPendingRow()
        {
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            var entries = new List<UdsLogEntry>();
            stack.DiagnosticEvent += (_, e) => entries.Add(e);

            // 0x60 非标准诊断服务——发送前即失败（未启用/不支持），不得出现悬挂 Pending 行
            var result = await stack.AsyncExecute(0x60);

            result.Success.Should().BeFalse();
            entries.Should().ContainSingle("发送前失败为单阶段事件");
            entries[0].Status.Should().NotBe(UdsResponseStatus.Pending);
            entries[0].PendingId.Should().Be(0);
            stack.Dispose();
        }

        [Fact]
        public async Task ExecuteRawAsync_TwoPhasePublish_PendingThenFinalWithSamePendingId()
        {
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            var responseQueue = new Queue<byte[]>();
            responseQueue.Enqueue(new byte[] { 0x04, 0x62, 0xF1, 0x90, 0x01 });
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => responseQueue.Dequeue());

            var entries = new List<UdsLogEntry>();
            stack.DiagnosticEvent += (_, e) => entries.Add(e);

            var result = await stack.AsyncExecuteRaw(new byte[] { 0x22, 0xF1, 0x90 }, 0x22);

            result.Success.Should().BeTrue();
            entries.Should().HaveCount(2, "AsyncExecuteRaw 同样两阶段发布");
            entries[0].Status.Should().Be(UdsResponseStatus.Pending);
            entries[1].Status.Should().Be(UdsResponseStatus.Positive);
            entries[1].PendingId.Should().Be(entries[0].PendingId);
            stack.Dispose();
        }

        // ═══════════════════════════════════════════════════════════
        //  扩展寻址：AsyncOpen(config) 必须把完整配置传给传输层
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task ExecuteAsync_ExtendedAddressing_ConfigReachesTransport()
        {
            // 回归：AsyncOpen 曾只把 FdFrame/FdBrs 传给传输层，导致
            // AddressingMode/AddressExtension 与 N_Bs/N_Cr 等配置被静默丢弃。
            var stack = CreateStack();
            (await stack.AsyncOpen(0, new UdsConnectionConfig
            {
                RequestCanId = "0x7E0",
                ResponseCanId = "0x7E8",
                FunctionCanId = "0x7DF",
                FdFrame = false,
                FdBrs = false,
                AddressingMode = nameof(UdsAddressingMode.Extended),
                AddressExtension = 0xDA
            })).Should().BeTrue();

            var sent = new List<byte[]>();
            _adapterMock
                .Setup(a => a.AsyncSend(It.IsAny<uint>(), It.IsAny<byte[]>(), It.IsAny<bool>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Callback<uint, byte[], bool, bool, bool, CancellationToken>(
                    (_, data, _, _, _, _) => sent.Add(data))
                .Returns(Task.CompletedTask);
            _adapterMock
                .Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new byte[] { 0xDA, 0x03, 0x62, 0xF1, 0x90, 0x00, 0x00, 0x00 });

            var result = await stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 });

            result.Success.Should().BeTrue();
            sent.Should().ContainSingle("22 F1 90 在扩展寻址下仍为单帧");
            sent[0].Should().StartWith(new byte[] { 0xDA, 0x03, 0x22, 0xF1, 0x90 },
                "请求帧必须携带配置的 N_TA");
            stack.Dispose();
        }

        // ═══════════════════════════════════════════════════════════
        //  P1-12 ③ + ISO 14229-2：0x78 等待窗口（ResponsePendingRetryPolicy）
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task ExecuteAsync_Nrc78_EcuPendsRepeatedly_ThenSilent_TimesOut_WithoutHang()
        {
            // ISO 14229-2：ECU 连发 0x78 每次重启 P2* 窗口继续等待（累计 5 次远在次数/总时长
            // 护栏内、不重发请求）；仅当窗口内 ECU 沉默（不再回 0x78 也无最终响应）
            // → 传输层 P2* 窗口超时失败
            var stack = CreateStack();
            (await stack.AsyncOpen(0, new UdsConnectionConfig
            {
                RequestCanId = "0x7E0",
                ResponseCanId = "0x7E8",
                FunctionCanId = "0x7DF",
                P2StarTimeoutMs = 100 // 小窗口：连发结束后快速超时
            })).Should().BeTrue();

            var pendingResponse = new byte[] { 0x03, 0x7F, 0x22, 0x78 };
            var receiveTimeouts = new List<int>();
            int receiveCount = 0;
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Callback<uint, int, CancellationToken>((_, timeoutMs, _) => receiveTimeouts.Add(timeoutMs))
                .Returns((uint _, int _, CancellationToken _) =>
                    // ECU 连发 5 次 0x78（护栏内，不触发 ResponsePendingBudget 上限），随后沉默
                    Interlocked.Increment(ref receiveCount) <= 5
                        ? Task.FromResult(pendingResponse)
                        : throw new TimeoutException("响应超时 (mock)"));
            int sendCount = 0;
            _adapterMock.Setup(a => a.AsyncSend(It.IsAny<uint>(), It.IsAny<byte[]>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask)
                .Callback(() => Interlocked.Increment(ref sendCount));

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var result = await stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 })
                .WaitAsync(TimeSpan.FromSeconds(10));

            result.Success.Should().BeFalse();
            result.TransportError.Should().Contain("超时");
            sendCount.Should().Be(1, "0x78 等待期间不得重发请求");
            // 首次 P2=50ms；连发 5 次 0x78 每次重启 P2*=100ms 窗口继续等待；
            // 第 6 次等待 ECU 沉默，传输层内部重试（retry 0..2）均以 100ms 窗口超时
            receiveTimeouts.Should().Equal(new[] { 50, 100, 100, 100, 100, 100, 100, 100 },
                "连发 0x78 逐次重启 P2* 窗口，而非按次数截断");
            sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5), "P2*=100ms 小窗口快速失败（不悬挂）");
            stack.Dispose();
        }

        [Fact]
        public async Task ExecuteAsync_Nrc78_EcuPendsRepeatedly_ThenFinalResponse_Succeeds()
        {
            // ISO 14229-2：ECU 连发 0x78 属长处理合法行为（总耗时可超 1×P2*，
            // 常见 0x27/0x31/0x34/0x36），客户端每次重启 P2* 窗口等待，最终正响应 → 成功
            var stack = CreateStack();
            (await stack.AsyncOpen(0, new UdsConnectionConfig
            {
                RequestCanId = "0x7E0",
                ResponseCanId = "0x7E8",
                FunctionCanId = "0x7DF",
                P2StarTimeoutMs = 100
            })).Should().BeTrue();

            int receiveCount = 0;
            var receiveTimeouts = new List<int>();
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Callback<uint, int, CancellationToken>((_, timeoutMs, _) => receiveTimeouts.Add(timeoutMs))
                .Returns((uint _, int _, CancellationToken _) =>
                {
                    int call = Interlocked.Increment(ref receiveCount);
                    return call <= 3
                        ? Task.FromResult(new byte[] { 0x03, 0x7F, 0x22, 0x78 })
                        : Task.FromResult(new byte[] { 0x04, 0x62, 0xF1, 0x90, 0x01 });
                });

            var result = await stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 })
                .WaitAsync(TimeSpan.FromSeconds(10));

            result.Success.Should().BeTrue("ECU 连发 0x78 后的最终正响应应被接受");
            receiveTimeouts.Should().Equal(new[] { 50, 100, 100, 100 },
                "首次 P2=50ms，3 次连发 0x78 每次重启 P2*=100ms 窗口继续等待");
            stack.Dispose();
        }

        [Fact]
        public async Task ExecuteAsync_Nrc78_Cancellation_ReturnsPromptly()
        {
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // 第一次响应 0x78，之后挂起等待最终响应
            var pendingResponse = new byte[] { 0x03, 0x7F, 0x22, 0x78 };
            var hangGate = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            int call = 0;
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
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
            var result = await stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 }, ct: cts.Token)
                .WaitAsync(TimeSpan.FromSeconds(5));

            result.Success.Should().BeFalse();
            sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3), "0x78 等待中取消应快速返回（释放执行锁）");
            stack.Dispose();
        }

        // ═══════════════════════════════════════════════════════════
        //  P1-12 ②：安全算法异常不逃逸（SecurityKeyResult）
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task RequestSecurityAccess_CancellationDuringTransport_CompletesPendingRow()
        {
            // 回归：0x27 种子/密钥等待期间取消——已上屏的 Pending 行必须补全终态，
            // 不得永久停在"等待响应"（与 AsyncExecute 的取消语义对齐）
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            var entries = new List<UdsLogEntry>();
            stack.DiagnosticEvent += (_, e) => entries.Add(e);

            // 确定性取消：Pending 行发布后在发送瞬间取消 token，
            // 接收等待随即抛 OperationCanceledException
            using var cts = new CancellationTokenSource();
            _adapterMock.Setup(a => a.AsyncSend(It.IsAny<uint>(), It.IsAny<byte[]>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Callback(() => cts.Cancel())
                .Returns(Task.CompletedTask);
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Returns<uint, int, CancellationToken>((_, _, t) =>
                    Task.FromException<byte[]>(new OperationCanceledException(t)));

            var result = await stack.AsyncRequestSecurityAccess(
                    SecurityAccessLevelType.RequestSeedLevel1, OemType.AVATR, cts.Token)
                .WaitAsync(TimeSpan.FromSeconds(10));

            result.Success.Should().BeFalse();
            result.TransportError.Should().Contain("取消");

            var pending = entries.Single(e => e.Status == UdsResponseStatus.Pending);
            var terminal = entries.Where(e => e.Status != UdsResponseStatus.Pending).ToList();
            terminal.Should().HaveCount(1, "取消后必须且只能补全一次终态");
            terminal[0].PendingId.Should().Be(pending.PendingId, "终态事件必须关联同一 Pending 行");
            terminal[0].Status.Should().Be(UdsResponseStatus.Timeout, "取消终态以传输失败（Timeout）呈现");
            stack.Dispose();
        }

        [Fact]
        public async Task RequestSecurityAccess_ShortNonZeroSeed_ReturnsFailure_AndLocksSecurity()
        {
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // 0x27 01 种子响应：SF [0x03, 0x67, 0x01, 0x01]——1 字节非零种子 {0x01}
            // （AVATR 算法 BytesToUInt 要求 ≥4 字节 → ArgumentException → 管理边界转 Fail）
            var responseQueue = new Queue<byte[]>();
            responseQueue.Enqueue(new byte[] { 0x03, 0x67, 0x01, 0x01 });
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => responseQueue.Dequeue());

            var result = await stack.AsyncRequestSecurityAccess(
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
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            var responseQueue = new Queue<byte[]>();
            responseQueue.Enqueue(new byte[] { 0x05, 0x67, 0x03, 0x12, 0x34, 0x56 }); // level 3 与请求不符
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => responseQueue.Dequeue());

            var result = await stack.AsyncRequestSecurityAccess(
                SecurityAccessLevelType.RequestSeedLevel1, OemType.AVATR);

            result.Success.Should().BeFalse("level 不匹配必须视为响应异常");
            // 正响应回显统一由基类校验：0x27 回显安全等级，不匹配时给出期望/实际字节
            result.ValidationError.Should().Contain("回显不一致")
                .And.Contain("期望 01，实际 03");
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
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // 捕获总线上的全部发送帧；RequestSeed 与恢复 0x10 均会触发 AsyncSend
            var sentFrames = new List<byte[]>();
            _adapterMock.Setup(a => a.AsyncSend(It.IsAny<uint>(), It.IsAny<byte[]>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Callback<uint, byte[], bool, bool, bool, CancellationToken>((_, data, _, _, _, _) => sentFrames.Add(data))
                .Returns(Task.CompletedTask);
            // RequestSeed 无响应（P2 超时）——AsyncReceive 直接抛 TimeoutException
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException("响应超时 (50ms)"));

            var result = await stack.AsyncRequestSecurityAccess(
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
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // 0x11 0x01 正响应：SF [0x02, 0x51, 0x01]
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new byte[] { 0x02, 0x51, 0x01 });

            var eventFiredAt = DateTime.MinValue;
            stack.DiagnosticEvent += (_, _) => { eventFiredAt = DateTime.Now; };

            var start = DateTime.Now;
            var result = await stack.AsyncExecute(0x11, subFunction: 0x01)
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
            // P2-18：排队阶段取消（AsyncAcquire 抛 OCE）与传输阶段取消语义统一——
            // 返回失败结果而非裸抛 OCE
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // 第一个请求持锁挂起（等待响应）
            var responseGate = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Returns(responseGate.Task);
            var first = stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 });
            await Task.Delay(100);

            // 第二个请求排队等待执行权 → 取消 → 必须返回失败结果（不抛 OCE）
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
            var second = await stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 }, ct: cts.Token)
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
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // 计数每次 0x3E 发送（tick）
            int tickCount = 0;
            _adapterMock.Setup(a => a.AsyncSend(It.IsAny<uint>(), It.IsAny<byte[]>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask)
                .Callback(() => Interlocked.Increment(ref tickCount));

            await stack.AsyncStartTesterPresent(TimeSpan.FromMilliseconds(20));
            await Task.Delay(200);
            tickCount.Should().BeGreaterThan(0, "循环应在运行并发送 0x3E");

            // Stop 返回时循环必须已退出——计数不再增长
            await stack.AsyncStopTesterPresent();
            int afterStop = tickCount;
            await Task.Delay(200);
            tickCount.Should().Be(afterStop, "Stop 等待循环退出后，不应再有 tick 发送");
            stack.Dispose();
        }

        [Fact]
        public async Task TesterPresent_Start_SendsFirstFrameImmediately()
        {
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            int tickCount = 0;
            _adapterMock.Setup(a => a.AsyncSend(It.IsAny<uint>(), It.IsAny<byte[]>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask)
                .Callback(() => Interlocked.Increment(ref tickCount));

            // 周期 5s：若仍沿用 PeriodicTimer「首拍在间隔之后」语义，200ms 内不应有任何帧
            await stack.AsyncStartTesterPresent(TimeSpan.FromSeconds(5));
            await Task.Delay(200);

            tickCount.Should().BeGreaterOrEqualTo(1, "启动后应立即发送首帧 0x3E 80，不等待一个周期");
            await stack.AsyncStopTesterPresent();
            stack.Dispose();
        }

        [Fact]
        public async Task TesterPresent_RapidStartStop_NoResidualLoop()
        {
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            int tickCount = 0;
            _adapterMock.Setup(a => a.AsyncSend(It.IsAny<uint>(), It.IsAny<byte[]>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask)
                .Callback(() => Interlocked.Increment(ref tickCount));

            // Start→Start→Stop 快速切换：Start 幂等停旧 + Stop 等待退出，不得残留双循环
            await stack.AsyncStartTesterPresent(TimeSpan.FromMilliseconds(20));
            await stack.AsyncStartTesterPresent(TimeSpan.FromMilliseconds(20));
            await Task.Delay(100);
            await stack.AsyncStopTesterPresent();

            // Stop 返回瞬间可能仍有一个已派发的 AsyncSend 回调在并发执行（并行用例抢占 CPU 时更明显），
            // 先等待计数稳定，再断言此后不再增长
            int afterStop = Volatile.Read(ref tickCount);
            var stabilizeDeadline = DateTime.UtcNow.AddSeconds(1);
            while (DateTime.UtcNow < stabilizeDeadline)
            {
                await Task.Delay(50);
                int current = Volatile.Read(ref tickCount);
                if (current == afterStop) break;
                afterStop = current;
            }

            await Task.Delay(200);
            Volatile.Read(ref tickCount).Should().Be(afterStop, "快速启停后不得有残留循环继续发送");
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
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            int tickCount = 0;
            _adapterMock.Setup(a => a.AsyncSend(It.IsAny<uint>(), It.IsAny<byte[]>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask)
                .Callback(() => Interlocked.Increment(ref tickCount));

            await stack.AsyncStartTesterPresent(TimeSpan.FromMilliseconds(20));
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
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            using var cts = new CancellationTokenSource();
            await stack.AsyncStartTesterPresent(TimeSpan.FromMilliseconds(20), cts.Token);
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
        public async Task AsyncExecute_SchemaValidationFailure_ReturnsValidationError_WithoutSending()
        {
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // 0x14 需要扩展会话：先注入 0x10 03 正响应切换到扩展会话
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new byte[] { 0x06, 0x50, 0x03, 0x00, 0x32, 0x01, 0xF4 });
            (await stack.AsyncExecute(0x10, subFunction: 0x03)).Success.Should().BeTrue();

            _adapterMock.Invocations.Clear();

            // 缺少 3 字节 DTC 组：必须在传输前被 schema 校验拒绝
            var result = await stack.AsyncExecute(0x14);

            result.Success.Should().BeFalse();
            result.ValidationError.Should().Contain("3 字节 DTC 组");
            _adapterMock.Verify(a => a.AsyncSend(It.IsAny<uint>(), It.IsAny<byte[]>(),
                It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);

            stack.Dispose();
        }

        [Fact]
        public async Task ExecuteAsync_CancellationDuringTransport_ReturnsCancelledResult_WithoutStackError()
        {
            // 批量执行点停止：在途请求在传输等待中被 ct 取消——
            // 预期控制流：返回结果对象（TransportError 含"取消"），不触发 StackError 事件
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            int stackErrorCount = 0;
            stack.StackError += (_, _) => stackErrorCount++;

            using var cts = new CancellationTokenSource();

            // AsyncReceive 挂起（模拟等待 ECU 响应中），收到取消时抛 OperationCanceledException
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Returns<uint, int, CancellationToken>((_, _, token) => Task.FromException<byte[]>(
                    new OperationCanceledException(token)));

            // 用户点击停止：令牌取消后才发起请求，传输等待中被中断
            cts.Cancel();
            var result = await stack.AsyncExecute(0x2F, subFunction: 0x03,
                dataIdentifier: new byte[] { 0x1C, 0x25 }, ct: cts.Token);

            result.Should().NotBeNull();
            result.Success.Should().BeFalse();
            result.Sid.Should().Be(0x2F);
            result.TransportError.Should().Contain("取消");
            stackErrorCount.Should().Be(0, "用户主动取消是预期控制流，不得触发 StackError（错误面板误报根因）");
            stack.Dispose();
        }

        [Fact]
        public async Task ExecuteAsync_ResetP3WaitCancelled_KeepsSinglePositiveTerminalRow()
        {
            // 回归：0x11 正响应已发布并补全行后，P3 复位等待被取消——
            // 取消只能终止等待，不得再补发"请求执行被取消"造成同一请求两条矛盾终态行
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // 0x11 03 软复位正响应：SF [0x02, 0x51, 0x03]
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new byte[] { 0x02, 0x51, 0x03 });

            var entries = new List<UdsLogEntry>();
            stack.DiagnosticEvent += (_, e) => entries.Add(e);

            // P3 软复位等待 500ms，150ms 时取消
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
            var result = await stack.AsyncExecute(0x11, subFunction: 0x03, ct: cts.Token)
                .WaitAsync(TimeSpan.FromSeconds(10));

            result.Success.Should().BeTrue("P3 等待取消不影响已收到的正响应结果");
            var terminal = entries.Where(e => e.Status != UdsResponseStatus.Pending).ToList();
            terminal.Should().HaveCount(1, "复位等待取消不得追加第二条终态行");
            terminal[0].Status.Should().Be(UdsResponseStatus.Positive);
            stack.Dispose();
        }

        [Fact]
        public async Task OnDiagnosticEvent_DirectionDlc_MeasuredFromFrameLogs()
        {
            // DLC 实测回归：请求/响应 DLC 取自帧日志中实际收发帧的长度求和，
            // 而非按净荷长度推测（CAN FD 推测会漏掉物理层填充到 8 字节的规则）
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            // 经典 CAN SF 响应：04 62 F1 90 01（PCI=04 声明 4B 净荷）
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new byte[] { 0x04, 0x62, 0xF1, 0x90, 0x01 });

            UdsLogEntry? entry = null;
            stack.DiagnosticEvent += (_, e) => entry = e;

            var result = await stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 });
            result.Success.Should().BeTrue();

            entry.Should().NotBeNull("成功请求应发布 DiagnosticEvent");
            // 请求 SF 帧实测 4B（03 22 F1 90）；响应 SF 帧实测 5B（04 62 F1 90 01）
            entry!.Direction.Should().Be("7E0(dlc=4)→7E8(dlc=5)");
            // 请求列含 SF PCI 长度声明（02/03 恢复长度信息）
            entry.RequestData.Should().Be("03 22 F1 90");
            // 响应列帧级视图：单帧响应无流控帧，为 RX 帧原始字节（含 SF PCI 04）
            entry.ResponseData.Should().Be("04 62 F1 90 01");
            entry.ResponseDataLength.Should().Be(5);
            stack.Dispose();
        }

        [Fact]
        public async Task OnDiagnosticEvent_ResponseColumn_IncludesTxFlowControlInChronologicalOrder()
        {
            // 多帧响应：ECU 发 FF → 测试端发流控帧（TX 30 xx）→ ECU 发 CF。
            // 响应列须按真实时间顺序串联 RX 帧与 TX 流控帧，与标准总线数据流逐帧一致。
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            var received = new Queue<byte[]>();
            // FF：总长 10B，首帧携带 6B 净荷（62 F1 90 01 02 03，0x22 正响应）
            received.Enqueue(new byte[] { 0x10, 0x0A, 0x62, 0xF1, 0x90, 0x01, 0x02, 0x03 });
            // CF：补足剩余 4B（04 05 06 07）
            received.Enqueue(new byte[] { 0x21, 0x04, 0x05, 0x06, 0x07, 0x00, 0x00, 0x00 });
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => received.Dequeue());

            var sentFrames = new List<byte[]>();
            _adapterMock.Setup(a => a.AsyncSend(It.IsAny<uint>(), It.IsAny<byte[]>(),
                    It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Callback<uint, byte[], bool, bool, bool, CancellationToken>(
                    (_, data, _, _, _, _) => sentFrames.Add(data))
                .Returns(Task.CompletedTask);

            var entries = new List<UdsLogEntry>();
            stack.DiagnosticEvent += (_, e) => entries.Add(e);

            var result = await stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 });
            result.Success.Should().BeTrue();

            entries.Should().HaveCount(2);
            var entry = entries[1];

            // 请求 SF 4B；响应 DLC 仅计 ECU 接收帧（FF 8B + CF 8B = 16B），不含 TX 流控
            entry.Direction.Should().Be("7E0(dlc=4)→7E8(dlc=16)");
            // 响应列 = FF(8B) + 流控 30 00 0A(8B) + CF(8B)，共 24B
            entry.ResponseData.Should().Be(
                "10 0A 62 F1 90 01 02 03 30 00 0A 00 00 00 00 00 21 04 05 06 07 00 00 00",
                "响应列须按 FF → TX 流控(30 xx) → CF 的真实顺序串联");
            entry.ResponseDataLength.Should().Be(24, "响应长度按显示帧字节计数（含流控帧）");
            entry.ResponsePayload.Should().Be("62 F1 90 01 02 03 04 05 06 07",
                "净荷字段保留重组后的 UDS 字节（不含 PCI/填充/流控）");
            entry.ResponseDataLines.Should().Be(
                "7E8 08 10 0A 62 F1 90 01 02 03\n" +
                "7E0 08 30 00 0A 00 00 00 00 00\n" +
                "7E8 08 21 04 05 06 07 00 00 00",
                "响应列逐帧展示：首帧/流控帧/连续帧均自带 CAN ID 与帧长");
            entry.ResponseFrameRows.Should().HaveCount(3);
            entry.ResponseFrameRows[0].IsTx.Should().BeFalse("接收首帧按响应状态色显示");
            entry.ResponseFrameRows[1].IsTx.Should().BeTrue("TX 流控帧按请求侧颜色显示（与 19 0A 请求单帧同色）");
            entry.ResponseFrameRows[2].IsTx.Should().BeFalse("接收连续帧按响应状态色显示");
            sentFrames.Should().Contain(f => f.Length == 8 && f[0] == 0x30,
                "接收多帧响应时测试端须发送流控帧（30）");
            stack.Dispose();
        }

        // ═══════════════════════════════════════════════════════════
        //  0x78 优化：等待窗口接入配置（策略2）+ ECU 广播 P2*（策略1）
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task ExecuteAsync_SessionControlPositive_AdvertisedP2StarOverridesWaitWindow()
        {
            // 策略1：0x50 正响应广播 P2ServerMax=0x0032(50ms)、P2*ServerMax=0x000A(10×10ms=100ms)
            // → 后续 0x78 等待窗口 = 广播 P2*(100ms)，覆盖连接配置默认 5000ms
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            var responseQueue = new Queue<byte[]>();
            // SF（PCI=06，6B 净荷）: 50 03 00 32 00 0A（P2=50ms，P2*=100ms）
            responseQueue.Enqueue(new byte[] { 0x06, 0x50, 0x03, 0x00, 0x32, 0x00, 0x0A });
            responseQueue.Enqueue(new byte[] { 0x03, 0x7F, 0x22, 0x78 }); // 0x22 首个响应：0x78
            var receiveTimeouts = new List<int>();
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Callback<uint, int, CancellationToken>((_, timeoutMs, _) => receiveTimeouts.Add(timeoutMs))
                .Returns((uint _, int _, CancellationToken _) =>
                    responseQueue.Count > 0
                        ? Task.FromResult(responseQueue.Dequeue())
                        : throw new TimeoutException("响应超时 (mock)"));

            (await stack.AsyncExecute(0x10, subFunction: (byte)SessionType.Extended)
                .WaitAsync(TimeSpan.FromSeconds(5))).Success.Should().BeTrue();

            var result = await stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 })
                .WaitAsync(TimeSpan.FromSeconds(10));

            result.Success.Should().BeFalse();
            // 跳过 0x10 首次与 0x22 首次等待：0x78 后所有等待窗口均为广播 P2*=100ms
            //（沉默窗口由传输层内部重试 3 次尝试，仍以 100ms 窗口计）——证明采用 ECU 广播值而非默认 5000ms
            receiveTimeouts.Skip(2).Should().HaveCount(3, "1 个 0x78 后窗口 + 传输层 2 次内部重试");
            receiveTimeouts.Skip(2).Should().OnlyContain(t => t == 100,
                "0x50 广播的 P2*ServerMax=100ms 已覆盖默认 5000ms 等待窗口");
            stack.Dispose();
        }

        [Fact]
        public async Task ExecuteAsync_AdvertisedP2_AppliesToEcuResetAndTesterPresentFirstWindow()
        {
            // ISO 14229-2：0x50 广播 P2ServerMax=100ms → P2_client=100+50=150ms；
            // 0x11 / 0x3E 的首个响应窗口必须使用 P2_client，而不是 P2* 或专用超时。
            var stack = CreateStack();
            (await stack.AsyncOpen(0, new UdsConnectionConfig
            {
                RequestCanId = "0x7E0",
                ResponseCanId = "0x7E8",
                FunctionCanId = "0x7DF",
                P2TimeoutMs = 50,
                P2ClientMarginMs = 50,
                P2StarTimeoutMs = 5000
            })).Should().BeTrue();

            var responseQueue = new Queue<byte[]>();
            responseQueue.Enqueue(new byte[] { 0x06, 0x50, 0x03, 0x00, 0x64, 0x01, 0xF4 }); // P2=100ms, P2*=5000ms
            responseQueue.Enqueue(new byte[] { 0x03, 0x7F, 0x11, 0x22 });                     // 0x11 否定响应
            responseQueue.Enqueue(new byte[] { 0x02, 0x7E, 0x00 });                           // 0x3E 正响应
            var receiveTimeouts = new List<int>();
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Callback<uint, int, CancellationToken>((_, timeoutMs, _) => receiveTimeouts.Add(timeoutMs))
                .Returns((uint _, int _, CancellationToken _) =>
                    responseQueue.Count > 0
                        ? Task.FromResult(responseQueue.Dequeue())
                        : throw new TimeoutException("响应超时 (mock)"));

            (await stack.AsyncExecute(0x10, subFunction: (byte)SessionType.Extended)).Success.Should().BeTrue();

            var resetResult = await stack.AsyncExecute(0x11, subFunction: 0x01);
            resetResult.NrcCode.Should().Be(0x22, "0x11 应真实到达传输层并收到否定响应");

            var testerPresentResult = await stack.AsyncExecute(0x3E, subFunction: 0x00);
            testerPresentResult.Success.Should().BeTrue();

            receiveTimeouts.Should().Equal(new[] { 50, 150, 150 },
                "0x10 首次使用配置 P2=50ms；0x50 广播后 0x11/0x3E 首次均使用 P2_client=150ms");
            stack.Dispose();
        }

        [Fact]
        public async Task ExecuteAsync_SessionControlPositiveWithoutTiming_KeepsConfiguredWindow()
        {
            // 反向用例：截断的 0x50 响应（无时序参数字节）不得更新策略，
            // 保持连接配置的 0x78 等待窗口（P2StarTimeoutMs=150ms）
            var stack = CreateStack();
            (await stack.AsyncOpen(0, new UdsConnectionConfig
            {
                RequestCanId = "0x7E0",
                ResponseCanId = "0x7E8",
                FunctionCanId = "0x7DF",
                P2StarTimeoutMs = 150
            })).Should().BeTrue();

            var responseQueue = new Queue<byte[]>();
            responseQueue.Enqueue(new byte[] { 0x02, 0x50, 0x03 }); // 仅 SID+会话类型，无 P2/P2* 字节
            responseQueue.Enqueue(new byte[] { 0x03, 0x7F, 0x22, 0x78 });
            var receiveTimeouts = new List<int>();
            _adapterMock.Setup(a => a.AsyncReceive(It.IsAny<uint>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Callback<uint, int, CancellationToken>((_, timeoutMs, _) => receiveTimeouts.Add(timeoutMs))
                .Returns((uint _, int _, CancellationToken _) =>
                    responseQueue.Count > 0
                        ? Task.FromResult(responseQueue.Dequeue())
                        : throw new TimeoutException("响应超时 (mock)"));

            (await stack.AsyncExecute(0x10, subFunction: (byte)SessionType.Extended)
                .WaitAsync(TimeSpan.FromSeconds(5))).Success.Should().BeTrue();

            var result = await stack.AsyncExecute(0x22, dataIdentifier: new byte[] { 0xF1, 0x90 })
                .WaitAsync(TimeSpan.FromSeconds(10));

            result.Success.Should().BeFalse();
            receiveTimeouts.Skip(2).Should().HaveCount(3, "1 个 0x78 后窗口 + 传输层 2 次内部重试");
            receiveTimeouts.Skip(2).Should().OnlyContain(t => t == 150,
                "截断响应未携带时序参数，0x78 等待窗口保持配置 P2StarTimeoutMs=150ms");
            stack.Dispose();
        }

        // ═══════════════════════════════════════════════════════════
        //  适配器错误路由：传输层发送失败不发布 StackError
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task AdapterError_DiagnosticError_DoesNotRaiseStackError()
        {
            // 回归：适配器发送失败（DiagnosticError）只记文件日志，不发布 StackError——
            // 诊断日志行由 AsyncExecute 的 DiagnosticEvent 统一产出，
            // 否则呈现层会按"当前选中服务"追加一条无请求数据的空错误行。
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            int stackErrorCount = 0;
            stack.StackError += (_, _) => stackErrorCount++;

            _adapterMock.Raise(a => a.ErrorOccurred += null,
                "UDS 发送失败：模拟队列淘汰", new InvalidOperationException("模拟发送失败"),
                UdsErrorKind.DiagnosticError);

            stackErrorCount.Should().Be(0, "传输层发送失败不得发布 StackError");
            stack.Dispose();
        }

        [Fact]
        public async Task AdapterError_ChannelError_StillRaisesStackError()
        {
            // 通道生命周期错误仍须传递到上层（呈现层据 Kind 仅记文件日志）
            var stack = CreateStack();
            (await stack.AsyncOpen(0, 0x7E0, 0x7E8)).Should().BeTrue();

            UdsStackError? raised = null;
            stack.StackError += (_, e) => raised = e;

            _adapterMock.Raise(a => a.ErrorOccurred += null,
                "CAN 通道断开: Ch=0", new InvalidOperationException("模拟通道异常"),
                UdsErrorKind.ChannelError);

            raised.Should().NotBeNull("通道错误必须发布 StackError");
            raised!.Kind.Should().Be(UdsErrorKind.ChannelError);
            stack.Dispose();
        }
    }
}
