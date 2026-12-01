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
                await service.StartReceiveAsync(0);
                await readEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                var reading = await manager.CloseChannelAsync(0, TimeSpan.FromMilliseconds(150))
                    .WaitAsync(TimeSpan.FromSeconds(3));
                reading.Stage.Should().Be(CanCloseStage.DrainingNativeCalls);
                reading.Generation.Should().BePositive();
                reading.Hardware.Should().Be(CanHardwareType.KVASER);
                manager.GetCloseStatus(0)!.Elapsed.Should().BeGreaterThanOrEqualTo(reading.Elapsed);
                closes.Should().Be(0, "读取仍占用句柄");
                readGate.Set();
                await closeEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                var closing = await manager.CloseChannelAsync(0, TimeSpan.Zero);
                closing.Stage.Should().Be(CanCloseStage.ClosingHandle);
                closing.Generation.Should().Be(reading.Generation);
                closes.Should().Be(1);
                service.GetConnectedChannels().Should().Equal(0);
                cts.Token.IsCancellationRequested.Should().BeTrue();
                closeGate.Set();
                (await manager.CloseChannelAsync(0, TimeSpan.FromSeconds(3))).Stage.Should().Be(CanCloseStage.Closed);
                closes.Should().Be(1);
                service.GetConnectedChannels().Should().BeEmpty();
            }
            finally { readGate.Set(); closeGate.Set(); }
        }

        [Fact]
        public async Task BlockedCanClose_OtherHandleClosesBeforeBlockedHandleReturns()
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
            var first = manager.DisconnectChannelAsync(0);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                (await manager.CloseChannelAsync(1, TimeSpan.FromSeconds(3))).Stage.Should().Be(CanCloseStage.Closed);
                closed.Should().Equal(6789);
                manager.GetCloseStatus(0)!.Stage.Should().Be(CanCloseStage.ClosingHandle);
            }
            finally { release.Set(); await first.WaitAsync(TimeSpan.FromSeconds(3)); }
            closed.Should().Equal(6789, 12345);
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
                var failure = await Assert.ThrowsAsync<CanServiceException>(() => service.DisconnectAsync(0));
                failure.Message.Should().Contain("关闭未确认");
                service.GetConnectedChannels().Should().Equal(0);
                closes.Should().Be(1, "关闭事务已提交但尚未完成");

                // 恢复后重试应加入同一次关闭事务，而不是再次 canClose。
                timeoutField.SetValue(service, TimeSpan.FromSeconds(2));
                var retry = service.DisconnectAsync(0);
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
            await service.DisconnectAsync(1);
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
                var failure = await Assert.ThrowsAsync<CanServiceException>(() => service.DisconnectAsync(0));
                failure.ErrorCode.Should().Be((int)Canlib.canStatus.canERR_DRIVER);
                service.GetConnectedChannels().Should().Equal(0);
                cts.Token.IsCancellationRequested.Should().BeTrue();
                await service.DisconnectAsync(0);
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

            var transmit = typeof(KvaserCanService).GetMethod("OnTransmitAsync", flags,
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
            var transmit = typeof(KvaserCanService).GetMethod("OnTransmitAsync", flags,
                [typeof(int), typeof(CanMessage), typeof(CanSendOptions), typeof(CancellationToken)])!;
            var result = await (Task<TransmitResult>)transmit.Invoke(
                service, [0, message, CanSendOptions.Default, CancellationToken.None])!;

            result.Success.Should().BeTrue();
            capturedDlc.Should().Be(5, "经典 CAN 不填充");
            capturedPayload.Should().Equal(1, 2, 3, 4, 5);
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
            var transmit = typeof(KvaserCanService).GetMethod("OnTransmitAsync", flags,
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
            var transmit = typeof(KvaserCanService).GetMethod("OnTransmitAsync", flags,
                [typeof(int), typeof(CanMessage), typeof(CancellationToken)])!;
            var frame = new CanMessage(0, 0, 1, new byte[] { 1 }, CanDirectionType.Tx);
            var pending = (Task<TransmitResult>)transmit.Invoke(service, [0, frame, CancellationToken.None])!;
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var close = service.DisconnectAsync(0);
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

            var method = typeof(KvaserCanService).GetMethod("DisconnectHardwareAsync",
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

            var method = typeof(KvaserCanService).GetMethod("DisconnectHardwareAsync",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            var task = (Task)method.Invoke(service, [0, CancellationToken.None])!;

            await task.WaitAsync(TimeSpan.FromSeconds(5));
            task.IsCompletedSuccessfully.Should().BeTrue("未连接通道的断开应为空操作");
        }

        [Fact]
        public async Task DisconnectHardwareAsync_NormalCancellation_CompletesWithoutThrowing()
        {
            var (service, rtCts, _, _) = CreateServiceWithInjectedChannel();

            var method = typeof(KvaserCanService).GetMethod("DisconnectHardwareAsync",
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
    }
}
