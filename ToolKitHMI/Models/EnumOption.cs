namespace ToolKitHMI.Models
{
    /// <summary>通用枚举选项模型，用于 ComboBox 绑定。
    /// 注意：Value 为 byte 类型，承载多种不同枚举（SessionType、EcuResetType、InputOutputControlType 等）的值。
    /// 多个枚举的值在此复用同一 byte 通道，调用方需根据当前 SID 上下文解释其语义。</summary>
    public class EnumOption
    {
        public byte Value { get; set; }
        public string Name { get; set; } = string.Empty;
        public string DisplayName => $"0x{Value:X2} - {Name}";
    }
}
