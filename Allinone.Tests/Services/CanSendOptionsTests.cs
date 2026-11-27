using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>P0-2：发送选项与投递语义的纯值对象测试。</summary>
    public class CanSendOptionsTests
    {
        [Fact]
        public void Default_DoesNotWaitForAck()
        {
            CanSendOptions.Default.WaitForAck.Should().BeFalse();
            CanSendOptions.Default.AckTimeoutMs.Should().Be(0);
        }

        [Fact]
        public void RequireAck_UsesGivenTimeout()
        {
            var options = CanSendOptions.RequireAck(250);

            options.WaitForAck.Should().BeTrue();
            options.AckTimeoutMs.Should().Be(250);
        }

        [Fact]
        public void SendResult_Ok_DefaultsToQueued()
        {
            var result = CanSendResult.Ok(10);

            result.Status.Should().Be(CanSendStatus.Ok);
            result.Delivery.Should().Be(CanTxDelivery.Queued);
            result.IsAcknowledged.Should().BeFalse();
        }

        [Fact]
        public void SendResult_OkWithBusAck_IsAcknowledged()
        {
            var result = CanSendResult.Ok(10, CanTxDelivery.BusAck);

            result.IsSuccess.Should().BeTrue();
            result.IsAcknowledged.Should().BeTrue();
        }

        [Fact]
        public void SendResult_Fail_DeliveryIsNone()
        {
            var result = CanSendResult.Fail(CanSendStatus.Timeout, "ack timeout");

            result.Delivery.Should().Be(CanTxDelivery.None);
            result.IsAcknowledged.Should().BeFalse();
        }

        [Fact]
        public void SendResult_QueueFull_IsRetryable()
        {
            var result = CanSendResult.Fail(CanSendStatus.QueueFull, "tx buffer overflow");

            result.IsRetryable.Should().BeTrue("发送缓冲溢出属于瞬时背压，可稍后重试");
        }

        [Fact]
        public void TransmitResult_BusAck_ToSendResult_IsAcknowledged()
        {
            var result = TransmitResult.Ok(CanTxDelivery.BusAck).ToSendResult(5);

            result.IsAcknowledged.Should().BeTrue();
            result.ElapsedMicroseconds.Should().Be(5);
        }
    }
}
