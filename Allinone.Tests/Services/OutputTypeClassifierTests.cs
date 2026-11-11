using FluentAssertions;
using Allinone.Models.Hwa;
using Allinone.Services.HwaIoGen;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// OutputTypeClassifier 测试。
    /// 验证：u8_outputType 宏 → 枚举的精确映射（含未识别回落）、
    /// 以及 OutputMonitor getter 归一化分派（PWM 类 + L9305_POINT_OUT 归一化，
    /// 其余已知类型与 Unknown 按 PWM 启发式兜底）。
    /// </summary>
    public class OutputTypeClassifierTests
    {
        // ──────────── Classify：22 个已知宏 → 对应枚举 ────────────

        [Theory]
        [InlineData("TMM8512_OUT", OutputTypeKind.TMM8512_OUT)]
        [InlineData("TMM8512_PWM_OUT", OutputTypeKind.TMM8512_PWM_OUT)]
        [InlineData("YTM32_DIGITAL_OUT", OutputTypeKind.YTM32_DIGITAL_OUT)]
        [InlineData("DRV780X_OUT", OutputTypeKind.DRV780X_OUT)]
        [InlineData("DRV780X_PWM_OUT", OutputTypeKind.DRV780X_PWM_OUT)]
        [InlineData("PWM_OUT", OutputTypeKind.PWM_OUT)]
        [InlineData("MCU_OUT", OutputTypeKind.MCU_OUT)]
        [InlineData("LSD_OUT", OutputTypeKind.LSD_OUT)]
        [InlineData("NSD83xx_OUT", OutputTypeKind.NSD83xx_OUT)]
        [InlineData("NSD83xx_PWM_OUT", OutputTypeKind.NSD83xx_PWM_OUT)]
        [InlineData("SA521xxhhp_OUT", OutputTypeKind.SA521xxhhp_OUT)]
        [InlineData("SILM9210x_OUT", OutputTypeKind.SILM9210x_OUT)]
        [InlineData("SILM9210x_PWM_OUT", OutputTypeKind.SILM9210x_PWM_OUT)]
        [InlineData("L9305_MODE_OUT", OutputTypeKind.L9305_MODE_OUT)]
        [InlineData("SA521xxhhp_PWM_OUT", OutputTypeKind.SA521xxhhp_PWM_OUT)]
        [InlineData("L9305_POINT_OUT", OutputTypeKind.L9305_POINT_OUT)]
        [InlineData("LSD75008_OUT", OutputTypeKind.LSD75008_OUT)]
        [InlineData("SA5290x_OUT", OutputTypeKind.SA5290x_OUT)]
        [InlineData("SA5290x_INTPWM_OUT", OutputTypeKind.SA5290x_INTPWM_OUT)]
        [InlineData("TMM872x_OUT", OutputTypeKind.TMM872x_OUT)]
        [InlineData("HSD_OUT", OutputTypeKind.HSD_OUT)]
        [InlineData("YTM32_PWM_OUT", OutputTypeKind.YTM32_PWM_OUT)]
        public void Classify_KnownMacro_ReturnsExpectedKind(string macro, OutputTypeKind expected)
        {
            OutputTypeClassifier.Classify(macro).Should().Be(expected);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("UNKNOWN_OUT")]
        [InlineData("tmm8512_out")]      // 大小写不符（C 宏大小写敏感）→ 不识别
        [InlineData("L9305_POINT_OUT ")] // 带尾随空格 → 不识别
        [InlineData("11")]               // 数字字符串：Enum.Parse 可解析，但并非宏 → 不识别
        public void Classify_UnknownOrEmpty_ReturnsUnknown(string? macro)
        {
            OutputTypeClassifier.Classify(macro).Should().Be(OutputTypeKind.Unknown);
        }

        // ──────────── UsesNormalizedGetter：按枚举分派 ────────────

        // 归一化白名单：PWM 类 + L9305_POINT_OUT —— 与 isPwmLike 无关，恒为三元
        [Theory]
        [InlineData(OutputTypeKind.PWM_OUT)]
        [InlineData(OutputTypeKind.SA521xxhhp_PWM_OUT)]
        [InlineData(OutputTypeKind.YTM32_PWM_OUT)]
        [InlineData(OutputTypeKind.TMM8512_PWM_OUT)]
        [InlineData(OutputTypeKind.NSD83xx_PWM_OUT)]
        [InlineData(OutputTypeKind.DRV780X_PWM_OUT)]
        [InlineData(OutputTypeKind.SILM9210x_PWM_OUT)]
        [InlineData(OutputTypeKind.SA5290x_INTPWM_OUT)]
        [InlineData(OutputTypeKind.L9305_POINT_OUT)]
        public void UsesNormalizedGetter_NormalizedKind_AlwaysTrue_RegardlessOfPwmFlag(OutputTypeKind kind)
        {
            OutputTypeClassifier.UsesNormalizedGetter(kind, isPwmLike: false).Should().BeTrue();
            OutputTypeClassifier.UsesNormalizedGetter(kind, isPwmLike: true).Should().BeTrue();
        }

        // 其余已知类型（数字/驱动开关量）：非 PWM → 裸调用
        [Theory]
        [InlineData(OutputTypeKind.TMM8512_OUT)]
        [InlineData(OutputTypeKind.YTM32_DIGITAL_OUT)]
        [InlineData(OutputTypeKind.DRV780X_OUT)]
        [InlineData(OutputTypeKind.MCU_OUT)]
        [InlineData(OutputTypeKind.LSD_OUT)]
        [InlineData(OutputTypeKind.NSD83xx_OUT)]
        [InlineData(OutputTypeKind.SA521xxhhp_OUT)]
        [InlineData(OutputTypeKind.SILM9210x_OUT)]
        [InlineData(OutputTypeKind.L9305_MODE_OUT)]
        [InlineData(OutputTypeKind.LSD75008_OUT)]
        [InlineData(OutputTypeKind.SA5290x_OUT)]
        [InlineData(OutputTypeKind.TMM872x_OUT)]
        [InlineData(OutputTypeKind.HSD_OUT)]
        public void UsesNormalizedGetter_OtherKnownKind_WithoutPwmFlag_ReturnsFalse(OutputTypeKind kind)
        {
            OutputTypeClassifier.UsesNormalizedGetter(kind, isPwmLike: false).Should().BeFalse();
        }

        // 同上类型但被 PWM 启发式命中（grpName 含 PWM 的新格式）→ 仍须归一化，
        // 否则占空比原始值会被写进单个 bit
        [Theory]
        [InlineData(OutputTypeKind.TMM8512_OUT)]
        [InlineData(OutputTypeKind.YTM32_DIGITAL_OUT)]
        [InlineData(OutputTypeKind.DRV780X_OUT)]
        [InlineData(OutputTypeKind.MCU_OUT)]
        [InlineData(OutputTypeKind.LSD_OUT)]
        [InlineData(OutputTypeKind.NSD83xx_OUT)]
        [InlineData(OutputTypeKind.SA521xxhhp_OUT)]
        [InlineData(OutputTypeKind.SILM9210x_OUT)]
        [InlineData(OutputTypeKind.L9305_MODE_OUT)]
        [InlineData(OutputTypeKind.LSD75008_OUT)]
        [InlineData(OutputTypeKind.SA5290x_OUT)]
        [InlineData(OutputTypeKind.TMM872x_OUT)]
        [InlineData(OutputTypeKind.HSD_OUT)]
        public void UsesNormalizedGetter_OtherKnownKind_WithPwmFlag_ReturnsTrue(OutputTypeKind kind)
        {
            OutputTypeClassifier.UsesNormalizedGetter(kind, isPwmLike: true).Should().BeTrue();
        }

        [Fact]
        public void UsesNormalizedGetter_UnknownKind_FallsBackToBareGetter()
        {
            OutputTypeClassifier.UsesNormalizedGetter(OutputTypeKind.Unknown, isPwmLike: false).Should().BeFalse();
        }

        [Fact]
        public void UsesNormalizedGetter_UnknownKindButPwmLike_KeepsNormalized()
        {
            // 白名单外的新 PWM 宏：保留历史启发式兜底，避免把占空比原始值写进单个 bit
            OutputTypeClassifier.UsesNormalizedGetter(OutputTypeKind.Unknown, isPwmLike: true).Should().BeTrue();
        }
    }
}