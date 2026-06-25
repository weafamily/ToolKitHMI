using System;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Services.Can.Common;
using Xunit;

namespace ToolKitHMI.Tests.Can
{
    /// <summary>
    /// CAN 报文模型边界测试。
    /// </summary>
    public class CanMessageTests
    {
        [Fact]
        public void Constructor_ValidData_CreatesInstance()
        {
            var data = new byte[] { 0x01, 0x02, 0x03 };
            var msg = new CanMessage(1000, 0, 0x100, data, CanDirectionType.Tx);

            Assert.Equal(1000, msg.TimestampUs);
            Assert.Equal(0, msg.Channel);
            Assert.Equal(0x100u, msg.Id);
            Assert.Equal(3, msg.DataLength);
            Assert.Equal(CanDirectionType.Tx, msg.Direction);
            Assert.False(msg.IsCanFd);
        }

        [Fact]
        public void Constructor_CanFd_SetsBitRateSwitch()
        {
            var data = new byte[64];
            var msg = new CanMessage(0, 0, 0x100, data, CanDirectionType.Tx,
                CanFrameType.STD, isCanFd: true, bitRateSwitch: true);

            Assert.True(msg.IsCanFd);
            Assert.True(msg.BitRateSwitch);
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(32)]
        public void Constructor_InvalidChannel_Throws(int channel)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new CanMessage(0, channel, 0x100, new byte[] { 0x01 }, CanDirectionType.Tx));
        }

        [Theory]
        [InlineData(null)]
        [InlineData(new byte[0])]
        public void Constructor_InvalidData_Throws(byte[] data)
        {
            Assert.Throws<ArgumentException>(() =>
                new CanMessage(0, 0, 0x100, data, CanDirectionType.Tx));
        }

        [Fact]
        public void Constructor_DataExceeds64_Throws()
        {
            Assert.Throws<ArgumentException>(() =>
                new CanMessage(0, 0, 0x100, new byte[65], CanDirectionType.Tx));
        }

        [Fact]
        public void Constructor_IdExceeds29Bits_Throws()
        {
            Assert.Throws<ArgumentException>(() =>
                new CanMessage(0, 0, 0x20000000, new byte[] { 0x01 }, CanDirectionType.Tx));
        }

        [Fact]
        public void GetDataCopy_ReturnsDefensiveCopy()
        {
            var data = new byte[] { 0x01, 0x02, 0x03 };
            var msg = new CanMessage(0, 0, 0x100, data, CanDirectionType.Tx);

            var copy = msg.GetDataCopy();
            Assert.NotSame(data, copy);
            Assert.NotSame(msg.Data, copy);
            Assert.Equal(data, copy);

            // 修改原数组不影响消息
            data[0] = 0xFF;
            Assert.Equal(0x01, msg.Data[0]);
        }

        [Fact]
        public void Constructor_DataIsCloned()
        {
            var data = new byte[] { 0x01, 0x02, 0x03 };
            var msg = new CanMessage(0, 0, 0x100, data, CanDirectionType.Tx);

            // 修改原数组不影响消息内部数据
            data[0] = 0xFF;
            Assert.Equal(0x01, msg.Data[0]);
        }
    }
}
