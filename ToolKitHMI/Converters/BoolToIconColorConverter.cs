using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace ToolKitHMI.Converters
{
    /// <summary>选中状态转图标颜色（选中 → 深色, 未选中 → 灰色）</summary>
    public class BoolToIconColorConverter : IValueConverter
    {
        public static readonly BoolToIconColorConverter Instance = new();

        private static readonly SolidColorBrush SelectedBrush = new(Color.FromRgb(0x1A, 0x1C, 0x2E));
        private static readonly SolidColorBrush NormalBrush = new(Color.FromRgb(0x7A, 0x7D, 0x8C));

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is true ? SelectedBrush : NormalBrush;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}