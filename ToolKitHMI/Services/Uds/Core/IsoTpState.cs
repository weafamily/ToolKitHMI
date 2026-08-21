namespace ToolKitHMI.Services.Uds.Core
{
    /// <summary>
    /// ISO-TP 传输层状态。
    ///
    /// 状态转换图:
    ///
    ///  发送路径:
    ///    Idle → SendSF ──────────────────────────→ Done
    ///    Idle → SendFF → WaitFC → SendCF ────────→ Done
    ///                              ↑   (blockSize>0 时回到 WaitFC)
    ///
    ///  接收路径:
    ///    Idle → RecvSF ──────────────────────────→ Done
    ///    Idle → RecvFF → SendFC → RecvCF ────────→ Done
    ///                              ↑   (还有数据时继续 RecvCF)
    /// </summary>
    public enum IsoTpState
    {
        /// <summary>空闲，无活动事务</summary>
        Idle,

        // ── 发送状态 ──
        /// <summary>已发送 SF，等待响应</summary>
        SendSF_WaitResponse,
        /// <summary>已发送 FF，等待 ECU 流控帧</summary>
        SendFF_WaitFC,
        /// <summary>正在发送连续帧</summary>
        SendCF,

        // ── 接收状态 ──
        /// <summary>等待 ECU 响应帧</summary>
        Recv_WaitFrame,
        /// <summary>收到 FF，正在发送 FC</summary>
        RecvFF_SendFC,
        /// <summary>已发送 FC，正在接收连续帧</summary>
        RecvCF,

        /// <summary>事务完成</summary>
        Done,
        /// <summary>错误状态</summary>
        Error
    }
}
