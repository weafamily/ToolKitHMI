using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace ToolKitHMI.Converters
{
    /// <summary>布尔值转背景色（true → 绿色, false → 灰色）</summary>
    public class BoolToBackgroundConverter : IValueConverter
    {
        public static readonly BoolToBackgroundConverter Instance = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is true ? new SolidColorBrush(Color.FromRgb(0, 168, 107)) : new SolidColorBrush(Color.FromRgb(224, 224, 224));

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
