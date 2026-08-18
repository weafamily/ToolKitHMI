using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using ToolKitHMI.Services;
using ToolKitHMI.Services.Can.Hardware;
using Xunit;

namespace ToolKitHMI.Tests.Services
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
    }
}
