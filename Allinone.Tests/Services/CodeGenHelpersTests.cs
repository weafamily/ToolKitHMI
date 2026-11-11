using FluentAssertions;
using Allinone.Models.Hwa;
using Allinone.Services.HwaIoGen;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// CodeGenHelpers 测试。
    /// 验证：Monitor CAN ID 递减规则 + 下溢钳制（帧号超基址 → 0，不生成非法 C 代码）；
    /// getter 形态按 outputType 枚举分派（PWM 类 + L9305_POINT_OUT → 三元，其余 → 裸调用）。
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

        // ──────────── getter 形态（按 outputType 枚举归一化） ────────────

        [Fact]
        public void GetGetterExpr_BareAndNormalized_ProduceExpectedForms()
        {
            CodeGenHelpers.GetGetterExpr("SO_XXX_OUT", "HWA_GetOutputStatus", normalized: false)
                .Should().Be("HWA_GetOutputStatus(SO_XXX_OUT)");
            CodeGenHelpers.GetGetterExpr("SO_XXX_OUT", "HWA_GetOutputStatus", normalized: true)
                .Should().Be("((HWA_GetOutputStatus(SO_XXX_OUT)>0)?1:0)");
            // Input 侧同一入口（getter=HWA_GetInput），归一化参数为 false
            CodeGenHelpers.GetGetterExpr("SI_YYY_IN", "HWA_GetInput", normalized: false)
                .Should().Be("HWA_GetInput(SI_YYY_IN)");
        }

        [Fact]
        public void BuildBitPackLine_Normalized_GeneratesTernaryWithBitAndAlign()
        {
            var line = CodeGenHelpers.BuildBitPackLine("SO_PWM_CH1", byteIdx: 0, bitIdx: 1,
                dataArray: "s_au8_outputData0", getter: "HWA_GetOutputStatus", alignWidth: 0, normalized: true);

            line.Should().Be("    s_au8_outputData0[0] |=  ((HWA_GetOutputStatus(SO_PWM_CH1)>0)?1:0) << 1;");
        }

        [Fact]
        public void GetGetterExpr_HBridgeMember_ExcludesHighZ()
        {
            // H 桥成员：>0 且 != HIGHZ 记为 1；LOW(0)=0、HIGHZ(255)=0、HIGH(1)=1
            var member = new EnumMemberModel
            {
                MemberName = "SO_HB_P",
                Category = MemberCategory.Output,
                IsHBridgeMember = true,
            };

            CodeGenHelpers.GetGetterExpr(member, "HWA_GetOutputStatus").Should()
                .Be("((HWA_GetOutputStatus(SO_HB_P)>0 && (HWA_GetOutputStatus(SO_HB_P)!=TLE9210X_HIGHZ))?1:0)");
        }

        [Fact]
        public void GetGetterExpr_NonHBridgeMember_KeepsNormalizedForm()
        {
            var member = new EnumMemberModel
            {
                MemberName = "SO_PWM_CH1",
                Category = MemberCategory.Output,
                IsPwm = true,
                OutputTypeKind = OutputTypeKind.SA521xxhhp_PWM_OUT,
            };

            CodeGenHelpers.GetGetterExpr(member, "HWA_GetOutputStatus")
                .Should().Be("((HWA_GetOutputStatus(SO_PWM_CH1)>0)?1:0)");
        }

        [Fact]
        public void ShouldNormalizeGetter_KnownNonPwmOutput_ReturnsTrue()
        {
            // 需求指定场景：非 PWM 但 outputType 为 L9305_POINT_OUT → 仍归一化为三元
            var member = new EnumMemberModel
            {
                MemberName = "SO_POINT_OUT",
                Category = MemberCategory.Output,
                IsPwm = false,
                OutputTypeKind = OutputTypeKind.L9305_POINT_OUT,
            };

            CodeGenHelpers.ShouldNormalizeGetter(member).Should().BeTrue();
        }

        [Fact]
        public void ShouldNormalizeGetter_KnownPwmOutput_ReturnsTrue()
        {
            var member = new EnumMemberModel
            {
                MemberName = "SO_ROOF_LIGHT_PWM_OUT",
                Category = MemberCategory.Output,
                IsPwm = true,
                OutputTypeKind = OutputTypeKind.SA521xxhhp_PWM_OUT,
            };

            CodeGenHelpers.ShouldNormalizeGetter(member).Should().BeTrue();
        }

        [Fact]
        public void ShouldNormalizeGetter_KnownDigitalOutput_ReturnsFalse()
        {
            // 数字/驱动开关量（含 NSD83xx / YTM32 等）：原始状态即 0/1 → 裸调用
            var member = new EnumMemberModel
            {
                MemberName = "SO_LAMP_OUT",
                Category = MemberCategory.Output,
                IsPwm = false,
                OutputTypeKind = OutputTypeKind.NSD83xx_OUT,
            };

            CodeGenHelpers.ShouldNormalizeGetter(member).Should().BeFalse();
        }

        [Fact]
        public void ShouldNormalizeGetter_UnknownNonPwmOutput_ReturnsFalse()
        {
            var member = new EnumMemberModel
            {
                MemberName = "SO_UNKNOWN_OUT",
                Category = MemberCategory.Output,
                IsPwm = false,
                OutputTypeKind = OutputTypeKind.Unknown,
            };

            CodeGenHelpers.ShouldNormalizeGetter(member).Should().BeFalse();
        }

        [Fact]
        public void ShouldNormalizeGetter_UnknownPwmLikeOutput_ReturnsTrue()
        {
            // 白名单外的 PWM 宏：保留 IsPwm 启发式兜底
            var member = new EnumMemberModel
            {
                MemberName = "SO_FUTURE_PWM_OUT",
                Category = MemberCategory.Output,
                IsPwm = true,
                OutputTypeKind = OutputTypeKind.Unknown,
            };

            CodeGenHelpers.ShouldNormalizeGetter(member).Should().BeTrue();
        }

        [Fact]
        public void ShouldNormalizeGetter_InputMember_ReturnsFalse()
        {
            var member = new EnumMemberModel
            {
                MemberName = "SI_BRAKE_IN",
                Category = MemberCategory.Input,
            };

            CodeGenHelpers.ShouldNormalizeGetter(member).Should().BeFalse();
        }
    }
}
