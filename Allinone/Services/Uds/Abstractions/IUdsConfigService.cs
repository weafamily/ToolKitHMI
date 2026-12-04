using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Allinone.Services.Uds.Common;

namespace Allinone.Services.Uds.Abstractions
{
    /// <summary>
    /// UDS 配置服务接口
    /// </summary>
    public interface IUdsConfigService
    {
        event EventHandler? ConfigChanged;
        UdsServiceRootConfig CurrentConfig { get; }

        /// <summary>
        /// 当前配置对应的参数标识符名称目录（不可变快照，配置加载成功后整体替换）。
        /// 供诊断日志等展示层注入使用，避免依赖静态全局状态。
        /// </summary>
        ParameterNameCatalog ParameterNames { get; }

        /// <summary>
        /// 从指定路径的 JSON 文件异步加载配置。
        /// </summary>
        /// <param name="filePath">JSON 配置文件完整路径</param>
        /// <returns>成功返回 true；文件不存在或解析失败返回 false（保持原有配置不变）</returns>
        Task<bool> AsyncLoadConfig(string filePath);

        /// <summary>
        /// 从嵌入式 JSON 资源加载配置（内嵌资源 udsCanIdPresets 的 embeddedConfig 关联）。
        /// 用作出厂默认配置（启动时自动加载）或切换寻址预设时的联动加载；
        /// 同样受 CanId 门禁约束。
        /// </summary>
        /// <param name="resourceName">嵌入式资源名（csproj EmbeddedResource 的 LogicalName）</param>
        /// <returns>成功返回 true；资源不存在或解析失败返回 false（保持原有配置不变）</returns>
        Task<bool> AsyncLoadEmbeddedConfig(string resourceName);

        /// <summary>
        /// 导出配置到指定文件（只读操作）。
        /// 导出源由嵌入式预设配置资源决定：资源可用时导出该出厂配置，
        /// 资源名为空/资源缺失/内容非法时回退标准模板；两种来源均<b>不修改当前内存配置</b>
        /// （导出后 CurrentConfig 保持不变）。
        /// </summary>
        /// <param name="presetResourceName">预设嵌入式配置资源名；null/空白表示直接导出标准模板</param>
        /// <param name="filePath">导出目标完整路径</param>
        /// <returns>成功返回 true；路径非法或写入失败返回 false</returns>
        Task<bool> AsyncExportConfig(string? presetResourceName, string filePath);

        /// <summary>
        /// 判断指定嵌入式预设配置资源当前是否可用（存在且可反序列化）。
        /// 供调用方在导出前决定文件名/文案，避免"文件名带预设名而内容实为标准模板"。
        /// </summary>
        /// <param name="presetResourceName">预设嵌入式配置资源名</param>
        /// <returns>可用返回 true；资源名为空/资源缺失/为空/解析失败返回 false</returns>
        bool IsPresetConfigAvailable(string? presetResourceName);

        List<UdsParameterPresetJson> GetPresetsForService(byte sid);
        List<string> GetCmdPresets();
    }
}
