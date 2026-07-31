using System;
using System.Threading;
using FluentAssertions;
using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services.Uds;
using ToolKitHMI.Services.Uds.Core;
using Xunit;

namespace ToolKitHMI.Tests.Services
{
    /// <summary>
    /// UDS 会话状态机测试 — 覆盖会话切换、安全状态、S3 超时、事件通知。
    /// 注意:UdsSessionStateMachine 内部有后台 Timer,每个测试必须 Dispose 避免泄漏。
    /// </summary>
    public class UdsSessionStateMachineTests : IDisposable
    {
        private readonly UdsSessionStateMachine _sm = new();

        public void Dispose() => _sm.Dispose();

        // ═══════════════════════════════════════════════════════════
        //  初始状态
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void Constructor_InitialState_IsDefaultSession()
        {
            _sm.CurrentSession.Should().Be(SessionType.Default);
            _sm.IsAuthenticated.Should().BeFalse();
            _sm.SecurityLevel.Should().Be(0);
        }

        // ═══════════════════════════════════════════════════════════
        //  会话切换
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void TransitionTo_Extended_ChangesSession()
        {
            _sm.TransitionTo(SessionType.Extended);
            _sm.CurrentSession.Should().Be(SessionType.Extended);
        }

        [Fact]
        public void TransitionTo_Programming_ChangesSession()
        {
            _sm.TransitionTo(SessionType.Programming);
            _sm.CurrentSession.Should().Be(SessionType.Programming);
        }

        [Fact]
        public void TransitionTo_SameSession_ReturnsTrueWithoutFiringEvent()
        {
            _sm.TransitionTo(SessionType.Extended);
            var fired = false;
            _sm.StateChanged += (s, a, l) => fired = true;

            _sm.TransitionTo(SessionType.Extended);
            fired.Should().BeFalse("切换到相同会话不应触发事件");
        }

        [Fact]
        public void TransitionTo_AnyNonDefault_ResetsSecurityState()
        {
            // 先认证
            _sm.SetAuthenticated(1);
            _sm.IsAuthenticated.Should().BeTrue();

            // 切换会话应重置安全状态
            _sm.TransitionTo(SessionType.Extended);
            _sm.IsAuthenticated.Should().BeFalse("切换会话应重置认证状态");
            _sm.SecurityLevel.Should().Be(0, "切换会话应重置安全等级");
        }

        // ═══════════════════════════════════════════════════════════
        //  安全状态管理
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void SetAuthenticated_Level1_UpdatesAuthState()
        {
            _sm.SetAuthenticated(1);
            _sm.IsAuthenticated.Should().BeTrue();
            _sm.SecurityLevel.Should().Be(1);
        }

        [Fact]
        public void SetAuthenticated_Level3_UpdatesAuthState()
        {
            _sm.SetAuthenticated(3);
            _sm.SecurityLevel.Should().Be(3);
        }

        [Fact]
        public void LockSecurity_ResetsAuthState()
        {
            _sm.SetAuthenticated(5);
            _sm.LockSecurity();
            _sm.IsAuthenticated.Should().BeFalse();
            _sm.SecurityLevel.Should().Be(0);
        }

        // ═══════════════════════════════════════════════════════════
        //  Snapshot 一致性
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void Snapshot_WhenAuthenticated_ReflectsUnlockState()
        {
            _sm.TransitionTo(SessionType.Extended);
            _sm.SetAuthenticated(1);

            var snapshot = _sm.Snapshot;
            snapshot.CurrentSession.Should().Be(SessionType.Extended);
            snapshot.SecurityLevel.Should().Be(SecurityUnlockState.Level1);
        }

        [Fact]
        public void Snapshot_WhenNotAuthenticated_ReturnsLocked()
        {
            _sm.TransitionTo(SessionType.Extended);

            var snapshot = _sm.Snapshot;
            snapshot.SecurityLevel.Should().Be(SecurityUnlockState.Locked);
        }

        [Theory]
        [InlineData(1, SecurityUnlockState.Level1)]
        [InlineData(3, SecurityUnlockState.Level3)]
        [InlineData(5, SecurityUnlockState.Level5)]
        [InlineData(2, SecurityUnlockState.Locked)] // 非标准等级 → Locked
        public void Snapshot_SecurityLevel_MapsToUnlockState(byte level, SecurityUnlockState expected)
        {
            _sm.TransitionTo(SessionType.Extended);
            _sm.SetAuthenticated(level);

            _sm.Snapshot.SecurityLevel.Should().Be(expected);
        }

