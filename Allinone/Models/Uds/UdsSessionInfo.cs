using System;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Common;

namespace Allinone.Models.Uds
{
    /// <summary>
    /// UDS 诊断会话信息快照，用于 UI 状态展示绑定。
    /// 由状态机一次性构建（<c>UdsSessionStateMachine.Snapshot</c>），构建后不再变更，
    /// UI 通过 ViewModel 的 <c>SessionInfo</c> 属性整体替换来刷新，无需逐属性变更通知。
    /// </summary>
    public class UdsSessionInfo
    {
        public string EcuAddress { get; set; } = string.Empty;

        /// <summary>当前会话类型 (null 表示协议栈未打开/未激活)</summary>
        public SessionType? CurrentSession { get; set; }

        /// <summary>
        /// 安全解锁等级（原始子功能值，0 表示未解锁）。
        /// ISO 14229-1 中安全等级为单字节，常见值如 0x01/0x03/0x05/0x11/0x61 等，
        /// 故用 byte 而非枚举，避免新增扩展等级时被误映射为"未解锁"。
        /// </summary>
        public byte SecurityLevel { get; set; }

        public string TesterPresentStatus { get; set; } = "未启动";

        public DateTime LastActivity { get; set; } = DateTime.Now;

        /// <summary>当前会话显示文本</summary>
        public string CurrentSessionDisplay =>
            CurrentSession.HasValue ? CurrentSession.Value.ToString() : "未激活";

        /// <summary>安全等级显示文本</summary>
        public string SecurityLevelDisplay =>
            SecurityLevel == 0
                ? "未解锁"
                : $"Level ${SecurityLevel:X2}";
    }
}
