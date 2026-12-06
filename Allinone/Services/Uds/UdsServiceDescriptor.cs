using System;
using Allinone.Models.Uds;
using Allinone.Services.Uds.Common;

namespace Allinone.Services.Uds
{
    /// <summary>
    /// UDS 诊断服务模型。封装一种诊断服务（SID）的配置属性，
    /// 与 ViewModel 中 ComboBox 绑定对应。
    /// </summary>
    public class UdsServiceDescriptor : Prism.Mvvm.BindableBase
    {
        private byte _sid;
        public byte Sid { get => _sid; set => SetProperty(ref _sid, value); }

        private string _displayName = string.Empty;
        public string DisplayName { get => _displayName; set => SetProperty(ref _displayName, value); }

        private byte? _subFunctionId;
        public byte? SubFunctionId { get => _subFunctionId; set => SetProperty(ref _subFunctionId, value); }

        /// <summary>抑制正响应（功能寻址时自动设置）</summary>
        public bool SuppressPositiveResponse { get; set; }

        /// <summary>是否需要在 UI 中显示安全算法选择器（仅 0x27）</summary>
        public bool IsSecurityService => Sid == 0x27;

        /// <summary>是否需要 DID 选择器（0x22 / 0x2E / 0x2F / 0x31）</summary>
        public bool NeedsDataIdentifier => Sid is 0x22 or 0x2E or 0x2F or 0x31;

        /// <summary>是否需要数据输入区域（0x2E / 0x2F / 0x31 / 0x34-0x37 / 0x87）</summary>
        public bool NeedsDataPayload => Sid is 0x2E or 0x2F or 0x31 or 0x34 or 0x35 or 0x36 or 0x37 or 0x87;

        /// <summary>是否需要子功能选择器（0x14 使用 DTC 组下拉）</summary>
        public bool NeedsSubFunction => Sid switch
        {
            0x10 => true, // SessionType
            0x11 => true, // ResetType
            0x14 => true, // DtcGroupClearType
            0x19 => true, // DtcReportType
            0x28 => true, // CommunicationControlType
            0x31 => true, // RoutineControlType
            0x85 => true, // DtcControlType
            0x2F => true, // InputOutputControlType
            0x27 => true, // SecurityLevel
            0x87 => true, // LinkControlType
            _ => false
        };

        /// <summary>
        /// 判定当前服务在给定子功能下是否应自动应用 DID 预设的 DefaultValue。
        /// 将原先散落在 ViewModel 4 处的类型分支判断（DRY 违规）统一收敛到服务自描述。
        /// </summary>
        /// <param name="currentSubFunction">当前选中的子功能值（可为 null）</param>
        /// <returns>true = 应自动应用 DefaultValue；false = 不应用</returns>
        public bool ShouldApplyDefaultValue(byte? currentSubFunction) => Sid switch
        {
            // 0x2F I/O 控制：仅短期调整（ShortTermAdjustment=0x03）应用默认值
            0x2F => currentSubFunction == (byte)InputOutputControlType.ShortTermAdjustment,
            // 0x31 例程控制：仅启动例程（StartRoutine=0x01）应用默认值
            0x31 => currentSubFunction == (byte)RoutineControlType.StartRoutine,
            // 其余需要 DID 的服务（0x22 读/0x2E 写）始终自动应用默认值
            _ => NeedsDataIdentifier
        };

        public override string ToString() => DisplayName;
    }
}