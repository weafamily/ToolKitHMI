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
            CurrentSession = CurrentSession.ToString(),
            SecurityLevel = IsAuthenticated ? $"Level {SecurityLevel}" : "未解锁",
            LastActivity = LastActivity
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
            lock (_lock)
            {
                if (_currentSession == target) return true;

                if (_currentSession != SessionType.Default && target == SessionType.Default)
                {
                    _isAuthenticated = false;
                    _securityLevel = 0;
                }
                _currentSession = target;
                _lastActivity = DateTime.UtcNow;
                StateChanged?.Invoke(_currentSession, _isAuthenticated, _securityLevel);
                return true;
            }
        }

        public bool IsInSession(SessionType required) => CurrentSession == required;

        public bool NeedsSessionChange(SessionType required) => CurrentSession != required;

        public void SetAuthenticated(byte level)
        {
            lock (_lock) { _isAuthenticated = true; _securityLevel = level; }
        }

        public void LockSecurity()
        {
            lock (_lock) { _isAuthenticated = false; _securityLevel = 0; }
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
            lock (_lock)
            {
                _currentSession = SessionType.Default;
                _isAuthenticated = false;
                _securityLevel = 0;
                _lastActivity = DateTime.UtcNow;
                _ecuAddress = string.Empty;
            }
        }
    }
}
