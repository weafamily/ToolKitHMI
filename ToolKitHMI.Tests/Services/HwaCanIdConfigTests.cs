using System.Linq;
using FluentAssertions;
using ToolKitHMI.Models;
using ToolKitHMI.Services.HwaIoGen;
using Xunit;

namespace ToolKitHMI.Tests.Services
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
