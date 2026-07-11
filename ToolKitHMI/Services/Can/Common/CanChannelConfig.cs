using System;

namespace ToolKitHMI.Services.Can.Common
{
    /// <summary>
    /// TOSUN 设备子类型，对应 TSMaster API 中的 TLIB_TS_Device_Sub_Type。
    /// ⚠️ 数值必须与 Interop.TSMasterAPI.dll 的 TLIB_TS_Device_Sub_Type 完全一致，
    ///    否则 tsapp_set_mapping_verbose 会返回 code=81 "Invalid application channel mapping"。
    /// 默认使用 TC1013，实际使用时根据设备型号传入对应值。
    /// </summary>
    public enum TosunDeviceSubType
    {
        TS_UNKNOWN_DEVICE = 0,
        TSCAN_PRO         = 1,
        TSCAN_Lite1       = 2,
        TC1001            = 3,
        TL1001            = 4,
        TC1011            = 5,
        TM5011            = 6,
        TC1002            = 7,
        TC1014            = 8,
        TSCANFD2517       = 9,
        TC1026            = 10,
        TC1016            = 11,
        TC1012            = 12,
        TC1013            = 13,
        TLog1002          = 14,
        TC1034            = 15,
        TC1018            = 16,
        GW2116            = 17,
        TC2115            = 18,
        MP1013            = 19,
        TC1113            = 20,
        TC1114            = 21,
        TP1013            = 22,
        TC1017            = 23,
    }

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

        /// <summary>构造完整的通道配置</summary>
        public CanChannelConfig(
            int channelNumber,
            int baudrate,
            int fdBaudrate = 0,
            bool isCanFdEnabled = false,
            bool enableBitRateSwitch = false,
            TosunDeviceSubType tosunDeviceSubType = TosunDeviceSubType.TC1013,
            int tosunHardwareIndex = 0,
            int tosunHardwareChannel = 0)
        {
            if (channelNumber < 0 || channelNumber > 31)
                throw new ArgumentOutOfRangeException(nameof(channelNumber), "通道编号须在 0~31 之间");

            ChannelNumber = channelNumber;
            Baudrate = baudrate;
            FdBaudrate = fdBaudrate;
            IsCanFdEnabled = isCanFdEnabled;
            EnableBitRateSwitch = isCanFdEnabled && enableBitRateSwitch;
            TosunDeviceSubType = tosunDeviceSubType;
            TosunHardwareIndex = tosunHardwareIndex;
            TosunHardwareChannel = tosunHardwareChannel;
        }

        /// <summary>原型模式：深拷贝当前配置</summary>
        public object Clone() => new CanChannelConfig(
            ChannelNumber, Baudrate, FdBaudrate,
            IsCanFdEnabled, EnableBitRateSwitch, TosunDeviceSubType,
            TosunHardwareIndex, TosunHardwareChannel);

        /// <summary>基于当前配置修改通道号后返回新实例</summary>
        public CanChannelConfig WithChannel(int channel) =>
            new(channel, Baudrate, FdBaudrate, IsCanFdEnabled, EnableBitRateSwitch,
                TosunDeviceSubType, TosunHardwareIndex, TosunHardwareChannel);

        /// <summary>基于当前配置修改波特率后返回新实例</summary>
        public CanChannelConfig WithBaudrate(int baudrate) =>
            new(ChannelNumber, baudrate, FdBaudrate, IsCanFdEnabled, EnableBitRateSwitch, TosunDeviceSubType,
                TosunHardwareIndex, TosunHardwareChannel);

        public override string ToString() =>
            $"Ch{ChannelNumber} | {Baudrate / 1000}kbps" +
            (IsCanFdEnabled ? $" / FD:{FdBaudrate / 1000}kbps BRS={EnableBitRateSwitch}" : "") +
            (TosunHardwareIndex != 0 || TosunHardwareChannel != 0
                ? $" [HW={TosunHardwareIndex},CH={TosunHardwareChannel}]"
                : "");

        public override bool Equals(object? obj) =>
            obj is CanChannelConfig other &&
            ChannelNumber == other.ChannelNumber &&
            Baudrate == other.Baudrate &&
            FdBaudrate == other.FdBaudrate &&
            IsCanFdEnabled == other.IsCanFdEnabled &&
            EnableBitRateSwitch == other.EnableBitRateSwitch &&
            TosunDeviceSubType == other.TosunDeviceSubType &&
            TosunHardwareIndex == other.TosunHardwareIndex &&
            TosunHardwareChannel == other.TosunHardwareChannel;

        public override int GetHashCode() =>
            HashCode.Combine(ChannelNumber, Baudrate, FdBaudrate, IsCanFdEnabled,
                             EnableBitRateSwitch, TosunDeviceSubType,
                             TosunHardwareIndex, TosunHardwareChannel);
    }
}
