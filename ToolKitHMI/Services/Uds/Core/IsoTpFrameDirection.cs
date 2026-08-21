namespace ToolKitHMI.Services.Uds.Core
{
    /// <summary>ISO-TP 帧方向（发送 / 接收）。</summary>
    public enum IsoTpFrameDirection
    {
        /// <summary>发送方向（本端 → 总线）</summary>
        Send,

        /// <summary>接收方向（总线 → 本端）</summary>
        Receive
    }
}
