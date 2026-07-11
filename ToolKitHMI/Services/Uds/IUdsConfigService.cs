using System.Collections.Generic;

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
        bool LoadConfig(string filePath);
        bool SaveConfig(string? filePath = null);
        void ApplyDefaultTemplate();
        List<UdsParameterPresetJson> GetPresetsForService(byte sid);
    }
}
