namespace Allinone.Models.Hwa
{
    /// <summary>
    /// DOUT 配置 u8_outputType 字段的已知取值枚举。
    /// 成员名与 C 源文件中的 u8_outputType 宏字面量完全同名
    /// （来源：.c 的 c_s_DOUT_CONFIG / .h 的 OUTPUTS_DEFINE(...) 第 2 个参数），
    /// 便于宏与枚举逐一对照。
    /// 用途：决定 OutputMonitor 中该成员的 getter 形态——PWM 类（8 个 <c>*_PWM_OUT</c> 宏：
    /// <see cref="PWM_OUT"/>、<see cref="SA521xxhhp_PWM_OUT"/>、<see cref="YTM32_PWM_OUT"/>、
    /// <see cref="TMM8512_PWM_OUT"/>、<see cref="NSD83xx_PWM_OUT"/>、<see cref="DRV780X_PWM_OUT"/>、
    /// <see cref="SILM9210x_PWM_OUT"/>、<see cref="SA5290x_INTPWM_OUT"/>）与 <see cref="L9305_POINT_OUT"/> 归一化为三元
    /// <c>((HWA_GetOutputStatus(M)&gt;0)?1:0)</c>，其余已知类型（数字/驱动开关量，含
    /// <see cref="LSD_OUT"/>、<see cref="LSD75008_OUT"/>）与 <see cref="Unknown"/> 默认裸调用
    /// <c>HWA_GetOutputStatus(M)</c>，但保留 <see cref="EnumMemberModel.IsPwm"/> 启发式兜底
    /// （分派见 OutputTypeClassifier）。例外：属于 H 桥组的成员改用
    /// <see cref="EnumMemberModel.IsHBridgeMember"/> 的 <c>&gt;0 &amp;&amp; !=HIGHZ</c> 判定（LOW、HIGHZ → 0）。
    /// 不影响 HWA_vTestOutput / 缓冲估算（那两处仍用 <see cref="EnumMemberModel.IsPwm"/>）。
    /// </summary>
    public enum OutputTypeKind
    {
        /// <summary>未识别（或该成员没有 DOUT 配置项）— 无对应 C 宏</summary>
        Unknown = 0,

        /// <summary>TMM8512 驱动输出</summary>
        TMM8512_OUT,

        /// <summary>TMM8512 PWM 输出</summary>
        TMM8512_PWM_OUT,

        /// <summary>YTM32 数字输出</summary>
        YTM32_DIGITAL_OUT,

        /// <summary>DRV780X 驱动输出</summary>
        DRV780X_OUT,

        /// <summary>DRV780X PWM 输出（H 桥半桥驱动，参与 H 桥分组）</summary>
        DRV780X_PWM_OUT,

        /// <summary>PWM 通道输出</summary>
        PWM_OUT,

        /// <summary>MCU 端口输出</summary>
        MCU_OUT,

        /// <summary>低边驱动输出</summary>
        LSD_OUT,

        /// <summary>NSD83xx 驱动输出</summary>
        NSD83xx_OUT,

        /// <summary>NSD83xx PWM 输出</summary>
        NSD83xx_PWM_OUT,

        /// <summary>SA521xxhhp 驱动输出</summary>
        SA521xxhhp_OUT,

        /// <summary>SILM9210x 驱动输出</summary>
        SILM9210x_OUT,

        /// <summary>SILM9210x PWM 输出（H 桥半桥驱动，参与 H 桥分组）</summary>
        SILM9210x_PWM_OUT,

        /// <summary>L9305 模式输出</summary>
        L9305_MODE_OUT,

        /// <summary>SA521xxhhp PWM 输出</summary>
        SA521xxhhp_PWM_OUT,

        /// <summary>L9305 点输出</summary>
        L9305_POINT_OUT,

        /// <summary>LSD75008 低边驱动输出</summary>
        LSD75008_OUT,

        /// <summary>SA5290x 驱动输出</summary>
        SA5290x_OUT,

        /// <summary>SA5290x 内置 PWM 输出（H 桥半桥驱动，参与 H 桥分组）</summary>
        SA5290x_INTPWM_OUT,

        /// <summary>TMM872x 驱动输出</summary>
        TMM872x_OUT,

        /// <summary>HSD 高边驱动输出</summary>
        HSD_OUT,

        /// <summary>YTM32 PWM 输出</summary>
        YTM32_PWM_OUT,
    }
}