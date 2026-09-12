using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Xaml.Behaviors;

namespace Allinone.Behaviors
{
    /// <summary>
    /// CAN ID 输入行为：限制仅可输入十六进制字符（可选 0x 前缀），
    /// 校验输入值不超过 <see cref="MaxValue"/>（默认 0x1FFFFFFF，即 29 位 CAN ID 上限）。
    /// 超出范围时显示红色边框提示。
    /// </summary>
    public class CanIdInputBehavior : Behavior<TextBox>
    {
        /// <summary>允许的最大 CAN ID 值，默认 0x1FFFFFFF（29 位扩展帧上限）</summary>
        public uint MaxValue { get; set; } = 0x1FFFFFFF;

        /// <summary>超出范围时的错误提示文本</summary>
        public string ErrorTooltip { get; set; } = "CAN ID 超出合法范围";

        private Brush? _originalBorderBrush;
        private bool _isValid = true;
        private int _maxHexChars;
        private bool _hasLostFocus; // 失去焦点后启用空值必填校验

        /// <summary>以 MaxValue 的十六进制字符串长度作为最大 hex 字符数</summary>
        private int MaxHexChars
        {
            get
            {
                if (_maxHexChars == 0)
                    _maxHexChars = MaxValue.ToString("X").Length;
                return _maxHexChars;
            }
        }

        protected override void OnAttached()
        {
            base.OnAttached();

            InputMethod.SetIsInputMethodEnabled(AssociatedObject, false);

            AssociatedObject.PreviewTextInput += OnPreviewTextInput;
            AssociatedObject.PreviewKeyDown += OnPreviewKeyDown;
            AssociatedObject.TextChanged += OnTextChanged;
            AssociatedObject.LostFocus += OnLostFocus;

            // 保存原始边框色，用于恢复
            _originalBorderBrush = AssociatedObject.BorderBrush;
        }

        protected override void OnDetaching()
        {
            AssociatedObject.PreviewTextInput -= OnPreviewTextInput;
            AssociatedObject.PreviewKeyDown -= OnPreviewKeyDown;
            AssociatedObject.TextChanged -= OnTextChanged;
            AssociatedObject.LostFocus -= OnLostFocus;

            base.OnDetaching();
        }

        /// <summary>输入过滤：仅允许 hex 字符，x/X 仅限 "0x" 前缀位置</summary>
        private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            var textBox = AssociatedObject;
            var currentText = textBox.Text;

            // 计算输入后的文本
            var newText = currentText.Substring(0, textBox.SelectionStart)
                        + e.Text
                        + currentText.Substring(textBox.SelectionStart + textBox.SelectionLength);

            // 输入字符是 x/X → 仅当它位于 "0x" 前缀位置（index=1 且前面是 "0"）才允许
            if (e.Text.Length == 1 && (e.Text[0] == 'x' || e.Text[0] == 'X'))
            {
                if (!IsValidPrefixChar(newText, e.Text[0]))
                {
                    e.Handled = true;
                    return;
                }
            }
            else
            {
                // 普通字符：检查是否全是合法 hex 字符
                e.Handled = !e.Text.All(c => IsHexChar(c));
                if (e.Handled) return;
            }

            // 检查长度是否超限
            if (TextExceedsMaxHex(newText))
                e.Handled = true;
        }

        /// <summary>检查 x/X 是否在合法的 "0x" 前缀位置（仅 index=1 且 index=0 是 '0'）</summary>
        private static bool IsValidPrefixChar(string newText, char x)
        {
            // 统计所有 x/X 的位置
            var count = 0;
            var ok = true;
            for (int i = 0; i < newText.Length; i++)
            {
                var c = newText[i];
                if (c == 'x' || c == 'X')
                {
                    count++;
                    // 唯一合法位置：index=1，且前一位是 '0'
                    if (i != 1 || newText[0] != '0')
                        ok = false;
                }
            }
            return count == 1 && ok;
        }

