using System;

namespace ToolKitHMI.Models.Uds
{
    /// <summary>
    /// UDS 诊断会话信息，用于状态展示绑定
    /// </summary>
    public class UdsSessionInfo
    {
        public string EcuAddress { get; set; } = string.Empty;
        public string CurrentSession { get; set; } = "未激活";
        public string SecurityLevel { get; set; } = "未解锁";
        public string TesterPresentStatus { get; set; } = "未启动";
        public DateTime LastActivity { get; set; } = DateTime.Now;
    }
}
