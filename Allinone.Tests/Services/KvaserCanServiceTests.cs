using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Allinone.Services;
using Allinone.Services.Can.Hardware;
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

            return (service, rtCts, rtType, rt);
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
    }
}
