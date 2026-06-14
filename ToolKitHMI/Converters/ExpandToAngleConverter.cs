using System;
using System.Globalization;
using System.Windows.Data;

namespace ToolKitHMI.Converters
{
    /// <summary>展开状态转箭头旋转角度（true → 0°, false → -90°）</summary>
    public class ExpandToAngleConverter : IValueConverter
    {
        public static readonly ExpandToAngleConverter Instance = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is true ? 0.0 : -90.0;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}