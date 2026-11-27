using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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
    /// 4. 适配层尚未实现的能力不得提前声明（远程帧、过滤、错误计数器、总线状态、
    ///    驱动层周期发送、监听模式、发送回显），防止 UI 出现不可用开关；
    /// 5. Manager 对未实现能力接口的服务（含空对象）返回 None，不影响主路径。
    /// </para>
    /// </summary>
    public class CanCapabilityContractTests
    {
        /// <summary>当前阶段明确未实现、不得声明的能力位。</summary>
        private const CanCapabilities NotYetImplemented =
            CanCapabilities.RemoteFrame
            | CanCapabilities.MaskFilter
            | CanCapabilities.RangeFilter
            | CanCapabilities.PeriodicTx
            | CanCapabilities.ListenOnly
            | CanCapabilities.TxEcho;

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

        [Theory]
        [MemberData(nameof(DriverTypes))]
        public void DriversDeclaringDiagnostics_ImplementDiagnosticsInterface(Type driverType)
        {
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

        [Fact]
        public void Manager_DiagnosticsFollowDeclaredCapabilities()
        {
            using var service = new VirtualCanService("capability-diagnostics");
            service.SetBusState(CanBusState.ErrorPassive);
            service.SetErrorCounters(new CanErrorCounters(130, 4, 1));

            var factory = new Mock<ICanServiceFactory>(MockBehavior.Loose);
            factory.Setup(f => f.GetOrCreate(It.IsAny<CanHardwareType>())).Returns(service);
            using var manager = new CanServiceManager(factory.Object, null);

            manager.GetBusStateAsync(0).GetAwaiter().GetResult().Should().Be(CanBusState.ErrorPassive);
            manager.GetErrorCountersAsync(0).GetAwaiter().GetResult()
                .Should().Be(new CanErrorCounters(130, 4, 1));
        }

        [Fact]
        public void Manager_WhenServiceLacksDiagnostics_ReturnsUnknownAndNull()
        {
            var service = new Mock<ICanService>(MockBehavior.Loose);
            var factory = new Mock<ICanServiceFactory>(MockBehavior.Loose);
            factory.Setup(f => f.GetOrCreate(It.IsAny<CanHardwareType>())).Returns(service.Object);
            using var manager = new CanServiceManager(factory.Object, null);

            manager.GetBusStateAsync(0).GetAwaiter().GetResult()
                .Should().Be(CanBusState.Unknown, "未实现 ICanDiagnostics 时按 Unknown 降级");
            manager.GetErrorCountersAsync(0).GetAwaiter().GetResult()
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
