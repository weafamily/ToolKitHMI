using System;
using ToolKitHMI.Services.Uds;

namespace ToolKitHMI.Models.Uds
{
    /// <summary>
    /// 安全解锁状态 (SID 0x27 解锁后持有的等级)
    /// </summary>
    public enum SecurityUnlockState : byte
    {
        /// <summary>未解锁</summary>
        Locked = 0,
        /// <summary>Level 1 已解锁</summary>
        Level1 = 1,
        /// <summary>Level 3 已解锁</summary>
        Level3 = 3,
        /// <summary>Level 5 已解锁</summary>
        Level5 = 5
    }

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

        /// <summary>安全解锁状态</summary>
        public SecurityUnlockState SecurityLevel { get; set; } = SecurityUnlockState.Locked;

        public string TesterPresentStatus { get; set; } = "未启动";

        public DateTime LastActivity { get; set; } = DateTime.Now;

        /// <summary>当前会话显示文本</summary>
        public string CurrentSessionDisplay =>
            CurrentSession.HasValue ? CurrentSession.Value.ToString() : "未激活";

        /// <summary>安全等级显示文本</summary>
        public string SecurityLevelDisplay =>
            SecurityLevel == SecurityUnlockState.Locked
                ? "未解锁"
                : $"Level {(byte)SecurityLevel}";
    }
}
