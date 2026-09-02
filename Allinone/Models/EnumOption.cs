namespace Allinone.Models
{
    /// <summary>通用枚举选项模型，用于 ComboBox 绑定。
    /// 注意：Value 为 byte 类型，承载多种不同枚举（SessionType、EcuResetType、InputOutputControlType 等）的值。
    /// 多个枚举的值在此复用同一 byte 通道，调用方需根据当前 SID 上下文解释其语义。
    /// 对于 0x14 DTC 组等 3 字节数值，使用 Payload 承载实际字节，DisplayName 可自定义格式。</summary>
    public class EnumOption
    {
        public byte Value { get; set; }
        public string Name { get; set; } = string.Empty;

        /// <summary>显示文本。未设置时自动按 0x{Value:X2} - {Name} 格式生成。</summary>
        public string DisplayName
        {
            get => string.IsNullOrWhiteSpace(_displayName)
                ? $"0x{Value:X2} - {Name}"
                : _displayName;
            set => _displayName = value;
        }
        private string _displayName = string.Empty;

        /// <summary>可选的载荷字节。用于 0x14 DTC 组等场景，选中时自动填充到 DataPayload。</summary>
        public byte[]? Payload { get; set; }
    }
}
