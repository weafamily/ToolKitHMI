using System;
using System.Globalization;
using System.Windows.Data;

namespace ToolKitHMI.Converters
{
    /// <summary>展开状态转侧边栏宽度（true → 220, false → 56）</summary>
    public class ExpandToWidthConverter : IValueConverter
    {
        public static readonly ExpandToWidthConverter Instance = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is true ? 220.0 : 56.0;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}