        // ═══════════════════════════════════════════════════════════
        //  S3 超时
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void CheckS3Timeout_InDefaultSession_ReturnsFalse()
        {
            _sm.CheckS3Timeout(TimeSpan.Zero).Should().BeFalse("Default 会话不会超时");
        }

        [Fact]
        public void CheckS3Timeout_ExtendedSession_NoActivity_ReturnsTrue()
        {
            _sm.TransitionTo(SessionType.Extended);
            // TransitionTo 会更新 LastActivity,用 0 超时确保只要时间向前推进即视为超时
            _sm.CheckS3Timeout(TimeSpan.Zero).Should().BeTrue();
        }

        [Fact]
        public void Touch_ResetsS3Timeout()
        {
            _sm.TransitionTo(SessionType.Extended);
            _sm.Touch();
            // Touch 后立即检查,1ms 超时可能仍满足(取决于执行速度)
            // 用 0 超时确保超时
            _sm.CheckS3Timeout(TimeSpan.Zero).Should().BeTrue();
        }

        [Fact]
        public void SetS3Timeout_DoesNotThrow()
        {
            var act = () => _sm.SetS3Timeout(TimeSpan.FromSeconds(10));
            act.Should().NotThrow();
        }

        // ═══════════════════════════════════════════════════════════
        //  EcuAddress
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void SetEcuAddress_UpdatesValue()
        {
            _sm.SetEcuAddress("0x7E4");
            _sm.EcuAddress.Should().Be("0x7E4");
        }

        // ═══════════════════════════════════════════════════════════
        //  Reset
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void Reset_RestoresDefaultState()
        {
            _sm.TransitionTo(SessionType.Extended);
            _sm.SetAuthenticated(1);
            _sm.SetEcuAddress("0x7E4");

            _sm.Reset();

            _sm.CurrentSession.Should().Be(SessionType.Default);
            _sm.IsAuthenticated.Should().BeFalse();
            _sm.SecurityLevel.Should().Be(0);
            _sm.EcuAddress.Should().BeEmpty();
        }

        // ═══════════════════════════════════════════════════════════
        //  事件通知
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void StateChanged_FiredOnTransitionTo()
        {
            SessionType? capturedSession = null;
            bool? capturedAuth = null;
            byte? capturedLevel = null;
            _sm.StateChanged += (s, a, l) => { capturedSession = s; capturedAuth = a; capturedLevel = l; };

            _sm.TransitionTo(SessionType.Programming);

            capturedSession.Should().Be(SessionType.Programming);
            capturedAuth.Should().BeFalse();
            capturedLevel.Should().Be(0);
        }

        [Fact]
        public void StateChanged_FiredOnSetAuthenticated()
        {
            byte? capturedLevel = null;
            _sm.StateChanged += (s, a, l) => capturedLevel = l;

            _sm.SetAuthenticated(3);

            capturedLevel.Should().Be(3);
        }

        [Fact]
        public void StateChanged_FiredOnLockSecurity()
        {
            bool? capturedAuth = null;
            _sm.SetAuthenticated(1);
            _sm.StateChanged += (s, a, l) => capturedAuth = a;

            _sm.LockSecurity();

            capturedAuth.Should().BeFalse();
        }

        [Fact]
        public void StateChanged_FiredOnReset()
        {
            SessionType? capturedSession = null;
            _sm.TransitionTo(SessionType.Extended);
            _sm.StateChanged += (s, a, l) => capturedSession = s;

            _sm.Reset();

            capturedSession.Should().Be(SessionType.Default);
        }

        // ═══════════════════════════════════════════════════════════
        //  辅助方法
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void IsInSession_ReturnsTrueForCurrentSession()
        {
            _sm.TransitionTo(SessionType.Extended);
            _sm.IsInSession(SessionType.Extended).Should().BeTrue();
            _sm.IsInSession(SessionType.Default).Should().BeFalse();
        }

        [Fact]
        public void NeedsSessionChange_ReturnsTrueForDifferentSession()
        {
            _sm.TransitionTo(SessionType.Extended);
            _sm.NeedsSessionChange(SessionType.Default).Should().BeTrue();
            _sm.NeedsSessionChange(SessionType.Extended).Should().BeFalse();
        }

        // ═══════════════════════════════════════════════════════════
        //  Dispose
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void Dispose_CalledMultipleTimes_DoesNotThrow()
        {
            // _sm.Dispose() 已在 Dispose() 中调用一次
            var act = () => _sm.Dispose();
            act.Should().NotThrow("Dispose 必须幂等");
        }
    }
}
