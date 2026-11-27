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
        private sealed record ScriptedFrame(int Id, int Dlc, int Flags, byte[] Data);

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
            timestamp = 1_000_000;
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
    }
}
