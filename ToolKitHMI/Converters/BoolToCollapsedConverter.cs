using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ToolKitHMI.Converters
{
    /// <summary>布尔值转折叠（true → Collapsed, false → Visible）</summary>
    public class BoolToCollapsedConverter : IValueConverter
    {
        public static readonly BoolToCollapsedConverter Instance = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is true ? Visibility.Collapsed : Visibility.Visible;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}