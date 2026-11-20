using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace Allinone.Converters
{
    /// <summary>
    /// Bus 按钮文字/图标颜色：按「总线状态 + 是否悬停」组合取值
    /// （true → 红色系, false → 绿色系；悬停时加深一档，作为按钮的悬停反馈）。
    /// 输入顺序：IsBusOn、IsMouseOver。
    /// </summary>
    public class BoolToBusForegroundConverter : IMultiValueConverter
    {
        public static readonly BoolToBusForegroundConverter Instance = new();

        private static readonly Brush BusOnBrush = CreateBrush(0xF1, 0x13, 0x36);
        private static readonly Brush BusOnHoverBrush = CreateBrush(0xC2, 0x0E, 0x26);
        private static readonly Brush BusOffBrush = CreateBrush(0x1C, 0xAF, 0x50);
        private static readonly Brush BusOffHoverBrush = CreateBrush(0x12, 0x85, 0x3C);

        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            bool isBusOn = values.Length > 0 && values[0] is true;
            bool isMouseOver = values.Length > 1 && values[1] is true;

            if (isBusOn)
                return isMouseOver ? BusOnHoverBrush : BusOnBrush;
            return isMouseOver ? BusOffHoverBrush : BusOffBrush;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
            => throw new NotSupportedException();

        private static Brush CreateBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}
