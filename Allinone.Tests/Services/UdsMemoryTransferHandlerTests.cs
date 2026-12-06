using System.Linq;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Common;
using Allinone.Services.Uds.Factory;
using Allinone.Services.Uds.Services;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 0x34/0x35/0x36/0x37/0x87 服务处理器与正响应回显校验测试。
    /// 覆盖 ISO 14229-1:2020 的请求格式、正响应格式与回显一致性。
    /// </summary>
    public class UdsMemoryTransferHandlerTests
    {
        private static UdsServiceContext NewContext(
            byte sid, byte? subFunction = null, byte[]? identifier = null, byte[]? payload = null)
            => new()
            {
                Sid = sid,
                SubFunctionId = subFunction,
                DataIdentifier = identifier,
                DataPayload = payload
            };

        // ── 0x34 / 0x35 ──

        [Fact]
        public void RequestDownload_ValidRequest_BuildsExpectedFrame()
        {
            var handler = new RequestDownloadHandler();
            // dataFormatIdentifier=00，ALFID=0x24（大小 2 字节 / 地址 4 字节），地址 12345678，大小 0010
            var context = NewContext(0x34, payload: new byte[] { 0x00, 0x24, 0x12, 0x34, 0x56, 0x78, 0x00, 0x10 });

            handler.ValidateRequest(context).Should().BeNull();
            handler.BuildRequest(context).Should().Equal(0x34, 0x00, 0x24, 0x12, 0x34, 0x56, 0x78, 0x00, 0x10);
        }

        [Theory]
        [InlineData(new byte[] { 0x00, 0x20, 0x12, 0x34, 0x00, 0x10 }, "内存地址长度不能为 0")]
        [InlineData(new byte[] { 0x00, 0x04, 0x12, 0x34, 0x56, 0x78, 0x00, 0x10 }, "内存大小长度不能为 0")]
        [InlineData(new byte[] { 0x00, 0x24, 0x12, 0x34, 0x56, 0x78, 0x00 }, "参数长度不匹配")]
        public void RequestDownload_InvalidAlfidOrLength_Rejected(byte[] payload, string expectedMessage)
        {
            var handler = new RequestDownloadHandler();

            handler.ValidateRequest(NewContext(0x34, payload: payload))
                .Should().NotBeNull().And.Contain(expectedMessage);
        }

        [Fact]
        public void RequestDownload_ParsePositiveResponse_ParsesMaxBlockLength()
        {
            var handler = new RequestDownloadHandler();
            // LFI=0x20（块长度 2 字节），maxNumberOfBlockLength=0x0400=1024
            var result = handler.ParseResponse(
                new byte[] { 0x74, 0x20, 0x04, 0x00 },
                NewContext(0x34, payload: new byte[] { 0x00, 0x24, 0x12, 0x34, 0x56, 0x78, 0x00, 0x10 }));

            result.Success.Should().BeTrue();
            result.Message.Should().Contain("1024");
        }

        [Theory]
        [InlineData(new byte[] { 0x74, 0x21, 0x00, 0x40 }, "保留低半字节")]
        [InlineData(new byte[] { 0x74, 0x20, 0x04 }, "长度与 LFI 不一致")]
        [InlineData(new byte[] { 0x74, 0x10, 0x00 }, "maxNumberOfBlockLength 不能为 0")]
        public void RequestDownload_InvalidPositiveResponse_Rejected(byte[] response, string expectedMessage)
        {
            var handler = new RequestDownloadHandler();

            var result = handler.ParseResponse(response,
                NewContext(0x34, payload: new byte[] { 0x00, 0x24, 0x12, 0x34, 0x56, 0x78, 0x00, 0x10 }));

            result.Success.Should().BeFalse();
            result.ValidationError.Should().Contain(expectedMessage);
        }

        [Fact]
        public void RequestUpload_ValidRequestAndResponse_UsesSameFormatAsDownload()
        {
            var handler = new RequestUploadHandler();
            var context = NewContext(0x35, payload: new byte[] { 0x00, 0x13, 0x12, 0x34, 0x00, 0x10 });

            handler.ValidateRequest(context).Should().BeNull();
            handler.BuildRequest(context).Should().Equal(0x35, 0x00, 0x13, 0x12, 0x34, 0x00, 0x10);

            var result = handler.ParseResponse(new byte[] { 0x75, 0x10, 0x40 }, context);
            result.Success.Should().BeTrue();
            result.Message.Should().Contain("64");
        }

        // ── 0x36 ──

        [Fact]
        public void TransferData_ValidRequest_BuildsExpectedFrame()
        {
            var handler = new TransferDataHandler();
            var context = NewContext(0x36, payload: new byte[] { 0x01, 0xAA, 0xBB });

            handler.ValidateRequest(context).Should().BeNull();
            handler.BuildRequest(context).Should().Equal(0x36, 0x01, 0xAA, 0xBB);
        }

        [Fact]
        public void TransferData_MissingBlockSequenceCounter_Rejected()
        {
            var handler = new TransferDataHandler();

            handler.ValidateRequest(NewContext(0x36, payload: null))
                .Should().NotBeNull().And.Contain("blockSequenceCounter");
            handler.ValidateRequest(NewContext(0x36, payload: System.Array.Empty<byte>()))
                .Should().NotBeNull().And.Contain("blockSequenceCounter");
        }

        [Fact]
        public void TransferData_BlockSequenceMismatch_Rejected()
        {
            var handler = new TransferDataHandler();
            var context = NewContext(0x36, payload: new byte[] { 0x01, 0xAA });

            handler.ParseResponse(new byte[] { 0x76, 0x01 }, context).Success.Should().BeTrue();

            var mismatch = handler.ParseResponse(new byte[] { 0x76, 0x02 }, context);
            mismatch.Success.Should().BeFalse();
            mismatch.ValidationError.Should().Contain("回显不一致").And.Contain("期望 01，实际 02");
        }

        // ── 0x37 ──

        [Fact]
        public void RequestTransferExit_NoParameter_BuildsSingleByteFrame()
        {
            var handler = new RequestTransferExitHandler();

            handler.BuildRequest(NewContext(0x37, payload: null)).Should().Equal(0x37);
            handler.BuildRequest(NewContext(0x37, payload: new byte[] { 0xAA })).Should().Equal(0x37, 0xAA);
        }

        [Fact]
        public void RequestTransferExit_ParsePositiveResponse_AllowsOptionalRecord()
        {
            var handler = new RequestTransferExitHandler();

            handler.ParseResponse(new byte[] { 0x77 }, NewContext(0x37)).Success.Should().BeTrue();

            var withRecord = handler.ParseResponse(new byte[] { 0x77, 0xAA, 0xBB }, NewContext(0x37));
            withRecord.Success.Should().BeTrue();
            withRecord.Message.Should().Contain("2 字节");
        }

        // ── 0x87 ──

        [Theory]
        [InlineData(null, "必须指定 linkControlType")]
        [InlineData((byte)0x00, "无效")]
        [InlineData((byte)0x04, "无效")]
        public void LinkControl_InvalidLinkControlType_Rejected(byte? subFunction, string expectedMessage)
        {
            var handler = new LinkControlHandler();

            handler.ValidateRequest(NewContext(0x87, subFunction))
                .Should().NotBeNull().And.Contain(expectedMessage);
        }

        [Fact]
        public void LinkControl_ValidRequest_BuildsExpectedFrame()
        {
            var handler = new LinkControlHandler();

            handler.BuildRequest(NewContext(0x87, 0x01, payload: null)).Should().Equal(0x87, 0x01);
            handler.BuildRequest(NewContext(0x87, 0x03, payload: new byte[] { 0xAA }))
                .Should().Equal(0x87, 0x03, 0xAA);
        }

        [Fact]
        public void LinkControl_LinkControlTypeMismatch_Rejected()
        {
            var handler = new LinkControlHandler();
            var context = NewContext(0x87, 0x01);

            handler.ParseResponse(new byte[] { 0xC7, 0x01 }, context).Success.Should().BeTrue();

            var mismatch = handler.ParseResponse(new byte[] { 0xC7, 0x02 }, context);
            mismatch.Success.Should().BeFalse();
            mismatch.ValidationError.Should().Contain("回显不一致").And.Contain("期望 01，实际 02");
        }

        // ── 正响应回显校验（既有服务） ──

        [Fact]
        public void SessionControl_EchoMismatchAndTruncatedResponse_Rejected()
        {
            var handler = new SessionControlHandler();
            var context = NewContext(0x10, subFunction: 0x02);

            handler.ParseResponse(new byte[] { 0x50, 0x02, 0x00, 0x32, 0x01, 0xF4 }, context)
                .Success.Should().BeTrue();

            handler.ParseResponse(new byte[] { 0x50, 0x03, 0x00, 0x32, 0x01, 0xF4 }, context)
                .ValidationError.Should().Contain("回显不一致").And.Contain("期望 02，实际 03");

            handler.ParseResponse(new byte[] { 0x50 }, context)
                .ValidationError.Should().Contain("正响应长度不足");
        }

        [Fact]
        public void ReadDataByIdentifier_EchoAndMinimumLength_Validated()
        {
            var handler = new ReadDataByIdentifierHandler();
            var context = NewContext(0x22, identifier: new byte[] { 0xF1, 0x90 });

            handler.ParseResponse(new byte[] { 0x62, 0xF1, 0x90, 0x31 }, context)
                .Success.Should().BeTrue();

            handler.ParseResponse(new byte[] { 0x62, 0xF1 }, context)
                .ValidationError.Should().Contain("正响应长度不足");

            handler.ParseResponse(new byte[] { 0x62, 0xF1, 0x91, 0x31 }, context)
                .ValidationError.Should().Contain("回显不一致").And.Contain("期望 F1 90，实际 F1 91");
        }

        [Fact]
        public void WriteDataByIdentifier_EchoMismatch_Rejected()
        {
            var handler = new WriteDataByIdentifierHandler();
            var context = NewContext(0x2E, identifier: new byte[] { 0xF1, 0x90 }, payload: new byte[] { 0xAA });

            handler.ParseResponse(new byte[] { 0x6E, 0xF1, 0x90 }, context).Success.Should().BeTrue();
            handler.ParseResponse(new byte[] { 0x6E, 0xF1, 0x91 }, context)
                .ValidationError.Should().Contain("回显不一致");
        }

        // ── 工厂注册 ──

        [Theory]
        [InlineData(0x34)]
        [InlineData(0x35)]
        [InlineData(0x36)]
        [InlineData(0x37)]
        [InlineData(0x87)]
        public void ServiceFactory_TransferServices_AreRegistered(byte sid)
        {
            var factory = new UdsServiceFactory();

            factory.IsSupported(sid).Should().BeTrue();
            factory.Create(sid).SupportedSid.Should().Be(sid);
        }
    }
}
