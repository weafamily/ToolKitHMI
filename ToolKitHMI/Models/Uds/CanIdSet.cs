using System;

namespace ToolKitHMI.Models.Uds
{
    /// <summary>
    /// CAN ID 预设组 — 请求 / 响应 / 功能寻址三组 CAN ID 的组合，
    /// 用于 UDS 工具页的 CAN ID 预设 ComboBox 快速切换。
    /// </summary>
    public class CanIdSet
    {
        /// <summary>预设名称（app.config udsCanIdPresets 节的 name 属性）：
        /// 约定为 OemType 枚举同名字符串，切换预设时据此单向联动安全算法；
        /// 空/非 OemType 名字不联动（仅作人工标注）</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>关联的嵌入式 JSON 配置资源名（app.config embeddedConfig 属性，
        /// 对应 csproj EmbeddedResource 的 LogicalName）：启动时自动加载第一个含此属性的
        /// 预设配置作为出厂默认；切换预设时联动加载对应嵌入式配置；
        /// 空表示该预设无关联嵌入式配置</summary>
        public string EmbeddedConfigResource { get; set; } = string.Empty;

        public string RequestCanId { get; set; } = string.Empty;
        public string ResponseCanId { get; set; } = string.Empty;
        public string FunctionCanId { get; set; } = string.Empty;

        /// <summary>ComboBox 显示文本</summary>
        public string DisplayName => $"TX={RequestCanId} / RX={ResponseCanId} / FN={FunctionCanId}";

        /// <summary>
        /// 预设名称对应的 <see cref="OemType"/>（大小写不敏感解析）；
        /// Name 为空或非 OemType 同名字符串时返回 null（无算法联动）。
        /// </summary>
        public OemType? LinkedOemType =>
            Enum.TryParse<OemType>(Name, ignoreCase: true, out var oem) ? oem : null;
    }
}
