using System;
using System.Globalization;
using System.Windows;
using FluentAssertions;
using Allinone.Converters;
using Xunit;

namespace Allinone.Tests.Converters
{
    /// <summary>BoolToVisibilityConverter 取值映射 + ConvertBack 只读契约。</summary>
    public class BoolToVisibilityConverterTests
    {
        private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

        [Theory]
        [InlineData(true, Visibility.Visible)]
        [InlineData(false, Visibility.Collapsed)]
        [InlineData(null, Visibility.Collapsed)]
        public void Convert_MapsBooleanToVisibility(bool? value, Visibility expected)
        {
            var actual = BoolToVisibilityConverter.Instance
                .Convert(value!, typeof(Visibility), null!, Culture);

            actual.Should().Be(expected);
        }

        [Fact]
        public void ConvertBack_ThrowsNotSupported()
        {
            Action call = () => BoolToVisibilityConverter.Instance
                .ConvertBack(null!, typeof(bool), null!, Culture);

            call.Should().Throw<NotSupportedException>();
        }
    }
}
