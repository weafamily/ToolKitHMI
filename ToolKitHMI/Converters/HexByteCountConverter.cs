using System;
using System.Globalization;
using System.Windows.Data;

namespace ToolKitHMI.Converters
{
    /// <summary>
    /// 将 HEX 字符串转换为字节数数值（如 "22 F1 90" → "3"）。
    /// 统计有效 hex 字符数（0-9/A-F/a-f），每 2 个字符为 1 字节，与 HexByteInputBehavior 的分组逻辑一致。
    /// 仅返回数字，单位文字由 XAML 端静态 Run 提供，便于 UI 排版控制。
    /// </summary>
    public class HexByteCountConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not string hex || string.IsNullOrWhiteSpace(hex))
                return "0";

            int hexCharCount = 0;
            foreach (var c in hex)
            {
                if (c >= '0' && c <= '9' || c >= 'A' && c <= 'F' || c >= 'a' && c <= 'f')
                    hexCharCount++;
            }

            // 向上取整：单个 hex 字符（如正在输入的 "2"）也算 1 字节
            int byteCount = (hexCharCount + 1) / 2;
            return byteCount.ToString();
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
