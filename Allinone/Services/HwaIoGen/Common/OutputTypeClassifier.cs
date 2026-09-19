using System;
using Allinone.Models.Hwa;

namespace Allinone.Services.HwaIoGen
{
    /// <summary>
    /// u8_outputType 宏字面量 → <see cref="OutputTypeKind"/> 的映射，
    /// 以及 OutputMonitor getter 形态的归一化分派。
    /// 映射集中在此，避免字符串比较散落到各生成器。
    /// </summary>
    public static class OutputTypeClassifier
    {
        /// <summary>
        /// 解析 u8_outputType 宏字面量。
        /// <see cref="OutputTypeKind"/> 成员名与 C 宏同名，故直接按名匹配（大小写敏感，与 C 宏一致）；
        /// 用 <see cref="Enum.IsDefined(Type, object)"/> 判定，天然排除 null / 空 / 未识别，
        /// 以及 <see cref="Enum.Parse(Type, string)"/> 能解析但语义上并非宏的数字字符串（如 "5"）。
        /// </summary>
        /// <param name="outputType">DoutConfigModel.OutputType 原始宏字符串</param>
        /// <returns>对应的已知类型；未识别为 <see cref="OutputTypeKind.Unknown"/></returns>
        public static OutputTypeKind Classify(string? outputType)
        {
            if (string.IsNullOrEmpty(outputType)
                || !Enum.IsDefined(typeof(OutputTypeKind), outputType))
            {
                return OutputTypeKind.Unknown;
            }

            return Enum.Parse<OutputTypeKind>(outputType);
        }

        /// <summary>
        /// OutputMonitor 的 getter 是否需要归一化为 <c>((getter(M)&gt;0)?1:0)</c>。
        /// 逐枚举显式分派：当前 11 个已知类型均为归一化（含非 PWM 类型），
        /// 保留逐分支写法以便后续对单个类型差异化调整，勿简化为常量返回。
        /// </summary>
        /// <param name="kind">由 <see cref="Classify"/> 得到的类型</param>
        /// <param name="isPwmLike">该成员是否被历史 PWM 启发式判定为 PWM（EnumMemberModel.IsPwm）</param>
        /// <returns>true = 生成三元归一化 getter；false = 生成裸调用 getter</returns>
        public static bool UsesNormalizedGetter(OutputTypeKind kind, bool isPwmLike) => kind switch
        {
            OutputTypeKind.TMM8512_OUT => true,
            OutputTypeKind.YTM32_DIGITAL_OUT => true,
            OutputTypeKind.DRV780X_OUT => true,
            OutputTypeKind.PWM_OUT => true,
            OutputTypeKind.MCU_OUT => true,
            OutputTypeKind.NSD83xx_OUT => true,
            OutputTypeKind.SA521xxhhp_OUT => true,
            OutputTypeKind.SILM9210x_OUT => true,
            OutputTypeKind.L9305_MODE_OUT => true,
            OutputTypeKind.SA521xxhhp_PWM_OUT => true,
            OutputTypeKind.L9305_POINT_OUT => true,
            // 未识别类型：回落裸调用；仅保留历史 PWM 启发式兜底，
            // 避免白名单外的新 PWM 宏被判为裸调用而把占空比原始值写进单个 bit
            OutputTypeKind.Unknown => isPwmLike,
            _ => false,
        };
    }
}