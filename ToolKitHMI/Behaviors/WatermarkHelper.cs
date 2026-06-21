using System.Windows;
using System.Windows.Controls;

namespace ToolKitHMI
{
    /// <summary>
    /// 为 TextBox 提供 Watermark 水印提示附加属性
    /// </summary>
    public static class WatermarkHelper
    {
        public static readonly DependencyProperty WatermarkProperty =
            DependencyProperty.RegisterAttached(
                "Watermark",
                typeof(string),
                typeof(WatermarkHelper),
                new PropertyMetadata(string.Empty));

        public static string GetWatermark(TextBox textBox) =>
            (string)textBox.GetValue(WatermarkProperty);

        public static void SetWatermark(TextBox textBox, string value) =>
            textBox.SetValue(WatermarkProperty, value);
    }
}