using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Services;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Hardware;
using Allinone.Services.Can.Observer;
using FluentAssertions;
using Kvaser.CanLib;
using Moq;
using Xunit;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// Kvaser 接收循环过滤逻辑测试（回归：0x1D 非法 CAN ID 根因）。
    /// 通过反射将脚本帧源注入 <see cref="KvaserCanService"/> 的私有委托 <c>_frameReader</c>，
    /// 无需真实 Kvaser 硬件即可验证异常/状态帧（NERR / 错误帧 / 错误掩码 / TXACK）被丢弃，
    /// 仅正常帧进入业务链路（UI 报文列表）。
    /// </summary>
    public class KvaserReceiveFilterTests
    {
        private readonly Mock<ILogService> _logMock = new(MockBehavior.Loose);

        /// <summary>脚本帧：与接收循环 ReadFrame 的 out 参数一一对应。</summary>
        private sealed record ScriptedFrame(int Id, int Dlc, int Flags, byte[] Data, long TimestampMs = 1_000_000);

        /// <summary>测试脚本队列（由注入的帧读取委托消费）。</summary>
        private ConcurrentQueue<ScriptedFrame>? _script;

        /// <summary>脚本帧读取委托（匹配 KvaserCanService.FrameReaderDelegate 签名）。</summary>
        private Canlib.canStatus ScriptedReadFrame(
            int handle, byte[] buffer, out int id, out int dlc, out int flags, out long timestamp)
        {
            id = 0; dlc = 0; flags = 0; timestamp = 0;
            // 脚本耗尽：抛 OCE 让接收循环 break 退出（与循环内 catch (OperationCanceledException) 一致）
            if (_script == null || !_script.TryDequeue(out var f))
                throw new OperationCanceledException("script exhausted");

            id = f.Id;
            dlc = f.Dlc;
            flags = f.Flags;
            timestamp = f.TimestampMs;
            Array.Copy(f.Data, 0, buffer, 0, f.Data.Length);
            return Canlib.canStatus.canOK;
        }

        /// <summary>通过反射将脚本帧源注入服务（生产路径 _frameReader 为 null，此处仅供测试）。</summary>
        private static void InjectFrameReader(KvaserCanService service, ScriptedFrame[] script, KvaserReceiveFilterTests self)
        {
            self._script = new ConcurrentQueue<ScriptedFrame>(script);
            var delType = typeof(KvaserCanService).GetNestedType("FrameReaderDelegate", BindingFlags.NonPublic)!;
            var del = Delegate.CreateDelegate(delType, self, nameof(KvaserReceiveFilterTests.ScriptedReadFrame));
            typeof(KvaserCanService).GetField("_frameReader", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(service, del);
        }

        private static (KvaserCanService service, object rt, CancellationTokenSource rtCts)
            InjectChannel(KvaserCanService service, int handle = 12345)
        {
            var channelsField = typeof(KvaserCanService).GetField("_channels",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            var channels = (System.Collections.IDictionary)channelsField.GetValue(service)!;

            var rtType = typeof(KvaserCanService).GetNestedType("ChannelRuntime", BindingFlags.NonPublic)!;
            var rt = Activator.CreateInstance(rtType)!;
            rtType.GetProperty("Handle")!.SetValue(rt, handle);
            var rtCts = new CancellationTokenSource();
            rtType.GetProperty("Cts")!.SetValue(rt, rtCts);
            channels[0] = rt;
            return (service, rt, rtCts);
        }

        private static async Task AsyncStartReceive(KvaserCanService service, int channel, CancellationToken ct)
        {
            var method = typeof(KvaserCanService).GetMethod("AsyncStartReceiveHardware",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            await (Task)method.Invoke(service, [channel, ct])!;
        }

        private static Task? GetReceiveTask(object rt) =>
            (Task?)rt.GetType().GetProperty("ReceiveTask")!.GetValue(rt);

        [Fact]
        public async Task StopReceive_KeepsTxUsableAndAllowsRestart()
        {
            using var service = new KvaserCanService(_logMock.Object);
            var (_, rt, _) = InjectChannel(service);
            InjectFrameReader(service, [], this);
            await service.AsyncStartReceive(0);
            await service.AsyncStopReceive(0);

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            Func<int, int, byte[], int, int, Canlib.canStatus> write = (_, _, _, _, _) => Canlib.canStatus.canOK;
            typeof(KvaserCanService).GetField("_writeFrame", flags)!.SetValue(service, write);
            var transmit = typeof(KvaserCanService).GetMethod("AsyncOnTransmit", flags,
                [typeof(int), typeof(CanMessage), typeof(CancellationToken)])!;
            var tx = (Task<TransmitResult>)transmit.Invoke(service,
                [0, new CanMessage(0, 0, 1, new byte[] { 1 }, CanDirectionType.Tx), CancellationToken.None])!;
            (await tx).Success.Should().BeTrue();
            var received = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
            service.AttachObserver(ObserverExtensions.CreateMessageObserver("restart", (_, m) => received.TrySetResult(m.Id)));
            _script!.Enqueue(new ScriptedFrame(0x321, 0, Canlib.canMSG_STD, []));
            await service.AsyncStartReceive(0);
            (await received.Task.WaitAsync(TimeSpan.FromSeconds(5))).Should().Be(0x321);
            await GetReceiveTask(rt)!.WaitAsync(TimeSpan.FromSeconds(5));
        }

        [Fact]
        public async Task StartReceiveHardwareAsync_TimerWraps_ErrorAndDataKeepMillisecondInterval()
        {
            var service = new KvaserCanService(_logMock.Object);
            var (_, rt, rtCts) = InjectChannel(service);
            InjectFrameReader(service, new[]
            {
                new ScriptedFrame(0, 0, Canlib.canMSG_ERROR_FRAME, Array.Empty<byte>(), uint.MaxValue - 49L),
                new ScriptedFrame(0x321, 0, Canlib.canMSG_STD, Array.Empty<byte>(), 50)
            }, this);
            var error = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
            var data = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
            service.BusError += (_, e) => error.TrySetResult(e.TimestampUs);
            service.AttachObserver(ObserverExtensions.CreateMessageObserver(
                "timestamp-test", (_, msg) => data.TrySetResult(msg.TimestampUs)));

            await AsyncStartReceive(service, 0, rtCts.Token);
            await GetReceiveTask(rt)!.WaitAsync(TimeSpan.FromSeconds(5));
            var timestamps = await Task.WhenAll(error.Task, data.Task).WaitAsync(TimeSpan.FromSeconds(5));
            (timestamps[1] - timestamps[0]).Should().Be(100_000,
                $"error={timestamps[0]} data={timestamps[1]}");
        }

        [Fact]
        public async Task StartReceiveHardwareAsync_TimerScale10us_ConvertsTicksToMicroseconds()
        {
            var service = new KvaserCanService(_logMock.Object);
            var (_, rt, rtCts) = InjectChannel(service);
            // 模拟连接期 canIOCTL_SET_TIMER_SCALE 回读为 10µs/计数
            rt.GetType().GetField("TimerScaleUs")!.SetValue(rt, 10);
            InjectFrameReader(service, new[]
            {
                new ScriptedFrame(0x320, 0, Canlib.canMSG_STD, Array.Empty<byte>(), 1000),
                new ScriptedFrame(0x321, 0, Canlib.canMSG_STD, Array.Empty<byte>(), 1100)
            }, this);

            var received = new ConcurrentQueue<long>();
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            service.AttachObserver(ObserverExtensions.CreateMessageObserver("ts10us", (_, m) =>
            {
                received.Enqueue(m.TimestampUs);
                if (received.Count >= 2) done.TrySetResult();
            }));

            await AsyncStartReceive(service, 0, rtCts.Token);
            await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await GetReceiveTask(rt)!.WaitAsync(TimeSpan.FromSeconds(5));

            var timestamps = received.ToArray();
            (timestamps[1] - timestamps[0]).Should().Be(1_000, "100 tick × 10µs");
        }

        [Fact]
        public async Task StartReceiveHardwareAsync_TimerScale10us_WrapCompensation()
        {
            var service = new KvaserCanService(_logMock.Object);
            var (_, rt, rtCts) = InjectChannel(service);
            rt.GetType().GetField("TimerScaleUs")!.SetValue(rt, 10);
            InjectFrameReader(service, new[]
            {
                new ScriptedFrame(0x320, 0, Canlib.canMSG_STD, Array.Empty<byte>(), uint.MaxValue - 49L),
                new ScriptedFrame(0x321, 0, Canlib.canMSG_STD, Array.Empty<byte>(), 50)
            }, this);

            var received = new ConcurrentQueue<long>();
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            service.AttachObserver(ObserverExtensions.CreateMessageObserver("ts-wrap-10us", (_, m) =>
            {
                received.Enqueue(m.TimestampUs);
                if (received.Count >= 2) done.TrySetResult();
            }));

            await AsyncStartReceive(service, 0, rtCts.Token);
            await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await GetReceiveTask(rt)!.WaitAsync(TimeSpan.FromSeconds(5));

            var timestamps = received.ToArray();
            (timestamps[1] - timestamps[0]).Should().Be(1_000, "32 位计数跨回绕后仍是 100 tick × 10µs");
        }

        [Fact]
        public async Task StartReceiveHardwareAsync_NerrFrame_IsDeliveredAndReportedOnce()
        {
            // 官方 canstat.h L400：NERR 表示“该消息期间 NERR 有效”，消息本身仍然有效；
            // 官方《Bus Errors》只规定错误帧（canMSG_ERROR_FRAME）的 id/DLC/data 未定义。
            // 因此 NERR 帧必须保留，仅在上升沿上报一次 ControllerStatus，避免逐帧刷屏/丢帧。
            var script = new[]
            {
                new ScriptedFrame(0x1D, 8,
                    (int)(Canlib.canMSG_NERR | Canlib.canMSG_STD), new byte[8]),
            };

            var service = new KvaserCanService(_logMock.Object);
            var (_, rt, rtCts) = InjectChannel(service);
            InjectFrameReader(service, script, this);

            var received = new ConcurrentBag<uint>();
            var errors = new ConcurrentBag<CanBusError>();
            service.AttachObserver(ObserverExtensions.CreateMessageObserver(
                "nerr-test",
                (_, msg) => received.Add(msg.Id)));
            service.BusError += (_, error) => errors.Add(error);

            await AsyncStartReceive(service, 0, rtCts.Token);
            var rxTask = GetReceiveTask(rt);
            if (rxTask != null) await rxTask.WaitAsync(TimeSpan.FromSeconds(5));

            await Task.Delay(TimeSpan.FromMilliseconds(200));

            received.Should().Contain(0x1Du, "NERR 只是消息标志，帧必须保留并投递");
            errors.Count(e => e.Kind == CanBusErrorKind.ControllerStatus)
                .Should().Be(1, "NERR 按上升沿锁存，只上报一次");
        }

        [Fact]
        public async Task StartReceiveHardwareAsync_MixedFrames_OnlyErrorFrameDropped()
        {
            var script = new[]
            {
                new ScriptedFrame(0x7E8, 8, (int)Canlib.canMSG_STD, new byte[8]),                          // 正常 STD → 通过
                new ScriptedFrame(0x1D, 8, (int)(Canlib.canMSG_NERR | Canlib.canMSG_STD), new byte[8]),    // NERR → 保留
                new ScriptedFrame(0x7FF, 8, (int)Canlib.canMSG_ERROR_FRAME, new byte[8]),                  // 错误帧 → 丢弃
                new ScriptedFrame(0x7FF, 8, (int)(Canlib.canMSG_STD | Canlib.canMSGERR_OVERRUN), new byte[8]), // 溢出位 → 保留并上报
                new ScriptedFrame(0x7FF, 8, (int)(Canlib.canMSG_STD | Canlib.canMSG_TXACK), new byte[8]),      // TXACK → 以 Tx 方向投递
                new ScriptedFrame(0x7E8, 64, (int)(Canlib.canFDMSG_FDF | Canlib.canMSG_STD), new byte[64]), // 正常 FD → 通过
                new ScriptedFrame(0x18DAF100, 8, (int)Canlib.canMSG_EXT, new byte[8]),                     // 正常 EXT → 通过
            };

            var service = new KvaserCanService(_logMock.Object);
            var (_, rt, rtCts) = InjectChannel(service);
            InjectFrameReader(service, script, this);

            var received = new ConcurrentBag<(uint Id, bool IsCanFd, CanDirectionType Direction)>();
            var completion = new TaskCompletionSource<bool>();
            const int expected = 6;
            service.AttachObserver(ObserverExtensions.CreateMessageObserver(
                "mixed-test",
                (_, msg) =>
                {
                    received.Add((msg.Id, msg.IsCanFd, msg.Direction));
                    if (received.Count >= expected) completion.TrySetResult(true);
                }));

            await AsyncStartReceive(service, 0, rtCts.Token);
            var rxTask = GetReceiveTask(rt);
            if (rxTask != null) await rxTask.WaitAsync(TimeSpan.FromSeconds(5));

            await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));

            received.Should().HaveCount(expected,
                "只有 canMSG_ERROR_FRAME 被丢弃；NERR 与 overrun 位消息仍然保留");
            received.Select(i => i.Id).Should().Contain(0x1Du, "NERR 帧必须保留");
            received.Should().Contain(i => i.Id == 0x7E8u && i.IsCanFd == false, "经典 CAN STD 帧应保留");
            received.Should().Contain(i => i.Id == 0x7E8u && i.IsCanFd == true, "CAN FD 帧应保留");
            received.Should().Contain(i => i.Id == 0x18DAF100u, "扩展帧应保留");
            received.Should().Contain(i => i.Id == 0x7FFu && i.Direction == CanDirectionType.Tx,
                "TXACK 回显帧必须以 Tx 方向投递，供 UI 显示真实发送时刻");
            received.Count(i => i.Id == 0x7FFu).Should().Be(2,
                "0x7FF 仅保留 TXACK 回显与 overrun 消息；ERROR_FRAME 必须丢弃");
            received.Count(i => i.Direction == CanDirectionType.Rx).Should()
                .Be(5, "正常接收帧方向必须仍为 Rx");
        }

        [Fact]
        public async Task StartReceiveHardwareAsync_ZeroDlcFrame_Delivered_WithEmptyData()
        {
            var script = new[]
            {
                new ScriptedFrame(0x321, 0, (int)Canlib.canMSG_STD, Array.Empty<byte>()),
            };

            var service = new KvaserCanService(_logMock.Object);
            var (_, rt, rtCts) = InjectChannel(service);
            InjectFrameReader(service, script, this);

            var completion = new TaskCompletionSource<CanMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            service.AttachObserver(ObserverExtensions.CreateMessageObserver(
                "zero-dlc-test", (_, msg) => completion.TrySetResult(msg)));

            await AsyncStartReceive(service, 0, rtCts.Token);
            var rxTask = GetReceiveTask(rt);
            if (rxTask != null) await rxTask.WaitAsync(TimeSpan.FromSeconds(5));

            var received = await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
            received.Id.Should().Be(0x321u);
            received.DataLength.Should().Be(0, "DLC=0 是合法空数据帧，必须投递");
            received.IsRemoteFrame.Should().BeFalse();
        }

        [Fact]
        public async Task StartReceiveHardwareAsync_RtrFrame_DeliveredAsRemoteWithEmptyData()
        {
            var script = new[]
            {
                // RTR 帧：硬件返回的 dlc 是请求长度，数据段不存在（缓冲区内容不可信）
                new ScriptedFrame(0x456, 8, (int)(Canlib.canMSG_RTR | Canlib.canMSG_STD), Array.Empty<byte>()),
            };

            var service = new KvaserCanService(_logMock.Object);
            var (_, rt, rtCts) = InjectChannel(service);
            InjectFrameReader(service, script, this);

            var completion = new TaskCompletionSource<CanMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            service.AttachObserver(ObserverExtensions.CreateMessageObserver(
                "rtr-test", (_, msg) => completion.TrySetResult(msg)));

            await AsyncStartReceive(service, 0, rtCts.Token);
            var rxTask = GetReceiveTask(rt);
            if (rxTask != null) await rxTask.WaitAsync(TimeSpan.FromSeconds(5));

            var received = await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
            received.Id.Should().Be(0x456u);
            received.IsRemoteFrame.Should().BeTrue("RTR 标志必须映射为远程帧");
            received.DataLength.Should().Be(0, "远程帧不携带数据段");
            received.Dlc.Should().Be(8, "远程帧 DLC 表示请求的数据长度，不得被抹成 0");
        }

        [Fact]
        public async Task StartReceiveHardwareAsync_RtrFdFrame_DroppedAndCountedWithoutBusError()
        {
            // 实测 20261203_092103425：flags=0xF64C9（RTR + FDF/BRS/ESI + TXRQ/TXACK）
            // 这类条目在物理层不可能成立，且 errFrame/TEC/REC 无变化；
            // 只能计入 badMsgEntry 丢弃，不得上报为 BusError（否则 UI 错误事件虚增）。
            var script = new[]
            {
                new ScriptedFrame(0x456, 8,
                    (int)(Canlib.canMSG_RTR | Canlib.canFDMSG_FDF | Canlib.canMSG_STD), Array.Empty<byte>()),
            };

            var service = new KvaserCanService(_logMock.Object);
            var (_, rt, rtCts) = InjectChannel(service);
            InjectFrameReader(service, script, this);

            var received = new ConcurrentBag<uint>();
            service.AttachObserver(ObserverExtensions.CreateMessageObserver(
                "rtr-fd-test", (_, msg) => received.Add(msg.Id)));

            var errors = new ConcurrentBag<CanBusError>();
            service.BusError += (_, e) => errors.Add(e);

            await AsyncStartReceive(service, 0, rtCts.Token);
            var rxTask = GetReceiveTask(rt);
            if (rxTask != null) await rxTask.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(TimeSpan.FromMilliseconds(200));

            received.Should().BeEmpty("RTR + FD 非法组合不得进入业务链路");
            errors.Should().BeEmpty("异常条目不得上报为总线错误");
            GetCounter(rt, "MalformedMessages").Should().Be(1);
        }

        [Fact]
        public async Task StartReceiveHardwareAsync_ClassicDlc12_ClampedTo8()
        {
            var script = new[]
            {
                new ScriptedFrame(0x654, 12, (int)Canlib.canMSG_STD, new byte[12]),
            };

            var service = new KvaserCanService(_logMock.Object);
            var (_, rt, rtCts) = InjectChannel(service);
            InjectFrameReader(service, script, this);

            var completion = new TaskCompletionSource<CanMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            service.AttachObserver(ObserverExtensions.CreateMessageObserver(
                "classic-clamp-test", (_, msg) => completion.TrySetResult(msg)));

            await AsyncStartReceive(service, 0, rtCts.Token);
            var rxTask = GetReceiveTask(rt);
            if (rxTask != null) await rxTask.WaitAsync(TimeSpan.FromSeconds(5));

            var received = await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
            received.DataLength.Should().Be(8, "经典 CAN DLC 9~15 为非法保留值，必须钳制到 8");
        }

        [Fact]
        public async Task StartReceiveHardwareAsync_StandardIdAbove0x7FF_Dropped()
        {
            var script = new[]
            {
                new ScriptedFrame(0x800, 8, (int)Canlib.canMSG_STD, new byte[8]),
            };

            var service = new KvaserCanService(_logMock.Object);
            var (_, rt, rtCts) = InjectChannel(service);
            InjectFrameReader(service, script, this);

            var received = new ConcurrentBag<uint>();
            service.AttachObserver(ObserverExtensions.CreateMessageObserver(
                "std-id-test", (_, msg) => received.Add(msg.Id)));

            await AsyncStartReceive(service, 0, rtCts.Token);
            var rxTask = GetReceiveTask(rt);
            if (rxTask != null) await rxTask.WaitAsync(TimeSpan.FromSeconds(5));

            await Task.Delay(TimeSpan.FromMilliseconds(200));
            received.Should().BeEmpty("标准帧 ID 超过 0x7FF 属非法帧，应在模型边界被拒绝");
        }

        // ──────────── P1-6：接收过滤规则 → 硬件验收过滤器映射 ────────────

        /// <summary>通过反射调用私有静态映射方法，返回 [标准帧, 扩展帧] 两个 (code, mask)。</summary>
        private static ((int Code, int Mask) Std, (int Code, int Mask) Ext) MapFilters(params CanFilter[] filters)
        {
            var method = typeof(KvaserCanService).GetMethod("BuildAcceptanceFilters",
                BindingFlags.Static | BindingFlags.NonPublic)!;
            var mapped = ((int Code, int Mask)[])method.Invoke(null, new object[] { filters })!;
            return (mapped[0], mapped[1]);
        }

        [Fact]
        public void BuildAcceptanceFilters_NoRules_AcceptsAllForBothFrameTypes()
        {
            var (std, ext) = MapFilters();
            std.Should().Be((0, 0), "无规则时标准帧硬件全收");
            ext.Should().Be((0, 0), "无规则时扩展帧硬件全收");
        }

        [Fact]
        public void BuildAcceptanceFilters_MultipleRules_FallsBackToAcceptAll()
        {
            // Kvaser 每帧类型仅支持一个验收过滤器，多条 OR 规则无法无损表达 →
            // 回退全收，由软件过滤精确裁剪（超集语义，不会漏帧）
            var (std, ext) = MapFilters(
                CanFilter.IdMask(0x7E8, 0x7FF, isExtended: false),
                CanFilter.IdMask(0x7E9, 0x7FF, isExtended: false));

            std.Should().Be((0, 0));
            ext.Should().Be((0, 0));
        }

        [Fact]
        public void BuildAcceptanceFilters_SingleStandardRule_MapsStandardOnly()
        {
            var (std, ext) = MapFilters(CanFilter.IdMask(0x7E8, 0x7FF, isExtended: false));

            std.Should().Be(((int)0x7E8, 0x7FF), "标准帧规则可无损下沉");
            ext.Should().Be((0, 0), "扩展帧保持全收，由软件过滤拒绝");
        }

        [Fact]
        public void BuildAcceptanceFilters_SingleExtendedRule_MapsExtendedOnly()
        {
            var (std, ext) = MapFilters(CanFilter.IdMask(0x18DAF100, 0x1FFFFFFF, isExtended: true));

            std.Should().Be((0, 0), "标准帧保持全收，由软件过滤拒绝");
            ext.Should().Be((unchecked((int)0x18DAF100), 0x1FFFFFFF), "扩展帧规则可无损下沉");
        }

        [Fact]
        public void BuildAcceptanceFilters_UnsignedFrameTypeRule_AppliesToBothWhenRepresentable()
        {
            var (std, ext) = MapFilters(CanFilter.IdMask(0x7E8, 0x7FF));

            std.Should().Be(((int)0x7E8, 0x7FF));
            ext.Should().Be(((int)0x7E8, 0x7FF), "不限帧类型的低 ID 规则可同时下发两种帧类型");
        }

        [Fact]
        public void BuildAcceptanceFilters_UnsignedHighIdRule_DoesNotConstrainStandard()
        {
            // ID 高位参与匹配而标准帧高位恒 0 → 该规则不可能命中标准帧，
            // 不得把高位下发到标准帧验收器（否则驱动可能返回参数错误）
            var (std, ext) = MapFilters(CanFilter.IdMask(0x18DAF100, 0x1FFFFFFF));

            std.Should().Be((0, 0));
            ext.Should().Be((unchecked((int)0x18DAF100), 0x1FFFFFFF));
        }

        [Fact]
        public void BuildAcceptanceFilters_TypeOnlyRule_FallsBackToAcceptAll()
        {
            // 仅类型规则无法在硬件上“拒绝另一类型”（CANlib 无 reject-all 语义），回退全收
            var (std, ext) = MapFilters(CanFilter.Standard());

            std.Should().Be((0, 0));
            ext.Should().Be((0, 0));
        }

        [Fact]
        public void KvaserCanService_DeclaresHardwareMaskFilterCapability()
        {
            using var service = new KvaserCanService(_logMock.Object);
            service.Capabilities.Supports(CanCapabilities.MaskFilter).Should().BeTrue(
                "P1-6 已把单条 IdMask 规则下沉到 canSetAcceptanceFilter，能力位必须声明");
        }

        [Fact]
        public void BuildAcceptanceFilters_SingleAlignedRange_MapsExactly()
        {
            var (std, ext) = MapFilters(CanFilter.Range(0x100, 0x1FF, isExtended: false));

            std.Should().Be((0x100, 0x700), "对齐的 2 的幂区间可无损下沉");
            ext.Should().Be((0, 0), "扩展帧保持全收，由软件过滤拒绝");
        }

        [Fact]
        public void BuildAcceptanceFilters_SingleUnalignedRange_FallsBackToAcceptAll()
        {
            var (std, ext) = MapFilters(CanFilter.Range(0x100, 0x200, isExtended: false));

            std.Should().Be((0, 0), "非 2 的幂/未对齐区间无法用单掩码表达，回退全收");
            ext.Should().Be((0, 0));
        }

        [Fact]
        public void BuildAcceptanceFilters_ExtendedAlignedRange_MapsExtendedOnly()
        {
            var (std, ext) = MapFilters(CanFilter.Range(0x18FF5000, 0x18FF50FF, isExtended: true));

            std.Should().Be((0, 0), "标准帧保持全收，由软件过滤拒绝");
            ext.Should().Be((0x18FF5000, 0x1FFFFF00), "扩展帧对齐区间可无损下沉");
        }

        [Fact]
        public void KvaserCanService_DeclaresHardwareRangeFilterCapability()
        {
            using var service = new KvaserCanService(_logMock.Object);
            service.Capabilities.Supports(CanCapabilities.RangeFilter).Should().BeTrue(
                "对齐区间可下沉 canSetAcceptanceFilter，能力位必须声明");
        }

        [Fact]
        public async Task StartReceiveHardwareAsync_UndefinedFieldsEntry_IsIgnoredAndNotCounted()
        {
            // 实测驱动在错误/状态场景会返回自相矛盾字段（RTR+STD+EXT+TXRQ 等）。
            // 这类条目既不是有效报文，也不能作为 NERR/溢出等错误事件的证据。
            var script = new[]
            {
                new ScriptedFrame(
                    unchecked((int)0x8E307B00), 8,
                    (int)(Canlib.canMSG_RTR | Canlib.canMSG_STD | Canlib.canMSG_EXT
                        | Canlib.canMSG_NERR | Canlib.canMSG_TXACK | Canlib.canMSGERR_STUFF),
                    new byte[8],
                    TimestampMs: 0),
            };

            var service = new KvaserCanService(_logMock.Object);
            var (_, rt, rtCts) = InjectChannel(service);
            InjectFrameReader(service, script, this);

            var received = new ConcurrentBag<uint>();
            var errors = new ConcurrentBag<CanBusError>();
            service.AttachObserver(ObserverExtensions.CreateMessageObserver(
                "undefined-entry", (_, msg) => received.Add(msg.Id)));
            service.BusError += (_, error) => errors.Add(error);

            await AsyncStartReceive(service, 0, rtCts.Token);
            var rxTask = GetReceiveTask(rt);
            if (rxTask != null) await rxTask.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(TimeSpan.FromMilliseconds(200));

            received.Should().BeEmpty("字段自相矛盾的条目不是有效报文，不得投递");
            errors.Should().BeEmpty("不得把未定义条目计入 NERR/总线错误事件");
        }

        [Fact]
        public async Task StartReceiveHardwareAsync_ErrorFrameWithZeroTimestamp_UsesArrivalTime()
        {
            // 官方定义错误帧的 id/DLC/data 未定义；实测驱动还会返回 time=0。
            // 事件时间必须回退到到达时刻，避免 UI 出现 T+0.000000/负时间戳。
            var script = new[]
            {
                new ScriptedFrame(0, 8, (int)Canlib.canMSG_ERROR_FRAME, new byte[8], TimestampMs: 0),
            };

            var service = new KvaserCanService(_logMock.Object);
            var (_, rt, rtCts) = InjectChannel(service);
            InjectFrameReader(service, script, this);

            var errors = new ConcurrentBag<CanBusError>();
            service.BusError += (_, error) => errors.Add(error);

            await AsyncStartReceive(service, 0, rtCts.Token);
            var rxTask = GetReceiveTask(rt);
            if (rxTask != null) await rxTask.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(TimeSpan.FromMilliseconds(200));

            var errorFrame = errors.Single(e => e.Kind == CanBusErrorKind.ErrorFrame);
            errorFrame.TimestampUs.Should().BeGreaterThan(0,
                "错误帧 time=0 时必须用到达时刻补正");
        }

        [Fact]
        public async Task StartReceiveHardwareAsync_MalformedErrorFrameEntry_IsDroppedAndCounted()
        {
            // 实测日志 20261203_082115691：canRead 返回 flags=0x55833EAC 的“错误帧”条目，
            // 同时置位 FD 位、TX 专用位、STUFF|FORM|CRC|OVERRUN，而 errFrame 恒为 16、TEC/REC=0。
            // 该组合按 canstat.h 位定义不可能成立，必须丢弃且不得上报为总线错误。
            var script = new[]
            {
                new ScriptedFrame(0, 0, unchecked((int)0x55833EAC), Array.Empty<byte>(),
                    TimestampMs: 195_807_441),
            };

            var service = new KvaserCanService(_logMock.Object);
            var (_, rt, rtCts) = InjectChannel(service);
            InjectFrameReader(service, script, this);

            var errors = new ConcurrentBag<CanBusError>();
            service.BusError += (_, error) => errors.Add(error);

            await AsyncStartReceive(service, 0, rtCts.Token);
            var rxTask = GetReceiveTask(rt);
            if (rxTask != null) await rxTask.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(TimeSpan.FromMilliseconds(200));

            errors.Should().BeEmpty("字段不自洽的错误帧条目对应的硬件错误计数并未变化，不得计入总线错误");
            GetMalformedErrorEntries(rt).Should().Be(1, "丢弃条目需要计数，便于与 errFrame 对账");
        }

        [Fact]
        public async Task StartReceiveHardwareAsync_ErrorFrameWithMultipleTypeBits_IsDropped()
        {
            // 单个错误帧只能对应一种错误类型；STUFF+FORM 并存属于驱动异常条目。
            var script = new[]
            {
                new ScriptedFrame(0, 0,
                    (int)(Canlib.canMSG_ERROR_FRAME | Canlib.canMSGERR_STUFF | Canlib.canMSGERR_FORM),
                    Array.Empty<byte>(), TimestampMs: 1_000_000),
            };

            var service = new KvaserCanService(_logMock.Object);
            var (_, rt, rtCts) = InjectChannel(service);
            InjectFrameReader(service, script, this);

            var errors = new ConcurrentBag<CanBusError>();
            service.BusError += (_, error) => errors.Add(error);

            await AsyncStartReceive(service, 0, rtCts.Token);
            var rxTask = GetReceiveTask(rt);
            if (rxTask != null) await rxTask.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(TimeSpan.FromMilliseconds(200));

            errors.Should().BeEmpty("多个互斥错误类型并存不是合法的错误帧条目");
        }

        [Fact]
        public async Task StartReceiveHardwareAsync_ErrorFrameWithSingleSubtype_IsReported()
        {
            var script = new[]
            {
                new ScriptedFrame(0, 0,
                    (int)(Canlib.canMSG_ERROR_FRAME | Canlib.canMSGERR_STUFF),
                    Array.Empty<byte>(), TimestampMs: 1_000_000),
            };

            var service = new KvaserCanService(_logMock.Object);
            var (_, rt, rtCts) = InjectChannel(service);
            InjectFrameReader(service, script, this);

            var errors = new ConcurrentBag<CanBusError>();
            service.BusError += (_, error) => errors.Add(error);

            await AsyncStartReceive(service, 0, rtCts.Token);
            var rxTask = GetReceiveTask(rt);
            if (rxTask != null) await rxTask.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(TimeSpan.FromMilliseconds(200));

            var errorFrame = errors.Single(e => e.Kind == CanBusErrorKind.ErrorFrame);
            errorFrame.ErrorFrameKind.Should().Be(CanErrorFrameKind.Stuff,
                "单类型错误帧条目必须按原样上报");
            errorFrame.RawMessageFlags.Should().Be(
                (uint)(Canlib.canMSG_ERROR_FRAME | Canlib.canMSGERR_STUFF));
        }

        [Fact]
        public void IsPlausibleErrorFrame_RejectsImpossibleCombinations()
        {
            int ef = (int)Canlib.canMSG_ERROR_FRAME;

            IsPlausibleErrorFrame(ef).Should().BeTrue("实测真实 ACK 错误帧仅置位 ERROR_FRAME");
            IsPlausibleErrorFrame(ef | (int)Canlib.canMSGERR_STUFF).Should().BeTrue();
            IsPlausibleErrorFrame(ef | (int)Canlib.canMSGERR_OVERRUN).Should().BeTrue("overrun 位与错误类型正交");
            IsPlausibleErrorFrame(ef | (int)Canlib.canMSGERR_BIT0 | (int)Canlib.canMSGERR_BIT1)
                .Should().BeTrue("canMSGERR_BIT(0xC000) 是便捷值");

            IsPlausibleErrorFrame(ef | (int)Canlib.canMSGERR_STUFF | (int)Canlib.canMSGERR_FORM)
                .Should().BeFalse("单个错误帧只能对应一种错误类型");
            IsPlausibleErrorFrame(ef | (int)Canlib.canMSGERR_STUFF | (int)Canlib.canMSGERR_BIT1)
                .Should().BeFalse("位错误与填充错误互斥");
            IsPlausibleErrorFrame(ef | (int)Canlib.canFDMSG_FDF).Should().BeFalse("错误帧不是 CAN FD 数据帧");
            IsPlausibleErrorFrame(ef | (int)Canlib.canMSG_SINGLE_SHOT).Should().BeFalse("SINGLE_SHOT 仅用于发送");
            IsPlausibleErrorFrame(ef | (int)Canlib.canMSG_ABL).Should().BeFalse("ABL 必须伴随 TXNACK");
            IsPlausibleErrorFrame(ef | (int)Canlib.canMSG_LOCAL_TXACK).Should().BeFalse("LOCAL_TXACK 必须伴随 TXACK");
            IsPlausibleErrorFrame(unchecked((int)0x55833EAC)).Should().BeFalse("实测驱动异常条目");
        }

        private static bool IsPlausibleErrorFrame(int flags)
        {
            var method = typeof(KvaserCanService).GetMethod("IsPlausibleErrorFrame",
                BindingFlags.Static | BindingFlags.NonPublic)!;
            return (bool)method.Invoke(null, [flags])!;
        }

        private static long GetMalformedErrorEntries(object rt) =>
            (long)rt.GetType().GetField("MalformedErrorEntries")!.GetValue(rt)!;

        private static long GetMalformedMessages(object rt) =>
            (long)rt.GetType().GetField("MalformedMessages")!.GetValue(rt)!;

        private static long GetCounter(object rt, string fieldName) =>
            (long)rt.GetType().GetField(fieldName)!.GetValue(rt)!;

        [Fact]
        public async Task StartReceiveHardwareAsync_EntryWithoutFormatBits_IsDroppedAndCounted()
        {
            // 实测 20261203_092817489：09:28:41 收到 flags=0x0 id=0x0 dlc=0 ts=126 的条目，
            // 既无 STD 也无 EXT，却被投递为 0x000 报文（旧校验未要求格式位）。
            var script = new[]
            {
                new ScriptedFrame(0x000, 0, 0x0, Array.Empty<byte>(), TimestampMs: 126),
            };

            var service = new KvaserCanService(_logMock.Object);
            var (_, rt, rtCts) = InjectChannel(service);
            InjectFrameReader(service, script, this);

            var received = new ConcurrentBag<uint>();
            service.AttachObserver(ObserverExtensions.CreateMessageObserver(
                "no-format", (_, msg) => received.Add(msg.Id)));

            await AsyncStartReceive(service, 0, rtCts.Token);
            var rxTask = GetReceiveTask(rt);
            if (rxTask != null) await rxTask.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(TimeSpan.FromMilliseconds(200));

            received.Should().BeEmpty("缺少 STD/EXT 格式位的条目不是有效报文");
            GetCounter(rt, "MalformedMessages").Should().Be(1);
        }

        [Fact]
        public async Task StartReceiveHardwareAsync_TimestampRegressionEntry_IsDeliveredWithArrivalTime()
        {
            // 实测 20261203_095432121：flags=0x30002 id=0x5FF dlc=64 ts=164，而上一帧 ts=4769931，
            // 字段完全合法、仅驱动时间戳瞬间回跳。改为用到达时刻修正后投递，不丢真实数据。
            var script = new[]
            {
                new ScriptedFrame(0x123, 1, (int)Canlib.canMSG_STD, new byte[] { 0xAA }, TimestampMs: 10_000_000),
                new ScriptedFrame(0x5FF, 64, (int)(Canlib.canMSG_STD | Canlib.canFDMSG_FDF), new byte[64], TimestampMs: 164),
            };

            var service = new KvaserCanService(_logMock.Object);
            var (_, rt, rtCts) = InjectChannel(service);
            InjectFrameReader(service, script, this);

            var received = new ConcurrentQueue<(uint Id, long Time)>();
            service.AttachObserver(ObserverExtensions.CreateMessageObserver(
                "ts-regress", (_, msg) => received.Enqueue((msg.Id, msg.TimestampUs))));

            await AsyncStartReceive(service, 0, rtCts.Token);
            var rxTask = GetReceiveTask(rt);
            if (rxTask != null) await rxTask.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(TimeSpan.FromMilliseconds(200));

            var frames = received.ToArray();
            frames.Should().HaveCount(2, "时间戳回跳的真实帧必须保留");
            frames[0].Id.Should().Be(0x123u);
            frames[1].Id.Should().Be(0x5FFu);
            frames[1].Time.Should().BeGreaterThanOrEqualTo(frames[0].Time, "修正后的时间应为到达时刻");
            GetCounter(rt, "TimestampCorrections").Should().Be(1);
        }

        [Fact]
        public async Task StartReceiveHardwareAsync_ZeroTimestampMessage_IsDroppedAndCounted()
        {
            // 实测 20261203_090819787：驱动异常条目 flags=0x7 id=0x2 dlc=0 ts=0；
            // 正常运行中硬件时间戳不会为 0（同日志所有有效帧 ts≥149793），ts=0 的普通条目必须丢弃，
            // 否则会以合法小 ID 混入报文列表（例如 0x000/0x003）。
            var script = new[]
            {
                new ScriptedFrame(0x123, 1, (int)Canlib.canMSG_STD, new byte[] { 0xAA }, TimestampMs: 0),
            };

            var service = new KvaserCanService(_logMock.Object);
            var (_, rt, rtCts) = InjectChannel(service);
            InjectFrameReader(service, script, this);

            var received = new ConcurrentBag<uint>();
            service.AttachObserver(ObserverExtensions.CreateMessageObserver(
                "zero-ts", (_, msg) => received.Add(msg.Id)));

            await AsyncStartReceive(service, 0, rtCts.Token);
            var rxTask = GetReceiveTask(rt);
            if (rxTask != null) await rxTask.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(TimeSpan.FromMilliseconds(200));

            received.Should().BeEmpty("时间戳为 0 的条目属于驱动异常条目，不能投递");
            GetCounter(rt, "MalformedMessages").Should().Be(1);
            GetCounter(rt, "InvalidTimestampMessages").Should().Be(1);
        }

        [Fact]
        public async Task StartReceiveHardwareAsync_UndefinedMessageEntry_IsDroppedAndCounted()
        {
            // 实测日志 20261203_083621087：08:37:58 一条 flags=0xE08BE4D0、id=0x0 的普通条目
            // 同时触发了 NERR(ControllerStatus) 与“消息标志包含错误位”两条事件。
            // 该 flags 含未定义位(0x80000000/0x00800000)与 STUFF/FORM/CRC/位错误位，且无 ERROR_FRAME，
            // 属于驱动异常条目，必须整体丢弃，不能产生任何事件，也不能投递为报文。
            var script = new[]
            {
                new ScriptedFrame(0, 0, unchecked((int)0xE08BE4D0), Array.Empty<byte>(),
                    TimestampMs: 92_119_123),
            };

            var service = new KvaserCanService(_logMock.Object);
            var (_, rt, rtCts) = InjectChannel(service);
            InjectFrameReader(service, script, this);

            var received = new ConcurrentBag<uint>();
            var errors = new ConcurrentBag<CanBusError>();
            service.AttachObserver(ObserverExtensions.CreateMessageObserver(
                "undefined-msg", (_, msg) => received.Add(msg.Id)));
            service.BusError += (_, error) => errors.Add(error);

            await AsyncStartReceive(service, 0, rtCts.Token);
            var rxTask = GetReceiveTask(rt);
            if (rxTask != null) await rxTask.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(TimeSpan.FromMilliseconds(200));

            received.Should().BeEmpty("字段未定义的条目不是有效报文");
            errors.Should().BeEmpty("字段未定义的条目不得产生 NERR/消息错误事件");
            GetMalformedMessages(rt).Should().Be(1, "丢弃条目需要计数，便于与 errFrame 对账");
        }

        [Fact]
        public void IsPlausibleMessage_RejectsContradictoryDriverEntries()
        {
            int std = (int)Canlib.canMSG_STD;
            int ext = (int)Canlib.canMSG_EXT;
            int rtr = (int)Canlib.canMSG_RTR;
            int fdf = (int)Canlib.canFDMSG_FDF;
            int txAck = (int)Canlib.canMSG_TXACK;
            int txRq = (int)Canlib.canMSG_TXRQ;
            int txNack = (int)Canlib.canMSG_TXNACK;
            int abl = (int)Canlib.canMSG_ABL;
            int localTxAck = (int)Canlib.canMSG_LOCAL_TXACK;

            IsPlausibleMessage(std, 0x123).Should().BeTrue();
            IsPlausibleMessage(ext, 0x18DAF100).Should().BeTrue();
            IsPlausibleMessage(0, 0x7FF).Should().BeFalse("实测 flags=0x0 id=0x0 为驱动异常条目，不能缺少格式位");

            IsPlausibleMessage(std | ext, 0x123).Should().BeFalse("STD/EXT 互斥");
            IsPlausibleMessage(rtr | fdf, 0x123).Should().BeFalse("RTR 不能与 CAN FD 并存");
            IsPlausibleMessage(txRq, 0x123).Should().BeFalse("TXRQ 必须伴随 TXACK/TXNACK/LOCAL_TXACK");
            IsPlausibleMessage(abl, 0x123).Should().BeFalse("ABL 必须伴随 TXNACK");
            IsPlausibleMessage(localTxAck, 0x123).Should().BeFalse("LOCAL_TXACK 必须伴随 TXACK");
            IsPlausibleMessage(std, 0x800).Should().BeFalse("标准帧 ID 上限 0x7FF");
            IsPlausibleMessage(ext, 0x20000000).Should().BeFalse("扩展帧 ID 上限 0x1FFFFFFF");

            IsPlausibleMessage(std | txRq | txAck, 0x123).Should().BeTrue();
            IsPlausibleMessage(std | txNack | abl, 0x123).Should().BeTrue();

            // 未定义/保留位：实测驱动异常条目出现过 0x80000000/0x40000000/0x00800000 等
            IsPlausibleMessage(std, 0x123).Should().BeTrue("合法条目不受新增规则影响");
            IsPlausibleMessage(unchecked((int)0x80000000), 0x123).Should().BeFalse("保留位不可出现");
            IsPlausibleMessage(0x00800000, 0x123).Should().BeFalse("FD 区未定义位不可出现");
            IsPlausibleMessage(std | (int)Canlib.canMSGERR_OVERRUN, 0x123)
                .Should().BeTrue("官方：overrun 位附加在溢出后第一条普通消息上");

            // 错误类型位只能随 ERROR_FRAME 上报（官方《Bus Errors》）
            IsPlausibleMessage(std | (int)Canlib.canMSGERR_STUFF, 0x123)
                .Should().BeFalse("普通消息不应携带填充错误位");
            IsPlausibleMessage(std | (int)Canlib.canMSGERR_CRC, 0x123)
                .Should().BeFalse("普通消息不应携带 CRC 错误位");
            IsPlausibleMessage(unchecked((int)0xE08BE4D0), 0x0)
                .Should().BeFalse("实测驱动异常条目：未定义位 + 错误类型位并存");
        }

        private static bool IsPlausibleMessage(int flags, int id)
        {
            var method = typeof(KvaserCanService).GetMethod("IsPlausibleMessage",
                BindingFlags.Static | BindingFlags.NonPublic)!;
            return (bool)method.Invoke(null, [flags, id])!;
        }

        // ──────────── P2-1：错误帧子类型解码（官方 canstat.h / 《Bus Errors》） ────────────

        private static (CanErrorFrameKind Subtype, bool IsTransmit, bool SubtypeInferred, string? Detail)
            ClassifyErrorFrame(int flags, uint errorFrameId)
        {
            var method = typeof(KvaserCanService).GetMethod("ClassifyErrorFrame",
                BindingFlags.Static | BindingFlags.NonPublic)!;
            return ((CanErrorFrameKind, bool, bool, string?))method
                .Invoke(null, [flags, errorFrameId])!;
        }

        private static (CanBusErrorKind Kind, CanErrorFrameKind Subtype)
            ClassifyMessageErrorFlags(int flags)
        {
            var method = typeof(KvaserCanService).GetMethod("ClassifyMessageErrorFlags",
                BindingFlags.Static | BindingFlags.NonPublic)!;
            return ((CanBusErrorKind, CanErrorFrameKind))method.Invoke(null, [flags])!;
        }

        [Fact]
        public void ClassifyErrorFrame_StuffAndCrc_AreDecodedAsFlags()
        {
            var result = ClassifyErrorFrame(
                (int)Canlib.canMSGERR_STUFF | (int)Canlib.canMSGERR_CRC, 0x123);

            result.Subtype.Should().Be(CanErrorFrameKind.Stuff | CanErrorFrameKind.Crc);
            result.IsTransmit.Should().BeFalse();
            result.SubtypeInferred.Should().BeFalse();
        }

        [Fact]
        public void ClassifyErrorFrame_Bit0OrBit1_IsBitError()
        {
            ClassifyErrorFrame((int)Canlib.canMSGERR_BIT0, 0x123).Subtype
                .Should().Be(CanErrorFrameKind.Bit);
            ClassifyErrorFrame((int)Canlib.canMSGERR_BIT1, 0x123).Subtype
                .Should().Be(CanErrorFrameKind.Bit);
        }

        [Fact]
        public void ClassifyMessageErrorFlags_OnlyOverrun_IsOverflowKind()
        {
            var result = ClassifyMessageErrorFlags(
                (int)Canlib.canMSGERR_HW_OVERRUN | (int)Canlib.canMSGERR_SW_OVERRUN);

            result.Kind.Should().Be(CanBusErrorKind.Overflow);
            result.Subtype.Should().Be(CanErrorFrameKind.Overrun);
        }

        [Fact]
        public void ClassifyErrorFrame_Sja1000AckSlot_MarksTransmitAck()
        {
            // 官方示例：错误帧 ID = 0x800 + 0xD9 → other type / TX / ACK 槽
            var result = ClassifyErrorFrame((int)Canlib.canMSG_ERROR_FRAME, 0x8D9);

            result.Subtype.Should().Be(CanErrorFrameKind.Ack);
            result.IsTransmit.Should().BeTrue("0xD9 的 bit5=0 表示发送方向");
            result.SubtypeInferred.Should().BeFalse("官方错误码解码结果不是推断值");
            result.Detail.Should().Contain("ACK 槽");
        }

        [Fact]
        public void ClassifyErrorFrame_Sja1000BitError_IsDecoded()
        {
            var result = ClassifyErrorFrame((int)Canlib.canMSG_ERROR_FRAME, 0x800);

            result.Subtype.Should().Be(CanErrorFrameKind.Bit);
            result.IsTransmit.Should().BeTrue();
            result.SubtypeInferred.Should().BeFalse();
        }

        [Fact]
        public void ClassifyErrorFrame_BusErrMask_ExpandsToAllBusErrorSubtypes()
        {
            // 包装层 canMSGERR_BUSERR = STUFF|FORM|CRC|BIT0|BIT1 的组合掩码（0xF800），不是方向标志
            var result = ClassifyErrorFrame((int)Canlib.canMSGERR_BUSERR, 0x123);

            result.Subtype.Should().Be(
                CanErrorFrameKind.Stuff | CanErrorFrameKind.Form | CanErrorFrameKind.Crc
                | CanErrorFrameKind.Bit);
            result.IsTransmit.Should().BeFalse();
        }

        [Fact]
        public void ClassifyErrorFrame_NoSubtype_FallsBackToInferredOther_AndIgnoresTxnack()
        {
            // CANlib 没有 ACK 子类型位；非 SJA1000 错误码 + 无子类型位时只能标为未细分。
            // TXNACK 只用于 SINGLE_SHOT（本适配层未启用），不得作为方向判据。
            var result = ClassifyErrorFrame(
                (int)Canlib.canMSG_ERROR_FRAME | (int)Canlib.canMSG_TXNACK, 0x123);

            result.Subtype.Should().Be(CanErrorFrameKind.Other);
            result.SubtypeInferred.Should().BeTrue();
            result.IsTransmit.Should().BeFalse("TX 方向只能来自 SJA1000 错误码或 canSTAT_TXERR");
        }

        [Fact]
        public void ClassifyErrorFrame_KnownSubtype_IsNotInferred()
        {
            ClassifyErrorFrame((int)Canlib.canMSGERR_CRC, 0x123).SubtypeInferred.Should().BeFalse();
            ClassifyErrorFrame((int)Canlib.canMSGERR_HW_OVERRUN, 0x123).SubtypeInferred.Should().BeFalse();
        }
    }
}
