using System;
using System.Linq;
using System.Reflection;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Hardware;
using FluentAssertions;
using TSMaster;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// TOSUN RTR 组帧/解帧纯函数测试（无需真实硬件）。
    /// <para>
    /// 生产方法为 internal static，测试通过反射调用，覆盖回调与 FIFO 两条接收路径共用的
    /// 转换逻辑，避免为测试引入额外的原生注入点。
    /// </para>
    /// </summary>
    public class TosunCanServiceTests
    {
        private const BindingFlags Flags = BindingFlags.Static | BindingFlags.NonPublic;

        private static TLIBCANFD CreateTxFrame(int channel, CanMessage message, byte[] buffer)
            => (TLIBCANFD)typeof(TosunCanService)
                .GetMethod("CreateTxFrame", Flags)!
                .Invoke(null, new object[] { channel, message, buffer })!;

        private static CanMessage BuildReceivedMessage(int channel, TLIBCANFD frame)
            => (CanMessage)typeof(TosunCanService)
                .GetMethod("BuildReceivedMessage", Flags)!
                .Invoke(null, new object[] { channel, frame, 1_234L, 5_678L })!;

        private static bool IsIllegalRemoteFd(TLIBCANFD frame)
            => (bool)typeof(TosunCanService)
                .GetMethod("IsIllegalRemoteFd", Flags)!
                .Invoke(null, new object[] { frame })!;

        private static TLIBCANFD ReceivedFrame(
            uint id,
            byte dlc,
            byte[] data,
            bool isFd = false,
            bool isRemote = false,
            bool isExt = false,
            bool isBrs = false)
        {
            var buffer = new byte[64];
            if (data.Length > 0)
                Array.Copy(data, buffer, Math.Min(data.Length, buffer.Length));

            return new TLIBCANFD
            {
                FIdxChn = 0,
                FIdentifier = (int)id,
                FDLC = dlc,
                FIsFD = isFd,
                FIsRemote = isRemote,
                FIsExt = isExt,
                FIsBRS = isBrs,
                FIsTx = false,
                FData = buffer,
            };
        }

        [Fact]
        public void CreateTxFrame_RemoteFrame_SetsRtrRequestedDlcAndNoData()
        {
            var message = new CanMessage(
                0, 0, 0x123, Array.Empty<byte>(), CanDirectionType.Tx,
                isRemoteFrame: true, dlc: 8);
            var buffer = new byte[64];
            buffer[0] = 0xEE; // 验证复用缓冲区被清零

            var frame = CreateTxFrame(0, message, buffer);

            frame.FIsRemote.Should().BeTrue();
            frame.FIsFD.Should().BeFalse();
            frame.FDLC.Should().Be(8, "远程帧 DLC 表示请求长度");
            frame.FData.Take(8).Should().OnlyContain(b => b == 0, "远程帧不得携带有效数据");
        }

        [Fact]
        public void CreateTxFrame_ClassicFrame_CopiesDataAndDlc()
        {
            var message = new CanMessage(0, 0, 0x123, new byte[] { 1, 2, 3 }, CanDirectionType.Tx);

            var frame = CreateTxFrame(0, message, new byte[64]);

            frame.FIsRemote.Should().BeFalse();
            frame.FDLC.Should().Be(3);
            frame.FData.Take(3).Should().Equal(1, 2, 3);
        }

        [Fact]
        public void BuildReceivedMessage_RemoteFrame_EmptyDataAndRequestedDlc()
        {
            var rx = ReceivedFrame(0x456, 8, new byte[] { 0xDE, 0xAD }, isRemote: true);

            var message = BuildReceivedMessage(0, rx);

            message.Id.Should().Be(0x456u);
            message.IsRemoteFrame.Should().BeTrue();
            message.DataLength.Should().Be(0, "远程帧不携带数据段");
            message.Dlc.Should().Be(8, "远程帧 DLC 表示请求长度");
            message.Direction.Should().Be(CanDirectionType.Rx);
        }

        [Fact]
        public void BuildReceivedMessage_ClassicFrame_CopiesData()
        {
            var rx = ReceivedFrame(0x123, 3, new byte[] { 0x11, 0x22, 0x33 });

            var message = BuildReceivedMessage(0, rx);

            message.IsRemoteFrame.Should().BeFalse();
            message.Data.ToArray().Should().Equal(0x11, 0x22, 0x33);
            message.Dlc.Should().Be(3);
        }

        [Fact]
        public void IsIllegalRemoteFd_OnlyTrueForRemoteFdCombination()
        {
            IsIllegalRemoteFd(ReceivedFrame(0x1, 8, Array.Empty<byte>(), isFd: true, isRemote: true))
                .Should().BeTrue();
            IsIllegalRemoteFd(ReceivedFrame(0x1, 8, Array.Empty<byte>(), isRemote: true))
                .Should().BeFalse();
            IsIllegalRemoteFd(ReceivedFrame(0x1, 8, Array.Empty<byte>(), isFd: true))
                .Should().BeFalse();
        }
    }
}
