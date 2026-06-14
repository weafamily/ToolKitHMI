using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace ToolKitHMI.Converters
{
    /// <summary>布尔值转 Bus 按钮文字颜色（true → 红色, false → 绿色）</summary>
    public class BoolToBusForegroundConverter : IValueConverter
    {
        public static readonly BoolToBusForegroundConverter Instance = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is true
                ? new SolidColorBrush(Color.FromRgb(0xF1, 0x13, 0x36))
                : new SolidColorBrush(Color.FromRgb(0x1C, 0xAF, 0x50));

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
