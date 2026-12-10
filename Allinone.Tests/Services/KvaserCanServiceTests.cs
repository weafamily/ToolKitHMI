using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Allinone.Services;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Hardware;
using Allinone.Services.Can.Manager;
using Allinone.Tests.TestInfrastructure;
using Kvaser.CanLib;
using Xunit;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// KvaserCanService 断开清理测试（P1-17）。
    /// 原生 static API 无法 mock，通过反射注入 ChannelRuntime 绕过真实连接，
    /// 验证清理例程的行为契约：预取消 ct 不得跳过 canClose/Cts.Dispose（句柄泄漏根因）。
    /// </summary>
    public class KvaserCanServiceTests
    {
        private readonly Mock<ILogService> _logMock = new(MockBehavior.Loose);

        /// <summary>创建服务并通过反射向 _channels 注入一个通道运行时（绕过原生连接）。</summary>
        private (KvaserCanService service, CancellationTokenSource rtCts, Type rtType, object rt)
            CreateServiceWithInjectedChannel()
        {
            var service = new KvaserCanService(_logMock.Object);

            var channelsField = typeof(KvaserCanService).GetField("_channels",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            // 非泛型 IDictionary 访问（Dictionary<int, ChannelRuntime> 无法强转 Dictionary<int, object>）
            var channels = (System.Collections.IDictionary)channelsField.GetValue(service)!;

            var rtType = typeof(KvaserCanService).GetNestedType("ChannelRuntime", BindingFlags.NonPublic)!;
            var rt = Activator.CreateInstance(rtType)!;
            rtType.GetProperty("Handle")!.SetValue(rt, 12345);
            var rtCts = new CancellationTokenSource();
            rtType.GetProperty("Cts")!.SetValue(rt, rtCts);
            channels[0] = rt;
            Func<int, Canlib.canStatus> ok = _ => Canlib.canStatus.canOK;
            typeof(KvaserCanService).GetField("_busOff", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(service, ok);
            typeof(KvaserCanService).GetField("_closeHandle", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(service, ok);

            return (service, rtCts, rtType, rt);
        }

        [Fact]
        public async Task BlockedReadThenBlockedClose_DoNotReleaseRuntimeAtCallerTimeout()
        {
            var (service, cts, _, _) = CreateServiceWithInjectedChannel();
            using var owned = service;
            using var readGate = new ManualResetEventSlim();
            using var closeGate = new ManualResetEventSlim();
            var readEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var closeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int closes = 0;
            Canlib.canStatus Read(int handle, byte[] buffer, out int id, out int dlc, out int flags, out long time)
            {
                id = dlc = flags = 0;
                time = 0;
                readEntered.TrySetResult();
                if (!readGate.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException();
                return Canlib.canStatus.canERR_NOMSG;
            }
            Func<int, Canlib.canStatus> close = _ =>
            {
                Interlocked.Increment(ref closes);
                closeEntered.TrySetResult();
                return closeGate.Wait(TimeSpan.FromSeconds(8)) ? Canlib.canStatus.canOK : Canlib.canStatus.canERR_TIMEOUT;
            };
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
            var reader = typeof(KvaserCanService).GetField("_frameReader", fields)!;
            var method = ((ReadDelegate)Read);
            reader.SetValue(service, method.Method.CreateDelegate(reader.FieldType, method.Target));
            typeof(KvaserCanService).GetField("_closeHandle", fields)!.SetValue(service, close);
            var factory = new Mock<ICanServiceFactory>();
            factory.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(service);
            using var manager = new CanServiceManager(factory.Object);
            try
            {
                await service.AsyncStartReceive(0);
                await readEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                var reading = await manager.AsyncCloseChannel(0, TimeSpan.FromMilliseconds(150))
                    .WaitAsync(TimeSpan.FromSeconds(3));
                reading.Stage.Should().Be(CanCloseStage.DrainingNativeCalls);
                reading.Generation.Should().BePositive();
                reading.Hardware.Should().Be(CanHardwareType.KVASER);
                manager.GetCloseStatus(0)!.Elapsed.Should().BeGreaterThanOrEqualTo(reading.Elapsed);
                closes.Should().Be(0, "读取仍占用句柄");
                readGate.Set();
                await closeEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                var closing = await manager.AsyncCloseChannel(0, TimeSpan.Zero);
                closing.Stage.Should().Be(CanCloseStage.ClosingHandle);
                closing.Generation.Should().Be(reading.Generation);
                closes.Should().Be(1);
                service.GetConnectedChannels().Should().Equal(0);
                cts.Token.IsCancellationRequested.Should().BeTrue();
                closeGate.Set();
                (await manager.AsyncCloseChannel(0, TimeSpan.FromSeconds(3))).Stage.Should().Be(CanCloseStage.Closed);
                closes.Should().Be(1);
                service.GetConnectedChannels().Should().BeEmpty();
            }
            finally { readGate.Set(); closeGate.Set(); }
        }

        [Fact]
        public async Task BlockedCanClose_SerializesOtherChannelNativeClose()
        {
            var (service, _, rtType, _) = CreateServiceWithInjectedChannel();
            using var owned = service;
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
            var channels = (System.Collections.IDictionary)typeof(KvaserCanService)
                .GetField("_channels", fields)!.GetValue(service)!;
            var other = Activator.CreateInstance(rtType)!;
            rtType.GetProperty("Handle")!.SetValue(other, 6789);
            rtType.GetProperty("Cts")!.SetValue(other, new CancellationTokenSource());
            channels[1] = other;
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var closed = new System.Collections.Concurrent.ConcurrentQueue<int>();
            Func<int, Canlib.canStatus> close = handle =>
            {
                if (handle == 12345)
                {
                    entered.SetResult();
                    if (!release.Wait(TimeSpan.FromSeconds(10))) return Canlib.canStatus.canERR_TIMEOUT;
                }
                closed.Enqueue(handle);
                return Canlib.canStatus.canOK;
            };
            typeof(KvaserCanService).GetField("_closeHandle", fields)!.SetValue(service, close);
            var factory = new Mock<ICanServiceFactory>();
            factory.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(service);
            using var manager = new CanServiceManager(factory.Object);
            var first = manager.AsyncDisconnectChannel(0);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                // 全局原生串行锁：Ch0 的原生关闭未返回时，Ch1 不得进入原生层（同句柄/同库互斥）。
                (await manager.AsyncCloseChannel(1, TimeSpan.FromSeconds(3))).Stage
                    .Should().NotBe(CanCloseStage.Closed);
                closed.Should().BeEmpty();
                manager.GetCloseStatus(0)!.Stage.Should().Be(CanCloseStage.ClosingHandle);
            }
            finally { release.Set(); await first.WaitAsync(TimeSpan.FromSeconds(3)); }

            // 锁释放后，重试可加入并完成 Ch1 的原生关闭。
            (await manager.AsyncCloseChannel(1, TimeSpan.FromSeconds(5))).Stage.Should().Be(CanCloseStage.Closed);
            closed.Should().BeEquivalentTo(new[] { 6789, 12345 });
        }

        [Fact]
        public async Task CloseStuck_DisconnectReportsUnconfirmed_ThenRetryJoinsSingleClose()
        {
            var (service, _, _, _) = CreateServiceWithInjectedChannel();
            using var owned = service;
            using var closeGate = new ManualResetEventSlim();
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
            var timeoutField = typeof(KvaserCanService).GetField("_receiveExitTimeout", fields)!;
            timeoutField.SetValue(service, TimeSpan.FromMilliseconds(50));

            int closes = 0;
            typeof(KvaserCanService).GetField("_closeHandle", fields)!
                .SetValue(service, (Func<int, Canlib.canStatus>)(_ =>
                {
                    Interlocked.Increment(ref closes);
                    return closeGate.Wait(TimeSpan.FromSeconds(8))
                        ? Canlib.canStatus.canOK
                        : Canlib.canStatus.canERR_TIMEOUT;
                }));

            try
            {
                // 关闭卡住：调用方在有限时间内得到“关闭未确认”，而不是永久挂起。
                var failure = await Assert.ThrowsAsync<CanServiceException>(() => service.AsyncDisconnect(0));
                failure.Message.Should().Contain("关闭未确认");
                service.GetConnectedChannels().Should().Equal(0);
                closes.Should().Be(1, "关闭事务已提交但尚未完成");

                // 恢复后重试应加入同一次关闭事务，而不是再次 canClose。
                timeoutField.SetValue(service, TimeSpan.FromSeconds(2));
                var retry = service.AsyncDisconnect(0);
                closeGate.Set();
                await retry;
                service.GetConnectedChannels().Should().BeEmpty();
                closes.Should().Be(1);
            }
            finally { closeGate.Set(); }
        }

        private delegate Canlib.canStatus ReadDelegate(int handle, byte[] buffer, out int id, out int dlc,
            out int flags, out long time);

        [Fact]
        public async Task OpenRollbackFailure_PreservesPrimaryAndCleanupErrorsAndHandle()
        {
            var (service, _, _, _) = CreateServiceWithInjectedChannel();
            using var owned = service;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var close = typeof(KvaserCanService).GetField("_closeHandle", flags)!;
            var handles = new List<int>();
            close.SetValue(service, (Func<int, Canlib.canStatus>)(h =>
            {
                handles.Add(h);
                return handles.Count == 1 ? Canlib.canStatus.canERR_DRIVER : Canlib.canStatus.canOK;
            }));
            var primary = new CanServiceException("SetBusParams failed", -1, "Kvaser", CanErrorDomain.Kvaser);
            var rollback = typeof(KvaserCanService).GetMethod("RollbackOpenChannel", flags)!;
            var error = Assert.IsType<CanServiceException>(Assert.Throws<TargetInvocationException>(
                () => rollback.Invoke(service, [1, 4321, primary])).InnerException);
            error.ErrorCode.Should().Be(-1);
            var causes = Assert.IsType<AggregateException>(error.InnerException).InnerExceptions;
            causes[0].Should().BeSameAs(primary);
            Assert.IsType<CanServiceException>(causes[1]).ErrorCode.Should().Be((int)Canlib.canStatus.canERR_DRIVER);
            service.GetConnectedChannels().Should().Contain(1);
            await service.AsyncDisconnect(1);
            handles.Should().Equal(4321, 4321);
            service.GetConnectedChannels().Should().NotContain(1);
        }

        [Fact]
        public async Task CloseNotConfirmed_RetainsOriginalHandleUntilRetry()
        {
            var (service, cts, _, _) = CreateServiceWithInjectedChannel();
            using (service)
            {
                var handles = new List<int>();
                Func<int, Canlib.canStatus> close = h =>
                {
                    handles.Add(h);
                    return handles.Count == 1 ? Canlib.canStatus.canERR_DRIVER : Canlib.canStatus.canERR_INVHANDLE;
                };
                typeof(KvaserCanService).GetField("_closeHandle", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(service, close);
                var failure = await Assert.ThrowsAsync<CanServiceException>(() => service.AsyncDisconnect(0));
                failure.ErrorCode.Should().Be((int)Canlib.canStatus.canERR_DRIVER);
                service.GetConnectedChannels().Should().Equal(0);
                cts.Token.IsCancellationRequested.Should().BeTrue();
                await service.AsyncDisconnect(0);
                handles.Should().Equal(12345, 12345);
                service.GetConnectedChannels().Should().BeEmpty();
            }
        }

        [Theory]
        [InlineData(9, 12)]
        [InlineData(10, 12)]
        [InlineData(11, 12)]
        [InlineData(12, 12)]
        [InlineData(13, 16)]
        [InlineData(16, 16)]
        [InlineData(20, 20)]
        [InlineData(24, 24)]
        [InlineData(32, 32)]
        [InlineData(48, 48)]
        [InlineData(64, 64)]
        public async Task TransmitFd_NonCanonicalLength_PaddedToCanonicalDlc(int dataLength, int expectedDlc)
        {
            var (service, _, _, _) = CreateServiceWithInjectedChannel();
            using var owned = service;

            byte[]? capturedPayload = null;
            int capturedDlc = -1;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            // CANlib canWrite 对 CAN FD 只接受 0~8/12/16/20/24/32/48/64；
            // 非规范长度必须在驱动边界向上取整并零填充。
            Func<int, int, byte[], int, int, Canlib.canStatus> write = (_, _, data, dlc, _) =>
            {
                capturedPayload = data;
                capturedDlc = dlc;
                return Canlib.canStatus.canOK;
            };
            typeof(KvaserCanService).GetField("_writeFrame", flags)!.SetValue(service, write);

            var data = new byte[dataLength];
            for (int i = 0; i < dataLength; i++) data[i] = (byte)(i + 1);
            var message = new CanMessage(0, 0, 0x123, data, CanDirectionType.Tx,
                CanFrameFormat.CANFD, isCanFd: true);

            var transmit = typeof(KvaserCanService).GetMethod("AsyncOnTransmit", flags,
                [typeof(int), typeof(CanMessage), typeof(CanSendOptions), typeof(CancellationToken)])!;
            var result = await (Task<TransmitResult>)transmit.Invoke(
                service, [0, message, CanSendOptions.Default, CancellationToken.None])!;

            result.Success.Should().BeTrue();
            capturedDlc.Should().Be(expectedDlc);
            capturedPayload!.Length.Should().Be(expectedDlc);
            capturedPayload.Take(dataLength).Should().Equal(data, "原始数据必须保留");
            for (int i = dataLength; i < expectedDlc; i++)
                capturedPayload[i].Should().Be(0, "尾部必须零填充");
        }

        [Fact]
        public async Task TransmitClassic_DoesNotPadOrAlterDlc()
        {
            var (service, _, _, _) = CreateServiceWithInjectedChannel();
            using var owned = service;

            byte[]? capturedPayload = null;
            int capturedDlc = -1;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            Func<int, int, byte[], int, int, Canlib.canStatus> write = (_, _, data, dlc, _) =>
            {
                capturedPayload = data;
                capturedDlc = dlc;
                return Canlib.canStatus.canOK;
            };
            typeof(KvaserCanService).GetField("_writeFrame", flags)!.SetValue(service, write);

            var message = new CanMessage(0, 0, 0x123, new byte[] { 1, 2, 3, 4, 5 }, CanDirectionType.Tx);
            var transmit = typeof(KvaserCanService).GetMethod("AsyncOnTransmit", flags,
                [typeof(int), typeof(CanMessage), typeof(CanSendOptions), typeof(CancellationToken)])!;
            var result = await (Task<TransmitResult>)transmit.Invoke(
                service, [0, message, CanSendOptions.Default, CancellationToken.None])!;

            result.Success.Should().BeTrue();
            capturedDlc.Should().Be(5, "经典 CAN 不填充");
            capturedPayload.Should().Equal(1, 2, 3, 4, 5);
        }

        [Fact]
        public async Task TransmitWaitAck_ReturnsBusAck_WhenMatchingTxAckEchoArrives()
        {
            var (service, _, rtType, rt) = CreateServiceWithInjectedChannel();
            using var owned = service;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            rtType.GetProperty("TxAckEnabled", flags)!.SetValue(rt, true);

            typeof(KvaserCanService).GetField("_writeFrame", flags)!.SetValue(service,
                (Func<int, int, byte[], int, int, Canlib.canStatus>)((_, _, _, _, _) => Canlib.canStatus.canOK));

            var message = new CanMessage(0, 0, 0x123, new byte[] { 1, 2, 3 }, CanDirectionType.Tx);
            var transmit = typeof(KvaserCanService).GetMethod("AsyncOnTransmit", flags,
                [typeof(int), typeof(CanMessage), typeof(CanSendOptions), typeof(CancellationToken)])!;
            var task = (Task<TransmitResult>)transmit.Invoke(
                service, [0, message, CanSendOptions.RequireAck(1000), CancellationToken.None])!;

            await Task.Delay(50);
            task.IsCompleted.Should().BeFalse("TXACK 未回送前不得提前确认");

            rtType.GetMethod("CompletePendingAck", flags)!
                .Invoke(rt, [0x123u, false, new byte[] { 1, 2, 3 }, 3]);

            var result = await task.WaitAsync(TimeSpan.FromSeconds(3));
            result.Success.Should().BeTrue();
            result.Delivery.Should().Be(CanTxDelivery.BusAck);
        }

        [Fact]
        public async Task TransmitWaitAck_TimesOut_WhenNoTxAckEcho()
        {
            var (service, _, rtType, rt) = CreateServiceWithInjectedChannel();
            using var owned = service;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            rtType.GetProperty("TxAckEnabled", flags)!.SetValue(rt, true);
            typeof(KvaserCanService).GetField("_writeFrame", flags)!.SetValue(service,
                (Func<int, int, byte[], int, int, Canlib.canStatus>)((_, _, _, _, _) => Canlib.canStatus.canOK));

            var message = new CanMessage(0, 0, 0x124, new byte[] { 1 }, CanDirectionType.Tx);
            var transmit = typeof(KvaserCanService).GetMethod("AsyncOnTransmit", flags,
                [typeof(int), typeof(CanMessage), typeof(CanSendOptions), typeof(CancellationToken)])!;
            var result = await ((Task<TransmitResult>)transmit.Invoke(
                service, [0, message, CanSendOptions.RequireAck(50), CancellationToken.None])!)
                .WaitAsync(TimeSpan.FromSeconds(3));

            result.Success.Should().BeFalse();
            result.Status.Should().Be(CanSendStatus.Timeout);
        }

        [Fact]
        public void RescanChannels_UsesCanEnumHardwareEx_WhileChannelConnected()
        {
            var (service, _, _, _) = CreateServiceWithInjectedChannel();
            using var owned = service;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            int calls = 0;
            typeof(KvaserCanService).GetField("_enumHardware", flags)!.SetValue(service,
                (Func<Canlib.canStatus>)(() =>
                {
                    calls++;
                    return Canlib.canStatus.canOK;
                }));

            service.RescanChannels();

            calls.Should().Be(1,
                "有在途连接时也必须重建通道表：canEnumHardwareEx 不会使已打开句柄失效");
        }

        [Fact]
        public void TimeDomain_JoinResets_LeaveRemoves_LastMemberDeletes()
        {
            var (service, _, rtType, rt) = CreateServiceWithInjectedChannel();
            using var owned = service;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var events = new List<string>();

            typeof(KvaserCanService).GetField("_timeDomainCreate", flags)!.SetValue(service,
                (Func<object?>)(() =>
                {
                    events.Add("create");
                    return new object();
                }));
            typeof(KvaserCanService).GetField("_timeDomainAdd", flags)!.SetValue(service,
                (Func<object, int, Canlib.canStatus>)((_, handle) =>
                {
                    events.Add($"add:{handle}");
                    return Canlib.canStatus.canOK;
                }));
            typeof(KvaserCanService).GetField("_timeDomainReset", flags)!.SetValue(service,
                (Func<object, Canlib.canStatus>)(_ =>
                {
                    events.Add("reset");
                    return Canlib.canStatus.canOK;
                }));
            typeof(KvaserCanService).GetField("_timeDomainRemove", flags)!.SetValue(service,
                (Func<object, int, Canlib.canStatus>)((_, handle) =>
                {
                    events.Add($"remove:{handle}");
                    return Canlib.canStatus.canOK;
                }));
            typeof(KvaserCanService).GetField("_timeDomainDelete", flags)!.SetValue(service,
                (Func<object, Canlib.canStatus>)(_ =>
                {
                    events.Add("delete");
                    return Canlib.canStatus.canOK;
                }));

            var join = typeof(KvaserCanService).GetMethod("JoinTimeDomain", flags)!;
            var leave = typeof(KvaserCanService).GetMethod("LeaveTimeDomain", flags)!;
            join.Invoke(service, [rt, 0]);
            leave.Invoke(service, [rt, 0]);

            events.Should().Equal("create", "add:12345", "reset", "remove:12345", "delete");
            rtType.GetProperty("InTimeDomain")!.GetValue(rt).Should().Be(false);
        }

        [Fact]
        public void SampleBusStatistics_RequestsFirst_ThenReadsPreviousSnapshotNextCycle()
        {
            var (service, _, _, _) = CreateServiceWithInjectedChannel();
            using var owned = service;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;

            var samplerType = typeof(KvaserCanService).GetNestedType("BusStatsSampler", flags)!;
            var samplers = (System.Collections.IDictionary)typeof(KvaserCanService)
                .GetField("_busStatsSamplers", flags)!.GetValue(service)!;
            samplers[0] = Activator.CreateInstance(samplerType)!;

            var counterType = typeof(KvaserCanService).GetNestedType("CanChannelCounters", flags)!;
            var counters = (System.Collections.IDictionary)typeof(KvaserCanService)
                .GetField("_channelCounters", flags)!.GetValue(service)!;
            counters[0] = Activator.CreateInstance(counterType)!;

            int requests = 0;
            int reads = 0;
            typeof(KvaserCanService).GetField("_requestBusStatistics", flags)!.SetValue(service,
                (Func<int, Canlib.canStatus>)(_ =>
                {
                    requests++;
                    return Canlib.canStatus.canOK;
                }));
            typeof(KvaserCanService).GetField("_readBusStatistics", flags)!.SetValue(service,
                (Func<int, (Canlib.canStatus Status, Canlib.canBusStatistics? Stats)>)(_ =>
                {
                    reads++;
                    return (Canlib.canStatus.canERR_NOMSG, null);
                }));

            var sample = typeof(KvaserCanService).GetMethod("SampleBusStatistics", flags)!;

            sample.Invoke(service, [0, true]).Should().BeNull("首轮只发起 request，不立即 get");
            requests.Should().Be(1);
            reads.Should().Be(0);

            sample.Invoke(service, [0, true]).Should().BeNull("读取上一轮快照失败时保留缓存");
            reads.Should().Be(1, "第二轮先取上一轮 request 的结果");
            requests.Should().Be(2, "随后立即发起下一轮 request");
        }

        [Fact]
        public void TryComputeTq_PrescalerTwo_ComputesQuantaAndRejectsBitrateDrift()
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
            var method = typeof(KvaserCanService).GetMethod("TryComputeTq", flags)!;

            object?[] args = [80_000_000d, 500_000, 0];
            ((bool)method.Invoke(null, args)!).Should().BeTrue();
            ((int)args[2]!).Should().Be(80);

            args = [80_000_000d, 2_000_000, 0];
            ((bool)method.Invoke(null, args)!).Should().BeTrue();
            ((int)args[2]!).Should().Be(20);

            // 80MHz / (1.85Mbps × 2) ≈ 21.6 → tq=22 时实际码率偏差 > 0.5%，必须拒绝
            args = [80_000_000d, 1_850_000, 0];
            ((bool)method.Invoke(null, args)!).Should().BeFalse();
        }

        [Fact]
        public void BuildTqParams_SatisfiesCanlibCanFdConstraints()
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
            var build = typeof(KvaserCanService).GetMethod("BuildTqParams", flags)!;

            var rec = new Canlib.kvBusParamsTq
            {
                tq = 20,
                phase1 = 15,
                phase2 = 4,
                sjw = 4,
                prop = 0,
                prescaler = 8
            };

            var dataTiming = CanBitTiming.FromSamplePoint(80);
            var data = (Canlib.kvBusParamsTq)build.Invoke(null, [dataTiming, 20, 2, true, rec])!;
            data.tq.Should().Be(20);
            data.prop.Should().Be(0, "数据域 prop 必须为 0");
            data.prescaler.Should().Be(2);
            (1 + data.phase1 + data.phase2).Should().Be(20);
            data.sjw.Should().BeLessThanOrEqualTo(Math.Min(data.phase1, data.phase2));

            rec = new Canlib.kvBusParamsTq
            {
                tq = 20,
                phase1 = 13,
                phase2 = 4,
                sjw = 4,
                prop = 2,
                prescaler = 8
            };
            var arbTiming = CanBitTiming.FromSegments(15, 4, 4);
            var arb = (Canlib.kvBusParamsTq)build.Invoke(null, [arbTiming, 80, 2, false, rec])!;
            arb.tq.Should().Be(80);
            arb.prescaler.Should().Be(2);
            (1 + arb.prop + arb.phase1 + arb.phase2).Should().Be(80);
            arb.sjw.Should().BeLessThanOrEqualTo(Math.Min(arb.phase1, arb.phase2));
        }

        [Fact]
        public void ResolveClassicBusParams_PredefinedConstant_LeavesDefaultsToLibrary()
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
            var method = typeof(KvaserCanService).GetMethod("ResolveClassicBusParams", flags)!;

            var result = method.Invoke(null, [new CanChannelConfig(0, 500_000)])!;
            var type = result.GetType();
            type.GetField("Item1")!.GetValue(result).Should().Be(Canlib.canBITRATE_500K);
            type.GetField("Item2")!.GetValue(result).Should().Be(0);
            type.GetField("Item3")!.GetValue(result).Should().Be(0);
            type.GetField("Item4")!.GetValue(result).Should().Be(0);
            type.GetField("Item5")!.GetValue(result).Should().Be(0,
                "预置常量时 tseg/sjw/noSamp 传 0 表示由库补全（官方样例 thread.c L78）");
        }

        [Fact]
        public void ResolveClassicBusParams_CustomBaudrate_SuppliesFullTimingAndLegalNoSamp()
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
            var method = typeof(KvaserCanService).GetMethod("ResolveClassicBusParams", flags)!;

            // 800K 无预置常量：库不提供默认值，必须自带完整时序，且 noSamp 只能为 1 或 3
            var custom = method.Invoke(null, [new CanChannelConfig(0, 800_000)])!;
            var type = custom.GetType();
            type.GetField("Item1")!.GetValue(custom).Should().Be(800_000);
            type.GetField("Item2")!.GetValue(custom).Should().Be(15);
            type.GetField("Item3")!.GetValue(custom).Should().Be(4);
            type.GetField("Item4")!.GetValue(custom).Should().Be(4);
            type.GetField("Item5")!.GetValue(custom).Should().Be(1, "显式时序时 noSamp 必须是合法值");

            // 配置了 BitTiming 时保持原有行为：传裸 bps + 用户时序 + noSamp=1
            var explicitTiming = method.Invoke(null,
                [new CanChannelConfig(0, 500_000, bitTiming: CanBitTiming.FromSamplePoint(75))])!;
            type.GetField("Item1")!.GetValue(explicitTiming).Should().Be(500_000);
            type.GetField("Item2")!.GetValue(explicitTiming).Should().Be(14, "75% 采样点：20 量化 → tseg1=14");
            type.GetField("Item3")!.GetValue(explicitTiming).Should().Be(5);
            type.GetField("Item5")!.GetValue(explicitTiming).Should().Be(1);
        }

        [Fact]
        public void ResolveFdDataBusParams_PredefinedVsCustomBaudrate()
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
            var method = typeof(KvaserCanService).GetMethod("ResolveFdDataBusParams", flags)!;

            // 2M 命中预置常量：全 0 交由库补全
            var predefined = method.Invoke(null,
                [new CanChannelConfig(0, 500_000, 2_000_000, isCanFdEnabled: true)])!;
            var type = predefined.GetType();
            type.GetField("Item1")!.GetValue(predefined).Should().Be(Canlib.canFD_BITRATE_2M_80P);
            type.GetField("Item2")!.GetValue(predefined).Should().Be(0);
            type.GetField("Item3")!.GetValue(predefined).Should().Be(0);
            type.GetField("Item4")!.GetValue(predefined).Should().Be(0);

            // 5M 无预置常量：>4Mbps 取 16 量化，80% 采样点 → tseg1=12/tseg2=3/sjw=3
            var custom = method.Invoke(null,
                [new CanChannelConfig(0, 500_000, 5_000_000, isCanFdEnabled: true)])!;
            type.GetField("Item1")!.GetValue(custom).Should().Be(5_000_000);
            type.GetField("Item2")!.GetValue(custom).Should().Be(12);
            type.GetField("Item3")!.GetValue(custom).Should().Be(3);
            type.GetField("Item4")!.GetValue(custom).Should().Be(3);
        }

        [Fact]
        public void ClassifyErrorFrame_UsesSja1000OfficialErrorCode()
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
            var method = typeof(KvaserCanService).GetMethod("ClassifyErrorFrame", flags)!;

            // 官方《Bus Errors》示例：id=0x8D9 = 0x800+0xD9 → other type / TX / ACK 槽
            var ack = method.Invoke(null, [(int)Canlib.canMSG_ERROR_FRAME, 0x8D9u])!;
            var type = ack.GetType();
            type.GetField("Item1")!.GetValue(ack).Should().Be(CanErrorFrameKind.Ack);
            type.GetField("Item2")!.GetValue(ack).Should().Be(true, "0xD9 的 bit5=0 表示发送方向");
            type.GetField("Item3")!.GetValue(ack).Should().Be(false, "官方错误码解码后不再是推断值");
            ((string?)type.GetField("Item4")!.GetValue(ack)).Should().Contain("ACK 槽");

            // 0x00 → bit error / TX / 位置 0
            var bit = method.Invoke(null, [(int)Canlib.canMSG_ERROR_FRAME, 0x800u])!;
            type.GetField("Item1")!.GetValue(bit).Should().Be(CanErrorFrameKind.Bit);
            type.GetField("Item2")!.GetValue(bit).Should().Be(true);
        }

        [Fact]
        public void ClassifyErrorFrame_WithoutSubtype_FallsBackToInferredOther_AndIgnoresTxnack()
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
            var method = typeof(KvaserCanService).GetMethod("ClassifyErrorFrame", flags)!;

            // 非 SJA1000 错误码 + 无 canMSGERR_* 子类型；即使 TXNACK 置位也不得判为本节点发送
            var result = method.Invoke(null,
                [(int)(Canlib.canMSG_ERROR_FRAME | Canlib.canMSG_TXNACK), 0x123u])!;
            var type = result.GetType();
            type.GetField("Item1")!.GetValue(result).Should().Be(CanErrorFrameKind.Other);
            type.GetField("Item2")!.GetValue(result).Should().Be(false,
                "canMSG_TXNACK 仅用于 SINGLE_SHOT，本适配层未启用，不能作为方向判据");
            type.GetField("Item3")!.GetValue(result).Should().Be(true);
        }

        [Fact]
        public void ClassifyMessageErrorFlags_OverrunOnlyIsOverflow_OthersAreErrorFrame()
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
            var method = typeof(KvaserCanService).GetMethod("ClassifyMessageErrorFlags", flags)!;

            var overflow = method.Invoke(null, [(int)Canlib.canMSGERR_SW_OVERRUN])!;
            var type = overflow.GetType();
            type.GetField("Item1")!.GetValue(overflow).Should().Be(CanBusErrorKind.Overflow);
            type.GetField("Item2")!.GetValue(overflow).Should().Be(CanErrorFrameKind.Overrun);

            var error = method.Invoke(null, [(int)(Canlib.canMSGERR_STUFF | Canlib.canMSGERR_CRC)])!;
            type.GetField("Item1")!.GetValue(error).Should().Be(CanBusErrorKind.ErrorFrame);
            type.GetField("Item2")!.GetValue(error).Should().Be(
                CanErrorFrameKind.Stuff | CanErrorFrameKind.Crc);
        }

        [Fact]
        public async Task Receive_NerrAndOverrunFrames_AreReportedButNotDropped()
        {
            var (service, _, _, _) = CreateServiceWithInjectedChannel();
            using var owned = service;

            var scripted = new Queue<(int Id, int Dlc, int Flags, long Ts)>(new[]
            {
                (0x123, 8, (int)Canlib.canMSG_STD | (int)Canlib.canMSG_NERR, 100L),
                (0x124, 8, (int)Canlib.canMSG_STD | (int)Canlib.canMSGERR_SW_OVERRUN, 200L),
                (0x8D9, 0, (int)Canlib.canMSG_STD | (int)Canlib.canMSG_ERROR_FRAME, 300L),
            });

            var delivered = new List<CanMessage>();
            var deliveredSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            service.AttachObserver(new CollectingObserver(message =>
            {
                lock (delivered)
                {
                    delivered.Add(message);
                    if (delivered.Count >= 2) deliveredSignal.TrySetResult();
                }
            }));

            var errors = new List<CanBusError>();
            service.BusError += (_, error) => { lock (errors) errors.Add(error); };

            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
            ReadDelegate read = (int handle, byte[] buffer, out int id, out int dlc, out int flags, out long ts) =>
            {
                lock (scripted)
                {
                    if (scripted.Count == 0)
                    {
                        id = dlc = flags = 0; ts = 0;
                        return Canlib.canStatus.canERR_NOMSG;
                    }
                    var frame = scripted.Dequeue();
                    id = frame.Id; dlc = frame.Dlc; flags = frame.Flags; ts = frame.Ts;
                    for (int i = 0; i < 8; i++) buffer[i] = (byte)(i + 1);
                    return Canlib.canStatus.canOK;
                }
            };
            var reader = typeof(KvaserCanService).GetField("_frameReader", fields)!;
            reader.SetValue(service, read.Method.CreateDelegate(reader.FieldType, read.Target));

            await service.AsyncStartReceive(0);
            await deliveredSignal.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await service.AsyncStopReceive(0);

            delivered.Should().HaveCount(2, "NERR / overrun 标志不得导致正常帧被丢弃");
            delivered.Select(m => m.Id).Should().BeEquivalentTo(new uint[] { 0x123, 0x124 });
            delivered.Should().OnlyContain(m => m.DataLength == 8);

            lock (errors)
            {
                errors.Should().Contain(e => e.Kind == CanBusErrorKind.ControllerStatus && !e.SubtypeInferred);
                errors.Should().Contain(e =>
                    e.Kind == CanBusErrorKind.Overflow && e.ErrorFrameKind == CanErrorFrameKind.Overrun);
                var errorFrame = errors.Single(e => e.Kind == CanBusErrorKind.ErrorFrame);
                errorFrame.ErrorFrameKind.Should().Be(CanErrorFrameKind.Ack);
                errorFrame.IsTransmitError.Should().BeTrue();
                errorFrame.SubtypeInferred.Should().BeFalse();
                errorFrame.RawId.Should().Be(0x8D9u);
            }
        }

        [Fact]
        public async Task TransmitRemote_UsesRtrFlagAndRequestedDlc_WithoutData()
        {
            var (service, _, _, _) = CreateServiceWithInjectedChannel();
            using var owned = service;

            byte[]? capturedPayload = null;
            int capturedDlc = -1;
            int capturedFlags = 0;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            Func<int, int, byte[], int, int, Canlib.canStatus> write = (_, _, data, dlc, writeFlags) =>
            {
                capturedPayload = data;
                capturedDlc = dlc;
                capturedFlags = writeFlags;
                return Canlib.canStatus.canOK;
            };
            typeof(KvaserCanService).GetField("_writeFrame", flags)!.SetValue(service, write);

            var message = new CanMessage(0, 0, 0x123, Array.Empty<byte>(), CanDirectionType.Tx,
                isRemoteFrame: true, dlc: 8);
            var transmit = typeof(KvaserCanService).GetMethod("AsyncOnTransmit", flags,
                [typeof(int), typeof(CanMessage), typeof(CancellationToken)])!;
            var result = await (Task<TransmitResult>)transmit.Invoke(
                service, [0, message, CancellationToken.None])!;

            result.Success.Should().BeTrue();
            service.Capabilities.Supports(CanCapabilities.RemoteFrame).Should().BeTrue(
                "Kvaser 已实现 RTR 收发，能力位必须声明");
            (capturedFlags & (int)Canlib.canMSG_RTR).Should().NotBe(0, "远程帧必须置 canMSG_RTR");
            capturedDlc.Should().Be(8, "远程帧 DLC 表示请求的数据长度");
            capturedPayload.Should().NotBeNull();
            capturedPayload!.Length.Should().Be(8, "原生按 DLC 读取缓冲，需提供等长零填充缓冲");
            capturedPayload.Should().OnlyContain(b => b == 0, "远程帧不携带有效数据");
        }

        [Fact]
        public async Task DisconnectHardwareAsync_WhileWriteInFlight_DrainsBeforeClosing()
        {
            var (service, cts, _, _) = CreateServiceWithInjectedChannel();
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Func<int, int, byte[], int, int, Canlib.canStatus> write = (_, _, _, _, _) =>
            {
                entered.TrySetResult();
                return release.Wait(TimeSpan.FromSeconds(8)) ? Canlib.canStatus.canOK : Canlib.canStatus.canERR_TIMEOUT;
            };
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(KvaserCanService).GetField("_writeFrame", flags)!.SetValue(service, write);
            var transmit = typeof(KvaserCanService).GetMethod("AsyncOnTransmit", flags,
                [typeof(int), typeof(CanMessage), typeof(CancellationToken)])!;
            var frame = new CanMessage(0, 0, 1, new byte[] { 1 }, CanDirectionType.Tx);
            var pending = (Task<TransmitResult>)transmit.Invoke(service, [0, frame, CancellationToken.None])!;
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var close = service.AsyncDisconnect(0);
            try
            {
                cts.IsCancellationRequested.Should().BeTrue();
                close.IsCompleted.Should().BeFalse();
                var later = (Task<TransmitResult>)transmit.Invoke(service, [0, frame, CancellationToken.None])!;
                (await later).Status.Should().Be(CanSendStatus.NotConnected);
            }
            finally { release.Set(); }
            (await pending).Success.Should().BeTrue();
            await close.WaitAsync(TimeSpan.FromSeconds(5));
            service.Dispose();
        }

        [Fact]
        public async Task DisconnectHardwareAsync_PreCancelledCt_CompletesWithoutThrowing_AndDisposesCts()
        {
            var (service, rtCts, _, _) = CreateServiceWithInjectedChannel();

            // 预取消的 ct：原实现 Task.Run(..., ct) 跳过 canClose lambda 并抛
            // TaskCanceledException（句柄/CTS 泄漏）；P1-17 清理例程不随 ct 取消。
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            var method = typeof(KvaserCanService).GetMethod("AsyncDisconnectHardware",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            var task = (Task)method.Invoke(service, [0, cts.Token])!;

            await task.WaitAsync(TimeSpan.FromSeconds(5));
            task.IsFaulted.Should().BeFalse("预取消 ct 不得使断开清理失败（清理不随调用方取消）");

            // Cts 必须已被释放（P1-17：finally 保证）——访问已释放 CTS 的 Token 抛 ObjectDisposedException
            var act = () => rtCts.Token;
            act.Should().Throw<ObjectDisposedException>("断开后 Cts 必须被释放（finally 保证）");
        }

        [Fact]
        public async Task DisconnectHardwareAsync_ChannelNotConnected_ReturnsQuietly()
        {
            var service = new KvaserCanService(_logMock.Object);
            // 未注入任何通道：TryGetValue 失败 → 直接返回

            var method = typeof(KvaserCanService).GetMethod("AsyncDisconnectHardware",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            var task = (Task)method.Invoke(service, [0, CancellationToken.None])!;

            await task.WaitAsync(TimeSpan.FromSeconds(5));
            task.IsCompletedSuccessfully.Should().BeTrue("未连接通道的断开应为空操作");
        }

        [Fact]
        public async Task DisconnectHardwareAsync_NormalCancellation_CompletesWithoutThrowing()
        {
            var (service, rtCts, _, _) = CreateServiceWithInjectedChannel();

            var method = typeof(KvaserCanService).GetMethod("AsyncDisconnectHardware",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            var task = (Task)method.Invoke(service, [0, CancellationToken.None])!;

            await task.WaitAsync(TimeSpan.FromSeconds(5));
            task.IsFaulted.Should().BeFalse("正常断开不得抛异常（清理步骤异常已隔离为日志）");

            var act = () => rtCts.Token;
            act.Should().Throw<ObjectDisposedException>("正常断开后 Cts 同样必须被释放");
        }

        // ─────────────────────────────────────────────────────────────
        // 虚拟通道能力位图判定（ProbeAvailableChannels 过滤 "Virtual #0" 软件通道）
        // ─────────────────────────────────────────────────────────────

        /// <summary>反射调用私有静态方法 TryGetChannelCapability（原生 API 装箱值 → long 位图）。</summary>
        private static (bool ok, long value) InvokeTryGetChannelCapability(object? boxed)
        {
            var method = typeof(KvaserCanService).GetMethod("TryGetChannelCapability",
                BindingFlags.NonPublic | BindingFlags.Static)!;
            var args = new object?[] { boxed, null };
            var ok = (bool)method.Invoke(null, args)!;
            return (ok, (long)args[1]!);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(65536)]         // canCHANNEL_CAP_VIRTUAL
        [InlineData(int.MaxValue)]
        public void TryGetChannelCapability_Int32Boxed_ReturnsSameValue(int raw)
        {
            var (ok, value) = InvokeTryGetChannelCapability(raw);

            ok.Should().BeTrue("int 是 canGetChannelData 的常见封箱类型");
            value.Should().Be(raw);
        }

        [Theory]
        [InlineData(0u)]
        [InlineData(65536u)]        // canCHANNEL_CAP_VIRTUAL（canlib 中为 unsigned int 位图）
        [InlineData(uint.MaxValue)] // 高位图：验证无符号不因符号扩展变负
        public void TryGetChannelCapability_UInt32Boxed_ReturnsUnsignedValue(uint raw)
        {
            var (ok, value) = InvokeTryGetChannelCapability(raw);

            ok.Should().BeTrue("CHANNEL_CAP 在 canlib 中是 unsigned int 位图，包装层可能封箱为 uint");
            value.Should().Be(raw, "uint 必须按无符号展开，避免符号扩展导致位判定翻转");
        }

        [Theory]
        [InlineData(null)]
        [InlineData("not-a-number")]
        [InlineData(1.5d)]
        public void TryGetChannelCapability_UnknownType_ReturnsFalse(object? raw)
        {
            var (ok, value) = InvokeTryGetChannelCapability(raw);

            ok.Should().BeFalse("类型未知时返回 false，调用方据此保守保留该通道（不误杀真实通道）");
            value.Should().Be(0);
        }

        [Fact]
        public void TryGetChannelCapability_VirtualCapBitmap_IsDetectedAsVirtual()
        {
            // 语义回归：ProbeAvailableChannels 依据 (cap & canCHANNEL_CAP_VIRTUAL) != 0 剔除
            // 名称为 "Virtual #0" 的软件虚拟通道（无真实总线，不能用于连接/发送）。
            // 直接用 Kvaser.CanLib 的真实常量，避免硬编码数值随驱动版本漂移而失效。
            int virtualFlag = Canlib.canCHANNEL_CAP_VIRTUAL;

            // 物理通道能力位图：具备 CAN FD 等能力但不带虚拟位
            int physicalCap = Canlib.canCHANNEL_CAP_CAN_FD | Canlib.canCHANNEL_CAP_EXTENDED_CAN;
            // 虚拟通道能力位图：物理能力之外额外带虚拟位
            int virtualCap = physicalCap | Canlib.canCHANNEL_CAP_VIRTUAL;

            (physicalCap & virtualFlag).Should().Be(0, "物理通道不得命中虚拟位（否则会被误过滤）");
            (virtualCap & virtualFlag).Should().NotBe(0, "虚拟通道必须命中虚拟位才能被过滤");

            var virtualParsed = InvokeTryGetChannelCapability(virtualCap);
            virtualParsed.ok.Should().BeTrue();
            virtualParsed.value.Should().Be(virtualCap, "位图值需完整保留，供调用方做位判定");
        }

        // ─────────────────────────────────────────────────────────────
        // 波特率契约（RealValue 规范单位 = bps；canlib 负值哨兵只在原生调用边界翻译）
        // ─────────────────────────────────────────────────────────────

        private static int InvokeToCanlibBitrate(int bps) =>
            PrivateMethodInvoker.InvokeStatic<int>(typeof(KvaserCanService), "ToCanlibBitrate", bps);

        private static int InvokeToCanlibFdBaudrate(int bps) =>
            PrivateMethodInvoker.InvokeStatic<int>(typeof(KvaserCanService), "ToCanlibFdBaudrate", bps);

        [Fact]
        public void GetBaudrateInfos_Standard_ReturnsCanonicalBps()
        {
            var service = new KvaserCanService(_logMock.Object);

            var rates = service.GetBaudrateInfos(false);

            rates.Select(r => (r.RealValue, r.DisplayName)).Should().Equal(
                (100_000, "100K"), (125_000, "125K"), (250_000, "250K"), (500_000, "500K"));
            rates.Should().OnlyContain(r => r.RealValue > 0,
                "RealValue 必须是正数 bps——负值哨兵曾让统计栏显示 -2bit/s");
        }

        [Fact]
        public void GetBaudrateInfos_Fd_ReturnsCanonicalBps()
        {
            var service = new KvaserCanService(_logMock.Object);

            var rates = service.GetBaudrateInfos(true);

            rates.Select(r => (r.RealValue, r.DisplayName)).Should().Equal(
                (1_000_000, "1M"), (2_000_000, "2M"), (4_000_000, "4M"));
            rates.Should().OnlyContain(r => r.RealValue > 0,
                "FD 数据域同样必须以正数 bps 对外暴露");
        }

        [Fact]
        public void ToCanlibBitrate_AllStandardDropdownRates_MapToCanlibPredefinedConstants()
        {
            var service = new KvaserCanService(_logMock.Object);

            foreach (var rate in service.GetBaudrateInfos(false))
            {
                InvokeToCanlibBitrate(rate.RealValue).Should().BeLessThan(0,
                    $"{rate.DisplayName} 必须映射为 canlib 预置常量（绑定推荐时序），不得传裸 bps");
            }

            InvokeToCanlibBitrate(100_000).Should().Be(Canlib.canBITRATE_100K);
            InvokeToCanlibBitrate(125_000).Should().Be(Canlib.canBITRATE_125K);
            InvokeToCanlibBitrate(250_000).Should().Be(Canlib.canBITRATE_250K);
            InvokeToCanlibBitrate(500_000).Should().Be(Canlib.canBITRATE_500K);
        }

        [Fact]
        public void ToCanlibFdBaudrate_AllFdDropdownRates_MapToCanlibPredefinedConstants()
        {
            var service = new KvaserCanService(_logMock.Object);

            foreach (var rate in service.GetBaudrateInfos(true))
            {
                InvokeToCanlibFdBaudrate(rate.RealValue).Should().BeLessThan(0,
                    $"{rate.DisplayName} 必须映射为 canFD_BITRATE_*_80P，保留 80% 采样点");
            }

            InvokeToCanlibFdBaudrate(1_000_000).Should().Be(Canlib.canFD_BITRATE_1M_80P);
            InvokeToCanlibFdBaudrate(2_000_000).Should().Be(Canlib.canFD_BITRATE_2M_80P);
            InvokeToCanlibFdBaudrate(4_000_000).Should().Be(Canlib.canFD_BITRATE_4M_80P);
        }

        [Theory]
        [InlineData(800_000)]
        [InlineData(83_333)]
        public void ToCanlibBitrate_UnknownRate_FallsBackToRawBps(int bps)
        {
            InvokeToCanlibBitrate(bps).Should().Be(bps,
                "未命中预置项时回退裸 bps（canSetBusParams 同样接受 bit/s）");
        }

        [Theory]
        [InlineData(500_000)]
        [InlineData(8_000_000)]
        public void ToCanlibFdBaudrate_UnknownRate_FallsBackToRawBps(int bps)
        {
            InvokeToCanlibFdBaudrate(bps).Should().Be(bps,
                "未命中预置项时回退裸 bps（canSetBusParamsFd 同样接受 bit/s）");
        }

        private static long InvokeComputeTimestampDeltaTicks(long timestamp, long previous)
            => (long)typeof(KvaserCanService)
                .GetMethod("ComputeTimestampDeltaTicks", BindingFlags.Static | BindingFlags.NonPublic)!
                .Invoke(null, new object[] { timestamp, previous })!;

        [Fact]
        public void ComputeTimestampDeltaTicks_NormalForward()
        {
            InvokeComputeTimestampDeltaTicks(2_000, 1_000).Should().Be(1_000L);
        }

        [Fact]
        public void ComputeTimestampDeltaTicks_ForwardBeyondSigned32Bit_IsNotRegression()
        {
            // 实测样本：prev=140,048,522 -> ts=3,284,638,313（约 8.7 小时，超过 2^31 tick）
            long delta = InvokeComputeTimestampDeltaTicks(3_284_638_313, 140_048_522);
            delta.Should().Be(3_144_589_791L);
            delta.Should().BePositive("前进超过 2^31 tick 不得被误判为回退");
        }

        [Fact]
        public void ComputeTimestampDeltaTicks_Uint32Wrap_CountsAsForward()
        {
            // 计数器回绕：4,294,967,000 -> 500，实际前进 796 tick
            InvokeComputeTimestampDeltaTicks(500, 4_294_967_000).Should().Be(796L);
        }

        [Fact]
        public void ComputeTimestampDeltaTicks_RealRegression_ReturnsNegative()
        {
            // 实测样本：prev=1,610,540,351 -> ts=983,805,350
            InvokeComputeTimestampDeltaTicks(983_805_350, 1_610_540_351).Should().Be(-626_735_001L);
        }

        private static (bool Correct, bool Reset, bool Wrap, bool Gap) InvokeClassifyTimestampJump(
            long deltaTicks, int tickScaleUs)
        {
            object verdict = typeof(KvaserCanService)
                .GetMethod("ClassifyTimestampJump", BindingFlags.Static | BindingFlags.NonPublic)!
                .Invoke(null, new object[] { deltaTicks, tickScaleUs })!;
            var type = verdict.GetType();
            return ((bool?)type.GetProperty("CorrectToArrival")!.GetValue(verdict) ?? false,
                    (bool?)type.GetProperty("ResetMapperAnchor")!.GetValue(verdict) ?? false,
                    (bool?)type.GetProperty("WrapSuspect")!.GetValue(verdict) ?? false,
                    (bool?)type.GetProperty("GapSuspect")!.GetValue(verdict) ?? false);
        }

        [Fact]
        public void ClassifyTimestampJump_SmallForward_NoAction()
        {
            InvokeClassifyTimestampJump(1_000, 10).Should().Be((false, false, false, false));
        }

        [Fact]
        public void ClassifyTimestampJump_RegressionWithinOneMinute_CorrectsWithoutReanchor()
        {
            // -20 秒：用到达时刻修正，但幅度小于 60 秒，不重置映射锚点
            var v = InvokeClassifyTimestampJump(-2_000_000, 10);
            v.Correct.Should().BeTrue();
            v.Reset.Should().BeFalse();
            v.Wrap.Should().BeFalse();
        }

        [Fact]
        public void ClassifyTimestampJump_LargeRegression_ResetsAnchor()
        {
            // -70 秒：视为时基重置，修正并重置锚点（休眠唤醒/驱动重置场景）
            var v = InvokeClassifyTimestampJump(-7_000_000, 10);
            v.Correct.Should().BeTrue();
            v.Reset.Should().BeTrue();
            v.Wrap.Should().BeFalse();
        }

        [Fact]
        public void ClassifyTimestampJump_BeyondHalfRange_IsWrapSuspectNotRegression()
        {
            // 幅度达到 2^31 计数：与"回绕 + 长间隔"不可区分，按回绕处理（不计入回退修正）
            var v = InvokeClassifyTimestampJump(-0x80000000L, 10);
            v.Correct.Should().BeTrue("该帧仍用到达时刻保持单调");
            v.Reset.Should().BeTrue("时基已跳变，需重锚");
            v.Wrap.Should().BeTrue("必须与真实回退区分，避免把回绕记成驱动损坏");
        }

        [Fact]
        public void ClassifyTimestampJump_ForwardOverOneHour_MarksGapSuspectOnly()
        {
            // +2 小时：疑似回绕或长间隔，不修正、不重锚，仅记录
            var v = InvokeClassifyTimestampJump(720_000_000, 10);
            v.Correct.Should().BeFalse();
            v.Reset.Should().BeFalse();
            v.Gap.Should().BeTrue();
        }

        [Fact]
        public void WaitForCallbacksQuiescent_ReturnsFalseWhenCallbackStillInFlight()
        {
            var (service, _, rtType, rt) = CreateServiceWithInjectedChannel();
            _ = service;
            rtType.GetField("InFlightCallbacks", BindingFlags.Instance | BindingFlags.Public)!
                .SetValue(rt, 1L);

            var method = typeof(KvaserCanService).GetMethod(
                "WaitForCallbacksQuiescent", BindingFlags.Static | BindingFlags.NonPublic)!;
            bool quiescent = (bool)method.Invoke(null, new object[] { rt })!;

            quiescent.Should().BeFalse("在途回调未退出时不得释放回调对象");
            rtType.GetField("InFlightCallbacks", BindingFlags.Instance | BindingFlags.Public)!
                .SetValue(rt, 0L);
        }

        [Fact]
        public void WaitForCallbacksQuiescent_ReturnsTrueWhenNoCallbackInFlight()
        {
            var (service, _, _, rt) = CreateServiceWithInjectedChannel();
            _ = service;

            var method = typeof(KvaserCanService).GetMethod(
                "WaitForCallbacksQuiescent", BindingFlags.Static | BindingFlags.NonPublic)!;
            bool quiescent = (bool)method.Invoke(null, new object[] { rt })!;

            quiescent.Should().BeTrue("无在途回调时可正常释放");
        }

        [Fact]
        public void BusState_FromStatusFlags_MapsEachState()
        {
            KvaserCanService.ResolveBusStateFromFlags(0x8).Should().Be(CanBusState.ErrorActive);
            KvaserCanService.ResolveBusStateFromFlags(0x4).Should().Be(CanBusState.ErrorWarning);
            KvaserCanService.ResolveBusStateFromFlags(0x1).Should().Be(CanBusState.ErrorPassive);
            KvaserCanService.ResolveBusStateFromFlags(0x2).Should().Be(CanBusState.BusOff);
        }

        [Fact]
        public void BusState_WithoutUsableStatusFlags_IsUnknown_NotDerivedFromCounters()
        {
            // 官方 Bus Errors 指南：错误计数器可能是推算值；状态只能由 canReadStatus 给出。
            KvaserCanService.ResolveBusStateFromFlags(-1).Should().Be(CanBusState.Unknown,
                "状态位不可用时不得用 TEC/REC 反推状态");
            KvaserCanService.ResolveBusStateFromFlags(0).Should().Be(CanBusState.Unknown,
                "没有任何已知状态位时不得猜 ErrorActive");
        }

        /// <summary>仅收集报文，用于验证接收循环是否丢帧。</summary>
        private sealed class CollectingObserver : ICanMessageObserver        {
            private readonly Action<CanMessage> _onMessage;

            public CollectingObserver(Action<CanMessage> onMessage) => _onMessage = onMessage;

            public string ObserverId => "KvaserCanServiceTests.CollectingObserver";

            public void OnMessageReceived(object sender, CanMessage message) => _onMessage(message);

            public void OnChannelStatusChanged(object sender, ChannelStatusInfo status) { }
        }
    }
}
