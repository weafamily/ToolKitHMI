namespace ToolKitHMI.Services.HwaIoGen
{
    /// <summary>
    /// <see cref="IHwaCanIdConfigProvider.LoadAsync"/> 的返回结果，
    /// 携带实际生效配置与来源说明，用于 UI 提示与故障排查。
    /// </summary>
    public sealed class HwaCanIdConfigLoadResult
    {
        /// <summary>生效配置（永不 null）</summary>
        public HwaCanIdConfig Config { get; init; } = HwaCanIdConfig.Default;

        /// <summary>来源枚举</summary>
        public HwaCanIdConfigSource Source { get; init; } = HwaCanIdConfigSource.FallbackHardcode;

        /// <summary>人类可读来源路径（外部文件时填绝对路径，内嵌/兜底填说明文字）</summary>
        public string SourceDisplay { get; init; } = "硬编码兜底";
    }
}
