using FluentAssertions;
using Allinone.Models.Hwa;
using Allinone.Services.HwaIoGen;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// OutputTypeClassifier 测试。
    /// 验证：u8_outputType 宏 → 枚举的精确映射（含未识别回落）、
    /// 以及 OutputMonitor getter 归一化分派（已知类型归一化 / Unknown 依赖 PWM 启发式兜底）。
    /// </summary>
    public class OutputTypeClassifierTests
    {
        // ──────────── Classify：11 个已知宏 → 对应枚举 ────────────

        [Theory]
        [InlineData("TMM8512_OUT", OutputTypeKind.TMM8512_OUT)]
        [InlineData("YTM32_DIGITAL_OUT", OutputTypeKind.YTM32_DIGITAL_OUT)]
        [InlineData("DRV780X_OUT", OutputTypeKind.DRV780X_OUT)]
        [InlineData("PWM_OUT", OutputTypeKind.PWM_OUT)]
        [InlineData("MCU_OUT", OutputTypeKind.MCU_OUT)]
        [InlineData("NSD83xx_OUT", OutputTypeKind.NSD83xx_OUT)]
        [InlineData("SA521xxhhp_OUT", OutputTypeKind.SA521xxhhp_OUT)]
        [InlineData("SILM9210x_OUT", OutputTypeKind.SILM9210x_OUT)]
        [InlineData("L9305_MODE_OUT", OutputTypeKind.L9305_MODE_OUT)]
        [InlineData("SA521xxhhp_PWM_OUT", OutputTypeKind.SA521xxhhp_PWM_OUT)]
        [InlineData("L9305_POINT_OUT", OutputTypeKind.L9305_POINT_OUT)]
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

        [Theory]
        [InlineData(OutputTypeKind.TMM8512_OUT)]
        [InlineData(OutputTypeKind.YTM32_DIGITAL_OUT)]
        [InlineData(OutputTypeKind.DRV780X_OUT)]
        [InlineData(OutputTypeKind.PWM_OUT)]
        [InlineData(OutputTypeKind.MCU_OUT)]
        [InlineData(OutputTypeKind.NSD83xx_OUT)]
        [InlineData(OutputTypeKind.SA521xxhhp_OUT)]
        [InlineData(OutputTypeKind.SILM9210x_OUT)]
        [InlineData(OutputTypeKind.L9305_MODE_OUT)]
        [InlineData(OutputTypeKind.SA521xxhhp_PWM_OUT)]
        [InlineData(OutputTypeKind.L9305_POINT_OUT)]
        public void UsesNormalizedGetter_KnownKind_AlwaysTrue_RegardlessOfPwmFlag(OutputTypeKind kind)
        {
            OutputTypeClassifier.UsesNormalizedGetter(kind, isPwmLike: false).Should().BeTrue();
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