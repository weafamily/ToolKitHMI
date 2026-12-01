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

        private static async Task StartReceiveAsync(KvaserCanService service, int channel, CancellationToken ct)
        {
            var method = typeof(KvaserCanService).GetMethod("StartReceiveHardwareAsync",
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
            await service.StartReceiveAsync(0);
            await service.StopReceiveAsync(0);

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            Func<int, int, byte[], int, int, Canlib.canStatus> write = (_, _, _, _, _) => Canlib.canStatus.canOK;
            typeof(KvaserCanService).GetField("_writeFrame", flags)!.SetValue(service, write);
            var transmit = typeof(KvaserCanService).GetMethod("OnTransmitAsync", flags,
                [typeof(int), typeof(CanMessage), typeof(CancellationToken)])!;
            var tx = (Task<TransmitResult>)transmit.Invoke(service,
                [0, new CanMessage(0, 0, 1, new byte[] { 1 }, CanDirectionType.Tx), CancellationToken.None])!;
            (await tx).Success.Should().BeTrue();
            var received = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
            service.AttachObserver(ObserverExtensions.CreateMessageObserver("restart", (_, m) => received.TrySetResult(m.Id)));
            _script!.Enqueue(new ScriptedFrame(0x321, 0, Canlib.canMSG_STD, []));
            await service.StartReceiveAsync(0);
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

            await StartReceiveAsync(service, 0, rtCts.Token);
            await GetReceiveTask(rt)!.WaitAsync(TimeSpan.FromSeconds(5));
            var timestamps = await Task.WhenAll(error.Task, data.Task).WaitAsync(TimeSpan.FromSeconds(5));
            (timestamps[1] - timestamps[0]).Should().Be(100_000);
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

            await StartReceiveAsync(service, 0, rtCts.Token);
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

            await StartReceiveAsync(service, 0, rtCts.Token);
            await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await GetReceiveTask(rt)!.WaitAsync(TimeSpan.FromSeconds(5));

            var timestamps = received.ToArray();
            (timestamps[1] - timestamps[0]).Should().Be(1_000, "32 位计数跨回绕后仍是 100 tick × 10µs");
        }

        [Fact]
        public async Task StartReceiveHardwareAsync_NerrStatusFrame_Dropped_NoIllegalCanId()
        {
            // 复现线上 bug：Bus Off 期间 Kvaser 抛出 NERR 状态帧，曾被当作普通 STD 帧入 UI，
            // 解析出非法 ID 0x1D（STD/Rx/DLC=8/全 00）。该帧必须被丢弃，不进入报文列表。
            var script = new[]
            {
                new ScriptedFrame(0x1D, 8,
                    (int)(Canlib.canMSG_NERR | Canlib.canMSG_STD), new byte[8]),
            };

            var service = new KvaserCanService(_logMock.Object);
            var (_, rt, rtCts) = InjectChannel(service);
            InjectFrameReader(service, script, this);

            var received = new ConcurrentBag<uint>();
            service.AttachObserver(ObserverExtensions.CreateMessageObserver(
                "nerr-test",
                (_, msg) => received.Add(msg.Id)));

            await StartReceiveAsync(service, 0, rtCts.Token);
            var rxTask = GetReceiveTask(rt);
            if (rxTask != null) await rxTask.WaitAsync(TimeSpan.FromSeconds(5));

            // 派发循环在独立后台任务；NERR 帧被丢弃后无消息入队，短暂等待确保稳态
            await Task.Delay(TimeSpan.FromMilliseconds(200));

            received.Should().BeEmpty("NERR 状态帧（0x1D 非法 CAN ID）必须被丢弃，不进入 UI");
        }

        [Fact]
        public async Task StartReceiveHardwareAsync_MixedFrames_OnlyNormalForwarded()
        {
            var script = new[]
            {
                new ScriptedFrame(0x7E8, 8, (int)Canlib.canMSG_STD, new byte[8]),                          // 正常 STD → 通过
                new ScriptedFrame(0x1D, 8, (int)(Canlib.canMSG_NERR | Canlib.canMSG_STD), new byte[8]),    // NERR → 丢弃
                new ScriptedFrame(0x7FF, 8, (int)Canlib.canMSG_ERROR_FRAME, new byte[8]),                  // 错误帧 → 丢弃
                new ScriptedFrame(0x7FF, 8, (int)Canlib.canMSGERR_OVERRUN, new byte[8]),                   // 错误掩码 → 丢弃
                new ScriptedFrame(0x7FF, 8, (int)Canlib.canMSG_TXACK, new byte[8]),                        // TXACK → 以 Tx 方向投递
                new ScriptedFrame(0x7E8, 64, (int)(Canlib.canFDMSG_FDF | Canlib.canMSG_STD), new byte[64]), // 正常 FD → 通过
                new ScriptedFrame(0x18DAF100, 8, (int)Canlib.canMSG_EXT, new byte[8]),                     // 正常 EXT → 通过
            };

            var service = new KvaserCanService(_logMock.Object);
            var (_, rt, rtCts) = InjectChannel(service);
            InjectFrameReader(service, script, this);

            var received = new ConcurrentBag<(uint Id, bool IsCanFd, CanDirectionType Direction)>();
            var completion = new TaskCompletionSource<bool>();
            const int expected = 4;
            service.AttachObserver(ObserverExtensions.CreateMessageObserver(
                "mixed-test",
                (_, msg) =>
                {
                    received.Add((msg.Id, msg.IsCanFd, msg.Direction));
                    if (received.Count >= expected) completion.TrySetResult(true);
                }));

            await StartReceiveAsync(service, 0, rtCts.Token);
            var rxTask = GetReceiveTask(rt);
            if (rxTask != null) await rxTask.WaitAsync(TimeSpan.FromSeconds(5));

            // 等待异步派发投递完 3 帧正常报文
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));

            received.Should().HaveCount(expected, "3 帧正常报文 + 1 帧 TXACK 回显应进入业务链路");
            received.Select(i => i.Id).Should().NotContain(0x1Du, "NERR 状态帧（0x1D）必须被丢弃");
            received.Should().Contain(i => i.Id == 0x7E8u && i.IsCanFd == false, "经典 CAN STD 帧应保留");
            received.Should().Contain(i => i.Id == 0x7E8u && i.IsCanFd == true, "CAN FD 帧应保留");
            received.Should().Contain(i => i.Id == 0x18DAF100u, "扩展帧应保留");
            received.Should().Contain(i => i.Id == 0x7FFu && i.Direction == CanDirectionType.Tx,
                "TXACK 回显帧必须以 Tx 方向投递，供 UI 显示真实发送时刻");
            received.Count(i => i.Direction == CanDirectionType.Rx).Should()
                .Be(3, "正常接收帧方向必须仍为 Rx");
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

            await StartReceiveAsync(service, 0, rtCts.Token);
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

            await StartReceiveAsync(service, 0, rtCts.Token);
            var rxTask = GetReceiveTask(rt);
            if (rxTask != null) await rxTask.WaitAsync(TimeSpan.FromSeconds(5));

            var received = await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
            received.Id.Should().Be(0x456u);
            received.IsRemoteFrame.Should().BeTrue("RTR 标志必须映射为远程帧");
            received.DataLength.Should().Be(0, "远程帧不携带数据段");
            received.Dlc.Should().Be(8, "远程帧 DLC 表示请求的数据长度，不得被抹成 0");
        }

        [Fact]
        public async Task StartReceiveHardwareAsync_RtrFdFrame_Dropped_AndBusErrorRaised()
        {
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

            var busError = new TaskCompletionSource<CanBusError>(TaskCreationOptions.RunContinuationsAsynchronously);
            service.BusError += (_, e) => busError.TrySetResult(e);

            await StartReceiveAsync(service, 0, rtCts.Token);
            var rxTask = GetReceiveTask(rt);
            if (rxTask != null) await rxTask.WaitAsync(TimeSpan.FromSeconds(5));

            var error = await busError.Task.WaitAsync(TimeSpan.FromSeconds(5));
            error.Kind.Should().Be(CanBusErrorKind.ErrorFrame);
            error.Detail.Should().Contain("RTR");
            received.Should().BeEmpty("RTR + FD 非法组合不得进入业务链路");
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

            await StartReceiveAsync(service, 0, rtCts.Token);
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

            await StartReceiveAsync(service, 0, rtCts.Token);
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

        // ──────────── P2-1：错误帧子类型解码 ────────────

        private static (CanBusErrorKind Kind, CanErrorFrameKind Subtype, bool IsTransmit, bool SubtypeInferred)
            ClassifyErrorFlags(int flags)
        {
            var method = typeof(KvaserCanService).GetMethod("ClassifyErrorFlags",
                BindingFlags.Static | BindingFlags.NonPublic)!;
            return ((CanBusErrorKind, CanErrorFrameKind, bool, bool))method.Invoke(null, new object[] { flags })!;
        }

        [Fact]
        public void ClassifyErrorFlags_Nerr_IsControllerStatus()
        {
            var result = ClassifyErrorFlags((int)Canlib.canMSG_NERR);
            result.Kind.Should().Be(CanBusErrorKind.ControllerStatus);
            result.Subtype.Should().Be(CanErrorFrameKind.None);
        }

        [Fact]
        public void ClassifyErrorFlags_StuffAndCrc_AreDecodedAsFlags()
        {
            var result = ClassifyErrorFlags((int)Canlib.canMSGERR_STUFF | (int)Canlib.canMSGERR_CRC);

            result.Kind.Should().Be(CanBusErrorKind.ErrorFrame);
            result.Subtype.Should().Be(CanErrorFrameKind.Stuff | CanErrorFrameKind.Crc);
            result.IsTransmit.Should().BeFalse();
        }

        [Fact]
        public void ClassifyErrorFlags_Bit0OrBit1_IsBitError()
        {
            ClassifyErrorFlags((int)Canlib.canMSGERR_BIT0).Subtype.Should().Be(CanErrorFrameKind.Bit);
            ClassifyErrorFlags((int)Canlib.canMSGERR_BIT1).Subtype.Should().Be(CanErrorFrameKind.Bit);
        }

        [Fact]
        public void ClassifyErrorFlags_OnlyOverrun_IsOverflowKind()
        {
            var result = ClassifyErrorFlags((int)Canlib.canMSGERR_HW_OVERRUN | (int)Canlib.canMSGERR_SW_OVERRUN);

            result.Kind.Should().Be(CanBusErrorKind.Overflow);
            result.Subtype.Should().Be(CanErrorFrameKind.Overrun);
        }

        [Fact]
        public void ClassifyErrorFlags_TxNack_MarksTransmitError()
        {
            var result = ClassifyErrorFlags((int)Canlib.canMSG_TXNACK | (int)Canlib.canMSGERR_CRC);

            result.Kind.Should().Be(CanBusErrorKind.ErrorFrame);
            result.Subtype.Should().Be(CanErrorFrameKind.Crc);
            result.IsTransmit.Should().BeTrue("canMSG_TXNACK 表示发送失败");
        }

        [Fact]
        public void ClassifyErrorFlags_BusErrMask_ExpandsToAllBusErrorSubtypes()
        {
            // 包装层 canMSGERR_BUSERR = STUFF|FORM|CRC|BIT0|BIT1 的组合掩码（0xF800），不是方向标志
            var result = ClassifyErrorFlags((int)Canlib.canMSGERR_BUSERR);

            result.Subtype.Should().Be(
                CanErrorFrameKind.Stuff | CanErrorFrameKind.Form | CanErrorFrameKind.Crc | CanErrorFrameKind.Bit);
            result.IsTransmit.Should().BeFalse();
        }

        [Fact]
        public void ClassifyErrorFlags_TxNackWithForm_KeepsBoth()
        {
            var result = ClassifyErrorFlags((int)Canlib.canMSGERR_FORM | (int)Canlib.canMSG_TXNACK);

            result.Subtype.Should().Be(CanErrorFrameKind.Form);
            result.IsTransmit.Should().BeTrue();
        }

        [Fact]
        public void ClassifyErrorFlags_NoSubtype_DefaultsToAckAndMarksInferred()
        {
            // CANlib 没有 ACK 子类型位，部分设备只回 canMSG_ERROR_FRAME；
            // 与 TOSUN 适配层同源处理：无细分时按 ACK/总线错误归类，并标记为推断值。
            var result = ClassifyErrorFlags((int)Canlib.canMSG_ERROR_FRAME);

            result.Kind.Should().Be(CanBusErrorKind.ErrorFrame);
            result.Subtype.Should().Be(CanErrorFrameKind.Ack);
            result.SubtypeInferred.Should().BeTrue();
        }

        [Fact]
        public void ClassifyErrorFlags_KnownSubtype_IsNotInferred()
        {
            ClassifyErrorFlags((int)Canlib.canMSGERR_CRC).SubtypeInferred.Should().BeFalse();
            ClassifyErrorFlags((int)Canlib.canMSGERR_HW_OVERRUN).SubtypeInferred.Should().BeFalse();
        }
    }
}
