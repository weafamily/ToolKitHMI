using ToolKitHMI.Models.Uds;

namespace ToolKitHMI.Services.Uds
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

        /// <summary>是否需要数据输入区域（0x2E / 0x2F / 0x31）</summary>
        public bool NeedsDataPayload => Sid is 0x2E or 0x2F or 0x31;

        /// <summary>是否需要内存地址输入（0x23）</summary>
        public bool NeedsMemoryAddress => Sid == 0x23;

        /// <summary>是否需要安全算法选择（0x27）</summary>
        public bool NeedsSecurityAccess => Sid == 0x27;

        /// <summary>是否需要子功能选择器</summary>
        public bool NeedsSubFunction => Sid switch
        {
            0x10 => true, // SessionType
            0x11 => true, // ResetType
            0x19 => true, // DtcReportType
            0x28 => true, // CommunicationControlType
            0x31 => true, // RoutineControlType
            0x85 => true, // DtcControlType
            0x2F => true, // InputOutputControlType
            0x27 => true, // SecurityLevel
            _ => false
        };

        public override string ToString() => DisplayName;
    }
}
