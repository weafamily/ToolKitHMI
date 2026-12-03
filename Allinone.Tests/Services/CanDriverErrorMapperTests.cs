using System;
using Allinone.Services.Can.Common;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>P0-3：驱动错误码到发送状态的结构化映射。</summary>
    public class CanDriverErrorMapperTests
    {
        [Theory]
        [InlineData(0, CanSendStatus.Ok)]
        [InlineData(-1, CanSendStatus.InvalidFrame)]
        [InlineData(-2, CanSendStatus.DriverError)]
        [InlineData(-3, CanSendStatus.NotConnected)]
        [InlineData(-4, CanSendStatus.DriverError)]
        [InlineData(-5, CanSendStatus.NotConnected)]
        [InlineData(-7, CanSendStatus.Timeout)]
        [InlineData(-8, CanSendStatus.NotConnected)]
        [InlineData(-9, CanSendStatus.NotConnected)]
        [InlineData(-10, CanSendStatus.NotConnected)]
        [InlineData(-11, CanSendStatus.DriverError)]
        [InlineData(-12, CanSendStatus.NotConnected)]
        [InlineData(-13, CanSendStatus.QueueFull)]
        [InlineData(-99, CanSendStatus.DriverError)]
        public void MapKvaser_ReturnsExpectedStatus(int code, CanSendStatus expected)
        {
            CanDriverErrorMapper.MapKvaser(code).Should().Be(expected);
        }

        // 期望值按 TSMaster 官方 ReturnCode.html（实际值 = 序号 - 1）校准。
        [Theory]
        [InlineData(0, CanSendStatus.Ok)]
        [InlineData(1, CanSendStatus.DriverError)]      // Index out of range
        [InlineData(2, CanSendStatus.NotConnected)]     // Connect failed
        [InlineData(3, CanSendStatus.NotConnected)]     // Device not found
        [InlineData(4, CanSendStatus.InvalidFrame)]     // Error code not valid
        [InlineData(5, CanSendStatus.NotConnected)]     // HID device already connected
        [InlineData(6, CanSendStatus.DriverError)]      // HID write data failed
        [InlineData(7, CanSendStatus.DriverError)]      // HID read data failed
        [InlineData(8, CanSendStatus.QueueFull)]        // HID TX buffer overrun
        [InlineData(9, CanSendStatus.InvalidFrame)]     // HID TX buffer too large
        [InlineData(10, CanSendStatus.DriverError)]     // HID RX packet report ID invalid
        [InlineData(31, CanSendStatus.Timeout)]         // Transmit timed out
        [InlineData(81, CanSendStatus.NotSupported)]    // Invalid application channel mapping
        [InlineData(90, CanSendStatus.InvalidFrame)]    // appname length out of range
        [InlineData(97, CanSendStatus.NotConnected)]    // cannot find libTSMaster.dll
        [InlineData(99, CanSendStatus.DriverError)]     // Kvaser generic operation error
        public void MapTosun_ReturnsExpectedStatus(int code, CanSendStatus expected)
        {
            CanDriverErrorMapper.MapTosun(code).Should().Be(expected);
        }

        [Fact]
        public void Map_UnknownDomain_ReturnsDriverError()
        {
            CanDriverErrorMapper.Map(CanErrorDomain.Unknown, -7)
                .Should().Be(CanSendStatus.DriverError);
        }

        [Fact]
        public void Classify_ExplicitSendStatus_WinsOverDomainCode()
        {
            var ex = new CanServiceException(
                "控制器 BusOff", -7, "Kvaser",
                domain: CanErrorDomain.Kvaser,
                sendStatus: CanSendStatus.BusOff);

            var result = CanDriverErrorMapper.Classify(ex, 10);

            result.Status.Should().Be(CanSendStatus.BusOff);
            result.ErrorCode.Should().Be(-7);
            result.Exception.Should().BeSameAs(ex);
        }

        [Fact]
        public void Classify_KvaserTimeoutCode_ReturnsTimeout()
        {
            var ex = new CanServiceException("发送失败", -7, "Kvaser",
                domain: CanErrorDomain.Kvaser);

            CanDriverErrorMapper.Classify(ex, 0).Status
                .Should().Be(CanSendStatus.Timeout);
        }

        [Fact]
        public void Classify_TosunNotInitialized_ReturnsNotConnected()
        {
            var ex = new CanServiceException("发送失败", 97, "TOSUN",
                domain: CanErrorDomain.Tosun);

            CanDriverErrorMapper.Classify(ex, 0).Status
                .Should().Be(CanSendStatus.NotConnected);
        }

        [Fact]
        public void Classify_TextOnlyTimeout_ReturnsDriverError()
        {
            var ex = new CanServiceException("发送超时，请检查总线");

            CanDriverErrorMapper.Classify(ex, 0).Status
                .Should().Be(CanSendStatus.DriverError,
                    "P0-3 起归因不再依赖文本关键词");
        }

        [Fact]
        public void Classify_ObjectDisposed_ReturnsNotConnected()
        {
            CanDriverErrorMapper.Classify(new ObjectDisposedException("bus"), 0).Status
                .Should().Be(CanSendStatus.NotConnected);
        }

        [Fact]
        public void Classify_ArgumentException_ReturnsInvalidFrame()
        {
            CanDriverErrorMapper.Classify(new ArgumentException("bad frame"), 0).Status
                .Should().Be(CanSendStatus.InvalidFrame);
        }

        [Fact]
        public void Classify_TimeoutException_ReturnsTimeout()
        {
            CanDriverErrorMapper.Classify(new TimeoutException("ack timeout"), 0).Status
                .Should().Be(CanSendStatus.Timeout);
        }

        [Fact]
        public void Classify_OperationCanceled_ReturnsCanceled()
        {
            CanDriverErrorMapper.Classify(new OperationCanceledException(), 0).Status
                .Should().Be(CanSendStatus.Canceled);
        }

        [Fact]
        public void Classify_UnknownException_ReturnsDriverErrorAndKeepsElapsed()
        {
            var result = CanDriverErrorMapper.Classify(new InvalidCastException("x"), 123);

            result.Status.Should().Be(CanSendStatus.DriverError);
            result.ElapsedMicroseconds.Should().Be(123);
        }
    }
}
