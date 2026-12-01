using System;
using System.Collections.Generic;
using System.Linq;

namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// CAN 通道配置参数（原型模式）。
    /// 支持 ICloneable 实现原型复制，用于快速创建相似配置。
    /// 创建后通过 WithXxx 方法生成新实例，保持不可变性。
    /// </summary>
    public class CanChannelConfig : ICloneable
    {
        /// <summary>通道编号（0~63，见 <see cref="CanLimits.MaxChannelNumber"/>）</summary>
        public int ChannelNumber { get; }

        /// <summary>仲裁域波特率（bps，如 500000）</summary>
        public int Baudrate { get; }

        /// <summary>数据域波特率（CAN FD 时有效，如 2000000）</summary>
        public int FdBaudrate { get; }

        /// <summary>是否启用 CAN FD</summary>
        public bool IsCanFdEnabled { get; }

        /// <summary>是否启用比特率切换（BRS，CAN FD 时有效）</summary>
        public bool EnableBitRateSwitch { get; }

        /// <summary>
        /// TOSUN 设备子类型，用于 tsapp_set_mapping_verbose。
        /// 默认 TC1013，其他型号（TC1016/TC1018）请显式传入。
        /// </summary>
        public TosunDeviceSubType TosunDeviceSubType { get; }

        /// <summary>
        /// TOSUN 硬件设备索引（tsapp_enumerate_hw_devices 下标，0,1,2...）。
        /// 默认 0，由 ProbeAvailableChannels 枚举时按真实硬件填充。
        /// </summary>
        public int TosunHardwareIndex { get; }

        /// <summary>
        /// TOSUN 硬件设备上的物理通道号（0,1,2...）。
        /// 例如 TC1016 有 2 个通道，则两条配置的 HardwareChannel 分别为 0 和 1。
        /// 默认 0，由 ProbeAvailableChannels 枚举时按真实硬件填充。
        /// </summary>
        public int TosunHardwareChannel { get; }

        /// <summary>
        /// TOSUN 映射信息是否有效（不是默认占位值）。
        /// 判断标准：TosunHardwareIndex > 0 或 TosunHardwareChannel > 0 或 TosunDeviceSubType 不是 TC1013/UNKNOWN。
        /// 用于连接前判断是否需要从 TSCAN server 反查真实映射。
        /// </summary>
        public bool HasValidTosunMapping =>
            TosunHardwareIndex > 0 ||
            TosunHardwareChannel > 0 ||
            (TosunDeviceSubType != TosunDeviceSubType.TS_UNKNOWN_DEVICE &&
             TosunDeviceSubType != TosunDeviceSubType.TC1013);

        /// <summary>
        /// 接收过滤规则（阶段 4）。空集合表示全部接收；多条规则为“或”关系。
        /// 仅作用于接收方向，发送侧仍使用 <c>SendIsExtended</c> 等独立设置。
        /// </summary>
        public IReadOnlyList<CanFilter> ReceiveFilters { get; }

        /// <summary>是否配置了接收过滤。</summary>
        public bool HasReceiveFilter => ReceiveFilters.Count > 0;

        /// <summary>通道工作模式（阶段 4：Normal / ListenOnly）。</summary>
        public CanChannelMode Mode { get; }

        /// <summary>是否为只听模式。</summary>
        public bool IsListenOnly => Mode == CanChannelMode.ListenOnly;

        /// <summary>
        /// 仲裁域位时序（采样点 / TSEG / SJW）。null 表示使用驱动预置时序。
        /// 仅当驱动支持按量化数配置时生效（当前为 Kvaser）。
        /// </summary>
        public CanBitTiming? BitTiming { get; }

        /// <summary>
        /// CAN FD 数据域位时序。<see cref="CanBitTiming.Tdc"/> 仅在此处有意义。
        /// 未启用 CAN FD 时必须为 null。
        /// </summary>
        public CanBitTiming? FdBitTiming { get; }

        /// <summary>构造完整的通道配置</summary>
        public CanChannelConfig(
            int channelNumber,
            int baudrate,
            int fdBaudrate = 0,
            bool isCanFdEnabled = false,
            bool enableBitRateSwitch = false,
            TosunDeviceSubType tosunDeviceSubType = TosunDeviceSubType.TC1013,
            int tosunHardwareIndex = 0,
            int tosunHardwareChannel = 0,
            IReadOnlyList<CanFilter>? receiveFilters = null,
            CanChannelMode mode = CanChannelMode.Normal,
            CanBitTiming? bitTiming = null,
            CanBitTiming? fdBitTiming = null)
        {
            if (channelNumber < 0 || channelNumber > CanLimits.MaxChannelNumber)
                throw new ArgumentOutOfRangeException(
                    nameof(channelNumber), $"通道编号须在 0~{CanLimits.MaxChannelNumber} 之间");
            if (baudrate <= 0 || baudrate > 1_000_000)
                throw new ArgumentOutOfRangeException(nameof(baudrate), "仲裁域波特率须在 1~1000000 bps 之间");
            if (isCanFdEnabled)
            {
                if (fdBaudrate <= 0 || fdBaudrate > 8_000_000)
                    throw new ArgumentOutOfRangeException(nameof(fdBaudrate), "启用 CAN FD 时数据域波特率须在 1~8000000 bps 之间");
                if (enableBitRateSwitch && fdBaudrate <= baudrate)
                    throw new ArgumentOutOfRangeException(nameof(fdBaudrate), "启用 BRS 时数据域波特率须高于仲裁域波特率");
            }
            if (fdBitTiming != null && !isCanFdEnabled)
                throw new ArgumentException("未启用 CAN FD 时不能配置数据域位时序", nameof(fdBitTiming));
            if (bitTiming?.Tdc == true)
                throw new ArgumentException("TDC 仅适用于 CAN FD 数据域位时序", nameof(bitTiming));

            ChannelNumber = channelNumber;
            Baudrate = baudrate;
            FdBaudrate = fdBaudrate;
            IsCanFdEnabled = isCanFdEnabled;
            EnableBitRateSwitch = isCanFdEnabled && enableBitRateSwitch;
            TosunDeviceSubType = tosunDeviceSubType;
            TosunHardwareIndex = tosunHardwareIndex;
            TosunHardwareChannel = tosunHardwareChannel;
            // 复制一份，避免调用方后续修改列表影响不可变配置
            ReceiveFilters = receiveFilters?.ToArray() ?? Array.Empty<CanFilter>();
            Mode = mode;
            BitTiming = bitTiming;
            FdBitTiming = fdBitTiming;
        }

        /// <summary>原型模式：深拷贝当前配置</summary>
        public object Clone() => new CanChannelConfig(
            ChannelNumber, Baudrate, FdBaudrate,
            IsCanFdEnabled, EnableBitRateSwitch, TosunDeviceSubType,
            TosunHardwareIndex, TosunHardwareChannel, ReceiveFilters, Mode,
            BitTiming, FdBitTiming);

        /// <summary>基于当前配置修改通道号后返回新实例</summary>
        public CanChannelConfig WithChannel(int channel) =>
            new(channel, Baudrate, FdBaudrate, IsCanFdEnabled, EnableBitRateSwitch,
                TosunDeviceSubType, TosunHardwareIndex, TosunHardwareChannel, ReceiveFilters, Mode,
                BitTiming, FdBitTiming);

        /// <summary>基于当前配置修改波特率后返回新实例</summary>
        public CanChannelConfig WithBaudrate(int baudrate) =>
            new(ChannelNumber, baudrate, FdBaudrate, IsCanFdEnabled, EnableBitRateSwitch, TosunDeviceSubType,
                TosunHardwareIndex, TosunHardwareChannel, ReceiveFilters, Mode, BitTiming, FdBitTiming);

        /// <summary>基于当前配置替换接收过滤规则后返回新实例</summary>
        public CanChannelConfig WithReceiveFilters(IReadOnlyList<CanFilter>? filters) =>
            new(ChannelNumber, Baudrate, FdBaudrate, IsCanFdEnabled, EnableBitRateSwitch, TosunDeviceSubType,
                TosunHardwareIndex, TosunHardwareChannel, filters, Mode, BitTiming, FdBitTiming);

        /// <summary>基于当前配置替换工作模式后返回新实例</summary>
        public CanChannelConfig WithMode(CanChannelMode mode) =>
            new(ChannelNumber, Baudrate, FdBaudrate, IsCanFdEnabled, EnableBitRateSwitch, TosunDeviceSubType,
                TosunHardwareIndex, TosunHardwareChannel, ReceiveFilters, mode, BitTiming, FdBitTiming);

        /// <summary>基于当前配置替换仲裁域位时序后返回新实例</summary>
        public CanChannelConfig WithBitTiming(CanBitTiming? timing) =>
            new(ChannelNumber, Baudrate, FdBaudrate, IsCanFdEnabled, EnableBitRateSwitch, TosunDeviceSubType,
                TosunHardwareIndex, TosunHardwareChannel, ReceiveFilters, Mode, timing, FdBitTiming);

        /// <summary>基于当前配置替换数据域位时序后返回新实例</summary>
        public CanChannelConfig WithFdBitTiming(CanBitTiming? timing) =>
            new(ChannelNumber, Baudrate, FdBaudrate, IsCanFdEnabled, EnableBitRateSwitch, TosunDeviceSubType,
                TosunHardwareIndex, TosunHardwareChannel, ReceiveFilters, Mode, BitTiming, timing);

        public override string ToString() =>
            $"Ch{ChannelNumber} | {Baudrate} bps" +
            (IsCanFdEnabled ? $" / FD:{FdBaudrate} bps BRS={EnableBitRateSwitch}" : "") +
            (BitTiming != null ? $" {BitTiming}" : "") +
            (FdBitTiming != null ? $" FD{FdBitTiming}" : "") +
            (TosunHardwareIndex != 0 || TosunHardwareChannel != 0
                ? $" [HW={TosunHardwareIndex},CH={TosunHardwareChannel}]"
                : "") +
            (HasReceiveFilter ? $" [RX filters={ReceiveFilters.Count}]" : "") +
            (IsListenOnly ? " [ListenOnly]" : "");

        public override bool Equals(object? obj) =>
            obj is CanChannelConfig other &&
            ChannelNumber == other.ChannelNumber &&
            Baudrate == other.Baudrate &&
            FdBaudrate == other.FdBaudrate &&
            IsCanFdEnabled == other.IsCanFdEnabled &&
            EnableBitRateSwitch == other.EnableBitRateSwitch &&
            TosunDeviceSubType == other.TosunDeviceSubType &&
            TosunHardwareIndex == other.TosunHardwareIndex &&
            TosunHardwareChannel == other.TosunHardwareChannel &&
            Mode == other.Mode &&
            Equals(BitTiming, other.BitTiming) &&
            Equals(FdBitTiming, other.FdBitTiming) &&
            ReceiveFilters.SequenceEqual(other.ReceiveFilters);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(ChannelNumber);
            hash.Add(Baudrate);
            hash.Add(FdBaudrate);
            hash.Add(IsCanFdEnabled);
            hash.Add(EnableBitRateSwitch);
            hash.Add(TosunDeviceSubType);
            hash.Add(TosunHardwareIndex);
            hash.Add(TosunHardwareChannel);
            hash.Add(Mode);
            hash.Add(BitTiming);
            hash.Add(FdBitTiming);
            foreach (var filter in ReceiveFilters)
                hash.Add(filter);
            return hash.ToHashCode();
        }
    }
}
