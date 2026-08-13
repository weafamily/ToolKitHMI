using System.Collections.Generic;
using System.Threading.Tasks;

namespace ToolKitHMI.Services.Uds
{
    /// <summary>
    /// UDS 配置服务接口
    /// </summary>
    public interface IUdsConfigService
    {
        event System.EventHandler? ConfigChanged;
        UdsServiceRootConfig CurrentConfig { get; }
        string ConfigFilePath { get; }
        bool ConfigFileExists { get; }
        Task<bool> LoadConfigAsync(string filePath);
        Task<bool> SaveConfigAsync(string? filePath = null);
        void ApplyDefaultTemplate();
        List<UdsParameterPresetJson> GetPresetsForService(byte sid);
        List<string> GetCmdPresets();
    }
}
