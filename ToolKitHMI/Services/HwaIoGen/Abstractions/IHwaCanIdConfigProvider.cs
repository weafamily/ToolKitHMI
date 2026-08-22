namespace ToolKitHMI.Services.HwaIoGen
{
    /// <summary>
    /// HWA IO 代码生成 CAN ID 配置供应器。
    /// 职责：按"外部 Files/hwa_canid_config.json → 内嵌默认 → 硬编码兜底"
    /// 三优先级合并读取。
    /// </summary>
    public interface IHwaCanIdConfigProvider
    {
        /// <summary>
        /// 按优先级加载 CAN ID 配置。
        /// 永不返回 null；任何失败最终回退到 <see cref="HwaCanIdConfig.Default"/>。
        /// </summary>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>加载结果（含实际生效配置 + 本次来源说明）</returns>
        Task<HwaCanIdConfigLoadResult> LoadAsync(CancellationToken cancellationToken = default);
    }
}
