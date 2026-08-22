using System.Linq;
using FluentAssertions;
using ToolKitHMI.Services.HwaIoGen;
using Xunit;

namespace ToolKitHMI.Tests.Services
{
    /// <summary>
    /// <see cref="HwaCanIdConfig"/> 单元测试：
    /// 覆盖基址范围校验、帧映射计算（递增/递减）、越界钳制、默认值与 VIU 黄金参考一致。
    /// </summary>
    public class HwaCanIdConfigTests
    {
        // ────────────────────────── 默认值 / Validate ──────────────────────────

        [Fact]
        public void Default_MatchesViuGoldenReference_Input5FF_Output6FF_Adc7FF_Decrement()
        {
            var cfg = HwaCanIdConfig.Default;
            cfg.InputMonitorBaseId.Should().Be(0x5FF);
            cfg.OutputMonitorBaseId.Should().Be(0x6FF);
            cfg.AdcMonitorBaseId.Should().Be(0x7FF);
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

        // ────────────────────────── BuildPreviewMap ──────────────────────────

        [Fact]
        public void BuildPreviewMap_Returns3Functions_EachUpToMax8Frames()
        {
            var cfg = HwaCanIdConfig.Default;
            var map = cfg.BuildPreviewMap(inputFrameCount: 20, outputFrameCount: 5, adcFrameCount: 1, maxFramesPerFunc: 8);

            map.Should().HaveCount(3);
            map["InputMonitor"].Select(x => x.Frame).Should().Equal(0, 1, 2, 3, 4, 5, 6, 7);   // max 8 截断
            map["InputMonitor"][0].CanId.Should().Be(0x5FF);
            map["OutputMonitor"].Select(x => x.Frame).Should().Equal(0, 1, 2, 3, 4);               // 实际 5
            map["OutputMonitor"][2].CanId.Should().Be(0x6FF - 2);
            map["AdcMonitor"].Select(x => x.Frame).Should().Equal(0);                               // 实际 1
            map["AdcMonitor"][0].CanId.Should().Be(0x7FF);
        }
    }
}
