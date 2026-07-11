using System;
using Prism.Mvvm;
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
    /// UDS 诊断会话信息，用于状态展示绑定。继承 Prism BindableBase 实现属性级变更通知。
    /// </summary>
    public class UdsSessionInfo : BindableBase
    {
        private string _ecuAddress = string.Empty;
        private SessionType? _currentSession;
        private SecurityUnlockState _securityLevel = SecurityUnlockState.Locked;
        private string _testerPresentStatus = "未启动";
        private DateTime _lastActivity = DateTime.Now;

        public string EcuAddress
        {
            get => _ecuAddress;
            set => SetProperty(ref _ecuAddress, value);
        }

        /// <summary>当前会话类型 (null 表示协议栈未打开/未激活)</summary>
        public SessionType? CurrentSession
        {
            get => _currentSession;
            set
            {
                if (SetProperty(ref _currentSession, value))
                    RaisePropertyChanged(nameof(CurrentSessionDisplay));
            }
        }

        /// <summary>安全解锁状态</summary>
        public SecurityUnlockState SecurityLevel
        {
            get => _securityLevel;
            set
            {
                if (SetProperty(ref _securityLevel, value))
                    RaisePropertyChanged(nameof(SecurityLevelDisplay));
            }
        }

        public string TesterPresentStatus
        {
            get => _testerPresentStatus;
            set => SetProperty(ref _testerPresentStatus, value);
        }

        public DateTime LastActivity
        {
            get => _lastActivity;
            set => SetProperty(ref _lastActivity, value);
        }

        /// <summary>当前会话显示文本</summary>
        public string CurrentSessionDisplay =>
            _currentSession.HasValue ? _currentSession.Value.ToString() : "未激活";

        /// <summary>安全等级显示文本</summary>
        public string SecurityLevelDisplay =>
            _securityLevel == SecurityUnlockState.Locked
                ? "未解锁"
                : $"Level {(byte)_securityLevel}";
    }
}
