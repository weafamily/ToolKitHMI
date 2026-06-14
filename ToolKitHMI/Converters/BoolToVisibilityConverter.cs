using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ToolKitHMI.Converters
{
    /// <summary>布尔值转可见性（true → Visible, false → Collapsed）</summary>
    public class BoolToVisibilityConverter : IValueConverter
    {
        public static readonly BoolToVisibilityConverter Instance = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is true ? Visibility.Visible : Visibility.Collapsed;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}