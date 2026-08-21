namespace ToolKitHMI.Models.Uds
{
    /// <summary>
    /// CAN ID 预设组 — 请求 / 响应 / 功能寻址三组 CAN ID 的组合，
    /// 用于 UDS 工具页的 CAN ID 预设 ComboBox 快速切换。
    /// </summary>
    public class CanIdSet
    {
        public string RequestCanId { get; set; } = string.Empty;
        public string ResponseCanId { get; set; } = string.Empty;
        public string FunctionCanId { get; set; } = string.Empty;
        public string DisplayName => $"TX={RequestCanId} / RX={ResponseCanId} / FN={FunctionCanId}";
    }
}
