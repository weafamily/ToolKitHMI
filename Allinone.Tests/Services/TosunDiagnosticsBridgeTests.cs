using System.Reflection;
using System.Runtime.CompilerServices;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Hardware;
using FluentAssertions;
using TSMaster;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 阶段 2B 方案 A：TOSUN 内部系统变量桥接的降级契约。
    /// 未连接/未探测到变量时不得声明诊断能力，查询返回 Unknown/null，且不影响既有能力。
    /// </summary>
    public class TosunDiagnosticsBridgeTests
    {
        [Fact]
        public void Disconnect_NativeFailure_RetainsContextUntilConfirmedRetry()
        {
            var type = typeof(TosunCanService);
            var service = (TosunCanService)RuntimeHelpers.GetUninitializedObject(type);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var channelsField = type.GetField("_channels", flags)!;
            var channels = (System.Collections.IDictionary)Activator.CreateInstance(channelsField.FieldType)!;
            channels[0] = Activator.CreateInstance(type.GetNestedType("ChannelCtx", BindingFlags.NonPublic)!)!;
            channelsField.SetValue(service, channels);
            type.GetField("_chLock", flags)!.SetValue(service, new object());
            var connected = type.GetField("_isGloballyConnected", flags)!;
            connected.SetValue(service, true);
            var disconnect = type.GetMethod("DisconnectChannelCore", flags)!;

            Action fail = () => disconnect.Invoke(service, [0, (Func<int>)(() => 81)]);
            var error = fail.Should().Throw<TargetInvocationException>().Which.InnerException;
            error.Should().BeOfType<CanServiceException>().Which.ErrorCode.Should().Be(81);
            channels.Contains(0).Should().BeTrue();
            connected.GetValue(service).Should().Be(true);
            disconnect.Invoke(service, [0, (Func<int>)(() => 0)]);
            channels.Count.Should().Be(0);
            connected.GetValue(service).Should().Be(false);
        }

        [Fact]
        public void UsbRemoval_UnregisterFails_RetriesSameDelegateWithoutDoubleRegistration()
        {
            // 不执行驱动构造函数；只验证委托与厂商返回码，不加载运行库或连接设备。
            var service = (TosunCanService)RuntimeHelpers.GetUninitializedObject(typeof(TosunCanService));
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var register = typeof(TosunCanService).GetMethod("RegisterUsbRemovalEvent", flags)!;
            var remove = typeof(TosunCanService).GetMethod("UnregisterUsbRemovalEvent", flags)!;
            TOnUSBPlugEvent? original = null;
            int registrations = 0;
            Func<TOnUSBPlugEvent, int> add = cb => { registrations++; original = cb; return 0; };
            Func<TOnUSBPlugEvent, int> fail = _ => 1;
            Func<TOnUSBPlugEvent, int> success = cb => { cb.Should().BeSameAs(original); return 0; };
            register.Invoke(service, [add]);
            try
            {
                remove.Invoke(service, [fail]).Should().Be(false);
                register.Invoke(service, [add]);
                registrations.Should().Be(1);
            }
            finally { remove.Invoke(service, [success]).Should().Be(true); }
        }

        [Fact]
        public void Unconnected_DoesNotDeclareDiagnosticsCapabilities()
        {
            if (NativeCanTestGate.SkipNativeServices) return;

            using var service = new TosunCanService();

            service.Capabilities.Supports(CanCapabilities.BusState).Should().BeFalse(
                "未连接、未探测到 StatisticsCAN 系统变量时不得声明 BusState");
            service.Capabilities.Supports(CanCapabilities.ErrorCounters).Should().BeFalse(
                "未探测到错误计数变量时不得声明 ErrorCounters");
        }

        [Fact]
        public void Unconnected_StillDeclaresBaselineCapabilities()
        {
            if (NativeCanTestGate.SkipNativeServices) return;

            using var service = new TosunCanService();

            service.Capabilities.Supports(CanCapabilities.ClassicCan).Should().BeTrue();
            service.Capabilities.Supports(CanCapabilities.BusUsage).Should().BeTrue();
            service.Capabilities.Supports(CanCapabilities.ErrorFrameCount).Should().BeTrue();
        }

        [Fact]
        public void Unconnected_QueriesReturnUnknownAndNull()
        {
            if (NativeCanTestGate.SkipNativeServices) return;

            using var service = new TosunCanService();

            service.GetBusStateAsync(0).GetAwaiter().GetResult().Should().Be(CanBusState.Unknown);
            service.GetErrorCountersAsync(0).GetAwaiter().GetResult().Should().BeNull();
        }

        [Fact]
        public void ErrorCounters_AllowUnknownReceiveCounter()
        {
            var counters = new CanErrorCounters(Tec: 12);

            counters.Tec.Should().Be(12);
            counters.Rec.Should().BeNull("只有 TEC 时 REC 必须保持未知，不能伪造成 0");
            counters.Overrun.Should().Be(0);
        }
    }
}
