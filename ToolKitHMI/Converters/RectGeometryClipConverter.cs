using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace ToolKitHMI.Converters
{
    /// <summary>
    /// 将元素尺寸（ActualWidth / ActualHeight）转换为圆角矩形裁剪几何，
    /// 使 Border 的子内容能随宿主 Border 的 CornerRadius 一起被裁剪成圆角。
    /// WPF 的 Border 默认只裁剪自身 Background/BorderBrush，不会裁剪子元素，
    /// 因此需要用本转换器把 Clip 几何绑定到 ActualWidth/ActualHeight。
    /// 圆角半径由 ConverterParameter 指定（默认 6）。
    /// </summary>
    public class RectGeometryClipConverter : IMultiValueConverter
    {
        public static readonly RectGeometryClipConverter Instance = new();

        [return: MaybeNull]
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values is not { Length: >= 2 }
                || !TryGetDouble(values[0], out double width)
                || !TryGetDouble(values[1], out double height)
                || width <= 0
                || height <= 0)
            {
                return null;
            }

            double radius = 6.0;
            if (parameter is not null && TryGetDouble(parameter, out double paramRadius))
            {
                radius = paramRadius;
            }

            return new RectangleGeometry(new Rect(0, 0, width, height), radius, radius);
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
            => throw new NotSupportedException();

        private static bool TryGetDouble(object value, out double result)
        {
            result = 0;
            if (value is double d)
            {
                result = d;
                return true;
            }

            if (value is int i)
            {
                result = i;
                return true;
            }

            return value is not null && double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out result);
        }
    }
}
