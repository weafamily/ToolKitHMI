using Prism.Mvvm;

namespace Allinone.Models.Hwa
{
    /// <summary>C 头文件中解析出的枚举成员模型</summary>
    public class EnumMemberModel : BindableBase
    {
        private bool _isSelected = true;
        private string _codePreview = string.Empty;

        /// <summary>所属枚举类型名称</summary>
        public string EnumTypeName { get; set; } = string.Empty;

        /// <summary>枚举成员名（C 标识符）</summary>
        public string MemberName { get; set; } = string.Empty;

        /// <summary>枚举成员的显式值（若有）</summary>
        public string? ExplicitValue { get; set; }

        /// <summary>
        /// 成员分类：Input / Output / AdcMcu / AdcMux。null 表示未分类（不参与代码生成）。
        /// 决定该成员的代码生成模式（HWA_GetInput / HWA_GetOutputStatus / hwa_setoutput）。
        /// GlobalIndex 在同一 Category 内独立计数，保证位打包各自独立。
        /// </summary>
        public MemberCategory? Category { get; set; } = null;

        /// <summary>在该 Category 内的索引（用于位打包 byteIdx/bitIdx）</summary>
        public int GlobalIndex { get; set; }

        /// <summary>
        /// 仅 Output 类别：是否为 PWM 类型输出（由 .c 文件中 c_s_DOUT_CONFIG 的 u8_outputType 字段判定）。
        /// 消费方：HWA_vTestOutput 的解包分支、HwaRxCalloutGenerator 与全局缓冲大小估算；
        /// OutputMonitor 的 getter 形态改由 <see cref="OutputTypeKind"/> 决定（见 OutputTypeClassifier）。
        /// </summary>
        public bool IsPwm { get; set; }

        /// <summary>
        /// 仅 Output 类别：DOUT 配置 u8_outputType 对应的已知类型（未识别或该成员无配置项时为 Unknown）。
        /// 决定 OutputMonitor 中该成员的 getter 形态——PWM 类（PWM_OUT / SA521xxhhp_PWM_OUT）与
        /// L9305_POINT_OUT 归一化为 ((HWA_GetOutputStatus(MEMBER)>0)?1:0)，
        /// 其余已知类型与 Unknown 回落裸调用 HWA_GetOutputStatus(MEMBER)。
        /// 例外：<see cref="IsHBridgeMember"/> 为 true 时改用 &gt;0 且非 HIGHZ 判定（LOW/HIGHZ → 0）。
        /// 不影响 HWA_vTestOutput / 缓冲估算（那两处仍用 <see cref="IsPwm"/>）。
        /// </summary>
        public OutputTypeKind OutputTypeKind { get; set; }

        /// <summary>
        /// 仅 Output 类别：该成员是否属于 H 桥组（由 <see cref="OutputLayoutPlanner"/> 规划结果标记）。
        /// H 桥成员的通道状态为 TLE9210X_LOW / HIGH / CTRLZ / HIGHZ 枚举码，OutputMonitor 按
        /// <c>&gt;0 &amp;&amp; !=HIGHZ</c> 记为 1（LOW=0、HIGHZ=255 → 0），避免 HIGHZ 被 <c>&gt;0</c> 误判为有输出。
        /// </summary>
        public bool IsHBridgeMember { get; set; }

        /// <summary>UI 显示用序号（从 1 开始，与 GlobalIndex 0-based 对应）</summary>
        public int DisplayIndex => GlobalIndex + 1;

        /// <summary>是否选中（勾选后才生成对应代码行）</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        /// <summary>
        /// 生成的代码行预览。由 ViewModel 根据 FuncName/ArrayName 推送，
        /// Model 自身不持有生成策略，保证 MVVM 中 ViewModel 主导业务逻辑。
        /// </summary>
        public string CodePreview
        {
            get => _codePreview;
            set => SetProperty(ref _codePreview, value);
        }
    }
}
