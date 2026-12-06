using System;
using System.Collections.Generic;
using FluentAssertions;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Services;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// UDS 服务 NRC (Negative Response Code) 合规性测试。
    ///
    /// 验证依据: ISO 14229-1:2020 Annex A.1 — 每个服务支持的 NRC 列表。
    /// 验证内容:
    ///   1. 各服务声明的 NRC 集合是否符合 ISO 标准
    ///   2. 合规 NRC 返回正常 Message,不合规 NRC 标记 IsNrcNonCompliant
    ///   3. 服务特有 NRC 描述正确
    ///   4. 0x78 (ResponsePending) 自动设置 IsResponsePending
    ///   5. Message 字段不再为 null (修复不足 ②)
    /// </summary>
    public class UdsNrcComplianceTests
    {
        // ═══════════════════════════════════════════════════════════
        //  基类默认行为
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void ParseResponse_NullResponse_ReturnsValidationError()
        {
            var handler = new SessionControlHandler();
            var ctx = new UdsServiceContext { Sid = 0x10, SubFunctionId = 0x01 };

            var result = handler.ParseResponse(null!, ctx);

            result.Success.Should().BeFalse();
            result.NrcCode.Should().BeNull();
            result.ValidationError.Should().NotBeNull();
        }

        [Fact]
        public void ParseResponse_EmptyResponse_ReturnsValidationError()
        {
            var handler = new SessionControlHandler();
            var ctx = new UdsServiceContext { Sid = 0x10, SubFunctionId = 0x01 };

            var result = handler.ParseResponse(Array.Empty<byte>(), ctx);

            result.Success.Should().BeFalse();
            result.ValidationError.Should().Contain("空响应");
        }

        [Fact]
        public void ParseResponse_SidMismatch_ReturnsValidationError()
        {
            var handler = new SessionControlHandler();
            var ctx = new UdsServiceContext { Sid = 0x10, SubFunctionId = 0x01 };
            // 期望 0x50,实际返回 0x62 (ReadDataByIdentifier 正响应)
            var response = new byte[] { 0x62, 0xF1, 0x90, 0x01 };

            var result = handler.ParseResponse(response, ctx);

            result.Success.Should().BeFalse();
            result.ValidationError.Should().Contain("SID 不匹配");
        }

        // ═══════════════════════════════════════════════════════════
        //  NRC Message 不再为 null (不足 ② 修复验证)
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void NrcResponse_MessageIsNotNull_ForCompliantNrc()
        {
            var handler = new SessionControlHandler();
            var ctx = new UdsServiceContext { Sid = 0x10, SubFunctionId = 0x01 };
            var response = new byte[] { 0x7F, 0x10, 0x33 }; // securityAccessDenied

            var result = handler.ParseResponse(response, ctx);

            result.Success.Should().BeFalse();
            result.NrcCode.Should().Be(0x33);
            result.Message.Should().NotBeNull();
            result.Message.Should().Contain("0x33");
            result.Message.Should().Contain("安全访问被拒");
        }

        // ═══════════════════════════════════════════════════════════
        //  IsResponsePending 自动识别 0x78 (不足 ④ 修复验证)
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void NrcResponse_0x78_SetsIsResponsePendingTrue()
        {
            var handler = new SessionControlHandler();
            var ctx = new UdsServiceContext { Sid = 0x10, SubFunctionId = 0x01 };
            var response = new byte[] { 0x7F, 0x10, 0x78 };

            var result = handler.ParseResponse(response, ctx);

            result.NrcCode.Should().Be(0x78);
            result.IsResponsePending.Should().BeTrue();
            result.Message.Should().Contain("响应待定");
        }

        [Fact]
        public void NrcResponse_Non0x78_SetsIsResponsePendingFalse()
        {
            var handler = new SessionControlHandler();
            var ctx = new UdsServiceContext { Sid = 0x10, SubFunctionId = 0x01 };
            var response = new byte[] { 0x7F, 0x10, 0x33 };

            var result = handler.ParseResponse(response, ctx);

            result.NrcCode.Should().Be(0x33);
            result.IsResponsePending.Should().BeFalse();
        }

        [Fact]
        public void NrcResponse_SuccessResult_IsResponsePendingFalse()
        {
            var result = UdsServiceResult.SuccessResult(0x10, "OK", "50 01");
            result.IsResponsePending.Should().BeFalse();
        }

        // ═══════════════════════════════════════════════════════════
        //  NRC 合规性校验 (不足 ③ 修复验证)
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void NrcResponse_CompliantNrc_SetsIsNrcNonCompliantFalse()
        {
            var handler = new SecurityAccessHandler();
            var ctx = new UdsServiceContext { Sid = 0x27, SubFunctionId = 0x01 };
            var response = new byte[] { 0x7F, 0x27, 0x35 }; // invalidKey - 0x27 支持

            var result = handler.ParseResponse(response, ctx);

            result.IsNrcNonCompliant.Should().BeFalse();
            result.Message.Should().NotContain("⚠");
        }

        [Fact]
        public void NrcResponse_NonCompliantNrc_SetsIsNrcNonCompliantTrue()
        {
            var handler = new TesterPresentHandler();
            var ctx = new UdsServiceContext { Sid = 0x3E, SubFunctionId = 0x00 };
            // 0x3E 不支持 0x22 (conditionsNotCorrect)
            var response = new byte[] { 0x7F, 0x3E, 0x22 };

            var result = handler.ParseResponse(response, ctx);

            result.IsNrcNonCompliant.Should().BeTrue();
            result.Message.Should().Contain("⚠");
            result.Message.Should().Contain("未在 ISO 14229-1");
        }

        // ═══════════════════════════════════════════════════════════
        //  各服务 NRC 集合合规性 (ISO 14229-1:2020 Annex A.1)
        // ═══════════════════════════════════════════════════════════

        public static IEnumerable<object[]> ServiceNrcComplianceData => new[]
        {
            // SID 0x10 DiagnosticSessionControl: 通用 NRC,无服务特有
            new object[] { (UdsServiceHandlerBase)new SessionControlHandler(), new byte[] { 0x10, 0x11, 0x12, 0x13, 0x22, 0x24, 0x31, 0x33, 0x78, 0x7E, 0x7F } },

            // SID 0x11 ECUReset: 通用 + 0x72
            new object[] { new EcuResetHandler(), new byte[] { 0x10, 0x11, 0x12, 0x13, 0x22, 0x24, 0x31, 0x33, 0x72, 0x78, 0x7E, 0x7F } },

            // SID 0x14 ClearDiagnosticInformation: 无子功能,去除 0x12/0x7E
            new object[] { new ClearDiagnosticInfoHandler(), new byte[] { 0x10, 0x11, 0x13, 0x22, 0x31, 0x78, 0x7F } },

            // SID 0x19 ReadDTCInformation: 通用 NRC
            new object[] { new ReadDtcInfoHandler(), new byte[] { 0x10, 0x11, 0x12, 0x13, 0x22, 0x24, 0x31, 0x33, 0x78, 0x7E, 0x7F } },

            // SID 0x22 ReadDataByIdentifier: 通用 + 0x14 + 0x4A
            new object[] { new ReadDataByIdentifierHandler(), new byte[] { 0x10, 0x11, 0x12, 0x13, 0x14, 0x22, 0x24, 0x31, 0x33, 0x4A, 0x78, 0x7E, 0x7F } },

            // SID 0x23 ReadMemoryByAddress: 无子功能 + 0x34
            new object[] { new ReadMemoryAddressHandler(), new byte[] { 0x10, 0x11, 0x13, 0x22, 0x31, 0x33, 0x34, 0x78, 0x7E, 0x7F } },

            // SID 0x27 SecurityAccess: 通用 + 0x35/0x36/0x37
            new object[] { new SecurityAccessHandler(), new byte[] { 0x10, 0x11, 0x12, 0x13, 0x22, 0x24, 0x31, 0x33, 0x35, 0x36, 0x37, 0x78, 0x7E, 0x7F } },

            // SID 0x28 CommunicationControl: 通用 NRC
            new object[] { new CommunicationControlHandler(), new byte[] { 0x10, 0x11, 0x12, 0x13, 0x22, 0x24, 0x31, 0x33, 0x78, 0x7E, 0x7F } },

            // SID 0x2E WriteDataByIdentifier: 通用 + 0x72
            new object[] { new WriteDataByIdentifierHandler(), new byte[] { 0x10, 0x11, 0x12, 0x13, 0x22, 0x24, 0x31, 0x33, 0x72, 0x78, 0x7E, 0x7F } },

            // SID 0x2F InputOutputControlByIdentifier: 通用 NRC
            new object[] { new InputOutputControlHandler(), new byte[] { 0x10, 0x11, 0x12, 0x13, 0x22, 0x24, 0x31, 0x33, 0x78, 0x7E, 0x7F } },

            // SID 0x31 RoutineControl: 通用 + 0x34/0x35/0x36/0x37/0x71/0x72/0x73
            new object[] { new RoutineControlHandler(), new byte[] { 0x10, 0x11, 0x12, 0x13, 0x22, 0x24, 0x31, 0x33, 0x34, 0x35, 0x36, 0x37, 0x71, 0x72, 0x73, 0x78, 0x7E, 0x7F } },

            // SID 0x3E TesterPresent: 最简集合
            new object[] { new TesterPresentHandler(), new byte[] { 0x10, 0x11, 0x12, 0x13, 0x78, 0x7E, 0x7F } },

            // SID 0x85 ControlDTCSetting: 通用 NRC
            new object[] { new ControlDtcSettingHandler(), new byte[] { 0x10, 0x11, 0x12, 0x13, 0x22, 0x24, 0x31, 0x33, 0x78, 0x7E, 0x7F } },
        };

        [Theory]
        [MemberData(nameof(ServiceNrcComplianceData))]
        public void GetSupportedNrcs_MatchesIso14229(UdsServiceHandlerBase handler, byte[] expectedNrcs)
        {
            // 通过反射调用受保护的 GetSupportedNrcs
            var method = typeof(UdsServiceHandlerBase)
                .GetMethod("GetSupportedNrcs",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var supported = (IReadOnlySet<byte>)method!.Invoke(handler, null)!;

            foreach (var nrc in expectedNrcs)
            {
                supported.Should().Contain(nrc,
                    $"SID 0x{handler.SupportedSid:X2} ({handler.ServiceName}) 应支持 NRC 0x{nrc:X2}");
            }

            supported.Count.Should().Be(expectedNrcs.Length,
                $"SID 0x{handler.SupportedSid:X2} 支持的 NRC 数量应为 {expectedNrcs.Length}");
        }

        // ═══════════════════════════════════════════════════════════
        //  服务特有 NRC 描述验证
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void SecurityAccess_Nrc35_ReturnsServiceSpecificDescription()
        {
            var handler = new SecurityAccessHandler();
            var ctx = new UdsServiceContext { Sid = 0x27, SubFunctionId = 0x02 };
            var response = new byte[] { 0x7F, 0x27, 0x35 };

            var result = handler.ParseResponse(response, ctx);

            result.Message.Should().Contain("密钥与 ECU 计算结果不匹配");
            result.Message.Should().Contain("invalidKey");
        }

        [Fact]
        public void SecurityAccess_Nrc36_ReturnsServiceSpecificDescription()
        {
            var handler = new SecurityAccessHandler();
            var ctx = new UdsServiceContext { Sid = 0x27, SubFunctionId = 0x02 };
            var response = new byte[] { 0x7F, 0x27, 0x36 };

            var result = handler.ParseResponse(response, ctx);

            result.Message.Should().Contain("失败次数超限");
            result.Message.Should().Contain("ECU 已锁定");
        }

        [Fact]
        public void SecurityAccess_Nrc37_ReturnsServiceSpecificDescription()
        {
            var handler = new SecurityAccessHandler();
            var ctx = new UdsServiceContext { Sid = 0x27, SubFunctionId = 0x01 };
            var response = new byte[] { 0x7F, 0x27, 0x37 };

            var result = handler.ParseResponse(response, ctx);

            result.Message.Should().Contain("延时");
            result.Message.Should().Contain("Seed");
        }

        [Fact]
        public void ReadMemoryAddress_Nrc34_ReturnsServiceSpecificDescription()
        {
            var handler = new ReadMemoryAddressHandler();
            var ctx = new UdsServiceContext
            {
                Sid = 0x23,
                DataIdentifier = new byte[] { 0x00, 0x00, 0x00, 0x08 },
                DataPayload = new byte[] { 0x00, 0x04 }
            };
            var response = new byte[] { 0x7F, 0x23, 0x34 };

            var result = handler.ParseResponse(response, ctx);

            result.Message.Should().Contain("内存地址无效");
            result.Message.Should().Contain("invalidMemoryAccessAddress");
        }

        [Fact]
        public void ReadDataByIdentifier_Nrc14_ReturnsServiceSpecificDescription()
        {
            var handler = new ReadDataByIdentifierHandler();
            var ctx = new UdsServiceContext
            {
                Sid = 0x22,
                DataIdentifier = new byte[] { 0xF1, 0x90 }
            };
            var response = new byte[] { 0x7F, 0x22, 0x14 };

            var result = handler.ParseResponse(response, ctx);

            result.Message.Should().Contain("响应数据过长");
            result.Message.Should().Contain("responseTooLong");
        }

        [Fact]
        public void ReadDataByIdentifier_Nrc4A_ReturnsServiceSpecificDescription()
        {
            var handler = new ReadDataByIdentifierHandler();
            var ctx = new UdsServiceContext
            {
                Sid = 0x22,
                DataIdentifier = new byte[] { 0xF1, 0x90 }
            };
            var response = new byte[] { 0x7F, 0x22, 0x4A };

            var result = handler.ParseResponse(response, ctx);

            result.Message.Should().Contain("DID 数量");
            result.Message.Should().Contain("tooManyDidsRequested");
        }

        [Fact]
        public void EcuReset_Nrc72_ReturnsServiceSpecificDescription()
        {
            var handler = new EcuResetHandler();
            var ctx = new UdsServiceContext { Sid = 0x11, SubFunctionId = 0x01 };
            var response = new byte[] { 0x7F, 0x11, 0x72 };

            var result = handler.ParseResponse(response, ctx);

            result.Message.Should().Contain("Flash 编程失败");
            result.Message.Should().Contain("generalProgrammingFailure");
        }

        [Fact]
        public void WriteDataByIdentifier_Nrc72_ReturnsServiceSpecificDescription()
        {
            var handler = new WriteDataByIdentifierHandler();
            var ctx = new UdsServiceContext
            {
                Sid = 0x2E,
                DataIdentifier = new byte[] { 0xF1, 0x90 },
                DataPayload = new byte[] { 0x01 }
            };
            var response = new byte[] { 0x7F, 0x2E, 0x72 };

            var result = handler.ParseResponse(response, ctx);

            result.Message.Should().Contain("Flash 编程失败");
            result.Message.Should().Contain("数据未写入");
        }

        [Fact]
        public void RoutineControl_Nrc71_ReturnsServiceSpecificDescription()
        {
            var handler = new RoutineControlHandler();
            var ctx = new UdsServiceContext
            {
                Sid = 0x31,
                SubFunctionId = 0x01,
                DataIdentifier = new byte[] { 0xFF, 0x01 }
            };
            var response = new byte[] { 0x7F, 0x31, 0x71 };

            var result = handler.ParseResponse(response, ctx);

            result.Message.Should().Contain("例程执行被挂起");
            result.Message.Should().Contain("transferSuspended");
        }

        [Fact]
        public void RoutineControl_Nrc73_ReturnsServiceSpecificDescription()
        {
            var handler = new RoutineControlHandler();
            var ctx = new UdsServiceContext
            {
                Sid = 0x31,
                SubFunctionId = 0x01,
                DataIdentifier = new byte[] { 0xFF, 0x01 }
            };
            var response = new byte[] { 0x7F, 0x31, 0x73 };

            var result = handler.ParseResponse(response, ctx);

            result.Message.Should().Contain("数据块序号错误");
            result.Message.Should().Contain("wrongBlockSequenceCounter");
        }

        // ═══════════════════════════════════════════════════════════
        //  跨服务对比: 同一 NRC 在不同服务下应有不同语义
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void SameNrc34_DifferentServices_ReturnDifferentDescriptions()
        {
            // 0x23: 内存地址无效
            var readMemHandler = new ReadMemoryAddressHandler();
            var readMemCtx = new UdsServiceContext
            {
                Sid = 0x23,
                DataIdentifier = new byte[] { 0x00, 0x00, 0x00, 0x08 },
                DataPayload = new byte[] { 0x00, 0x04 }
            };
            var readMemResult = readMemHandler.ParseResponse(
                new byte[] { 0x7F, 0x23, 0x34 }, readMemCtx);

            // 0x31: 例程访问的内存越界
            var routineHandler = new RoutineControlHandler();
            var routineCtx = new UdsServiceContext
            {
                Sid = 0x31,
                SubFunctionId = 0x01,
                DataIdentifier = new byte[] { 0xFF, 0x01 }
            };
            var routineResult = routineHandler.ParseResponse(
                new byte[] { 0x7F, 0x31, 0x34 }, routineCtx);

            readMemResult.Message.Should().Contain("内存地址无效");
            routineResult.Message.Should().Contain("例程访问的内存");
            // 两者描述不同
            readMemResult.Message.Should().NotBe(routineResult.Message);
        }

        // ═══════════════════════════════════════════════════════════
        //  NRC 合规性边界: 无子功能服务不应返回 0x12
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void ClearDiagnosticInfo_Nrc12_MarkedAsNonCompliant()
        {
            // 0x14 无子功能,不应返回 subFunctionNotSupported (0x12)
            var handler = new ClearDiagnosticInfoHandler();
            var ctx = new UdsServiceContext { Sid = 0x14 };
            var response = new byte[] { 0x7F, 0x14, 0x12 };

            var result = handler.ParseResponse(response, ctx);

            result.IsNrcNonCompliant.Should().BeTrue();
            result.Message.Should().Contain("⚠");
        }

        [Fact]
        public void ClearDiagnosticInfo_BuildRequest_ThreeByteGroup_SendsExactGroup()
        {
            var handler = new ClearDiagnosticInfoHandler();
            var ctx = new UdsServiceContext
            {
                Sid = 0x14,
                DataPayload = new byte[] { 0x10, 0x00, 0x00 }
            };

            handler.BuildRequest(ctx).Should().Equal(new byte[] { 0x14, 0x10, 0x00, 0x00 });
        }

        [Theory]
        [InlineData(null, "无 DataPayload")]
        [InlineData(new byte[] { 0x01 }, "不足 3 字节")]
        [InlineData(new byte[] { 0xFF, 0xFF, 0xFF, 0x02 }, "超过 3 字节")]
        [InlineData(new byte[] { 0x10, 0x00, 0x00, 0xDE, 0xAD }, "多字节追加")]
        public void ClearDiagnosticInfo_BuildRequest_InvalidLength_Rejected(byte[]? dataPayload, string because)
        {
            // ISO 14229-1：0x14 请求必须且仅为 3 字节 DTC 组，禁止缺省/追加
            var handler = new ClearDiagnosticInfoHandler();
            var ctx = new UdsServiceContext { Sid = 0x14, DataPayload = dataPayload };

            var act = () => handler.BuildRequest(ctx);

            act.Should().Throw<InvalidOperationException>()
                .WithMessage("*3 字节 DTC 组*", because);
        }

        [Fact]
        public void ReadMemoryAddress_Nrc12_MarkedAsNonCompliant()
        {
            // 0x23 无子功能,不应返回 subFunctionNotSupported (0x12)
            var handler = new ReadMemoryAddressHandler();
            var ctx = new UdsServiceContext
            {
                Sid = 0x23,
                DataIdentifier = new byte[] { 0x00, 0x00, 0x00, 0x08 },
                DataPayload = new byte[] { 0x00, 0x04 }
            };
            var response = new byte[] { 0x7F, 0x23, 0x12 };

            var result = handler.ParseResponse(response, ctx);

            result.IsNrcNonCompliant.Should().BeTrue();
        }

        [Fact]
        public void TesterPresent_Nrc22_MarkedAsNonCompliant()
        {
            // 0x3E 不支持 conditionsNotCorrect (0x22)
            var handler = new TesterPresentHandler();
            var ctx = new UdsServiceContext { Sid = 0x3E, SubFunctionId = 0x00 };
            var response = new byte[] { 0x7F, 0x3E, 0x22 };

            var result = handler.ParseResponse(response, ctx);

            result.IsNrcNonCompliant.Should().BeTrue();
        }

        // ═══════════════════════════════════════════════════════════
        //  ResponseData 保留原始响应
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void NrcResponse_ResponseData_PreservesRawBytes()
        {
            var handler = new SecurityAccessHandler();
            var ctx = new UdsServiceContext { Sid = 0x27, SubFunctionId = 0x01 };
            var response = new byte[] { 0x7F, 0x27, 0x35, 0xAA, 0xBB }; // 含扩展字节

            var result = handler.ParseResponse(response, ctx);

            result.ResponseData.Should().Equal(response);
        }

        // ═══════════════════════════════════════════════════════════
        //  通用的 NRC 描述回退 (无服务特有描述时使用通用)
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void SessionControl_Nrc33_UsesGenericDescription()
        {
            // 0x10 未覆写 GetServiceSpecificNrcDescription, 应回退到通用描述
            var handler = new SessionControlHandler();
            var ctx = new UdsServiceContext { Sid = 0x10, SubFunctionId = 0x01 };
            var response = new byte[] { 0x7F, 0x10, 0x33 };

            var result = handler.ParseResponse(response, ctx);

            result.Message.Should().Contain("安全访问被拒");
            result.Message.Should().Contain("0x10"); // 服务名包含 SID
        }
    }
}
