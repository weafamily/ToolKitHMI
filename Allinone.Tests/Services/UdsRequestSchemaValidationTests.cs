using System;
using FluentAssertions;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Services;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 请求 schema 校验测试 — 验证各服务在 BuildRequest 前按 ISO 14229-1 拒绝非法参数，
    /// 且不再使用危险缺省值（0x14 全清、0x28 禁发、0x19 默认 0x02）。
    /// </summary>
    public class UdsRequestSchemaValidationTests
    {
        // ═══════════════════════════════════════════════════════════
        //  0x14 ClearDiagnosticInformation
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void ClearDiagnosticInfo_MissingPayload_Rejected()
        {
            var handler = new ClearDiagnosticInfoHandler();
            var context = new UdsServiceContext { Sid = 0x14 };

            handler.ValidateRequest(context).Should().Contain("3 字节 DTC 组");
            var act = () => handler.BuildRequest(context);
            act.Should().Throw<InvalidOperationException>();
        }

        [Fact]
        public void ClearDiagnosticInfo_ExtraPayload_Rejected()
        {
            var handler = new ClearDiagnosticInfoHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x14,
                DataPayload = new byte[] { 0xFF, 0xFF, 0xFF, 0x00 }
            };

            handler.ValidateRequest(context).Should().Contain("3 字节 DTC 组");
        }

        [Fact]
        public void ClearDiagnosticInfo_ThreeBytes_AcceptedWithoutAppend()
        {
            var handler = new ClearDiagnosticInfoHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x14,
                DataPayload = new byte[] { 0x01, 0x02, 0x03 }
            };

            handler.ValidateRequest(context).Should().BeNull();
            handler.BuildRequest(context).Should().Equal(new byte[] { 0x14, 0x01, 0x02, 0x03 });
        }

        // ═══════════════════════════════════════════════════════════
        //  0x28 CommunicationControl
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void CommunicationControl_MissingControlType_Rejected()
        {
            var handler = new CommunicationControlHandler();
            var context = new UdsServiceContext { Sid = 0x28 };

            handler.ValidateRequest(context).Should().Contain("控制类型");
        }

        [Fact]
        public void CommunicationControl_InvalidControlType_Rejected()
        {
            var handler = new CommunicationControlHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x28,
                SubFunctionId = 0x06,
                DataPayload = new byte[] { 0x00 }
            };

            handler.ValidateRequest(context).Should().Contain("控制类型");
        }

        [Fact]
        public void CommunicationControl_MissingCommunicationType_Rejected()
        {
            var handler = new CommunicationControlHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x28,
                SubFunctionId = 0x01
            };

            handler.ValidateRequest(context).Should().Contain("communicationType");
        }

        [Fact]
        public void CommunicationControl_InvalidCommunicationType_Rejected()
        {
            var handler = new CommunicationControlHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x28,
                SubFunctionId = 0x01,
                DataPayload = new byte[] { 0x04 }
            };

            handler.ValidateRequest(context).Should().Contain("保留位");
        }

        [Fact]
        public void CommunicationControl_ExtraPayload_Rejected()
        {
            // ISO 14229-1：0x00-0x03 的请求仅为 SID + controlType + communicationType，
            // 不得静默追加额外字节。
            var handler = new CommunicationControlHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x28,
                SubFunctionId = 0x01,
                DataPayload = new byte[] { 0x00, 0x11 }
            };

            handler.ValidateRequest(context).Should().Contain("仅提供 1 字节");
        }

        [Fact]
        public void CommunicationControl_NoMessageTypeSelected_Rejected()
        {
            // communicationType=0x00 表示 bit0/bit1 均未置位，没有选择任何报文类别。
            var handler = new CommunicationControlHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x28,
                SubFunctionId = 0x01,
                DataPayload = new byte[] { 0x00 }
            };

            handler.ValidateRequest(context).Should().Contain("未选择任何报文类型");
        }

        [Fact]
        public void CommunicationControl_ValidRequest_BuildsExactBytes()
        {
            var handler = new CommunicationControlHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x28,
                SubFunctionId = 0x01,
                DataPayload = new byte[] { 0x01 }
            };

            handler.ValidateRequest(context).Should().BeNull();
            handler.BuildRequest(context).Should().Equal(new byte[] { 0x28, 0x01, 0x01 });
        }

        [Fact]
        public void CommunicationControl_SubnetNumberBits_Accepted()
        {
            // communicationType bit4-7 为子网号：0x11 = 普通报文 + 子网 1。
            var handler = new CommunicationControlHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x28,
                SubFunctionId = 0x03,
                DataPayload = new byte[] { 0x11 }
            };

            handler.ValidateRequest(context).Should().BeNull();
            handler.BuildRequest(context).Should().Equal(new byte[] { 0x28, 0x03, 0x11 });
        }

        [Fact]
        public void CommunicationControl_EnhancedAddressing_RequiresThreeBytes()
        {
            // controlType 0x04/0x05（增强寻址）必须携带 communicationType + 2 字节子网标识。
            var handler = new CommunicationControlHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x28,
                SubFunctionId = 0x04,
                DataPayload = new byte[] { 0x03 }
            };

            handler.ValidateRequest(context).Should().Contain("3 字节");
        }

        [Fact]
        public void CommunicationControl_EnhancedAddressing_BuildsExactBytes()
        {
            var handler = new CommunicationControlHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x28,
                SubFunctionId = 0x05,
                DataPayload = new byte[] { 0x03, 0xF0, 0x00 }
            };

            handler.ValidateRequest(context).Should().BeNull();
            handler.BuildRequest(context).Should().Equal(new byte[] { 0x28, 0x05, 0x03, 0xF0, 0x00 });
        }

        // ═══════════════════════════════════════════════════════════
        //  0x19 ReadDTCInformation
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void ReadDtcInfo_MissingSubFunction_Rejected()
        {
            var handler = new ReadDtcInfoHandler();
            var context = new UdsServiceContext { Sid = 0x19 };

            handler.ValidateRequest(context).Should().Contain("不会默认使用 0x02");
        }

        [Fact]
        public void ReadDtcInfo_SubFn03WithPayload_Rejected()
        {
            var handler = new ReadDtcInfoHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x19,
                SubFunctionId = 0x03,
                DataPayload = new byte[] { 0x01, 0x02, 0x03 }
            };

            handler.ValidateRequest(context).Should().Contain("不允许携带参数");
        }

        [Fact]
        public void ReadDtcInfo_SubFn03WithoutPayload_SendsOnlySidAndSubFunction()
        {
            var handler = new ReadDtcInfoHandler();
            var context = new UdsServiceContext { Sid = 0x19, SubFunctionId = 0x03 };

            handler.ValidateRequest(context).Should().BeNull();
            handler.BuildRequest(context).Should().Equal(new byte[] { 0x19, 0x03 });
        }

        [Fact]
        public void ReadDtcInfo_SubFn04WithFourBytes_Rejected()
        {
            var handler = new ReadDtcInfoHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x19,
                SubFunctionId = 0x04,
                DataPayload = new byte[] { 0x01, 0x02, 0x03, 0x04 }
            };

            handler.ValidateRequest(context).Should().Contain("必须为 5 字节");
        }

        [Fact]
        public void ReadDtcInfo_SubFn04WithFiveBytes_Accepted()
        {
            var handler = new ReadDtcInfoHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x19,
                SubFunctionId = 0x04,
                DataPayload = new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05 }
            };

            handler.ValidateRequest(context).Should().BeNull();
            handler.BuildRequest(context)
                .Should().Equal(new byte[] { 0x19, 0x04, 0x01, 0x02, 0x03, 0x04, 0x05 });
        }

        [Fact]
        public void ReadDtcInfo_SubFn0AWithPayload_Rejected()
        {
            var handler = new ReadDtcInfoHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x19,
                SubFunctionId = 0x0A,
                DataPayload = new byte[] { 0xFF }
            };

            handler.ValidateRequest(context).Should().Contain("不允许携带参数");
        }

        // ═══════════════════════════════════════════════════════════
        //  0x2E WriteDataByIdentifier
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void WriteDataByIdentifier_OneByteDid_Rejected()
        {
            var handler = new WriteDataByIdentifierHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x2E,
                DataIdentifier = new byte[] { 0xF1 },
                DataPayload = new byte[] { 0x01 }
            };

            handler.ValidateRequest(context).Should().Contain("DID 必须为 2 字节");
        }

        [Fact]
        public void WriteDataByIdentifier_ReservedDid_Rejected()
        {
            var handler = new WriteDataByIdentifierHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x2E,
                DataIdentifier = new byte[] { 0x00, 0x00 },
                DataPayload = new byte[] { 0x01 }
            };

            handler.ValidateRequest(context).Should().Contain("保留值");
        }

        [Fact]
        public void WriteDataByIdentifier_EmptyPayload_Rejected()
        {
            var handler = new WriteDataByIdentifierHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x2E,
                DataIdentifier = new byte[] { 0xF1, 0x90 }
            };

            handler.ValidateRequest(context).Should().Contain("数据负载");
        }

        // ═══════════════════════════════════════════════════════════
        //  0x2F InputOutputControlByIdentifier
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void InputOutputControl_InvalidControlParameter_Rejected()
        {
            var handler = new InputOutputControlHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x2F,
                SubFunctionId = 0x04,
                DataIdentifier = new byte[] { 0xFD, 0xA0 }
            };

            handler.ValidateRequest(context).Should().Contain("控制参数");
        }

        [Fact]
        public void InputOutputControl_ThreeByteDid_Rejected()
        {
            var handler = new InputOutputControlHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x2F,
                SubFunctionId = 0x03,
                DataIdentifier = new byte[] { 0xFD, 0xA0, 0x01 }
            };

            handler.ValidateRequest(context).Should().Contain("DID 必须为 2 字节");
        }

        [Fact]
        public void InputOutputControl_ValidRequest_BuildsExactBytes()
        {
            var handler = new InputOutputControlHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x2F,
                SubFunctionId = 0x03,
                DataIdentifier = new byte[] { 0xFD, 0xA0 },
                DataPayload = new byte[] { 0x01 }
            };

            handler.ValidateRequest(context).Should().BeNull();
            handler.BuildRequest(context).Should().Equal(new byte[] { 0x2F, 0xFD, 0xA0, 0x03, 0x01 });
        }

        // ═══════════════════════════════════════════════════════════
        //  0x31 RoutineControl
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void RoutineControl_InvalidControlType_Rejected()
        {
            var handler = new RoutineControlHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x31,
                SubFunctionId = 0x04,
                DataIdentifier = new byte[] { 0xFF, 0x01 }
            };

            handler.ValidateRequest(context).Should().Contain("控制类型");
        }

        [Fact]
        public void RoutineControl_ThreeByteRoutineId_Rejected()
        {
            var handler = new RoutineControlHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x31,
                SubFunctionId = 0x01,
                DataIdentifier = new byte[] { 0xFF, 0x01, 0x02 }
            };

            handler.ValidateRequest(context).Should().Contain("例程标识符必须为 2 字节");
        }

        [Fact]
        public void RoutineControl_ValidRequest_BuildsExactBytes()
        {
            var handler = new RoutineControlHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x31,
                SubFunctionId = 0x01,
                DataIdentifier = new byte[] { 0xFF, 0x01 }
            };

            handler.ValidateRequest(context).Should().BeNull();
            handler.BuildRequest(context).Should().Equal(new byte[] { 0x31, 0x01, 0xFF, 0x01 });
        }

        // ═══════════════════════════════════════════════════════════
        //  0x85 ControlDTCSetting
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void ControlDtcSetting_MissingSettingType_Rejected()
        {
            var handler = new ControlDtcSettingHandler();
            var context = new UdsServiceContext { Sid = 0x85 };

            handler.ValidateRequest(context).Should().Contain("设置类型");
        }

        [Fact]
        public void ControlDtcSetting_InvalidSettingType_Rejected()
        {
            var handler = new ControlDtcSettingHandler();
            var context = new UdsServiceContext { Sid = 0x85, SubFunctionId = 0x03 };

            handler.ValidateRequest(context).Should().Contain("设置类型");
        }

        [Fact]
        public void ControlDtcSetting_TwoByteDtcGroup_Rejected()
        {
            var handler = new ControlDtcSettingHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x85,
                SubFunctionId = 0x01,
                DataPayload = new byte[] { 0xFF, 0xFF }
            };

            handler.ValidateRequest(context).Should().Contain("DTC 组");
        }

        [Fact]
        public void ControlDtcSetting_WithThreeByteDtcGroup_AppendsGroup()
        {
            var handler = new ControlDtcSettingHandler();
            var context = new UdsServiceContext
            {
                Sid = 0x85,
                SubFunctionId = 0x01,
                DataPayload = new byte[] { 0xFF, 0xFF, 0xFF }
            };

            handler.ValidateRequest(context).Should().BeNull();
            handler.BuildRequest(context).Should().Equal(new byte[] { 0x85, 0x01, 0xFF, 0xFF, 0xFF });
        }
    }
}
