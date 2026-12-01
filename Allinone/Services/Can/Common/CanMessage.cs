using System;

namespace Allinone.Services.Can.Common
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
        /// <summary>协议格式（CAN / CANFD）</summary>
        public CanFrameFormat FrameFormat { get; }
        /// <summary>是否为 CAN FD 报文</summary>
        public bool IsCanFd { get; }
        /// <summary>是否为 29 位扩展标识符帧（false = 11 位标准帧）</summary>
        public bool IsExtended { get; }
        /// <summary>是否使用了比特率切换</summary>
        public bool BitRateSwitch { get; }
        /// <summary>
        /// 驱动层发送超时（canERR_TIMEOUT）时是否允许重试一次。
        /// 周期帧应置 false：超时可能是"帧已入硬件队列、仅等待确认超时"，
        /// 重试会在同一周期内发出两帧；下一拍本来就会自然重发。
        /// </summary>
        public bool AllowTimeoutRetry { get; }

        /// <summary>是否为远程帧（RTR）。远程帧不携带数据段，<see cref="Data"/> 为空数组。</summary>
        public bool IsRemoteFrame { get; }
        /// <summary>
        /// 接收落地时的系统墙钟时间（Unix 纪元微秒，0 表示驱动未提供）。
        /// 与 <see cref="TimestampUs"/>（驱动提供的进程相对时间，UI 时间列使用）语义不同，互不替代。
        /// </summary>
        public long SystemTimestampUs { get; }

        public CanMessage(
            long timestampUs,
            int channel,
            uint id,
            byte[] data,
            CanDirectionType direction,
            CanFrameFormat frameFormat = CanFrameFormat.CAN,
            bool isCanFd = false,
            bool bitRateSwitch = false,
            bool allowTimeoutRetry = true,
            bool isExtended = false,
            bool isRemoteFrame = false,
            long systemTimestampUs = 0)
            : this(timestampUs, channel, id, data, direction, frameFormat, isCanFd, bitRateSwitch,
                   allowTimeoutRetry, isExtended, isRemoteFrame, systemTimestampUs, ownsData: false)
        {
        }

        /// <summary>
        /// 私有构造：<paramref name="ownsData"/> 为 true 时直接接管调用方数组（不克隆），
        /// 仅由 <see cref="CreateWithOwnedData"/> 在驱动接收边界使用——调用方必须保证
        /// 该数组之后不再复用或修改。
        /// </summary>
        private CanMessage(
            long timestampUs,
            int channel,
            uint id,
            byte[] data,
            CanDirectionType direction,
            CanFrameFormat frameFormat,
            bool isCanFd,
            bool bitRateSwitch,
            bool allowTimeoutRetry,
            bool isExtended,
            bool isRemoteFrame,
            long systemTimestampUs,
            bool ownsData)
        {
            if (channel < 0 || channel > CanLimits.MaxChannelNumber)
                throw new ArgumentOutOfRangeException(
                    nameof(channel), $"通道编号须在 0~{CanLimits.MaxChannelNumber} 之间");
            if (id > 0x1FFFFFFF)
                throw new ArgumentException("CAN ID 超出 29 位范围", nameof(id));
            // 标准帧 ID 上限 0x7FF；扩展帧由调用方显式置位（支持低 ID 扩展帧，不按 ID 范围推断）
            if (!isExtended && id > 0x7FF)
                throw new ArgumentException("标准帧 ID 不得超过 0x7FF", nameof(id));
            if (isRemoteFrame && isCanFd)
                throw new ArgumentException("远程帧(RTR)仅适用于经典 CAN，不能与 CAN FD 同时设置", nameof(isRemoteFrame));

            if (isRemoteFrame)
            {
                if (data is { Length: > 0 })
                    throw new ArgumentException("远程帧不携带数据，data 必须为空", nameof(data));
                Data = Array.Empty<byte>();
            }
            else
            {
                // DLC=0 是合法帧（经典 CAN 与 CAN FD 均允许空数据段）
                if (data == null || data.Length > 64)
                    throw new ArgumentException("数据长度须在 0~64 字节之间", nameof(data));
                // 经典 CAN 单帧上限 8 字节；FD 帧不受此限制（0~64）
                if (!isCanFd && data.Length > CanDlc.MaxClassicLength)
                    throw new ArgumentException("经典 CAN 数据长度不得超过 8 字节", nameof(data));
                Data = ownsData ? data : (byte[])data.Clone();
            }

            TimestampUs = timestampUs;
            Channel = channel;
            Id = id;
            Direction = direction;
            FrameFormat = frameFormat;
            IsCanFd = isCanFd;
            IsExtended = isExtended;
            BitRateSwitch = isCanFd && bitRateSwitch;
            AllowTimeoutRetry = allowTimeoutRetry;
            IsRemoteFrame = isRemoteFrame;
            SystemTimestampUs = systemTimestampUs;
        }

        /// <summary>
        /// 接收边界专用：接管 <paramref name="data"/> 的所有权（不克隆），
        /// 避免"驱动拷贝一次 + 构造再克隆一次"的双拷贝。调用方不得再使用该数组。
        /// </summary>
        internal static CanMessage CreateWithOwnedData(
            long timestampUs,
            int channel,
            uint id,
            byte[] data,
            CanDirectionType direction,
            CanFrameFormat frameFormat = CanFrameFormat.CAN,
            bool isCanFd = false,
            bool bitRateSwitch = false,
            bool allowTimeoutRetry = true,
            bool isExtended = false,
            bool isRemoteFrame = false,
            long systemTimestampUs = 0)
            => new(timestampUs, channel, id, data, direction, frameFormat, isCanFd, bitRateSwitch,
                   allowTimeoutRetry, isExtended, isRemoteFrame, systemTimestampUs, ownsData: true);

        /// <summary>获取数据拷贝（防御性复制）</summary>
        public byte[] GetDataCopy() => (byte[])Data.Clone();

        public override string ToString() =>
            $"[{Channel}] {(Direction == CanDirectionType.Rx ? "RX" : "TX")} " +
            $"{Id:X8} [{DataLength}] {BitConverter.ToString(Data)}" +
            (IsExtended ? " EXT" : "") +
            (IsCanFd ? " FD" : "") +
            (IsRemoteFrame ? " RTR" : "");
    }
}
