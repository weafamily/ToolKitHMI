namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// 厂商映射查询设置能力（可选接口）。
    /// <para>
    /// 需要运行期修改"映射查询应用名 / 全量映射要求"的驱动实现此接口；
    /// Manager 只按接口调用，不依赖任何具体驱动类型。
    /// 设置仅当前进程有效，不持久化。
    /// </para>
    /// </summary>
    public interface ICanVendorSettings
    {
        /// <summary>
        /// 应用新的映射查询设置（应用名 + 全量映射要求），并使已加载的映射缓存失效。
        /// </summary>
        /// <param name="appName">映射查询应用名；空值表示恢复默认 <c>TSMaster</c>。</param>
        /// <param name="requireFullChannelMapping">是否要求逻辑通道 0..N 的映射必须完整。</param>
        /// <returns>成功返回 <c>null</c>；失败返回可直接展示的原因。</returns>
        string? ApplyMappingSettings(string? appName, bool requireFullChannelMapping);
    }
}
