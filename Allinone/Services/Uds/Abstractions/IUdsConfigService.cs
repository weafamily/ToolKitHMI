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
        /// 从指定路径的 JSON 文件异步加载配置。
        /// </summary>
        /// <param name="filePath">JSON 配置文件完整路径</param>
        /// <returns>成功返回 true；文件不存在或解析失败返回 false（保持原有配置不变）</returns>
        Task<bool> LoadConfigAsync(string filePath);

        /// <summary>
        /// 从嵌入式 JSON 资源加载配置（内嵌资源 udsCanIdPresets 的 embeddedConfig 关联）。
        /// 用作出厂默认配置（启动时自动加载）或切换寻址预设时的联动加载；
        /// 同样受 CanId 门禁约束。
        /// </summary>
        /// <param name="resourceName">嵌入式资源名（csproj EmbeddedResource 的 LogicalName）</param>
        /// <returns>成功返回 true；资源不存在或解析失败返回 false（保持原有配置不变）</returns>
        Task<bool> LoadEmbeddedConfigAsync(string resourceName);

        /// <summary>
        /// 导出标准模板到指定文件（P1-5）。
        /// 只读操作：构建默认模板 → 序列化 → 写文件，<b>不修改当前内存配置</b>
        /// （导出后 CurrentConfig 保持不变）。
        /// </summary>
        /// <param name="filePath">导出目标完整路径</param>
        /// <returns>成功返回 true；写入失败返回 false</returns>
        Task<bool> ExportTemplateAsync(string filePath);

        List<UdsParameterPresetJson> GetPresetsForService(byte sid);
        List<string> GetCmdPresets();
    }
}
