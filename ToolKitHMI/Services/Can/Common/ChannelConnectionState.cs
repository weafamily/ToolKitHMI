namespace ToolKitHMI.Services.Can.Common
{
    /// <summary>通道连接状态</summary>
    public enum ChannelConnectionState
    {
        /// <summary>已断开</summary>
        Disconnected,
        /// <summary>连接中</summary>
        Connecting,
        /// <summary>已连接</summary>
        Connected,
        /// <summary>故障</summary>
        Faulted
    }
}
