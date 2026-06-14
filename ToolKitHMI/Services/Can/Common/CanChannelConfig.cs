using System;

namespace ToolKitHMI.Services.Can.Common
{
    /// <summary>
    /// CAN 通道配置参数（原型模式）。
    /// 支持 ICloneable 实现原型复制，用于快速创建相似配置。
    /// 创建后通过 WithXxx 方法生成新实例，保持不可变性。
    /// </summary>
    public class CanChannelConfig : ICloneable
    {
        /// <summary>通道编号（0~31）</summary>
        public int ChannelNumber { get; }

        /// <summary>仲裁域波特率（bps，如 500000）</summary>
        public int Baudrate { get; }

        /// <summary>数据域波特率（CAN FD 时有效，如 2000000）</summary>
        public int FdBaudrate { get; }

        /// <summary>是否启用 CAN FD</summary>
        public bool IsCanFdEnabled { get; }

        /// <summary>是否启用比特率切换（BRS，CAN FD 时有效）</summary>
        public bool EnableBitRateSwitch { get; }

        /// <summary>构造完整的通道配置</summary>
        public CanChannelConfig(
            int channelNumber,
            int baudrate,
            int fdBaudrate = 0,
            bool isCanFdEnabled = false,
            bool enableBitRateSwitch = false)
        {
            if (channelNumber < 0 || channelNumber > 31)
                throw new ArgumentOutOfRangeException(nameof(channelNumber), "通道编号须在 0~31 之间");

            ChannelNumber = channelNumber;
            Baudrate = baudrate;
            FdBaudrate = fdBaudrate;
            IsCanFdEnabled = isCanFdEnabled;
            EnableBitRateSwitch = isCanFdEnabled && enableBitRateSwitch;
        }

        /// <summary>原型模式：深拷贝当前配置</summary>
        public object Clone() => new CanChannelConfig(
            ChannelNumber, Baudrate, FdBaudrate,
            IsCanFdEnabled, EnableBitRateSwitch);

        /// <summary>基于当前配置修改通道号后返回新实例</summary>
        public CanChannelConfig WithChannel(int channel) =>
            new(channel, Baudrate, FdBaudrate, IsCanFdEnabled, EnableBitRateSwitch);

        /// <summary>基于当前配置修改波特率后返回新实例</summary>
        public CanChannelConfig WithBaudrate(int baudrate) =>
            new(ChannelNumber, baudrate, FdBaudrate, IsCanFdEnabled, EnableBitRateSwitch);

        public override string ToString() =>
            $"Ch{ChannelNumber} | {Baudrate / 1000}kbps" +
            (IsCanFdEnabled ? $" / FD:{FdBaudrate / 1000}kbps BRS={EnableBitRateSwitch}" : "");

        public override bool Equals(object? obj) =>
            obj is CanChannelConfig other &&
            ChannelNumber == other.ChannelNumber &&
            Baudrate == other.Baudrate &&
            FdBaudrate == other.FdBaudrate &&
            IsCanFdEnabled == other.IsCanFdEnabled &&
            EnableBitRateSwitch == other.EnableBitRateSwitch;

        public override int GetHashCode() =>
            HashCode.Combine(ChannelNumber, Baudrate, FdBaudrate, IsCanFdEnabled, EnableBitRateSwitch);
    }
}
