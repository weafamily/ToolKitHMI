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
        /// 归一化白名单只有两类：PWM 类通道（占空比原始值会超出单个 bit，必须压成 0/1）
        /// 与 <see cref="OutputTypeKind.L9305_POINT_OUT"/>；其余已知类型是数字/驱动开关量，
        /// 原始状态本身即 0/1，保持裸调用。
        /// 逐枚举显式分派以便后续对单个类型差异化调整，勿简化为常量返回。
        /// </summary>
        /// <param name="kind">由 <see cref="Classify"/> 得到的类型</param>
        /// <param name="isPwmLike">该成员是否被 PWM 启发式判定为 PWM（EnumMemberModel.IsPwm：
        /// outputType 或 grpName 含 "PWM"）</param>
        /// <returns>true = 生成三元归一化 getter；false = 生成裸调用 getter</returns>
        public static bool UsesNormalizedGetter(OutputTypeKind kind, bool isPwmLike) => kind switch
        {
            // PWM 类通道：七个 PWM 宏恒为归一化
            OutputTypeKind.PWM_OUT => true,
            OutputTypeKind.SA521xxhhp_PWM_OUT => true,
            OutputTypeKind.YTM32_PWM_OUT => true,
            OutputTypeKind.TMM8512_PWM_OUT => true,
            OutputTypeKind.NSD83xx_PWM_OUT => true,
            OutputTypeKind.DRV780X_PWM_OUT => true,
            OutputTypeKind.SILM9210x_PWM_OUT => true,
            OutputTypeKind.SA5290x_INTPWM_OUT => true,
            // 非 PWM 但按要求归一化：L9305 点输出的状态同样以三元形态读取
            OutputTypeKind.L9305_POINT_OUT => true,

            // 其余已知类型：数字/驱动开关量 → 裸调用；
            // 保留 isPwmLike 兜底——新格式用 grpName 标记 PWM 通道
            // （如 outputType=DIA5810x_OUT + grpName=DIA5810x_PWM1，此时宏不在白名单），
            // 这类成员仍须归一化，避免把占空比原始值写进单个 bit
            OutputTypeKind.TMM8512_OUT => isPwmLike,
            OutputTypeKind.YTM32_DIGITAL_OUT => isPwmLike,
            OutputTypeKind.DRV780X_OUT => isPwmLike,
            OutputTypeKind.MCU_OUT => isPwmLike,
            OutputTypeKind.LSD_OUT => isPwmLike,
            OutputTypeKind.NSD83xx_OUT => isPwmLike,
            OutputTypeKind.SA521xxhhp_OUT => isPwmLike,
            OutputTypeKind.SILM9210x_OUT => isPwmLike,
            OutputTypeKind.L9305_MODE_OUT => isPwmLike,
            OutputTypeKind.LSD75008_OUT => isPwmLike,
            OutputTypeKind.SA5290x_OUT => isPwmLike,
            OutputTypeKind.TMM872x_OUT => isPwmLike,
            OutputTypeKind.HSD_OUT => isPwmLike,

            // 未识别类型：同上按 PWM 启发式兜底
            OutputTypeKind.Unknown => isPwmLike,
            _ => false,
        };
    }
}