        /// <summary>按键过滤：拦截 Ctrl+V，手动处理粘贴</summary>
        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                e.Handled = true;
                PasteHexOnly();
            }
        }

        /// <summary>从剪贴板粘贴，仅保留 hex 字符，并截断至最大长度</summary>
        private void PasteHexOnly()
        {
            if (!Clipboard.ContainsText()) return;

            var clipText = Clipboard.GetText();
            if (string.IsNullOrEmpty(clipText)) return;

            // 提取有效字符：hex + x（允许 0x 前缀）
            var validChars = clipText.Where(IsValidPasteChar).ToList();
            if (validChars.Count == 0) return;

            var inserted = new string(validChars.ToArray());

            var textBox = AssociatedObject;
            var caretIndex = textBox.CaretIndex;
            var oldText = textBox.Text;
            var prefix = oldText.Substring(0, Math.Min(caretIndex, oldText.Length));
            var suffix = oldText.Substring(Math.Min(caretIndex, oldText.Length));

            var newText = prefix + inserted + suffix;

            // 超长则截断插入部分
            while (TextExceedsMaxHex(newText) && inserted.Length > 0)
            {
                inserted = inserted.Substring(0, inserted.Length - 1);
                newText = prefix + inserted + suffix;
            }

            textBox.Text = newText;
            textBox.CaretIndex = (prefix + inserted).Length;
        }

        /// <summary>文本变更后校验范围</summary>
        private void OnTextChanged(object sender, TextChangedEventArgs e)
        {
            ValidateInput();
        }

        /// <summary>失去焦点时启用必填校验，空值也标红</summary>
        private void OnLostFocus(object sender, RoutedEventArgs e)
        {
            _hasLostFocus = true;
            ValidateInput();
        }

        private void ValidateInput()
        {
            var text = AssociatedObject.Text?.Trim();

            // 空值：首次使用时不标红，失去焦点后标红（必填校验）
            if (string.IsNullOrEmpty(text))
            {
                SetValidState(!_hasLostFocus);
                return;
            }

            // 恢复正常输入后重置标志
            _hasLostFocus = false;

            // 解析 hex，自动处理 0x 前缀
            var hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? text[2..]
                : text;

            if (string.IsNullOrEmpty(hex))
            {
                SetValidState(true);
                return;
            }

            // 检测非法 x/X（不在 "0x" 前缀位置）
            if (AssociatedObject.Text != null && ContainsIllegalX(AssociatedObject.Text))
            {
                SetValidState(false);
                return;
            }

            // 先用 ulong 解析检测溢出（uint.TryParse 会因溢出返回 false，误判为"输入中"）
            if (!ulong.TryParse(hex, NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture, out var parsed))
            {
                // 含非法字符 → 可能正在输入中，不做红色标记
                SetValidState(true);
                return;
            }

            var isValid = parsed <= MaxValue;
            SetValidState(isValid);
        }

        private void SetValidState(bool isValid)
        {
            if (_isValid == isValid) return;
            _isValid = isValid;

            // 仅以红色边框表达非法输入，不再弹出 ToolTip 提示（ErrorTooltip 保留以备扩展）。
            AssociatedObject.ToolTip = null;

            if (isValid)
            {
                AssociatedObject.BorderBrush = _originalBorderBrush;
            }
            else
            {
                AssociatedObject.BorderBrush = new SolidColorBrush(Color.FromRgb(0xF4, 0x43, 0x36));
            }
        }

        /// <summary>判断文本中的 hex 部分是否超过 MaxValue 对应的字符数</summary>
        /// <remarks>
        /// 无 "0x" 前缀时：hex 字符数不得超过 MaxHexChars（如 1FFFFFFF = 8 位）
        /// 有 "0x" 前缀时：hex 字符数不得超过 MaxHexChars（前缀不计入限制）
        /// </remarks>
        private bool TextExceedsMaxHex(string text)
        {
            var hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? text[2..]
                : text;

            // 仅有 "0x" 或 "0" 等前缀时，尚未输入 hex 部分，允许
            return hex.Length > MaxHexChars;
        }

        /// <summary>检测文本中是否有不在 "0x" 前缀位置的 x/X</summary>
        private static bool ContainsIllegalX(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c == 'x' || c == 'X')
                {
                    // 合法位置：index=1 且 index=0 是 '0'
                    if (i != 1 || text[0] != '0')
                        return true;
                }
            }
            return false;
        }

        /// <summary>判断字符是否为十六进制数字（0-9, A-F, a-f），不含 x/X</summary>
        private static bool IsHexChar(char c)
        {
            return (c >= '0' && c <= '9')
                || (c >= 'A' && c <= 'F')
                || (c >= 'a' && c <= 'f');
        }

        /// <summary>判断字符是否为合法输入字符（hex + 空格/换行 + x/X）</summary>
        /// <remarks>x/X 单独在 OnPreviewTextInput 中做位置校验，此处仅做 Paste 场景的预筛</remarks>
        private static bool IsValidPasteChar(char c)
        {
            return c == ' ' || c == '\r' || c == '\n'
                || c == 'x' || c == 'X'
                || IsHexChar(c);
        }
    }
}
