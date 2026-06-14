using System;
using System.Globalization;
using System.Windows.Data;

namespace ToolKitHMI.Converters
{
    /// <summary>布尔值转 Bus 按钮文字（true → "Bus Off", false → "Bus On"）</summary>
    public class BoolToBusTextConverter : IValueConverter
    {
        public static readonly BoolToBusTextConverter Instance = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is true ? "Bus Off" : "Bus On";

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
