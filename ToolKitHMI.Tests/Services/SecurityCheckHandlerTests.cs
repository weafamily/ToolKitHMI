using System;
using FluentAssertions;
using ToolKitHMI.Services.Uds.Core;
using ToolKitHMI.Services.Uds.Interfaces;
using ToolKitHMI.Services.Uds.Pipeline;
using Xunit;

namespace ToolKitHMI.Tests.Services
{
    /// <summary>
    /// 安全访问校验测试 — 覆盖 0x2E(写DID)/0x2F(IO控制)/0x31(例程控制) 三类需要安全解锁的服务。
    ///
    /// 背景: 这三类服务在未解锁时由 <see cref="SecurityCheckHandler"/> 拦截，
    /// 错误信息下沉到详情面板。本测试确保拦截逻辑与文案正确，防止回归。
    /// 注意: UdsSessionStateMachine 内部有后台 Timer，测试必须 Dispose。
    /// </summary>
    public class SecurityCheckHandlerTests : IDisposable
    {
        private readonly UdsSessionStateMachine _sm = new();
        private readonly SecurityCheckHandler _handler = new();
        private readonly UdsRequestPipeline _pipeline = new();

        public void Dispose() => _sm.Dispose();

        private static UdsServiceContext CreateContext(byte sid) => new() { Sid = sid };

        // ═══════════════════════════════════════════════════════════
        //  SecurityCheckHandler — 未认证拦截
        // ═══════════════════════════════════════════════════════════

        [Theory]
        [InlineData((byte)0x2E)]
        [InlineData((byte)0x2F)]
        [InlineData((byte)0x31)]
        public void Handle_NotAuthenticated_RequiresSecuritySid_ReturnsUnlockError(byte sid)
        {
            var result = _handler.Handle(CreateContext(sid), _sm);

            result.Should().Be($"诊断服务 0x{sid:X2} 需要安全访问解锁");
        }

        // ═══════════════════════════════════════════════════════════
        //  SecurityCheckHandler — 已认证放行
        // ═══════════════════════════════════════════════════════════

        [Theory]
        [InlineData((byte)0x2E)]
        [InlineData((byte)0x2F)]
        [InlineData((byte)0x31)]
        public void Handle_Authenticated_RequiresSecuritySid_ReturnsNull(byte sid)
        {
            _sm.SetAuthenticated(1);

            _handler.Handle(CreateContext(sid), _sm).Should().BeNull();
        }

        // ═══════════════════════════════════════════════════════════
        //  SecurityCheckHandler — 无需安全访问的 SID 跳过
        // ═══════════════════════════════════════════════════════════

        [Theory]
        [InlineData((byte)0x22)] // 读 DID
        [InlineData((byte)0x19)] // 读 DTC
        [InlineData((byte)0x10)] // 会话控制
        public void Handle_SidNotRequiringSecurity_ReturnsNull(byte sid)
        {
            _handler.Handle(CreateContext(sid), _sm).Should().BeNull();
        }

        // ═══════════════════════════════════════════════════════════
        //  UdsRequestPipeline — 责任链整合（安全校验位于第 4 关）
        // ═══════════════════════════════════════════════════════════

        [Theory]
        [InlineData((byte)0x2E)]
        [InlineData((byte)0x2F)]
        [InlineData((byte)0x31)]
        public void Pipeline_NotAuthenticated_RequiresSecuritySid_ReturnsUnlockError(byte sid)
        {
            var result = _pipeline.Execute(CreateContext(sid), _sm);

            result.Should().Be($"诊断服务 0x{sid:X2} 需要安全访问解锁");
        }

        [Theory]
        [InlineData((byte)0x2E)]
        [InlineData((byte)0x2F)]
        [InlineData((byte)0x31)]
        public void Pipeline_Authenticated_RequiresSecuritySid_ReturnsNull(byte sid)
        {
            _sm.SetAuthenticated(1);

            _pipeline.Execute(CreateContext(sid), _sm).Should().BeNull();
        }
    }
}
