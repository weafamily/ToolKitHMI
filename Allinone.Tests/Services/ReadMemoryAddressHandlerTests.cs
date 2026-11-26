using System;
using System.Linq;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Services;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 0x23 ReadMemoryByAddress Handler 单元测试：
    /// ALFID 组合、地址/长度字节序、参数异常、正响应长度校验（0x63 后无 ALFID 回显）。
    /// </summary>
    public class ReadMemoryAddressHandlerTests
    {
        private readonly ReadMemoryAddressHandler _handler = new();

        private static byte[] BuildAddress(int length) =>
            Enumerable.Range(0, length).Select(i => (byte)(0xA0 + i)).ToArray();

        private static byte[] BuildSize(int length) =>
            Enumerable.Range(0, length).Select(i => (byte)(0x10 + i)).ToArray();

        private static UdsServiceContext Context(byte[]? address, byte[]? size) => new()
        {
            Sid = 0x23,
            DataIdentifier = address,
            DataPayload = size
        };

        [Theory]
        [InlineData(1, 1)]
        [InlineData(1, 4)]
        [InlineData(2, 1)]
        [InlineData(2, 3)]
        [InlineData(3, 2)]
        [InlineData(4, 1)]
        [InlineData(4, 2)]
        [InlineData(4, 4)]
        public void BuildRequest_ComposesAlfidAndCopiesAddressSize(int addressLength, int sizeLength)
        {
            var address = BuildAddress(addressLength);
            var size = BuildSize(sizeLength);

            var request = _handler.BuildRequest(Context(address, size));

            request[0].Should().Be(0x23);
            request[1].Should().Be((byte)((sizeLength << 4) | addressLength),
                "ALFID 高半字节=长度字节数、低半字节=地址字节数");
            request.Length.Should().Be(2 + addressLength + sizeLength);
            request.Skip(2).Take(addressLength).Should().Equal(address, "地址按大端原样写入");
            request.Skip(2 + addressLength).Should().Equal(size, "长度按大端原样写入");
        }

        [Fact]
        public void BuildRequest_UiConvention_ProducesExpectedVector()
        {
            var request = _handler.BuildRequest(Context(
                new byte[] { 0xFB, 0x00, 0x00, 0x00 },
                new byte[] { 0x10 }));

            request.Should().Equal(new byte[] { 0x23, 0x14, 0xFB, 0x00, 0x00, 0x00, 0x10 },
                "0xFB000000 起 16 字节 → 23 14 FB 00 00 00 10");
        }

        [Fact]
        public void BuildRequest_MissingAddress_Throws()
        {
            Action act = () => _handler.BuildRequest(Context(null, new byte[] { 0x10 }));
            act.Should().Throw<InvalidOperationException>().WithMessage("*MemoryAddress*");
        }

        [Fact]
        public void BuildRequest_MissingSize_Throws()
        {
            Action act = () => _handler.BuildRequest(Context(new byte[] { 0xFB, 0, 0, 0 }, null));
            act.Should().Throw<InvalidOperationException>().WithMessage("*MemorySize*");
        }

        [Fact]
        public void BuildRequest_FieldLongerThan15Bytes_Throws()
        {
            var tooLong = new byte[16];
            Action act = () => _handler.BuildRequest(Context(tooLong, new byte[] { 0x10 }));
            act.Should().Throw<InvalidOperationException>().WithMessage("*15*");
        }

        [Fact]
        public void ParseResponse_ExactLength_ReturnsSuccess_AndStripsPositiveSidOnly()
        {
            var context = Context(new byte[] { 0xFB, 0x00, 0x00, 0x00 }, new byte[] { 0x04 });
            var data = new byte[] { 0xCC, 0xDD, 0xEE, 0xFF };
            var response = new byte[] { 0x63 }.Concat(data).ToArray();

            var result = _handler.ParseResponse(response, context);

            result.Success.Should().BeTrue();
            result.ResponseData.Should().Equal(data, "0x63 后直接是内存数据，无 ALFID/地址回显");
            result.Message.Should().Contain("0xFB000000");
        }

        [Fact]
        public void ParseResponse_TooShort_ReturnsValidationError()
        {
            var context = Context(new byte[] { 0xFB, 0x00, 0x00, 0x00 }, new byte[] { 0x04 });
            var response = new byte[] { 0x63, 0x01, 0x02 }; // 只有 2 字节数据

            var result = _handler.ParseResponse(response, context);

            result.Success.Should().BeFalse();
            result.ValidationError.Should().Contain("响应长度不符").And.Contain("4").And.Contain("2");
        }

        [Fact]
        public void ParseResponse_TooLong_ReturnsValidationError()
        {
            var context = Context(new byte[] { 0xFB, 0x00, 0x00, 0x00 }, new byte[] { 0x02 });
            var response = new byte[] { 0x63, 0x01, 0x02, 0x03 };

            var result = _handler.ParseResponse(response, context);

            result.Success.Should().BeFalse();
            result.ValidationError.Should().Contain("响应长度不符");
        }
    }
}
