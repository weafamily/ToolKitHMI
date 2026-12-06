using System;
using Allinone.Services.Uds.Common;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// UDS 连接配置测试 — 扩展寻址与 ISO-TP 时序参数的默认值与合法性校验。
    /// </summary>
    public class UdsConnectionConfigTests
    {
        [Fact]
        public void Default_UsesNormalAddressingAndStandardTiming()
        {
            var config = new UdsConnectionConfig();

            config.IsExtendedAddressing.Should().BeFalse("默认普通寻址");
            config.AddressExtension.Should().Be(0);
            config.N_AsTimeoutMs.Should().Be(UdsTiming.N_AsMs);
            config.N_ArTimeoutMs.Should().Be(UdsTiming.N_ArMs);
            config.MaxFCWaitFrames.Should().Be(UdsTiming.MaxFCWaitFrames);
            config.Invoking(c => c.Validate()).Should().NotThrow();
        }

        [Fact]
        public void Validate_ExtendedAddressingWithValidNta_Passes()
        {
            var config = new UdsConnectionConfig
            {
                AddressingMode = "extended", // 大小写不敏感
                AddressExtension = 0xDA
            };

            config.IsExtendedAddressing.Should().BeTrue();
            config.Invoking(c => c.Validate()).Should().NotThrow();
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(0x100)]
        public void Validate_ExtendedAddressingWithInvalidNta_Throws(int nta)
        {
            var config = new UdsConnectionConfig
            {
                AddressingMode = nameof(UdsAddressingMode.Extended),
                AddressExtension = nta
            };

            config.Invoking(c => c.Validate())
                .Should().Throw<ArgumentException>()
                .WithMessage("*AddressExtension*");
        }

        [Fact]
        public void Validate_UnknownAddressingMode_Throws()
        {
            var config = new UdsConnectionConfig { AddressingMode = "Mixed" };

            config.Invoking(c => c.Validate())
                .Should().Throw<ArgumentException>()
                .WithMessage("*AddressingMode*");
        }

        [Fact]
        public void Validate_NonPositiveNAsOrNAr_Throws()
        {
            var config = new UdsConnectionConfig { N_AsTimeoutMs = 0 };

            config.Invoking(c => c.Validate())
                .Should().Throw<ArgumentException>()
                .WithMessage("*N_AsTimeoutMs*");
        }

        [Fact]
        public void Validate_NegativeMaxFCWaitFrames_Throws()
        {
            var config = new UdsConnectionConfig { MaxFCWaitFrames = -1 };

            config.Invoking(c => c.Validate())
                .Should().Throw<ArgumentException>()
                .WithMessage("*MaxFCWaitFrames*");
        }
    }
}
