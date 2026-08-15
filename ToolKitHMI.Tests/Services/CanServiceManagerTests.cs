using System;
using System.Collections.Generic;
using FluentAssertions;
using Moq;
using ToolKitHMI.Models;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Common;
using ToolKitHMI.Services.Can.Manager;
using Xunit;

namespace ToolKitHMI.Tests.Services
{
    /// <summary>
    /// CanServiceManager.GetConnectionSnapshot 单元测试（P0-1 修复）。
    /// 验证快照 API 对内部降级状态的封装：
    /// 1. 构造期驱动初始化失败（_currentService == null）→ Unavailable 快照，不抛异常；
    /// 2. 正常连接 → 返回通道号与通道名；
    /// 3. 查询抛异常 → 返回安全默认值，不向调用方外泄异常。
    /// </summary>
    public class CanServiceManagerTests
    {
        private readonly Mock<ICanServiceFactory> _factoryMock = new(MockBehavior.Strict);
        private readonly Mock<ICanService> _serviceMock = new(MockBehavior.Loose);

        public CanServiceManagerTests()
        {
            _serviceMock.SetupGet(s => s.IsDisposed).Returns(false);
        }

        [Fact]
        public void GetConnectionSnapshot_WhenFactoryInitializationFailed_ReturnsUnavailable()
        {
            // 模拟驱动加载失败：工厂抛异常 → Manager 构造期降级为 _currentService = null
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER))
                .Throws(new InvalidOperationException("驱动加载失败"));

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            var snapshot = manager.GetConnectionSnapshot();

            snapshot.IsAvailable.Should().BeFalse();
            snapshot.IsConnected.Should().BeFalse();
            snapshot.Channel.Should().Be(-1);
            snapshot.ChannelName.Should().Be("—");
            snapshot.DriverType.Should().Be(CanHardwareType.KVASER);
        }

        [Fact]
        public void GetConnectionSnapshot_WhenConnected_ReturnsChannelAndName()
        {
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.GetConnectedChannel()).Returns(2);
            _serviceMock.Setup(s => s.GetAvailableChannels())
                .Returns(new List<CanChannelInfo> { new() { ChannelValue = 2, ChannelName = "CH2" } });

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            var snapshot = manager.GetConnectionSnapshot();

            snapshot.IsAvailable.Should().BeTrue();
            snapshot.IsConnected.Should().BeTrue();
            snapshot.Channel.Should().Be(2);
            snapshot.ChannelName.Should().Be("CH2");
        }

        [Fact]
        public void GetConnectionSnapshot_WhenQueryThrows_ReturnsSafeDefault()
        {
            // 服务存在但状态查询抛异常（如驱动句柄异常）→ 返回安全默认值而非外泄异常
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.GetConnectedChannel())
                .Throws(new InvalidOperationException("服务未初始化"));

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            var snapshot = manager.GetConnectionSnapshot();

            snapshot.IsAvailable.Should().BeTrue();   // 服务本身可用，仅查询失败
            snapshot.IsConnected.Should().BeFalse();
            snapshot.Channel.Should().Be(-1);
            snapshot.ChannelName.Should().Be("—");
        }

        [Fact]
        public void GetConnectionSnapshot_WhenDisconnected_ReturnsSafeDefault()
        {
            _factoryMock.Setup(f => f.GetOrCreate(CanHardwareType.KVASER)).Returns(_serviceMock.Object);
            _serviceMock.Setup(s => s.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _serviceMock.Setup(s => s.GetConnectedChannel()).Returns(-1);

            using var manager = new CanServiceManager(_factoryMock.Object, null);

            var snapshot = manager.GetConnectionSnapshot();

            snapshot.IsAvailable.Should().BeTrue();
            snapshot.IsConnected.Should().BeFalse();
            snapshot.Channel.Should().Be(-1);
            snapshot.ChannelName.Should().Be("—");
        }
    }
}
