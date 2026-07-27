using System;
using System.Threading;
using ToolKitHMI.Models.Uds;

namespace ToolKitHMI.Services.Uds.Core
{
    /// <summary>
    /// <b>状态模式 (State Pattern)</b> — UDS 诊断会话状态机。
    ///
    /// 管理 Iso 14229-1 定义的三层会话：
    ///   Default → Extended → Programming → Default (超时回退)
    ///
    /// 核心规则:
    ///   - 离开非 Default 会话时重置安全状态
    ///   - S3 超时自动回退 Default（后台 Timer 自动检查）
    ///   - 线程安全的状态管理
    /// </summary>
    public class UdsSessionStateMachine : IDisposable
    {
        private readonly object _lock = new();
        private SessionType _currentSession = SessionType.Default;
        private bool _isAuthenticated;
        private byte _securityLevel;
        private DateTime _lastActivity = DateTime.UtcNow;
        private string _ecuAddress = string.Empty;

        /// <summary>S3 超时时间（ISO 14229-1 默认 5 秒）</summary>
        private TimeSpan _s3Timeout = TimeSpan.FromSeconds(5);

        /// <summary>后台 S3 超时检查定时器（周期 500ms）</summary>
        private readonly Timer _s3Timer;

        /// <summary>M-5 修复：Dispose 标志，防止 Timer 回调在 Dispose 后执行</summary>
        private volatile bool _disposed;

        public SessionType CurrentSession { get { lock (_lock) return _currentSession; } }
        public bool IsAuthenticated { get { lock (_lock) return _isAuthenticated; } }
        public byte SecurityLevel { get { lock (_lock) return _securityLevel; } }
        public DateTime LastActivity { get { lock (_lock) return _lastActivity; } }
        public string EcuAddress { get { lock (_lock) return _ecuAddress; } }

        /// <summary>
        /// 获取当前会话状态的原子快照（P3-7 修复：单次 lock 读取所有字段，避免不一致）。
        /// </summary>
        public UdsSessionInfo Snapshot
        {
            get
            {
                lock (_lock)
                {
                    return new UdsSessionInfo
                    {
                        EcuAddress = _ecuAddress,
                        CurrentSession = _currentSession,
                        SecurityLevel = _isAuthenticated ? ToUnlockState(_securityLevel) : SecurityUnlockState.Locked,
                        LastActivity = _lastActivity
                    };
                }
            }
        }

        private static SecurityUnlockState ToUnlockState(byte level) => level switch
        {
            1 => SecurityUnlockState.Level1,
            3 => SecurityUnlockState.Level3,
            5 => SecurityUnlockState.Level5,
            _ => SecurityUnlockState.Locked
        };

        public event Action<SessionType, bool, byte>? StateChanged;

        /// <summary>
        /// 构造函数 — 启动后台 S3 超时检查定时器（P1-3 修复）。
        /// 定器周期 500ms，自动检查 S3 超时并在超时后回退到 Default 会话。
        /// </summary>
        public UdsSessionStateMachine()
        {
            _s3Timer = new Timer(OnS3TimerTick, null, 500, 500);
        }

        /// <summary>设置 S3 超时时间（可在协议栈打开时配置）</summary>
        public void SetS3Timeout(TimeSpan timeout)
        {
            lock (_lock) _s3Timeout = timeout;
        }

        /// <summary>S3 定时器回调 — 检查超时并自动回退 Default 会话</summary>
        private void OnS3TimerTick(object? state)
        {
            // M-5 修复：Dispose 后不再处理回调
            if (_disposed) return;

            try
            {
                TimeSpan timeout;
                lock (_lock) timeout = _s3Timeout;

                if (CheckS3Timeout(timeout))
                {
                    // S3 超时，自动回退到 Default 会话
                    TransitionTo(SessionType.Default);
                }
            }
            catch (ObjectDisposedException) { /* Dispose 竞态，忽略 */ }
            catch (Exception)
            {
                // Timer 回调异常不应传播
            }
        }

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

        /// <summary>
        /// 释放资源 — 停止后台 S3 超时检查定时器（P1-3 修复）。
        /// M-5 修复：先标记 _disposed 停止回调，再 Change(Timeout.Infinite) 停止新回调，最后 Dispose。
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            // 先停止新回调触发，再 Dispose 释放定时器
            try { _s3Timer?.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
            try { _s3Timer?.Dispose(); } catch { }
        }
    }
}
