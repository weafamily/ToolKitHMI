namespace ToolKitHMI.Services.HwaIoGen
{
    /// <summary>
    /// CAN ID 配置来源枚举。
    /// 由 <see cref="IHwaCanIdConfigProvider.LoadAsync"/> 输出，
    /// 用于 UI 显示当前配置的来源与优先级定位。
    /// </summary>
    public enum HwaCanIdConfigSource
    {
        /// <summary>应用目录 Files/hwa_canid_config.json（最高优先级）</summary>
        ExternalFile = 0,

        /// <summary>程序集内嵌资源 Files.hwa_canid_config.json</summary>
        EmbeddedResource = 1,

        /// <summary>兜底硬编码（<see cref="HwaCanIdConfig.Default"/>），最低优先级</summary>
        FallbackHardcode = 2,
    }
}
