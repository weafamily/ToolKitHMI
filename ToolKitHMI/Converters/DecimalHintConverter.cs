using System;
using System.Globalization;
using System.Windows.Data;

namespace ToolKitHMI.Converters
{
    /// <summary>
    /// 十进制整数转提示文本（用于 CAN ID 基址旁边的十进制提示）。
    /// 输入 int → 输出 "（十进制 XXX）"。非法值（0 或负值）输出空字符串。
    /// </summary>
    public class DecimalHintConverter : IValueConverter
    {
        public static readonly DecimalHintConverter Instance = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is int id && id > 0)
            {
                return $"（十进制 {id}）";
            }
            return string.Empty;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
