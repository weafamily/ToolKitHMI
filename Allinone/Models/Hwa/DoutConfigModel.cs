namespace Allinone.Models.Hwa
{
    /// <summary>
    /// 对应 C 头文件中的 DOUT_CONFIG_STRUCT 结构体。
    /// 从 .c 文件中 c_s_DOUT_CONFIG 数组解析，保存全部 6 个字段。
    /// </summary>
    public class DoutConfigModel
    {
        /// <summary>u8_outputIndex — 对应 OUTPUTS_ENUM 枚举成员名（如 SO_LR_WIN_UP_OUT）</summary>
        public string OutputIndex { get; set; } = string.Empty;

        /// <summary>
        /// u8_outputType — 输出类型宏（如 PWM_OUT / HSD_OUT / MCU_OUT / SA521xxhhp_PWM_OUT 等）。
        /// 用于判定是否为 PWM 类型（含 "PWM" → IsPwm = true）。
        /// </summary>
        public string OutputType { get; set; } = string.Empty;

        /// <summary>
        /// u8_grpName — 分组名 / 芯片选择器（如 SA52106HHP_PWM1 / TMM872x_SEL_1 / 0）。
        /// 原始 C 注释：only for 74HC595 output，实际各类驱动芯片均使用。
        /// </summary>
        public string GrpName { get; set; } = "0";

        /// <summary>
        /// u8_portName — 端口名 / 芯片实例选择器（如 SA52106HHP_SEL_1 / TMM872x_SEL_2 / HSD_Nxp_SEL_1）。
        /// MCU 输出时为 PORT_xxx 宏或 0。
        /// </summary>
        public string PortName { get; set; } = "0";

        /// <summary>
        /// u8_pinIndex — 引脚索引 / 通道号（如 SA52106HHP_HB1 / TMM872x_CHANNEL1 / PwmConf_PwmChannel_xxx）。
        /// 注释：lsd will use as lsdIdx。对于 TLE9210x 等驱动芯片，最大通道号为 8。
        /// 同 grpName 内两个成员若通道号构成相邻奇偶对（如 1 与 2），则视为一个 H 桥组。
        /// </summary>
        public string PinIndex { get; set; } = string.Empty;

        /// <summary>
        /// u8_activeLevel — 有效电平（H=0x01 / L=0x00）。
        /// </summary>
        public string ActiveLevel { get; set; } = "H";

        // ── 便捷属性 ──

        /// <summary>
        /// 是否为 PWM 类型输出。判定条件：
        ///   1. outputType 包含 "PWM"（传统格式，如 PWM_OUT / SA521xxhhp_PWM_OUT）
        ///   2. grpName 包含 "PWM"（新格式，如 DIA5810x_PWM_OUT，此时 outputType=DIA5810x_OUT）
        /// </summary>
        public bool IsPwmType => (!string.IsNullOrEmpty(OutputType) && OutputType.Contains("PWM", System.StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrEmpty(GrpName) && GrpName.Contains("PWM", System.StringComparison.OrdinalIgnoreCase));

        /// <summary>grpName 是否包含 "PWM"（不区分大小写）</summary>
        public bool IsPwmGroup => !string.IsNullOrEmpty(GrpName)
            && GrpName.Contains("PWM", System.StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// pinIndex 的通道号：取字符串尾部连续数字（如 SA52106HHP_HB1 → 1、TMM8512_HB12 → 12）。
        /// 无法提取数字时返回 null——该成员不参与 H 桥配对，回落为普通 PWM 通道。
        /// H 桥组要求同组内存在通道号相邻的奇偶对（1,2）(3,4)(5,6)(7,8)。
        /// </summary>
        public int? PinIndexNumber
        {
            get
            {
                if (string.IsNullOrEmpty(PinIndex))
                    return null;

                int end = PinIndex.Length - 1;
                while (end >= 0 && char.IsDigit(PinIndex[end]))
                    end--;

                int start = end + 1;
                if (start == PinIndex.Length)
                    return null;

                return int.TryParse(PinIndex.Substring(start), out int value) ? value : null;
            }
        }
    }
}
