namespace ToolKitHMI.Services.HwaIoGen
{
    /// <summary>
    /// HWA IO 代码生成 CAN ID 配置供应器。
    /// 职责：按"外部 Files/hwa_canid_config.json → 内嵌默认 → 硬编码兜底"
    /// 三优先级合并读取，并提供"把当前配置写回到外部 JSON 文件"的持久化能力。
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

        /// <summary>
        /// 把配置写回到应用运行目录下的 Files/hwa_canid_config.json 外部文件。
        /// 下次启动时该文件优先级高于内嵌默认，用户修改即持久化。
        /// </summary>
        /// <param name="config">要保存的配置</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>保存成功=true；失败返回 false（失败原因写 Provider 内部日志）</returns>
        Task<bool> SaveExternalAsync(HwaCanIdConfig config, CancellationToken cancellationToken = default);
    }
}
