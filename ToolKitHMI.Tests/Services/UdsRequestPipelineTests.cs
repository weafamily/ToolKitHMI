using System;
using FluentAssertions;
using ToolKitHMI.Services.Uds.Core;
using ToolKitHMI.Services.Uds.Interfaces;
using ToolKitHMI.Services.Uds.Pipeline;
using Xunit;

namespace ToolKitHMI.Tests.Services
{
    /// <summary>
    /// 请求预处理管道测试 — 覆盖参数校验、定时校验、会话校验。
    ///
    /// 安全访问校验（原 SecurityCheckHandler）已移除：
    ///   0x2E(写DID)/0x2F(IO控制)/0x31(例程控制) 在未解锁安全等级时不再由本地拦截，
    ///   而是实际发送到 ECU，由 ECU 返回 NRC 0x33 (securityAccessDenied) 否定响应。
    ///   协议栈层 UdsProtocolStack.ExecuteAsync 会将该否定响应记录为 Negative，
    ///   并携带正确的请求数据到诊断日志请求列。
    ///
    /// 注意: UdsSessionStateMachine 内部有后台 Timer，测试必须 Dispose。
    /// </summary>
    public class UdsRequestPipelineTests : IDisposable
    {
        private readonly UdsSessionStateMachine _sm = new();
        private readonly UdsRequestPipeline _pipeline = new();

        public void Dispose()
        {
            _sm.Dispose();
            GC.SuppressFinalize(this);
        }

        private static UdsServiceContext CreateContext(byte sid) => new() { Sid = sid };

        // ═══════════════════════════════════════════════════════════
        //  安全访问相关 SID — 未解锁时不再本地拦截，放行发送
        // ═══════════════════════════════════════════════════════════

        [Theory]
        [InlineData((byte)0x2E)]
        [InlineData((byte)0x2F)]
        [InlineData((byte)0x31)]
        public void Execute_NotAuthenticated_SecurityRequiredSids_ReturnsNull(byte sid)
        {
            // 未认证状态下，写DID/IO控制/例程控制应放行，由 ECU 决定是否返回 NRC 0x33
            _pipeline.Execute(CreateContext(sid), _sm).Should().BeNull();
        }

        [Theory]
        [InlineData((byte)0x2E)]
        [InlineData((byte)0x2F)]
        [InlineData((byte)0x31)]
        public void Execute_Authenticated_SecurityRequiredSids_ReturnsNull(byte sid)
        {
            _sm.SetAuthenticated(1);

            _pipeline.Execute(CreateContext(sid), _sm).Should().BeNull();
        }

        // ═══════════════════════════════════════════════════════════
        //  参数校验 — 管道仍拦截非法输入
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void Execute_EmptySid_ReturnsParameterError()
        {
            _pipeline.Execute(CreateContext(0x00), _sm).Should().Be("SID 不能为空");
        }

        [Fact]
        public void Execute_InvalidSubFunction_ReturnsParameterError()
        {
            var context = CreateContext(0x10);
            context.SubFunctionId = 0xFF;

            _pipeline.Execute(context, _sm).Should().Be($"子功能值非法: 0x{0xFF:X2}");
        }

        // ═══════════════════════════════════════════════════════════
        //  会话校验 — 编程会话服务不再本地拦截，依赖 ECU NRC 反馈
        // ═══════════════════════════════════════════════════════════

        [Theory]
        [InlineData((byte)0x34)]
        [InlineData((byte)0x36)]
        [InlineData((byte)0x37)]
        [InlineData((byte)0x38)]
        public void Execute_ProgrammingRequiredSid_InDefaultSession_ReturnsNull(byte sid)
        {
            // 刷写服务不再由本地硬拦截，直接放行发送，由 ECU 返回 NRC 0x7F 反馈
            _pipeline.Execute(CreateContext(sid), _sm).Should().BeNull();
        }
    }
}
