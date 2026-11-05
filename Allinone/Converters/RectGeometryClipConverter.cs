using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Allinone.Converters
{
    /// <summary>
    /// 将元素尺寸（ActualWidth / ActualHeight）转换为圆角矩形裁剪几何，
    /// 使 Border 的子内容能随宿主 Border 的 CornerRadius 一起被裁剪成圆角。
    /// WPF 的 Border 默认只裁剪自身 Background/BorderBrush，不会裁剪子元素，
    /// 因此需要用本转换器把 Clip 几何绑定到 ActualWidth/ActualHeight。
    /// 圆角半径由 ConverterParameter 指定：缺省为 6；单个数值表示四角同半径；
    /// 也支持 "左上,右上,右下,左下" 四值形式（与 Border.CornerRadius 的顺序一致），
    /// 用于只圆外侧角、相邻两块的接缝处保持直角的场景。
    /// </summary>
    public class RectGeometryClipConverter : IMultiValueConverter
    {
        public static readonly RectGeometryClipConverter Instance = new();

        private const double DefaultRadius = 6.0;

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

            double[] radii = ParseRadii(parameter);
            RadiusCorner value = new(
                ClampRadius(radii[0], width, height),
                ClampRadius(radii[1], width, height),
                ClampRadius(radii[2], width, height),
                ClampRadius(radii[3], width, height));

            return CreateGeometry(width, height, value);
        }


        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
            => throw new NotSupportedException();

        /// <summary>
        /// 解析 ConverterParameter：缺省为四角 6；单值表示四角同半径；
        /// 四值按 "左上,右上,右下,左下" 顺序解析，解析失败时退回默认值。
        /// </summary>
        private static double[] ParseRadii(object? parameter)
        {
            double[] radii = { DefaultRadius, DefaultRadius, DefaultRadius, DefaultRadius };
            if (parameter is null)
            {
                return radii;
            }

            if (TryGetDouble(parameter, out double uniform))
            {
                return new[] { uniform, uniform, uniform, uniform };
            }

            string[] parts = parameter.ToString()!.Split(
                ',',
                StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != radii.Length)
            {
                return radii;
            }

            for (int i = 0; i < parts.Length; i++)
            {
                if (!TryGetDouble(parts[i], out double radius))
                {
                    return radii;
                }

                radii[i] = radius;
            }

            return radii;
        }

        /// <summary>限制圆角半径不超过短边的一半，避免几何自交。</summary>
        private static double ClampRadius(double radius, double width, double height)
            => Math.Max(0, Math.Min(radius, Math.Min(width, height) / 2.0));

        /// <summary>
        /// 按四角半径生成裁剪几何；四角相同时走 RectangleGeometry 快路径，
        /// 否则用 StreamGeometry 逐角绘制圆弧（支持相邻两块接缝处保留直角）。
        /// </summary>
        private static Geometry CreateGeometry(double width, double height, RadiusCorner radii)
        {
            if (radii.TopLeft == radii.TopRight
                && radii.TopRight == radii.BottomRight
                && radii.BottomRight == radii.BottomLeft)
            {
                return new RectangleGeometry(new Rect(0, 0, width, height), radii.TopLeft, radii.TopLeft);
            }

            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                Point start = new(radii.TopLeft, 0);
                context.BeginFigure(start, isFilled: true, isClosed: true);
                context.LineTo(new Point(width - radii.TopRight, 0), isStroked: true, isSmoothJoin: false);
                AddCorner(context, new Point(width, radii.TopRight), radii.TopRight);
                context.LineTo(new Point(width, height - radii.BottomRight), isStroked: true, isSmoothJoin: false);
                AddCorner(context, new Point(width - radii.BottomRight, height), radii.BottomRight);
                context.LineTo(new Point(radii.BottomLeft, height), isStroked: true, isSmoothJoin: false);
                AddCorner(context, new Point(0, height - radii.BottomLeft), radii.BottomLeft);
                context.LineTo(new Point(0, radii.TopLeft), isStroked: true, isSmoothJoin: false);
                AddCorner(context, start, radii.TopLeft);
            }

            geometry.Freeze();
            return geometry;
        }

        private static void AddCorner(StreamGeometryContext context, Point endPoint, double radius)
        {
            if (radius <= 0)
            {
                return;
            }

            context.ArcTo(endPoint, new Size(radius, radius), 0, false, SweepDirection.Clockwise, true, false);
        }

        /// <summary>四角半径（左上、右上、右下、左下）。</summary>
        private readonly record struct RadiusCorner(
            double TopLeft,
            double TopRight,
            double BottomRight,
            double BottomLeft);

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
