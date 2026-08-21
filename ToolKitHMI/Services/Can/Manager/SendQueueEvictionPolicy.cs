namespace ToolKitHMI.Services.Can.Manager
{
    /// <summary>发送队列满时的淘汰策略（开闭原则：新增策略不触碰调用方）。</summary>
    public enum SendQueueEvictionPolicy
    {
        /// <summary>丢弃最旧条目（默认）：新条目优先入队，保证新请求不被拒。</summary>
        DropOldest,

        /// <summary>拒绝新条目：满时立即完成并返回失败，不淘汰已有条目。</summary>
        RejectNew
    }
}
