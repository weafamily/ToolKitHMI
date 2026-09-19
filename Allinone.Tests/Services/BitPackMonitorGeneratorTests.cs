using System.Collections.Generic;
using FluentAssertions;
using Allinone.Models.Hwa;
using Allinone.Services.HwaIoGen;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// BitPackMonitorGenerator 测试。
    /// 验证：OutputMonitor 的 getter 形态按 outputType 枚举分派——PWM 类与 L9305_POINT_OUT 生成三元，
    /// 其余已知类型（数字/驱动开关量）与未识别类型回落裸调用；InputMonitor 恒为裸调用。
    /// </summary>
    public class BitPackMonitorGeneratorTests
    {
        /// <summary>构造含 3 个 Output 成员（L9305_POINT_OUT / 数字量 / 未识别）与 1 个 Input 成员的上下文</summary>
        private static GenerationContext BuildContext()
        {
            var members = new List<EnumMemberModel>
            {
                new()
                {
                    MemberName = "SO_POINT_OUT",
                    Category = MemberCategory.Output,
                    GlobalIndex = 0,
                    IsPwm = false,
                    OutputTypeKind = OutputTypeKind.L9305_POINT_OUT,
                },
                new()
                {
                    MemberName = "SO_NSD_OUT",
                    Category = MemberCategory.Output,
                    GlobalIndex = 1,
                    IsPwm = false,
                    OutputTypeKind = OutputTypeKind.NSD83xx_OUT,
                },
                new()
                {
                    MemberName = "SO_UNKNOWN_OUT",
                    Category = MemberCategory.Output,
                    GlobalIndex = 2,
                    IsPwm = false,
                    OutputTypeKind = OutputTypeKind.Unknown,
                },
                new()
                {
                    MemberName = "SI_BRAKE_IN",
                    Category = MemberCategory.Input,
                    GlobalIndex = 0,
                },
            };

            return new GenerationContext
            {
                AllMembers = members,
                Bus = new CanStrategy(),
            };
        }

        [Fact]
        public void Generate_OutputMonitor_L9305PointOut_UsesNormalizedGetter()
        {
            var generator = new BitPackMonitorGenerator(MemberCategory.Output);

            var output = generator.Generate(BuildContext());

            output.Should().Contain("void OutputMonitor(void)");
            output.Should().Contain("((HWA_GetOutputStatus(SO_POINT_OUT)>0)?1:0) << 0;");
        }

        [Fact]
        public void Generate_OutputMonitor_KnownDigitalType_FallsBackToBareGetter()
        {
            // NSD83xx_OUT 等数字/驱动开关量：原始状态即 0/1，不再归一化
            var generator = new BitPackMonitorGenerator(MemberCategory.Output);

            var output = generator.Generate(BuildContext());

            output.Should().Contain("HWA_GetOutputStatus(SO_NSD_OUT)");
            output.Should().NotContain("SO_NSD_OUT)>0)?1:0)");
        }

        [Fact]
        public void Generate_OutputMonitor_UnknownType_FallsBackToBareGetter()
        {
            var generator = new BitPackMonitorGenerator(MemberCategory.Output);

            var output = generator.Generate(BuildContext());

            output.Should().Contain("HWA_GetOutputStatus(SO_UNKNOWN_OUT)");
            output.Should().NotContain("SO_UNKNOWN_OUT)>0)?1:0)");
        }

        [Fact]
        public void Generate_InputMonitor_AlwaysUsesBareGetter()
        {
            var generator = new BitPackMonitorGenerator(MemberCategory.Input);

            var output = generator.Generate(BuildContext());

            output.Should().Contain("void InputMonitor(void)");
            output.Should().Contain("HWA_GetInput(SI_BRAKE_IN)");
            output.Should().NotContain("((HWA_GetInput");
        }
    }
}