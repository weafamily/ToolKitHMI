using System;

namespace ToolKitHMI.Services.Can.Common
{
    /// <summary>通道连接状态</summary>
    public enum ChannelConnectionState
    {
        Disconnected,
        Connecting,
        Connected,
        Faulted
    }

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

        public ChannelStatusInfo(int channelNumber, ChannelConnectionState state, string? errorMessage = null)
        {
            ChannelNumber = channelNumber;
            State = state;
            ErrorMessage = errorMessage;
            Timestamp = DateTime.UtcNow;
        }

        public bool IsConnected => State == ChannelConnectionState.Connected;

        public bool Equals(ChannelStatusInfo? other)
        {
            if (other is null) return false;
            if (ReferenceEquals(this, other)) return true;
            return ChannelNumber == other.ChannelNumber
                && State == other.State
                && ErrorMessage == other.ErrorMessage;
        }

        public override bool Equals(object? obj) => Equals(obj as ChannelStatusInfo);

        public override int GetHashCode() =>
            HashCode.Combine(ChannelNumber, State, ErrorMessage);

        public static bool operator ==(ChannelStatusInfo? left, ChannelStatusInfo? right) =>
            Equals(left, right);

        public static bool operator !=(ChannelStatusInfo? left, ChannelStatusInfo? right) =>
            !Equals(left, right);

        public override string ToString() =>
            $"Ch{ChannelNumber}: {State}" + (ErrorMessage != null ? $" ({ErrorMessage})" : "");
    }
}
