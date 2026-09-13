using System.Collections.Generic;
using FluentAssertions;
using Allinone.Services.Uds;
using Xunit;
using Allinone.Services.Uds.Common;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// UdsSessionRequirements 常量源测试 — 验证需要 Extended 会话的诊断服务 SID 集合的完整性与正确性。
    ///
    /// 该集合由责任链会话校验（SessionCheckHandler）使用（仅日志提示），必须保证：
    ///   1. 恰好包含 9 个需要 Extended 会话的标准服务 SID；
    ///   2. 不包含 Default 会话服务（0x10/0x22/0x19/0x3E）；
    ///   3. 不包含 Programming 会话刷写服务（0x34/0x36/0x37/0x38）。
    /// </summary>
    public class UdsSessionRequirementsTests
    {
        [Fact]
        public void ExtendedSessionServices_Count_EqualsNine()
        {
            UdsSessionRequirements.ExtendedSessionServices.Should().HaveCount(9);
        }

        [Theory]
        [InlineData((byte)0x11)] // ECUReset
        [InlineData((byte)0x27)] // SecurityAccess
        [InlineData((byte)0x2E)] // WriteDataByIdentifier
        [InlineData((byte)0x2F)] // InputOutputControlByIdentifier
        [InlineData((byte)0x31)] // RoutineControl
        [InlineData((byte)0x28)] // CommunicationControl
        [InlineData((byte)0x85)] // ControlDTCSetting
        [InlineData((byte)0x14)] // ClearDiagnosticInformation
        [InlineData((byte)0x23)] // ReadMemoryByAddress
        public void ExtendedSessionServices_Contains_AllRequiredExtendedSids(byte sid)
        {
            UdsSessionRequirements.ExtendedSessionServices.Should().Contain(sid);
        }

        [Theory]
        [InlineData((byte)0x10)] // SessionControl — Default 会话服务
        [InlineData((byte)0x22)] // ReadDataByIdentifier — Default 会话服务
        [InlineData((byte)0x19)] // ReadDTCInformation — Default 会话服务
        [InlineData((byte)0x3E)] // TesterPresent — Default 会话即可发送（已从列表移除）
        [InlineData((byte)0x34)] // RequestDownload — Programming 会话服务
        [InlineData((byte)0x36)] // TransferData — Programming 会话服务
        [InlineData((byte)0x37)] // RequestTransferExit — Programming 会话服务
        [InlineData((byte)0x38)] // RequestFileTransfer — Programming 会话服务
        public void ExtendedSessionServices_DoesNotContain_NonExtendedSids(byte sid)
        {
            UdsSessionRequirements.ExtendedSessionServices.Should().NotContain(sid);
        }

        [Fact]
        public void ExtendedSessionServices_IsNotNull()
        {
            UdsSessionRequirements.ExtendedSessionServices.Should().NotBeNull();
        }

        [Theory]
        [InlineData((byte)0x00)] // 非法 SID 下限
        [InlineData((byte)0xFF)] // 非法 SID 上限
        public void ExtendedSessionServices_DoesNotContain_InvalidBoundarySids(byte sid)
        {
            UdsSessionRequirements.ExtendedSessionServices.Should().NotContain(sid);
        }

        [Fact]
        public void ExtendedSessionServices_ContainsExactly_ExpectedSids()
        {
            var expected = new HashSet<byte> { 0x11, 0x27, 0x2E, 0x2F, 0x31, 0x28, 0x85, 0x14, 0x23 };

            UdsSessionRequirements.ExtendedSessionServices.Should().BeEquivalentTo(expected);
        }
    }
}
