using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Hardware;
using Allinone.Services.Can.Manager;
using FluentAssertions;
using Moq;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 跨驱动能力声明契约（阶段 1）。
    /// <para>
    /// 契约：
    /// 1. 所有驱动实现都实现 <see cref="ICanCapabilityProvider"/>；
    /// 2. 必须声明 ClassicCan / ExtendedId；
    /// 3. 声明 CanFd 时必须同时声明 BitRateSwitch；
    /// 4. 适配层尚未实现的能力不得提前声明（当前无保留能力位），防止 UI 出现不可用开关；
    /// 5. Manager 对未实现能力接口的服务（含空对象）返回 None，不影响主路径；
    /// 6. 「声明即可用」（阶段 2D）：声明 BusState / ErrorCounters 后查询路径必须可调用
    ///    （不抛异常、返回值在定义域内），且 Manager 只在声明后转发查询。
    /// </para>
    /// </summary>
    public class CanCapabilityContractTests
    {
        /// <summary>
        /// 当前阶段明确未实现、不得声明的能力位：
        /// <see cref="CanCapabilities.HardwarePeriodicTx"/> 需要控制器/固件支持周期任务下沉，
        /// 现有适配层均为软件调度（声明 <see cref="CanCapabilities.PeriodicTx"/>），
        /// 待真实硬件周期通道落地后再打开，避免上层误以为节拍由硬件保证。
        /// </summary>
        private const CanCapabilities NotYetImplemented = CanCapabilities.HardwarePeriodicTx;

        public static IEnumerable<object[]> DriverTypes()
        {
            return typeof(ICanService).Assembly
                .GetTypes()
                .Where(t => t.IsClass && !t.IsAbstract && typeof(ICanService).IsAssignableFrom(t))
                .OrderBy(t => t.Name)
                .Select(t => new object[] { t });
        }

        [Theory]
        [MemberData(nameof(DriverTypes))]
        public void AllDrivers_ImplementCapabilityProvider(Type driverType)
        {
            if (NativeCanTestGate.ShouldSkip(driverType)) return;

            var (service, ownsInstance) = CreateDriver(driverType);
            try
            {
                service.Should().BeAssignableTo<ICanCapabilityProvider>(
                    $"{driverType.Name} 必须实现 ICanCapabilityProvider，供 UI 决定控件可用性");
            }
            finally
            {
                if (ownsInstance) service.Dispose();
            }
        }

        [Theory]
        [MemberData(nameof(DriverTypes))]
        public void AllDrivers_DeclareBaselineCapabilities(Type driverType)
        {
            if (NativeCanTestGate.ShouldSkip(driverType)) return;

            // 空对象（NullCanService）按设计不声明任何能力，不参与基线能力断言
            if (driverType.Name.Contains("Null", StringComparison.OrdinalIgnoreCase))
                return;

            var (service, ownsInstance) = CreateDriver(driverType);
            try
            {
                var capabilities = ((ICanCapabilityProvider)service).Capabilities;

                capabilities.Supports(CanCapabilities.ClassicCan).Should().BeTrue(
                    $"{driverType.Name} 至少应支持经典 CAN");
                capabilities.Supports(CanCapabilities.ExtendedId).Should().BeTrue(
                    $"{driverType.Name} 应支持 29 位扩展帧");

                if (capabilities.Supports(CanCapabilities.CanFd))
                {
                    capabilities.Supports(CanCapabilities.BitRateSwitch).Should().BeTrue(
                        $"{driverType.Name} 声明了 CAN FD，应同时声明 BRS（当前实现路径成对提供）");
                }
            }
            finally
            {
                if (ownsInstance) service.Dispose();
            }
        }

        [Theory]
        [MemberData(nameof(DriverTypes))]
        public void AllDrivers_DoNotOverClaimUnimplementedCapabilities(Type driverType)
        {
            if (NativeCanTestGate.ShouldSkip(driverType)) return;

            var (service, ownsInstance) = CreateDriver(driverType);
            try
            {
                var capabilities = ((ICanCapabilityProvider)service).Capabilities;
                (capabilities & NotYetImplemented).Should().Be(CanCapabilities.None,
                    $"{driverType.Name} 声明了尚未落地的能力位：{(capabilities & NotYetImplemented)}；" +
                    "能力位必须与已实现功能一致，功能落地后再开启");
            }
            finally
            {
                if (ownsInstance) service.Dispose();
            }
        }

        [Fact]
        public void VirtualBackend_DeclaresDiagnosticsCapabilities()
        {
            using var service = new VirtualCanService("capability-contract");
            service.Capabilities.Supports(CanCapabilities.BusUsage).Should().BeTrue();
            service.Capabilities.Supports(CanCapabilities.ErrorFrameCount).Should().BeTrue();
        }

        [Fact]
        public void VirtualBackend_DeclaresSoftwarePeriodicTxCapability()
        {
            using var service = new VirtualCanService("periodic-contract");
            service.Capabilities.Supports(CanCapabilities.PeriodicTx).Should().BeTrue(
                "Virtual 已实现驱动层软件周期调度，能力位必须声明");
            service.Capabilities.Supports(CanCapabilities.HardwarePeriodicTx).Should().BeFalse(
                "软件调度不等于硬件周期发送，不得声明 HardwarePeriodicTx");
            service.Should().BeAssignableTo<ICyclicTx>(
                "声明 PeriodicTx 后必须提供 ICyclicTx 实现");
        }

        /// <summary>
        /// 契约：声明软件周期发送（<see cref="CanCapabilities.PeriodicTx"/>）的驱动，
        /// 必须实现 <see cref="ICyclicTx"/>，否则 Manager 无法把 StartCyclic 转发下去。
        /// 硬件周期能力（<see cref="CanCapabilities.HardwarePeriodicTx"/>）不替代该要求。
        /// </summary>
        [Theory]
        [MemberData(nameof(DriverTypes))]
        public void DriversDeclaringPeriodicTx_ImplementCyclicTxInterface(Type driverType)
        {
            if (NativeCanTestGate.ShouldSkip(driverType)) return;

            var (service, ownsInstance) = CreateDriver(driverType);
            try
            {
                var capabilities = ((ICanCapabilityProvider)service).Capabilities;
                if (!capabilities.Supports(CanCapabilities.PeriodicTx))
                    return;

                service.Should().BeAssignableTo<ICyclicTx>(
                    $"{driverType.Name} 声明了 PeriodicTx（软件周期发送），必须实现 ICyclicTx");
            }
            finally
            {
                if (ownsInstance) service.Dispose();
            }
        }

        [Fact]
        public void VirtualBackend_DeclaresRemoteFrameCapability()
        {
            using var service = new VirtualCanService("rtr-contract");
            service.Capabilities.Supports(CanCapabilities.RemoteFrame).Should().BeTrue(
                "Virtual 已实现远程帧透传，能力位必须声明");
        }

        [Fact]
        public void VirtualBackend_DeclaresTxEchoCapability()
        {
            using var service = new VirtualCanService("tx-echo-contract");
            service.Capabilities.Supports(CanCapabilities.TxEcho).Should().BeTrue(
                "Virtual 已实现发送回显（本地回送 Tx 帧），能力位必须声明");
        }

        [Fact]
        public async System.Threading.Tasks.Task VirtualBackend_ListenOnly_DeclaresCapabilityAndRejectsTransmit()
        {
            using var service = new VirtualCanService("listen-only-contract");
            service.Capabilities.Supports(CanCapabilities.ListenOnly).Should().BeTrue(
                "Virtual 已实现 ListenOnly，能力位必须声明");

            var connected = await service.AsyncConnect(
                new CanChannelConfig(0, 500000, mode: CanChannelMode.ListenOnly));
            connected.Should().BeTrue();

            var frame = new CanMessage(
                0, 0, 0x123, new byte[] { 0x01 }, CanDirectionType.Tx, CanFrameFormat.CAN);

            (await service.AsyncTransmit(frame)).Should().BeFalse(
                "只听模式下发送入口必须拒绝");
            (await service.AsyncTransmitDetailed(frame)).Status.Should()
                .Be(CanSendStatus.NotSupported);
        }

        [Theory]
        [MemberData(nameof(DriverTypes))]
        public void DriversDeclaringDiagnostics_ImplementDiagnosticsInterface(Type driverType)
        {
            if (NativeCanTestGate.ShouldSkip(driverType)) return;

            var (service, ownsInstance) = CreateDriver(driverType);
            try
            {
                var capabilities = ((ICanCapabilityProvider)service).Capabilities;
                if (!capabilities.SupportsAny(CanCapabilities.BusState | CanCapabilities.ErrorCounters))
                    return;

                service.Should().BeAssignableTo<ICanDiagnostics>(
                    $"{driverType.Name} 声明了诊断能力位，必须实现 ICanDiagnostics，否则 Manager 无法转发查询");
            }
            finally
            {
                if (ownsInstance) service.Dispose();
            }
        }

        /// <summary>
        /// 「声明即可用」：能力位置位后，状态查询必须真实可调用。
        /// 未连接/尚未采样时允许返回 <see cref="CanBusState.Unknown"/>（<see cref="ICanDiagnostics"/>
        /// 约定的降级值），但不得抛异常或返回未定义的枚举值——否则 UI 拿到非法数据会渲染异常。
        /// </summary>
        [Theory]
        [MemberData(nameof(DriverTypes))]
        public async Task DeclaredBusState_QueryMustBeCallable(Type driverType)
        {
            if (NativeCanTestGate.ShouldSkip(driverType)) return;

            var (service, ownsInstance) = CreateDriver(driverType);
            try
            {
                var capabilities = ((ICanCapabilityProvider)service).Capabilities;
                if (!capabilities.Supports(CanCapabilities.BusState))
                    return;

                var state = await ((ICanDiagnostics)service).AsyncGetBusState(0);

                Enum.IsDefined(typeof(CanBusState), state).Should().BeTrue(
                    $"{driverType.Name} 声明了 BusState，查询必须返回定义的枚举值，实际为 {(int)state}");
            }
            finally
            {
                if (ownsInstance) service.Dispose();
            }
        }

        /// <summary>
        /// 「声明即可用」：声明 <see cref="CanCapabilities.ErrorCounters"/> 后查询不得抛异常，
        /// 返回的快照（可为 null）中各计数不得为负；TEC/REC 允许为 null 表示该方向未知。
        /// </summary>
        [Theory]
        [MemberData(nameof(DriverTypes))]
        public async Task DeclaredErrorCounters_QueryMustBeCallable(Type driverType)
        {
            if (NativeCanTestGate.ShouldSkip(driverType)) return;

            var (service, ownsInstance) = CreateDriver(driverType);
            try
            {
                var capabilities = ((ICanCapabilityProvider)service).Capabilities;
                if (!capabilities.Supports(CanCapabilities.ErrorCounters))
                    return;

                var counters = await ((ICanDiagnostics)service).AsyncGetErrorCounters(0);
                if (counters is not { } snapshot)
                    return;

                (snapshot.Tec ?? 0).Should().BeGreaterThanOrEqualTo(0,
                    $"{driverType.Name} 的 TEC 不得为负");
                (snapshot.Rec ?? 0).Should().BeGreaterThanOrEqualTo(0,
                    $"{driverType.Name} 的 REC 不得为负");
                if (snapshot.Overrun is { } overrun)
                    overrun.Should().BeGreaterThanOrEqualTo(0,
                        $"{driverType.Name} 的溢出计数不得为负");
            }
            finally
            {
                if (ownsInstance) service.Dispose();
            }
        }

        /// <summary>
        /// 「声明即可用」的正例：虚拟后端声明了诊断能力，注入的状态/计数器必须原样查出，
        /// 证明能力声明背后存在真实可用的查询实现，而不是为了点亮 UI 的空声明。
        /// </summary>
        [Fact]
        public async Task VirtualBackend_DeclaredDiagnostics_ReturnInjectedValues()
        {
            using var service = new VirtualCanService("capability-declared-usable");
            service.SetBusState(CanBusState.BusOff);
            service.SetErrorCounters(new CanErrorCounters(255, 0, 7));

            var capabilities = service.Capabilities;
            capabilities.Supports(CanCapabilities.BusState | CanCapabilities.ErrorCounters)
                .Should().BeTrue("虚拟后端声明了诊断能力");

            (await service.AsyncGetBusState(0)).Should().Be(CanBusState.BusOff);
            (await service.AsyncGetErrorCounters(0)).Should().Be(new CanErrorCounters(255, 0, 7));
        }

        /// <summary>
        /// 「声明即可用」的正例：虚拟后端声明的统计能力（总线负载 / 错误帧计数）必须返回具体值，
        /// 而不是 <c>-1</c> 哨兵（该哨兵是阶段 2B 之前"不支持"的隐式约定）。
        /// </summary>
        [Fact]
        public async Task VirtualBackend_DeclaredStatistics_ReturnConcreteValues()
        {
            using var service = new VirtualCanService("capability-stats-usable");
            service.SetBusLoad(12.5);
            service.InjectErrorFrames(3);

            service.Capabilities.Supports(CanCapabilities.BusUsage | CanCapabilities.ErrorFrameCount)
                .Should().BeTrue("虚拟后端声明了统计能力");

            (await service.AsyncGetBusLoad(0)).Should().Be(12.5);
            (await service.AsyncGetErrorFrameCount(0)).Should().Be(3);
        }

        /// <summary>
        /// Manager 只在驱动声明能力后转发查询，且返回值原样透传（不做二次映射/兜底）。
        /// </summary>
        [Fact]
        public async Task Manager_DeclaredDiagnostics_AreForwardedVerbatim()
        {
            var service = new Mock<ICanService>(MockBehavior.Loose);
            service.As<ICanCapabilityProvider>().SetupGet(p => p.Capabilities)
                .Returns(CanCapabilities.ClassicCan
                    | CanCapabilities.ExtendedId
                    | CanCapabilities.BusState
                    | CanCapabilities.ErrorCounters);
            service.As<ICanDiagnostics>()
                .Setup(d => d.AsyncGetBusState(3, It.IsAny<CancellationToken>()))
                .ReturnsAsync(CanBusState.ErrorWarning);
            service.As<ICanDiagnostics>()
                .Setup(d => d.AsyncGetErrorCounters(3, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new CanErrorCounters(96, 12, 1));

            var factory = new Mock<ICanServiceFactory>(MockBehavior.Loose);
            factory.Setup(f => f.GetOrCreate(It.IsAny<CanHardwareType>())).Returns(service.Object);
            using var manager = new CanServiceManager(factory.Object, null);

            (await manager.AsyncGetBusState(3)).Should().Be(CanBusState.ErrorWarning);
            (await manager.AsyncGetErrorCounters(3)).Should().Be(new CanErrorCounters(96, 12, 1));

            service.As<ICanDiagnostics>()
                .Verify(d => d.AsyncGetBusState(3, It.IsAny<CancellationToken>()), Times.Once,
                    "声明 BusState 后 Manager 必须转发查询");
            service.As<ICanDiagnostics>()
                .Verify(d => d.AsyncGetErrorCounters(3, It.IsAny<CancellationToken>()), Times.Once,
                    "声明 ErrorCounters 后 Manager 必须转发查询");
        }

        /// <summary>
        /// 未声明诊断能力时，Manager 不得调用查询（声明是唯一开关），直接返回降级值。
        /// 防止"能力位关闭但仍有查询流量"导致驱动在未就绪时被访问。
        /// </summary>
        [Fact]
        public async Task Manager_UndeclaredDiagnostics_AreNotQueried()
        {
            var service = new Mock<ICanService>(MockBehavior.Loose);
            service.As<ICanCapabilityProvider>().SetupGet(p => p.Capabilities)
                .Returns(CanCapabilities.ClassicCan | CanCapabilities.ExtendedId);
            service.As<ICanDiagnostics>()
                .Setup(d => d.AsyncGetBusState(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(CanBusState.ErrorPassive);
            service.As<ICanDiagnostics>()
                .Setup(d => d.AsyncGetErrorCounters(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new CanErrorCounters(130, 4, 1));

            var factory = new Mock<ICanServiceFactory>(MockBehavior.Loose);
            factory.Setup(f => f.GetOrCreate(It.IsAny<CanHardwareType>())).Returns(service.Object);
            using var manager = new CanServiceManager(factory.Object, null);

            (await manager.AsyncGetBusState(0))
                .Should().Be(CanBusState.Unknown, "未声明 BusState 时按 Unknown 降级");
            (await manager.AsyncGetErrorCounters(0))
                .Should().BeNull("未声明 ErrorCounters 时返回 null");

            service.As<ICanDiagnostics>().Verify(
                d => d.AsyncGetBusState(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never,
                "未声明能力位时不得发起状态查询");
            service.As<ICanDiagnostics>().Verify(
                d => d.AsyncGetErrorCounters(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never,
                "未声明能力位时不得发起计数器查询");
        }

        [Fact]
        public async Task Manager_DiagnosticsFollowDeclaredCapabilities()
        {
            using var service = new VirtualCanService("capability-diagnostics");
            service.SetBusState(CanBusState.ErrorPassive);
            service.SetErrorCounters(new CanErrorCounters(130, 4, 1));

            var factory = new Mock<ICanServiceFactory>(MockBehavior.Loose);
            factory.Setup(f => f.GetOrCreate(It.IsAny<CanHardwareType>())).Returns(service);
            using var manager = new CanServiceManager(factory.Object, null);

            (await manager.AsyncGetBusState(0)).Should().Be(CanBusState.ErrorPassive);
            (await manager.AsyncGetErrorCounters(0)).Should().Be(new CanErrorCounters(130, 4, 1));
        }

        [Fact]
        public async Task Manager_WhenServiceLacksDiagnostics_ReturnsUnknownAndNull()
        {
            var service = new Mock<ICanService>(MockBehavior.Loose);
            var factory = new Mock<ICanServiceFactory>(MockBehavior.Loose);
            factory.Setup(f => f.GetOrCreate(It.IsAny<CanHardwareType>())).Returns(service.Object);
            using var manager = new CanServiceManager(factory.Object, null);

            (await manager.AsyncGetBusState(0))
                .Should().Be(CanBusState.Unknown, "未实现 ICanDiagnostics 时按 Unknown 降级");
            (await manager.AsyncGetErrorCounters(0))
                .Should().BeNull("未实现 ICanDiagnostics 时返回 null，调用方不展示计数");
        }

        [Fact]
        public void Manager_ExposesCurrentServiceCapabilities()
        {
            using var service = new VirtualCanService("capability-manager");
            var factory = new Mock<ICanServiceFactory>(MockBehavior.Loose);
            factory.Setup(f => f.GetOrCreate(It.IsAny<CanHardwareType>())).Returns(service);
            using var manager = new CanServiceManager(factory.Object, null);

            var capabilities = manager.Capabilities;
            capabilities.Supports(CanCapabilities.ClassicCan | CanCapabilities.BusUsage)
                .Should().BeTrue("Manager 应转发当前服务的能力声明");
        }

        [Fact]
        public void Manager_WhenServiceLacksCapabilityProvider_ReturnsNone()
        {
            var service = new Mock<ICanService>(MockBehavior.Loose);
            var factory = new Mock<ICanServiceFactory>(MockBehavior.Loose);
            factory.Setup(f => f.GetOrCreate(It.IsAny<CanHardwareType>())).Returns(service.Object);
            using var manager = new CanServiceManager(factory.Object, null);

            manager.Capabilities.Should().Be(CanCapabilities.None,
                "未实现 ICanCapabilityProvider 的服务按 None 降级，不阻断原有收发路径");
        }

        /// <summary>
        /// 创建驱动实例：优先静态单例 Instance（Null Object 模式），否则公共无参构造。
        /// 与 <c>CanBaudrateContractTests</c> 保持一致的发现/构造策略。
        /// </summary>
        private static (ICanService service, bool ownsInstance) CreateDriver(Type driverType)
        {
            var instanceField = driverType.GetField("Instance", BindingFlags.Public | BindingFlags.Static);
            if (instanceField?.GetValue(null) is ICanService singleton)
                return (singleton, false);

            var ctor = driverType.GetConstructor(Type.EmptyTypes);
            if (ctor != null)
                return ((ICanService)ctor.Invoke(null), true);

            throw new InvalidOperationException(
                $"驱动 {driverType.FullName} 无法实例化（缺少公共无参构造或静态 Instance）");
        }
    }
}
