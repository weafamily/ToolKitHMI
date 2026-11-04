using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using FluentAssertions;
using Allinone.Converters;
using Xunit;

namespace Allinone.Tests.Converters
{
    /// <summary>
    /// SidebarView 使用的四个单向转换器：取值映射 + ConvertBack 只读契约。
    /// </summary>
    public class SidebarConverterTests
    {
        private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

        [Theory]
        [InlineData(true, 220.0)]
        [InlineData(false, 56.0)]
        [InlineData(null, 56.0)]
        public void ExpandToWidthConverter_MapsExpandedStateToWidth(bool? expanded, double expected)
        {
            var actual = ExpandToWidthConverter.Instance
                .Convert(expanded!, typeof(double), null!, Culture);

            actual.Should().Be(expected);
        }

        [Theory]
        [InlineData(true, 0.0)]
        [InlineData(false, -90.0)]
        [InlineData(null, -90.0)]
        public void ExpandToAngleConverter_MapsExpandedStateToAngle(bool? expanded, double expected)
        {
            var actual = ExpandToAngleConverter.Instance
                .Convert(expanded!, typeof(double), null!, Culture);

            actual.Should().Be(expected);
        }

        [Theory]
        [InlineData(true, Visibility.Visible)]
        [InlineData(false, Visibility.Collapsed)]
        [InlineData(null, Visibility.Collapsed)]
        public void BoolToVisibilityConverter_MapsBooleanToVisibility(bool? value, Visibility expected)
        {
            var actual = BoolToVisibilityConverter.Instance
                .Convert(value!, typeof(Visibility), null!, Culture);

            actual.Should().Be(expected);
        }

        [Fact]
        public void BoolToIconColorConverter_UsesSelectedAndNormalBrushes()
        {
            var converter = BoolToIconColorConverter.Instance;

            var selected = (SolidColorBrush)converter.Convert(true, typeof(SolidColorBrush), null!, Culture);
            var normal = (SolidColorBrush)converter.Convert(false, typeof(SolidColorBrush), null!, Culture);

            selected.Color.Should().Be(Color.FromRgb(0x1A, 0x1C, 0x2E));
            normal.Color.Should().Be(Color.FromRgb(0x7A, 0x7D, 0x8C));

            // 静态预建画刷：同状态多次转换返回同一实例
            converter.Convert(true, typeof(SolidColorBrush), null!, Culture).Should().BeSameAs(selected);
            converter.Convert(false, typeof(SolidColorBrush), null!, Culture).Should().BeSameAs(normal);
        }

        [Fact]
        public void AllSidebarConverters_ConvertBackThrowsNotSupported()
        {
            Action[] calls =
            {
                () => ExpandToWidthConverter.Instance.ConvertBack(null!, typeof(bool), null!, Culture),
                () => ExpandToAngleConverter.Instance.ConvertBack(null!, typeof(bool), null!, Culture),
                () => BoolToVisibilityConverter.Instance.ConvertBack(null!, typeof(bool), null!, Culture),
                () => BoolToIconColorConverter.Instance.ConvertBack(null!, typeof(bool), null!, Culture)
            };

            foreach (var call in calls)
                call.Should().Throw<NotSupportedException>();
        }
    }
}
