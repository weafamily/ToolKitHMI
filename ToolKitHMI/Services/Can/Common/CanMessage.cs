using System;
using ToolKitHMI.Models;

namespace ToolKitHMI.Services.Can.Common
{
    /// <summary>
    /// CAN 报文数据模型。
    /// 不可变类型，用于在服务层内部及观察者之间传递报文。
    /// </summary>
    public class CanMessage
    {
        /// <summary>时间戳（微妙级精度）</summary>
        public long TimestampUs { get; }
        /// <summary>通道编号</summary>
        public int Channel { get; }
        /// <summary>CAN ID（11 位或 29 位）</summary>
        public uint Id { get; }
        /// <summary>报文数据</summary>
        public byte[] Data { get; }
        /// <summary>实际数据长度（字节数）</summary>
        public int DataLength => Data.Length;
        /// <summary>方向</summary>
        public CanDirectionType Direction { get; }
        /// <summary>帧类型</summary>
        public CanFrameType FrameType { get; }
        /// <summary>是否为 CAN FD 报文</summary>
        public bool IsCanFd { get; }
        /// <summary>是否使用了比特率切换</summary>
        public bool BitRateSwitch { get; }

        public CanMessage(
            long timestampUs,
            int channel,
            uint id,
            byte[] data,
            CanDirectionType direction,
            CanFrameType frameType = CanFrameType.STD,
            bool isCanFd = false,
            bool bitRateSwitch = false)
        {
            if (channel < 0 || channel > 31)
                throw new ArgumentOutOfRangeException(nameof(channel));
            if (data == null || data.Length == 0 || data.Length > 64)
                throw new ArgumentException("数据长度须在 1~64 字节之间", nameof(data));
            if (id > 0x1FFFFFFF)
                throw new ArgumentException("CAN ID 超出 29 位范围", nameof(id));

            TimestampUs = timestampUs;
            Channel = channel;
            Id = id;
            Data = (byte[])data.Clone();
            Direction = direction;
            FrameType = frameType;
            IsCanFd = isCanFd;
            BitRateSwitch = isCanFd && bitRateSwitch;
        }

        /// <summary>获取数据拷贝（防御性复制）</summary>
        public byte[] GetDataCopy() => (byte[])Data.Clone();

        public override string ToString() =>
            $"[{Channel}] {(Direction == CanDirectionType.Rx ? "RX" : "TX")} " +
            $"{Id:X8} [{DataLength}] {BitConverter.ToString(Data)}" +
            (IsCanFd ? " FD" : "");
    }
}
