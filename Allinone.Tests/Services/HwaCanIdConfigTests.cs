using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Allinone.Models;
using Allinone.Models.Hwa;
using Allinone.Services.HwaIoGen;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// <see cref="HwaCanIdConfig"/> 单元测试：
    /// 覆盖 4 基址范围校验、帧映射计算（递增/递减）、接收回调恒递增、越界钳制、
    /// 默认值与 VIU 黄金参考一致、生成器消费配置。
    /// </summary>
    public class HwaCanIdConfigTests
    {
        // ────────────────────────── 默认值 / Validate ──────────────────────────

        [Fact]
        public void Default_MatchesViuGoldenReference_Input5FF_Output6FF_Adc7FF_Rx5F0_Decrement()
        {
            var cfg = HwaCanIdConfig.Default;
            cfg.InputMonitorBaseId.Should().Be(0x5FF);
            cfg.OutputMonitorBaseId.Should().Be(0x6FF);
            cfg.AdcMonitorBaseId.Should().Be(0x7FF);
            cfg.RxCalloutBaseId.Should().Be(0x5F0);
            cfg.FrameOrder.Should().Be(FrameIdOrder.Decrement);
            cfg.Validate().Should().BeNull();
        }

        [Fact]
        public void Validate_InputBaseOverflow_ReturnsErrorMessage()
        {
            var cfg = new HwaCanIdConfig
            {
                InputMonitorBaseId = 0x800,   // 超过 11-bit 上限 0x7FF
                OutputMonitorBaseId = 0x6FF,
                AdcMonitorBaseId = 0x7FF,
            };
            var error = cfg.Validate();
            error.Should().NotBeNull();
            error.Should().Contain(nameof(HwaCanIdConfig.InputMonitorBaseId));
            error.Should().Contain("0x800");
        }

        [Fact]
        public void Validate_OutputBaseUnderflow_ReturnsErrorMessage()
        {
            var cfg = new HwaCanIdConfig
            {
                InputMonitorBaseId = 0x5FF,
                OutputMonitorBaseId = -1,    // 负值
                AdcMonitorBaseId = 0x7FF,
            };
            var error = cfg.Validate();
            error.Should().NotBeNull();
            error.Should().Contain(nameof(HwaCanIdConfig.OutputMonitorBaseId));
        }

        [Fact]
        public void Validate_AdcBaseAtBoundary_AllowsZeroAnd7FF()
        {
            var low = new HwaCanIdConfig
            {
                InputMonitorBaseId = 0x000,
                OutputMonitorBaseId = 0x000,
                AdcMonitorBaseId = 0x000,
            };
            low.Validate().Should().BeNull();

            var high = new HwaCanIdConfig
            {
                InputMonitorBaseId = 0x7FF,
                OutputMonitorBaseId = 0x7FF,
                AdcMonitorBaseId = 0x7FF,
            };
            high.Validate().Should().BeNull();
        }

        // ────────────────────────── 帧映射 / 递减默认 ──────────────────────────

        [Fact]
        public void GetMonitorCanId_DefaultDecrement_Input_InputFrame0Is5FF_Frame1Is5FE()
        {
            var cfg = HwaCanIdConfig.Default;
            cfg.GetMonitorCanId("InputMonitor", 0).Should().Be(0x5FF);
            cfg.GetMonitorCanId("InputMonitor", 1).Should().Be(0x5FE);
            cfg.GetMonitorCanId("InputMonitor", 10).Should().Be(0x5FF - 10);
        }

        [Fact]
        public void GetMonitorCanId_DefaultDecrement_OutputMatches6FF_AdcMatches7FF()
        {
            var cfg = HwaCanIdConfig.Default;
            cfg.GetMonitorCanId("OutputMonitor", 0).Should().Be(0x6FF);
            cfg.GetMonitorCanId("OutputMonitor", 3).Should().Be(0x6FF - 3);
            cfg.GetMonitorCanId("AdcMonitor", 0).Should().Be(0x7FF);
            cfg.GetMonitorCanId("AdcMonitor", 1).Should().Be(0x7FE);
        }

        [Fact]
        public void GetMonitorCanId_UnknownFuncName_FallsBackToInputBase()
        {
            var cfg = HwaCanIdConfig.Default;
            cfg.GetMonitorCanId("UnknownMonitor", 0).Should().Be(0x5FF);
            cfg.GetMonitorCanId("", 0).Should().Be(0x5FF);
        }

        [Fact]
        public void GetMonitorCanId_DecrementUnderflow_ClampedToMin0x000()
        {
            var cfg = new HwaCanIdConfig
            {
                InputMonitorBaseId = 0x002,
                FrameOrder = FrameIdOrder.Decrement,
            };
            cfg.GetMonitorCanId("InputMonitor", 0).Should().Be(0x002);
            cfg.GetMonitorCanId("InputMonitor", 1).Should().Be(0x001);
            cfg.GetMonitorCanId("InputMonitor", 2).Should().Be(0x000);
            cfg.GetMonitorCanId("InputMonitor", 3).Should().Be(0x000);   // 钳制
            cfg.GetMonitorCanId("InputMonitor", 999).Should().Be(0x000);
        }

        // ────────────────────────── 帧映射 / 递增 ──────────────────────────

        [Fact]
        public void GetMonitorCanId_IncrementMode_BasePlusFrameIndex()
        {
            var cfg = new HwaCanIdConfig
            {
                InputMonitorBaseId = 0x100,
                OutputMonitorBaseId = 0x200,
                AdcMonitorBaseId = 0x300,
                FrameOrder = FrameIdOrder.Increment,
            };
            cfg.GetMonitorCanId("InputMonitor", 0).Should().Be(0x100);
            cfg.GetMonitorCanId("InputMonitor", 5).Should().Be(0x105);
            cfg.GetMonitorCanId("OutputMonitor", 2).Should().Be(0x202);
            cfg.GetMonitorCanId("AdcMonitor", 4).Should().Be(0x304);
        }

        [Fact]
        public void GetMonitorCanId_IncrementOverflow_ClampedToMax0x7FF()
        {
            var cfg = new HwaCanIdConfig
            {
                AdcMonitorBaseId = 0x7FE,
                FrameOrder = FrameIdOrder.Increment,
            };
            cfg.GetMonitorCanId("AdcMonitor", 0).Should().Be(0x7FE);
            cfg.GetMonitorCanId("AdcMonitor", 1).Should().Be(0x7FF);
            cfg.GetMonitorCanId("AdcMonitor", 2).Should().Be(0x7FF);   // 钳制
            cfg.GetMonitorCanId("AdcMonitor", 999).Should().Be(0x7FF);
        }

        [Fact]
        public void Validate_RxCalloutBaseOverflow_ReturnsErrorMessage()
        {
            var cfg = new HwaCanIdConfig
            {
                InputMonitorBaseId = 0x5FF,
                OutputMonitorBaseId = 0x6FF,
                AdcMonitorBaseId = 0x7FF,
                RxCalloutBaseId = 0x800,   // 超过 11-bit 上限
            };
            var error = cfg.Validate();
            error.Should().NotBeNull();
            error.Should().Contain(nameof(HwaCanIdConfig.RxCalloutBaseId));
            error.Should().Contain("0x800");
        }

        // ────────────────────────── 接收回调 CanRxPduId ──────────────────────────

        [Fact]
        public void GetRxCalloutPduId_Default5F0_AlwaysIncrement_EvenInDecrementFrameOrder()
        {
            var cfg = HwaCanIdConfig.Default;   // FrameOrder = Decrement
            cfg.GetRxCalloutPduId(0).Should().Be(0x5F0);
            cfg.GetRxCalloutPduId(1).Should().Be(0x5F1);
            cfg.GetRxCalloutPduId(10).Should().Be(0x5FA);
        }

        [Fact]
        public void GetRxCalloutPduId_CustomBase_IncrementIndependentOfFrameOrder()
        {
            var cfg = new HwaCanIdConfig
            {
                RxCalloutBaseId = 0x300,
                FrameOrder = FrameIdOrder.Increment,
            };
            cfg.GetRxCalloutPduId(0).Should().Be(0x300);
            cfg.GetRxCalloutPduId(2).Should().Be(0x302);
        }

        [Fact]
        public void GetRxCalloutPduId_Overflow_ClampedToMax0x7FF()
        {
            var cfg = new HwaCanIdConfig { RxCalloutBaseId = 0x7FE };
            cfg.GetRxCalloutPduId(0).Should().Be(0x7FE);
            cfg.GetRxCalloutPduId(1).Should().Be(0x7FF);
            cfg.GetRxCalloutPduId(2).Should().Be(0x7FF);   // 钳制
            cfg.GetRxCalloutPduId(999).Should().Be(0x7FF);
        }

        // ────────────────────────── 帧级手动修正（FrameIdOverrides） ──────────────────────────

        [Fact]
        public void BuildFrameOverrideKey_CombinesFuncNameAndFrameIndex()
        {
            HwaCanIdConfig.BuildFrameOverrideKey("InputMonitor", 3).Should().Be("InputMonitor:3");
            HwaCanIdConfig.BuildFrameOverrideKey(HwaCanIdConfig.RxCalloutFuncName, 0)
                .Should().Be("HWA_IO_Test_Message_Received_Callout:0");
        }

        [Fact]
        public void TryParseCanIdHex_ValidPrefixAndBareHex_Parses()
        {
            HwaCanIdConfig.TryParseCanIdHex("0x5FF", out int v1).Should().BeTrue();
            v1.Should().Be(0x5FF);

            HwaCanIdConfig.TryParseCanIdHex("0X5ff", out int v2).Should().BeTrue();
            v2.Should().Be(0x5FF);

            HwaCanIdConfig.TryParseCanIdHex("&h5FF", out int v3).Should().BeTrue();
            v3.Should().Be(0x5FF);

            HwaCanIdConfig.TryParseCanIdHex("5FF", out int v4).Should().BeTrue();
            v4.Should().Be(0x5FF);

            HwaCanIdConfig.TryParseCanIdHex(" 0x5FF ", out int v5).Should().BeTrue();
            v5.Should().Be(0x5FF);
        }

        [Fact]
        public void TryParseCanIdHex_InvalidText_ReturnsFalse()
        {
            HwaCanIdConfig.TryParseCanIdHex(null, out _).Should().BeFalse();
            HwaCanIdConfig.TryParseCanIdHex(string.Empty, out _).Should().BeFalse();
            HwaCanIdConfig.TryParseCanIdHex("   ", out _).Should().BeFalse();
            HwaCanIdConfig.TryParseCanIdHex("GG", out _).Should().BeFalse();
            HwaCanIdConfig.TryParseCanIdHex("0x", out _).Should().BeFalse("前缀后无十六进制主体");
            HwaCanIdConfig.TryParseCanIdHex("12345678901", out _).Should().BeFalse("超出 int 的十六进制溢出");
        }

        [Fact]
        public void GetMonitorCanId_FrameOverride_TakesPrecedenceOverBaseCalc()
        {
            // Arrange：帧 2 手动修正为 0x5FA（默认递减计算值应为 0x5FD）
            var cfg = HwaCanIdConfig.Default.WithFrameIdOverrides(
                new Dictionary<string, int> { [HwaCanIdConfig.BuildFrameOverrideKey("InputMonitor", 2)] = 0x5FA });

            // Act / Assert：修正帧按手动值，同函数其余帧保持计算值
            cfg.GetMonitorCanId("InputMonitor", 2).Should().Be(0x5FA);
            cfg.GetMonitorCanId("InputMonitor", 0).Should().Be(0x5FF);
            cfg.GetMonitorCanId("InputMonitor", 1).Should().Be(0x5FE);
        }

        [Fact]
        public void GetMonitorCanId_OverrideOnOtherFunction_DoesNotAffectInputFrames()
        {
            // Arrange：仅修正 OutputMonitor 帧 1
            var cfg = HwaCanIdConfig.Default.WithFrameIdOverrides(
                new Dictionary<string, int> { [HwaCanIdConfig.BuildFrameOverrideKey("OutputMonitor", 1)] = 0x6FA });

            // Act / Assert：InputMonitor 计算不受影响
            cfg.GetMonitorCanId("InputMonitor", 1).Should().Be(0x5FE);
            cfg.GetMonitorCanId("OutputMonitor", 1).Should().Be(0x6FA);
        }

        [Fact]
        public void GetRxCalloutPduId_FrameOverride_TakesPrecedence()
        {
            // Arrange：接收回调帧 1 修正为 0x6AB（默认恒递增值应为 0x5F1）
            var cfg = HwaCanIdConfig.Default.WithFrameIdOverrides(
                new Dictionary<string, int>
                {
                    [HwaCanIdConfig.BuildFrameOverrideKey(HwaCanIdConfig.RxCalloutFuncName, 1)] = 0x6AB,
                });

            // Act / Assert
            cfg.GetRxCalloutPduId(1).Should().Be(0x6AB);
            cfg.GetRxCalloutPduId(0).Should().Be(0x5F0, "未修正帧保持基址");
        }

        [Fact]
        public void WithFrameIdOverrides_CopiesBaseFieldsAndSnapshotsOverrides()
        {
            // Arrange：自定义基址 + 一处修正
            var source = new HwaCanIdConfig
            {
                InputMonitorBaseId = 0x600,
                OutputMonitorBaseId = 0x6F0,
                AdcMonitorBaseId = 0x7F0,
                RxCalloutBaseId = 0x500,
                FrameOrder = FrameIdOrder.Increment,
            };
            var overrides = new Dictionary<string, int>
            {
                [HwaCanIdConfig.BuildFrameOverrideKey("InputMonitor", 1)] = 0x605,
            };

            // Act
            var cfg = source.WithFrameIdOverrides(overrides);
            overrides[HwaCanIdConfig.BuildFrameOverrideKey("InputMonitor", 1)] = 0x100;   // 源字典突变

            // Assert：基址/方向拷贝保留；覆盖表为快照（源突变不影响）
            cfg.InputMonitorBaseId.Should().Be(0x600);
            cfg.OutputMonitorBaseId.Should().Be(0x6F0);
            cfg.AdcMonitorBaseId.Should().Be(0x7F0);
            cfg.RxCalloutBaseId.Should().Be(0x500);
            cfg.FrameOrder.Should().Be(FrameIdOrder.Increment);
            cfg.GetMonitorCanId("InputMonitor", 1).Should().Be(0x605, "覆盖表为快照拷贝");

            // Assert：源实例不含覆盖（不可变拷贝语义）
            source.FrameIdOverrides.Should().BeEmpty();
        }

        [Fact]
        public void Validate_FrameOverrideOutOfRange_ReturnsErrorMessage()
        {
            // Arrange：修正值超出 11-bit 上限
            var cfg = HwaCanIdConfig.Default.WithFrameIdOverrides(
                new Dictionary<string, int> { [HwaCanIdConfig.BuildFrameOverrideKey("InputMonitor", 0)] = 0x800 });

            // Act
            var error = cfg.Validate();

            // Assert
            error.Should().NotBeNull();
            error.Should().Contain("帧修正[InputMonitor:0]");
            error.Should().Contain("0x800");
        }

        [Fact]
        public void Validate_FrameOverrideInRange_ReturnsNull()
        {
            // Arrange：边界值 0x000 与 0x7FF 均合法
            var cfg = HwaCanIdConfig.Default.WithFrameIdOverrides(
                new Dictionary<string, int>
                {
                    [HwaCanIdConfig.BuildFrameOverrideKey("InputMonitor", 0)] = 0x000,
                    [HwaCanIdConfig.BuildFrameOverrideKey("AdcMonitor", 1)] = 0x7FF,
                });

            // Act / Assert
            cfg.Validate().Should().BeNull();
        }

        // ────────────────────────── 生成器消费配置 ──────────────────────────

        [Fact]
        public void HwaRxCalloutGenerator_DefaultConfig_Generates5F0Base()
        {
            var code = GenerateRxCallout(HwaCanIdConfig.Default);
            code.Should().Contain("CanRxPduId == 0x5F0");
        }

        [Fact]
        public void HwaRxCalloutGenerator_CustomRxBase_GeneratesConfiguredBase()
        {
            var code = GenerateRxCallout(new HwaCanIdConfig { RxCalloutBaseId = 0x300 });
            code.Should().Contain("CanRxPduId == 0x300");
            code.Should().NotContain("0x5F0");
        }

        /// <summary>构造 2 个已勾选 Output 成员的单帧上下文，返回接收回调生成代码。</summary>
        private static string GenerateRxCallout(HwaCanIdConfig canIdConfig)
        {
            var members = new[]
            {
                new EnumMemberModel { MemberName = "DOUT_LED1", Category = MemberCategory.Output, IsSelected = true },
                new EnumMemberModel { MemberName = "DOUT_LED2", Category = MemberCategory.Output, IsSelected = true },
            };
            var ctx = new GenerationContext
            {
                AllMembers = members,
                CanIdConfig = canIdConfig,
            };
            var generator = new HwaRxCalloutGenerator();
            generator.ShouldGenerate(ctx).Should().BeTrue();
            return generator.Generate(ctx);
        }
    }
}
