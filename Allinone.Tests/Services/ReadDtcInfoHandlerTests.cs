using System;
using FluentAssertions;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Services;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// ReadDtcInfoHandler 测试 — DTC 信息读取服务 (SID 0x19)。
    /// 覆盖请求构建、正/负响应解析、DTC 列表格式化。
    /// </summary>
    public class ReadDtcInfoHandlerTests
    {
        private readonly ReadDtcInfoHandler _handler = new();

        // ═══════════════════════════════════════════════════════════
        //  基本信息
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void SupportedSid_Is0x19()
        {
            _handler.SupportedSid.Should().Be(0x19);
        }

        [Fact]
        public void ServiceName_Contains0x19()
        {
            _handler.ServiceName.Should().Contain("0x19");
            _handler.ServiceName.Should().Contain("DTC");
        }

        // ═══════════════════════════════════════════════════════════
        //  BuildRequest
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void BuildRequest_MissingSubFunction_Throws()
        {
            var ctx = new UdsServiceContext { Sid = 0x19 };

            var act = () => _handler.BuildRequest(ctx);

            act.Should().Throw<InvalidOperationException>()
                .WithMessage("*必须显式选择子功能*");
            _handler.ValidateRequest(ctx).Should().Contain("不会默认使用 0x02");
        }

        [Fact]
        public void BuildRequest_WithStatusMask_IncludesMaskByte()
        {
            var ctx = new UdsServiceContext
            {
                Sid = 0x19,
                SubFunctionId = 0x02,
                DataPayload = new byte[] { 0xFF } // 全状态掩码
            };
            var request = _handler.BuildRequest(ctx);

            request.Should().Equal(new byte[] { 0x19, 0x02, 0xFF });
        }

        [Fact]
        public void BuildRequest_ReportSupportedDtc_SubFn0A_NoStatusMask()
        {
            var ctx = new UdsServiceContext
            {
                Sid = 0x19,
                SubFunctionId = 0x0A
            };
            var request = _handler.BuildRequest(ctx);

            // 0x0A 无参数: 19 0A（携带参数时 ValidateRequest 会拒绝）
            request.Should().Equal(new byte[] { 0x19, 0x0A });
        }

        [Fact]
        public void BuildRequest_SubFn03_WithPayload_Throws()
        {
            // ISO 14229-1:2020 — 0x03 reportDTCSnapshotIdentification 请求无参数
            var ctx = new UdsServiceContext
            {
                Sid = 0x19,
                SubFunctionId = 0x03,
                DataPayload = new byte[] { 0x01, 0x02, 0x03 }
            };

            var act = () => _handler.BuildRequest(ctx);

            act.Should().Throw<InvalidOperationException>()
                .WithMessage("*不允许携带参数*");
        }

        [Fact]
        public void BuildRequest_SubFn03_EmptyPayload_Sends19_03()
        {
            // 无 DTC 输入时仅发出 SID+子功能（实际字节数由用户在 Payload 框补齐）
            var ctx = new UdsServiceContext { Sid = 0x19, SubFunctionId = 0x03 };
            var request = _handler.BuildRequest(ctx);

            request.Should().Equal(new byte[] { 0x19, 0x03 });
        }

        [Fact]
        public void BuildRequest_SubFn04_UsesDtcmaskRecordAndSnapshotRecordNumber()
        {
            // 0x04 reportDTCSnapshotRecordByDTCNumber:
            // 19 04 [DTCMaskRecord: DTC 3 字节 + 状态掩码 1 字节] [SnapshotRecordNumber: 1 字节]
            var ctx = new UdsServiceContext
            {
                Sid = 0x19,
                SubFunctionId = 0x04,
                DataPayload = new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05 }
            };
            var request = _handler.BuildRequest(ctx);

            request.Should().Equal(new byte[] { 0x19, 0x04, 0x01, 0x02, 0x03, 0x04, 0x05 });
        }

        [Fact]
        public void BuildRequest_SubFn04_FourBytes_Throws()
        {
            var ctx = new UdsServiceContext
            {
                Sid = 0x19,
                SubFunctionId = 0x04,
                DataPayload = new byte[] { 0x01, 0x02, 0x03, 0x04 }
            };

            var act = () => _handler.BuildRequest(ctx);

            act.Should().Throw<InvalidOperationException>()
                .WithMessage("*必须为 5 字节*");
        }

        [Fact]
        public void BuildRequest_SubFn06_UsesDtcmaskRecordAndExtendedRecordNumber()
        {
            // 0x06 reportDTCExtendedDataRecordByDTCNumber:
            // 19 06 [DTCMaskRecord: DTC 3 字节 + 状态掩码 1 字节] [ExtendedDataRecordNumber: 1 字节]
            var ctx = new UdsServiceContext
            {
                Sid = 0x19,
                SubFunctionId = 0x06,
                DataPayload = new byte[] { 0x0A, 0x0B, 0x0C, 0x0D, 0x0E }
            };
            var request = _handler.BuildRequest(ctx);

            request.Should().Equal(new byte[] { 0x19, 0x06, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E });
        }

        [Fact]
        public void BuildRequest_SuppressPositiveResponse_SetsBit7()
        {
            var ctx = new UdsServiceContext
            {
                Sid = 0x19,
                SubFunctionId = 0x02,
                DataPayload = new byte[] { 0xFF },
                SuppressPositiveResponse = true
            };
            var request = _handler.BuildRequest(ctx);

            // SPR 位应设置: 0x02 | 0x80 = 0x82
            request[1].Should().Be(0x82);
        }

        // ═══════════════════════════════════════════════════════════
        //  ParseResponse — 负响应
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void ParseResponse_NegativeResponse_ReturnsNrcError()
        {
            var ctx = new UdsServiceContext { Sid = 0x19 };
            // 7F 19 33 (安全访问被拒)
            var response = new byte[] { 0x7F, 0x19, 0x33 };

            var result = _handler.ParseResponse(response, ctx);

            result.Success.Should().BeFalse();
            result.NrcCode.Should().Be(0x33);
        }

        [Fact]
        public void ParseResponse_EmptyResponse_ReturnsValidationError()
        {
            var ctx = new UdsServiceContext { Sid = 0x19 };
            var result = _handler.ParseResponse(Array.Empty<byte>(), ctx);

            result.Success.Should().BeFalse();
            result.ValidationError.Should().NotBeNullOrEmpty();
        }

        [Fact]
        public void ParseResponse_WrongSid_ReturnsValidationError()
        {
            var ctx = new UdsServiceContext { Sid = 0x19 };
            // 期望 0x59,实际 0x62
            var response = new byte[] { 0x62, 0xF1, 0x90 };

            var result = _handler.ParseResponse(response, ctx);

            result.Success.Should().BeFalse();
            result.ValidationError.Should().Contain("不匹配");
        }

        // ═══════════════════════════════════════════════════════════
        //  ParseResponse — 子功能 0x01 (DTC 数量)
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void ParseResponse_SubFn01_DtcCount_ParsesCountAndFormat()
        {
            var ctx = new UdsServiceContext { Sid = 0x19, SubFunctionId = 0x01 };
            // 59 01 [availMask=0xFF] [formatId=0x00] [countHi=0x00] [countLo=0x05]
            var response = new byte[] { 0x59, 0x01, 0xFF, 0x00, 0x00, 0x05 };

            var result = _handler.ParseResponse(response, ctx);

            result.Success.Should().BeTrue();
            result.Message.Should().Contain("5");
            result.Message.Should().Contain("ISO 14229");
            result.Message.Should().Contain("0xFF");
        }

        [Fact]
        public void ParseResponse_SubFn01_ShortData_ReturnsIncompleteMessage()
        {
            var ctx = new UdsServiceContext { Sid = 0x19, SubFunctionId = 0x01 };
            // 不足 6 字节
            var response = new byte[] { 0x59, 0x01, 0xFF };

            var result = _handler.ParseResponse(response, ctx);

            result.Success.Should().BeTrue();
            result.Message.Should().Contain("不完整");
        }

        [Theory]
        [InlineData(0x00, "ISO 14229")]
        [InlineData(0x01, "ISO 14230")]
        [InlineData(0x02, "SAE J1939")]
        public void ParseResponse_SubFn01_VariousFormatIds(byte formatId, string expectedName)
        {
            var ctx = new UdsServiceContext { Sid = 0x19, SubFunctionId = 0x01 };
            var response = new byte[] { 0x59, 0x01, 0xFF, formatId, 0x00, 0x03 };

            var result = _handler.ParseResponse(response, ctx);

            result.Message.Should().Contain(expectedName);
        }

        // ═══════════════════════════════════════════════════════════
        //  ParseResponse — 子功能 0x02 (DTC 列表)
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void ParseResponse_SubFn02_DtcList_ParsesMultipleDtcs()
        {
            var ctx = new UdsServiceContext { Sid = 0x19, SubFunctionId = 0x02 };
            // 59 02 [availMask=0xFF] [DTC1: AA BB CC 01] [DTC2: DD EE FF 09]
            var response = new byte[]
            {
                0x59, 0x02, 0xFF,
                0xAA, 0xBB, 0xCC, 0x01,
                0xDD, 0xEE, 0xFF, 0x09
            };

            var result = _handler.ParseResponse(response, ctx);

            result.Success.Should().BeTrue();
            result.Message.Should().Contain("2");
            result.Message.Should().Contain("AABBCC");
            result.Message.Should().Contain("DDEEFF");
            result.Message.Should().Contain("TestFailed");
        }

        [Fact]
        public void ParseResponse_SubFn02_EmptyList_ReturnsEmptyMessage()
        {
            var ctx = new UdsServiceContext { Sid = 0x19, SubFunctionId = 0x02 };
            // 59 02 [availMask=0x00] — 无 DTC
            var response = new byte[] { 0x59, 0x02, 0x00 };

            var result = _handler.ParseResponse(response, ctx);

            result.Success.Should().BeTrue();
            result.Message.Should().Contain("空");
        }

        // ═══════════════════════════════════════════════════════════
        //  ParseResponse — 子功能 0x0A (支持的 DTC)
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void ParseResponse_SubFn0A_SupportedDtc_ParsesList()
        {
            var ctx = new UdsServiceContext { Sid = 0x19, SubFunctionId = 0x0A };
            // P2-10 修正（规范对齐）：0x0A 含 availabilityMask——59 0A [mask] [DTC1: 01 02 03 04]
            var response = new byte[]
            {
                0x59, 0x0A, 0xFF,
                0x01, 0x02, 0x03, 0x04
            };

            var result = _handler.ParseResponse(response, ctx);

            result.Success.Should().BeTrue();
            result.Message.Should().Contain("010203");
        }

        // ═══════════════════════════════════════════════════════════
        //  ParseResponse — 子功能 0x03 (快照标识)
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void ParseResponse_SubFn03_SnapshotId_ParsesDtcAndRecords()
        {
            var ctx = new UdsServiceContext { Sid = 0x19, SubFunctionId = 0x03 };
            // ISO 14229-1: 59 03 后为 [DTC 3B + SnapshotRecordNumber 1B] × N，没有单独的数量字节
            // 记录1: AA BB CC / 01，记录2: DD EE FF / 02
            var response = new byte[]
            {
                0x59, 0x03,
                0xAA, 0xBB, 0xCC, 0x01,
                0xDD, 0xEE, 0xFF, 0x02
            };

            var result = _handler.ParseResponse(response, ctx);

            result.Success.Should().BeTrue();
            result.Message.Should().Contain("2 个记录");
            result.Message.Should().Contain("AABBCC");
            result.Message.Should().Contain("记录号: 1");
            result.Message.Should().Contain("DDEEFF");
            result.Message.Should().Contain("记录号: 2");
        }

        [Fact]
        public void ParseResponse_SubFn03_ShortData_ReturnsIncompleteMessage()
        {
            var ctx = new UdsServiceContext { Sid = 0x19, SubFunctionId = 0x03 };
            var response = new byte[] { 0x59, 0x03, 0xAA };

            var result = _handler.ParseResponse(response, ctx);

            result.Message.Should().Contain("不完整");
        }

        // ═══════════════════════════════════════════════════════════
        //  ParseResponse — 子功能 0x04 (快照记录)
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void ParseResponse_SubFn04_SnapshotRecord_ParsesDtcAndStatus()
        {
            var ctx = new UdsServiceContext { Sid = 0x19, SubFunctionId = 0x04 };
            // 59 04 [DTC: AA BB CC] [status=0x09] [data...]
            var response = new byte[] { 0x59, 0x04, 0xAA, 0xBB, 0xCC, 0x09, 0x01, 0x02 };

            var result = _handler.ParseResponse(response, ctx);

            result.Success.Should().BeTrue();
            result.Message.Should().Contain("AABBCC");
            result.Message.Should().Contain("0x09");
        }

        // ═══════════════════════════════════════════════════════════
        //  ParseResponse — 子功能 0x06 (扩展数据)
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void ParseResponse_SubFn06_ExtData_ParsesDtcAndStatus()
        {
            var ctx = new UdsServiceContext { Sid = 0x19, SubFunctionId = 0x06 };
            var response = new byte[] { 0x59, 0x06, 0xAA, 0xBB, 0xCC, 0x01, 0x10 };

            var result = _handler.ParseResponse(response, ctx);

            result.Success.Should().BeTrue();
            result.Message.Should().Contain("AABBCC");
            result.Message.Should().Contain("扩展数据");
        }

        // ═══════════════════════════════════════════════════════════
        //  ParseResponse — 未知子功能
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void ParseResponse_UnknownSubFn_ReturnsGenericMessage()
        {
            // 0x15 & 0x7F = 0x15, 不匹配任何已知子功能
            var ctx = new UdsServiceContext { Sid = 0x19, SubFunctionId = 0x15 };
            var response = new byte[] { 0x59, 0x15, 0x01, 0x02 };

            var result = _handler.ParseResponse(response, ctx);

            result.Success.Should().BeTrue();
            result.Message.Should().Contain("0x15");
        }

        // ═══════════════════════════════════════════════════════════
        //  ParseDtcInfoForDisplay (静态方法)
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void ParseDtcInfoForDisplay_NullResponse_ReturnsEmpty()
        {
            ReadDtcInfoHandler.ParseDtcInfoForDisplay(null!).Should().BeEmpty();
        }

        [Fact]
        public void ParseDtcInfoForDisplay_EmptyResponse_ReturnsEmpty()
        {
            ReadDtcInfoHandler.ParseDtcInfoForDisplay(Array.Empty<byte>()).Should().BeEmpty();
        }

        [Fact]
        public void ParseDtcInfoForDisplay_WrongSid_ReturnsEmpty()
        {
            // 非 0x59 响应
            var response = new byte[] { 0x62, 0xF1, 0x90 };
            ReadDtcInfoHandler.ParseDtcInfoForDisplay(response).Should().BeEmpty();
        }

        [Fact]
        public void ParseDtcInfoForDisplay_SubFn01_ReturnsEmpty_OnlyHandles02And0A()
        {
            // ParseDtcInfoForDisplay 仅处理 0x02 和 0x0A
            var response = new byte[] { 0x59, 0x01, 0xFF, 0x00, 0x00, 0x05 };
            ReadDtcInfoHandler.ParseDtcInfoForDisplay(response).Should().BeEmpty();
        }

        [Fact]
        public void ParseDtcInfoForDisplay_SubFn02_ReturnsDtcNumberAndCodes()
        {
            var response = new byte[]
            {
                0x59, 0x02, 0xFF,
                0xAA, 0xBB, 0xCC, 0x01,
                0xDD, 0xEE, 0xFF, 0x09
            };

            var display = ReadDtcInfoHandler.ParseDtcInfoForDisplay(response);
            display.Should().Contain("DTC Number:2");
            display.Should().Contain("$AABBCC 01");
            display.Should().Contain("$DDEEFF 09");
        }

        [Fact]
        public void ParseDtcInfoForDisplay_SubFn0A_ReturnsDtcList()
        {
            // P2-10 修正（规范对齐）：0x0A 含 availabilityMask——59 0A [mask] [DTC 记录]
            var response = new byte[]
            {
                0x59, 0x0A, 0xFF,
                0x01, 0x02, 0x03, 0x04
            };

            var display = ReadDtcInfoHandler.ParseDtcInfoForDisplay(response);
            display.Should().Contain("DTC Number:1");
            display.Should().Contain("$010203 04");
        }

        [Fact]
        public void ParseDtcInfoForDisplay_NoDtc_ReturnsEmpty()
        {
            // 源码: remaining < 4 时返回 string.Empty(不输出 DTC Number:0)
            var response = new byte[] { 0x59, 0x02, 0xFF };
            var display = ReadDtcInfoHandler.ParseDtcInfoForDisplay(response);
            display.Should().BeEmpty("剩余字节不足 4,DTC 列表为空");
        }

        [Fact]
        public void ParseDtcInfoForDisplay_WithSprBit_StripsBitBeforeChecking()
        {
            // 子功能 0x82 = 0x02 | 0x80 (SPR 位)
            var response = new byte[]
            {
                0x59, 0x82, 0xFF,
                0xAA, 0xBB, 0xCC, 0x01
            };

            var display = ReadDtcInfoHandler.ParseDtcInfoForDisplay(response);
            // pureSubFn = 0x82 & 0x7F = 0x02
            display.Should().Contain("DTC Number:1");
        }

        // ═══════════════════════════════════════════════════════════
        //  P2-10 修正：0x0A 含 availabilityMask（ISO 14229-1:2020 Table A.31）——
        //  与 0x02 同结构（59 0A mask [DTCAndStatusRecord...]），DTC 从 data[3] 开始
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void ParseDtcInfoForDisplay_SubFn0x0A_WithAvailabilityMask_DtcFromIndex3()
        {
            // 0x0A 响应：59 0A [mask=0xFF] [DTC1 3字节+status] [DTC2 3字节+status]
            var response = new byte[]
            {
                0x59, 0x0A, 0xFF,
                0x12, 0x34, 0x56, 0x40,
                0x78, 0x9A, 0xBC, 0x00
            };

            var display = ReadDtcInfoHandler.ParseDtcInfoForDisplay(response);

            display.Should().Contain("DTC Number:2");
            display.Should().Contain("$123456");
            display.Should().Contain("$789ABC");
        }

        [Fact]
        public void ParsePositiveResponse_SubFn0x0A_UsesAvailabilityMask()
        {
            // P2-10 修正：0x0A 与 0x02 同结构——59 0A mask + DTC 记录
            var response = new byte[]
            {
                0x59, 0x0A, 0xFF,
                0x12, 0x34, 0x56, 0x40,
                0x78, 0x9A, 0xBC, 0x00
            };

            var result = _handler.ParseResponse(response, new UdsServiceContext { Sid = 0x19, SubFunctionId = 0x0A });

            result.Success.Should().BeTrue();
            result.Message.Should().Contain("2 个 DTC");
            result.Message.Should().Contain("123456");
            result.Message.Should().Contain("789ABC");
            // 状态可用掩码应被显示（0x0A 含 mask）
            result.Message.Should().Contain("可用掩码: 0xFF");
        }
    }
}
