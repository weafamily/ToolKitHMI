using FluentAssertions;
using ToolKitHMI.Services.HwaIoGen;
using Xunit;

namespace ToolKitHMI.Tests.Services
{
    /// <summary>
    /// CodeGenHelpers 测试（P2-9）。
    /// 验证：Monitor CAN ID 递减规则 + 下溢钳制（帧号超基址 → 0，不生成非法 C 代码）。
    /// </summary>
    public class CodeGenHelpersTests
    {
        [Fact]
        public void GetMonitorCanId_FrameZero_UsesBaseId()
        {
            CodeGenHelpers.GetMonitorCanId("InputMonitor", 0).Should().Be(0x5FF);
            CodeGenHelpers.GetMonitorCanId("OutputMonitor", 0).Should().Be(0x6FF);
            CodeGenHelpers.GetMonitorCanId("AdcMonitor", 0).Should().Be(0x7FF);
        }

        [Fact]
        public void GetMonitorCanId_FrameIndex_DecrementsFromBase()
        {
            CodeGenHelpers.GetMonitorCanId("InputMonitor", 1).Should().Be(0x5FE);
            CodeGenHelpers.GetMonitorCanId("AdcMonitor", 3).Should().Be(0x7FC);
        }

        [Fact]
        public void GetMonitorCanId_FrameIndexBeyondBase_ClampsToZero_NoUnderflow()
        {
            // P2-9：帧号超过基址（如 0x5FF 基址 + 第 0x600 帧）→ 钳制到 0——
            // 负值经 :X3 格式化会生成 0x-1 之类的非法 C 代码
            CodeGenHelpers.GetMonitorCanId("InputMonitor", 0x5FF).Should().Be(0);
            CodeGenHelpers.GetMonitorCanId("InputMonitor", 0x600).Should().Be(0);
            CodeGenHelpers.GetMonitorCanId("InputMonitor", 5000).Should().Be(0);
        }

        [Fact]
        public void GetMonitorCanId_UnknownFunction_FallsBackToDefaultBase()
        {
            CodeGenHelpers.GetMonitorCanId("UnknownFunc", 0).Should().Be(0x5FF);
        }
    }
}
