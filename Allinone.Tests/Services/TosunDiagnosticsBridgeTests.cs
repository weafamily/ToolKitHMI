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
        // 独立的进程生命周期替身，不修改实际驱动的静态引用计数，不加载原生 DLL。
        private sealed class RuntimeFixture
        {
            private readonly object _lifetime = Activator.CreateInstance(typeof(TosunCanService)
                .GetNestedType("LibraryLifetime", BindingFlags.NonPublic)!)!;
            public readonly List<string> Calls = new();
            public string? FailAt;
            public bool FailRollback;

            public void Acquire() => _lifetime.GetType().GetMethod("Acquire")!.Invoke(_lifetime,
                [(Func<int>)(() => Step("init")), (Func<int>)(() => Step("add")),
                 (Func<int>)(() => Step("select")), (Action)FinalizeRuntime]);
            public void Release() => _lifetime.GetType().GetMethod("Release")!.Invoke(_lifetime, [(Action)FinalizeRuntime]);
            private int Step(string name)
            {
                Calls.Add(name);
                return name == FailAt ? 81 : 0;
            }
            private void FinalizeRuntime()
            {
                Calls.Add("finalize");
                if (FailRollback) throw new InvalidOperationException("finalize failed");
            }
        }

        [Theory]
        [InlineData("init", "init")]
        [InlineData("add", "init,add,finalize")]
        [InlineData("select", "init,add,select,finalize")]
        public void InitFailure_ReleasesOnlyAcquiredRuntime_ThenAllowsSharedRetry(string step, string expected)
        {
            var runtime = new RuntimeFixture { FailAt = step };
            var ex = Assert.Throws<TargetInvocationException>(runtime.Acquire);
            Assert.IsType<CanServiceException>(ex.InnerException).ErrorCode.Should().Be(81);
            runtime.Calls.Should().Equal(expected.Split(','));

            runtime.Calls.Clear();
            runtime.FailAt = null;
            runtime.Acquire();
            runtime.Acquire();
            runtime.Release();
            runtime.Calls.Should().Equal("init", "add", "select");
            runtime.Release();
            runtime.Calls.Should().Equal("init", "add", "select", "finalize");
        }

        [Fact]
        public void RollbackFailure_ReportsBothErrors_AndRejectsAnotherNativeInit()
        {
            var runtime = new RuntimeFixture { FailAt = "select", FailRollback = true };
            var ex = Assert.Throws<TargetInvocationException>(runtime.Acquire);
            var causes = Assert.IsType<AggregateException>(ex.InnerException).InnerExceptions;
            Assert.IsType<CanServiceException>(causes[0]).ErrorCode.Should().Be(81);
            causes[1].Message.Should().Be("finalize failed");
            Assert.IsType<InvalidOperationException>(Assert.Throws<TargetInvocationException>(runtime.Acquire).InnerException);
            runtime.Calls.Should().Equal("init", "add", "select", "finalize");
        }

        [Fact]
        public void IdleLibraryUser_DisposeDoesNotDisconnectOwnerOrAllowPrematureTakeover()
        {
            var type = typeof(TosunCanService);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var channels = type.GetField("_channels", flags)!;
            var channelCtxType = type.GetNestedType("ChannelCtx", BindingFlags.NonPublic)!;
            TosunCanService Create()
            {
                var service = (TosunCanService)RuntimeHelpers.GetUninitializedObject(type);
                channels.SetValue(service, Activator.CreateInstance(channels.FieldType));
                // 构造器被跳过：显式补齐无锁通道快照，断开/清理路径会写入该数组。
                type.GetField("_channelSlots", flags)!.SetValue(service,
                    Array.CreateInstance(channelCtxType, CanLimits.MaxChannelNumber + 1));
                type.GetField("_chLock", flags)!.SetValue(service, new object());
                type.GetField("_connectionToken", flags)!.SetValue(service, new object());
                type.GetField("_ownsLibraryReference", flags)!.SetValue(service, true);
                return service;
            }

            var owner = Create();
            var idle = Create();
            var next = Create();
            int disconnects = 0, releases = 0;
            var reserve = type.GetMethod("ReserveConnection", flags)!;
            var dispose = type.GetMethod("DisposeHardwareResources", flags)!;
            object[] cleanup = [(Func<int>)(() => { disconnects++; return 0; }), (Action)(() => releases++)];
            reserve.Invoke(owner, null);
            type.GetField("_isGloballyConnected", flags)!.SetValue(owner, true);
            try
            {
                dispose.Invoke(idle, cleanup);
                disconnects.Should().Be(0);
                releases.Should().Be(1);
                Assert.IsType<CanServiceException>(Assert.Throws<TargetInvocationException>(
                    () => reserve.Invoke(next, null)).InnerException);
            }
            finally { dispose.Invoke(owner, cleanup); }
            disconnects.Should().Be(1);
            releases.Should().Be(2);
            reserve.Invoke(next, null);
            dispose.Invoke(next, cleanup);
            disconnects.Should().Be(1);
        }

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
            // 构造器被跳过：显式补齐无锁通道快照（DisconnectChannelCore 会写入该数组）。
            type.GetField("_channelSlots", flags)!.SetValue(service,
                Array.CreateInstance(type.GetNestedType("ChannelCtx", BindingFlags.NonPublic)!,
                    CanLimits.MaxChannelNumber + 1));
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
        public async Task Unconnected_QueriesReturnUnknownAndNull()
        {
            if (NativeCanTestGate.SkipNativeServices) return;

            using var service = new TosunCanService();

            (await service.AsyncGetBusState(0)).Should().Be(CanBusState.Unknown);
            (await service.AsyncGetErrorCounters(0)).Should().BeNull();
        }

        [Fact]
        public void ErrorCounters_AllowUnknownReceiveCounter()
        {
            var counters = new CanErrorCounters(Tec: 12);

            counters.Tec.Should().Be(12);
            counters.Rec.Should().BeNull("只有 TEC 时 REC 必须保持未知，不能伪造成 0");
            counters.Overrun.Should().BeNull("未读取到溢出统计时必须保持未知，不能伪造成 0");
        }

        [Fact]
        public void DeriveStateFromCounters_UsesErrorCounterThresholds()
        {
            var method = typeof(TosunCanService).GetMethod(
                "DeriveStateFromCounters", BindingFlags.NonPublic | BindingFlags.Static)!;
            CanBusState Derive(CanErrorCounters? counters) =>
                (CanBusState)method.Invoke(null, new object?[] { counters })!;

            Derive(null).Should().Be(CanBusState.Unknown);
            Derive(new CanErrorCounters(null, null)).Should().Be(CanBusState.Unknown, "TEC/REC 都未知时不猜");
            Derive(new CanErrorCounters(0, 0)).Should().Be(CanBusState.ErrorActive);
            Derive(new CanErrorCounters(96, 0)).Should().Be(CanBusState.ErrorWarning);
            Derive(new CanErrorCounters(0, 128)).Should().Be(CanBusState.ErrorPassive);
            Derive(new CanErrorCounters(255, 0)).Should().Be(CanBusState.BusOff);
        }

        [Fact]
        public async Task ErrorFrameCount_IsPerChannel_AndResetIsIsolated()
        {
            if (NativeCanTestGate.SkipNativeServices) return;

            using var service = new TosunCanService();
            var type = typeof(TosunCanService);
            type.GetField("_isGloballyConnected", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(service, true);
            var handle = type.GetMethod("HandleErrorFrame", BindingFlags.NonPublic | BindingFlags.Instance)!;

            var captured = new List<CanBusError>();
            service.BusError += (_, error) => captured.Add(error);

            handle.Invoke(service, new object[] { 0, 0xFFFFFFFFu, (byte)0, (byte)0x80, 0L });
            handle.Invoke(service, new object[] { 0, 0xFFFFFFFFu, (byte)0, (byte)0x80, 0L });
            handle.Invoke(service, new object[] { 1, 0xFFFFFFFFu, (byte)0, (byte)0x80, 0L });
            handle.Invoke(service, new object[] { 0, 0xFFFFFFFFu, (byte)0, (byte)0x81, 0L });

            captured.Should().HaveCount(4);
            captured[0].RawMessageFlags.Should().Be(0x80, "错误日志必须保留官方 FProperties 的 0x80 标志");
            captured[0].IsTransmitError.Should().BeFalse("0x80 的方向位为 0，属于 RX");
            captured[3].RawMessageFlags.Should().Be(0x81);
            captured[3].IsTransmitError.Should().BeTrue("0x81 的方向位为 1，属于本节点 TX");

            (await service.AsyncGetErrorFrameCount(0)).Should().Be(3, "CH0 独立累计（RX 2 + TX 1）");
            (await service.AsyncGetErrorFrameCount(1)).Should().Be(1, "CH1 不得被 CH0 的计数污染");

            type.GetMethod("ResetErrorFrameCount", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(service, new object[] { 0 });

            (await service.AsyncGetErrorFrameCount(0)).Should().Be(0, "只重置 CH0");
            (await service.AsyncGetErrorFrameCount(1)).Should().Be(1, "CH1 不受 CH0 重置影响");
        }
    }
}
