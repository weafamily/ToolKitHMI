using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ToolKitHMI.Services.Uds
{
    /// <summary>
    /// UDS 配置服务接口
    /// </summary>
    public interface IUdsConfigService
    {
        event EventHandler? ConfigChanged;
        UdsServiceRootConfig CurrentConfig { get; }
        string ConfigFilePath { get; }
        bool ConfigFileExists { get; }
        Task<bool> LoadConfigAsync(string filePath);
        Task<bool> SaveConfigAsync(string? filePath = null);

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
