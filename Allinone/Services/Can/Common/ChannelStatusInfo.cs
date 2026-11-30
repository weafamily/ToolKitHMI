using System;

namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// 通道状态变更信息，通过观察者模式通知监听方。
    /// 不可变类型，可安全用于集合操作（去重、比较）。
    /// </summary>
    public class ChannelStatusInfo : IEquatable<ChannelStatusInfo>
    {
        public int ChannelNumber { get; }
        public ChannelConnectionState State { get; }
        public string? ErrorMessage { get; }
        public DateTime Timestamp { get; }

        /// <summary>
        /// CAN 控制器错误状态（与 <see cref="State"/> 连接状态正交）。
        /// 默认 <see cref="CanBusState.Unknown"/>，仅在驱动支持并上报时填充。
        /// </summary>
        public CanBusState BusState { get; }
        /// <summary>故障清理未能确认物理断开，保留断开操作供用户重试。</summary>
        public bool IsDisconnectPending { get; }

        public ChannelStatusInfo(int channelNumber, ChannelConnectionState state, string? errorMessage = null,
            CanBusState busState = CanBusState.Unknown, bool isDisconnectPending = false)
        {
            ChannelNumber = channelNumber;
            State = state;
            ErrorMessage = errorMessage;
            BusState = busState;
            IsDisconnectPending = isDisconnectPending;
            Timestamp = DateTime.UtcNow;
        }

        public bool IsConnected => State == ChannelConnectionState.Connected;

        public bool Equals(ChannelStatusInfo? other)
        {
            if (other is null) return false;
            if (ReferenceEquals(this, other)) return true;
            return ChannelNumber == other.ChannelNumber
                && State == other.State
                && BusState == other.BusState
                && IsDisconnectPending == other.IsDisconnectPending
                && ErrorMessage == other.ErrorMessage;
        }

        public override bool Equals(object? obj) => Equals(obj as ChannelStatusInfo);

        public override int GetHashCode() =>
            HashCode.Combine(ChannelNumber, State, BusState, ErrorMessage, IsDisconnectPending);

        public static bool operator ==(ChannelStatusInfo? left, ChannelStatusInfo? right) =>
            Equals(left, right);

        public static bool operator !=(ChannelStatusInfo? left, ChannelStatusInfo? right) =>
            !Equals(left, right);

        public override string ToString() =>
            $"Ch{ChannelNumber}: {State}" +
            (BusState != CanBusState.Unknown ? $" [{BusState}]" : "") +
            (ErrorMessage != null ? $" ({ErrorMessage})" : "");
    }
}
