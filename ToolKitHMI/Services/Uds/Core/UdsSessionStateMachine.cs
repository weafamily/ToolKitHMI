using System;
using ToolKitHMI.Models.Uds;

namespace ToolKitHMI.Services.Uds.Core
{
    /// <summary>
    /// <b>状态模式 (State Pattern)</b> — UDS 诊断会话状态机。
    /// 
    /// 管理 ISO 14229-1 定义的三层会话：
    ///   Default → Extended → Programming → Default (超时回退)
    /// 
    /// 核心规则:
    ///   - 离开非 Default 会话时重置安全状态
    ///   - S3 超时自动回退 Default
    ///   - 线程安全的状态管理
    /// </summary>
    public class UdsSessionStateMachine
    {
        private readonly object _lock = new();
        private SessionType _currentSession = SessionType.Default;
        private bool _isAuthenticated;
        private byte _securityLevel;
        private DateTime _lastActivity = DateTime.UtcNow;
        private string _ecuAddress = string.Empty;

        public SessionType CurrentSession { get { lock (_lock) return _currentSession; } }
        public bool IsAuthenticated { get { lock (_lock) return _isAuthenticated; } }
        public byte SecurityLevel { get { lock (_lock) return _securityLevel; } }
        public DateTime LastActivity { get { lock (_lock) return _lastActivity; } }
        public string EcuAddress { get { lock (_lock) return _ecuAddress; } }

        public UdsSessionInfo Snapshot => new()
        {
            EcuAddress = EcuAddress,
            CurrentSession = CurrentSession,
            SecurityLevel = IsAuthenticated ? ToUnlockState(SecurityLevel) : SecurityUnlockState.Locked,
            LastActivity = LastActivity
        };

        private static SecurityUnlockState ToUnlockState(byte level) => level switch
        {
            1 => SecurityUnlockState.Level1,
            3 => SecurityUnlockState.Level3,
            5 => SecurityUnlockState.Level5,
            _ => SecurityUnlockState.Locked
        };

        public event Action<SessionType, bool, byte>? StateChanged;

        public void Touch()
        {
            lock (_lock) _lastActivity = DateTime.UtcNow;
        }

        public void SetEcuAddress(string address)
        {
            lock (_lock) _ecuAddress = address;
        }

        public bool TransitionTo(SessionType target)
        {
            SessionType newSession;
            bool newAuth;
            byte newLevel;
            bool changed;

            lock (_lock)
            {
                if (_currentSession == target) return true;

                // ISO 14229-1: 任何会话切换都应重置安全状态
                _isAuthenticated = false;
                _securityLevel = 0;
                _currentSession = target;
                _lastActivity = DateTime.UtcNow;
                newSession = _currentSession;
                newAuth = _isAuthenticated;
                newLevel = _securityLevel;
                changed = true;
            }

            // 事件触发移到 lock 外部，避免订阅者回调访问 Snapshot 时死锁
            if (changed)
            {
                StateChanged?.Invoke(newSession, newAuth, newLevel);
            }
            return true;
        }

        public bool IsInSession(SessionType required) => CurrentSession == required;

        public bool NeedsSessionChange(SessionType required) => CurrentSession != required;

        public void SetAuthenticated(byte level)
        {
            SessionType newSession;
            bool newAuth;
            byte newLevel;

            lock (_lock)
            {
                _isAuthenticated = true;
                _securityLevel = level;
                newSession = _currentSession;
                newAuth = _isAuthenticated;
                newLevel = _securityLevel;
            }

            StateChanged?.Invoke(newSession, newAuth, newLevel);
        }

        public void LockSecurity()
        {
            SessionType newSession;
            bool newAuth;
            byte newLevel;

            lock (_lock)
            {
                _isAuthenticated = false;
                _securityLevel = 0;
                newSession = _currentSession;
                newAuth = _isAuthenticated;
                newLevel = _securityLevel;
            }

            StateChanged?.Invoke(newSession, newAuth, newLevel);
        }

        public bool CheckS3Timeout(TimeSpan s3Timeout)
        {
            lock (_lock)
            {
                if (_currentSession == SessionType.Default) return false;
                return DateTime.UtcNow - _lastActivity > s3Timeout;
            }
        }

        public void Reset()
        {
            SessionType newSession;
            bool newAuth;
            byte newLevel;

            lock (_lock)
            {
                _currentSession = SessionType.Default;
                _isAuthenticated = false;
                _securityLevel = 0;
                _lastActivity = DateTime.UtcNow;
                _ecuAddress = string.Empty;
                newSession = _currentSession;
                newAuth = _isAuthenticated;
                newLevel = _securityLevel;
            }

            // 事件触发移到 lock 外部，与 TransitionTo/SetAuthenticated/LockSecurity 保持一致
            StateChanged?.Invoke(newSession, newAuth, newLevel);
        }
    }
}
