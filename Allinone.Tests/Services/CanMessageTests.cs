using System;
using Allinone.Services.Can.Common;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 阶段 2A：CanMessage 帧语义扩展（远程帧 / 系统时间戳）回归。
    /// 约束：新增字段均为可选参数，既有调用方行为保持不变。
    /// </summary>
    public class CanMessageTests
    {
        [Fact]
        public void NonRemoteFrame_WithEmptyData_IsAllowed_DataLengthZero()
        {
            var message = new CanMessage(0, 0, 0x123, Array.Empty<byte>(), CanDirectionType.Tx);

            message.Data.Should().BeEmpty("DLC=0 是合法的空数据帧");
            message.DataLength.Should().Be(0);
            message.IsRemoteFrame.Should().BeFalse();
        }

        [Fact]
        public void StandardIdAbove0x7FF_WithoutExtendedFlag_Throws()
        {
            var act = () => new CanMessage(0, 0, 0x800, new byte[] { 0x01 }, CanDirectionType.Tx);

            act.Should().Throw<ArgumentException>()
                .WithParameterName("id", "标准帧 ID 上限为 0x7FF");
        }

        [Fact]
        public void ExtendedIdAbove0x7FF_WithExtendedFlag_IsAllowed()
        {
            var message = new CanMessage(0, 0, 0x1FFFFFFF, new byte[] { 0x01 }, CanDirectionType.Tx,
                isExtended: true);

            message.Id.Should().Be(0x1FFFFFFF);
            message.IsExtended.Should().BeTrue();
        }

        [Fact]
        public void ClassicFrameOver8Bytes_Throws()
        {
            var act = () => new CanMessage(0, 0, 0x123, new byte[9], CanDirectionType.Tx);

            act.Should().Throw<ArgumentException>()
                .WithParameterName("data", "经典 CAN 单帧最多 8 字节");
        }

        [Fact]
        public void FdFrame64Bytes_IsAllowed()
        {
            var message = new CanMessage(0, 0, 0x123, new byte[64], CanDirectionType.Tx,
                frameFormat: CanFrameFormat.CANFD, isCanFd: true);

            message.DataLength.Should().Be(64);
        }

        [Fact]
        public void RemoteFrame_WithEmptyData_IsAllowed_AndDataIsEmpty()
        {
            var message = new CanMessage(0, 0, 0x123, Array.Empty<byte>(), CanDirectionType.Rx,
                isRemoteFrame: true);

            message.IsRemoteFrame.Should().BeTrue();
            message.Data.Should().BeEmpty();
            message.DataLength.Should().Be(0);
        }

        [Fact]
        public void RemoteFrame_WithData_Throws()
        {
            var act = () => new CanMessage(0, 0, 0x123, new byte[] { 0x01 }, CanDirectionType.Rx,
                isRemoteFrame: true);

            act.Should().Throw<ArgumentException>("远程帧不携带数据段");
        }

        [Fact]
        public void RemoteFrame_WithCanFd_Throws()
        {
            var act = () => new CanMessage(0, 0, 0x123, Array.Empty<byte>(), CanDirectionType.Rx,
                frameFormat: CanFrameFormat.CANFD, isCanFd: true, isRemoteFrame: true);

            act.Should().Throw<ArgumentException>("RTR 仅适用于经典 CAN");
        }

        [Fact]
        public void SystemTimestamp_DefaultsToZero()
        {
            var message = new CanMessage(123, 0, 0x123, new byte[] { 0x01 }, CanDirectionType.Rx);

            message.SystemTimestampUs.Should().Be(0, "驱动未提供系统时间时保持默认值");
            message.TimestampUs.Should().Be(123, "TimestampUs 语义不变");
        }

        [Fact]
        public void SystemTimestamp_RetainsExplicitValue()
        {
            var message = new CanMessage(123, 0, 0x123, new byte[] { 0x01 }, CanDirectionType.Rx,
                systemTimestampUs: 1_700_000_000_000_000);

            message.SystemTimestampUs.Should().Be(1_700_000_000_000_000);
        }

        [Fact]
        public void ToString_IncludesRtrMarker()
        {
            var message = new CanMessage(0, 0, 0x123, Array.Empty<byte>(), CanDirectionType.Rx,
                isRemoteFrame: true);

            message.ToString().Should().Contain("RTR");
        }
    }
}
