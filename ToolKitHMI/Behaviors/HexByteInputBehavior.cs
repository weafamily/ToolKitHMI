using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Xaml.Behaviors;

namespace ToolKitHMI.Behaviors
{
    /// <summary>
    /// 十六进制字节输入行为：限制只能输入十六进制字符和空格，
    /// 自动以空格分隔每两个十六进制字符为一个字节，禁用 IME 防止中文/日文等非 hex 字符输入。
    /// </summary>
    public class HexByteInputBehavior : Behavior<TextBox>
    {
        /// <summary>最大字节数限制</summary>
        private const int MaxBytes = 64;

        private bool _isProcessing;

        protected override void OnAttached()
        {
            base.OnAttached();

            // 禁用输入法（IME），防止中文/日文等非 hex 字符通过输入法合成进入文本框
            InputMethod.SetIsInputMethodEnabled(AssociatedObject, false);

            AssociatedObject.PreviewTextInput += OnPreviewTextInput;
            AssociatedObject.PreviewKeyDown += OnPreviewKeyDown;
            AssociatedObject.TextChanged += OnTextChanged;
        }

        protected override void OnDetaching()
        {
            AssociatedObject.PreviewTextInput -= OnPreviewTextInput;
            AssociatedObject.PreviewKeyDown -= OnPreviewKeyDown;
            AssociatedObject.TextChanged -= OnTextChanged;
            base.OnDetaching();
        }

        /// <summary>
        /// 输入过滤：只允许 0-9、A-F、a-f 和空格
        /// </summary>
        private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            e.Handled = !e.Text.All(c => IsValidChar(c));
        }

        /// <summary>
        /// 按键过滤：拦截 Ctrl+V 粘贴，手动处理以保证粘贴内容不包含非 hex 字符
        /// </summary>
        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                // 拦截默认粘贴行为，走自定义粘贴逻辑
                e.Handled = true;
                PasteHexOnly();
            }
        }

        /// <summary>
        /// 从剪贴板粘贴，仅保留 hex 字符并以空格分隔
        /// </summary>
        private void PasteHexOnly()
        {
            var textBox = AssociatedObject;
            if (!Clipboard.ContainsText()) return;

            var clipText = Clipboard.GetText();
            if (string.IsNullOrEmpty(clipText)) return;

            // 仅提取有效 hex 字符，超过最大字节数则截断
            var hexChars = clipText.Where(IsValidChar).Where(c => c != ' ').Take(MaxBytes * 2).ToList();

            if (hexChars.Count == 0) return;

            // 在光标位置插入格式化后的 hex 数据
            var caretIndex = textBox.CaretIndex;
            var inserted = string.Join(" ",
                Enumerable.Range(0, hexChars.Count)
                    .GroupBy(i => i / 2)
                    .Select(g => string.Concat(g.Select(i => hexChars[i]))));

            var oldText = textBox.Text;
            var prefix = oldText.Substring(0, Math.Min(caretIndex, oldText.Length));
            var suffix = oldText.Substring(Math.Min(caretIndex, oldText.Length));

            // 处理插入后前后的空格衔接
            var needsLeadingSpace = prefix.Length > 0 && !prefix.EndsWith(" ");
            var needsTrailingSpace = suffix.Length > 0 && !suffix.StartsWith(" ");

            var mid = (needsLeadingSpace ? " " : "") + inserted + (needsTrailingSpace ? " " : "");
            textBox.Text = prefix + mid + suffix;
            textBox.CaretIndex = prefix.Length + mid.Length;
        }

        /// <summary>
        /// 文本变更后自动格式化：去除无效字符，每两个 hex 字符后加空格
        /// </summary>
        private void OnTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isProcessing) return;
            _isProcessing = true;

            try
            {
                var textBox = AssociatedObject;

                // 保留光标位置
                var caretIndex = textBox.CaretIndex;

                // 提取所有有效 hex 字符，超过最大字节数则截断
                var hexChars = textBox.Text
                    .Where(IsValidChar)
                    .Where(c => c != ' ')
                    .Take(MaxBytes * 2)
                    .ToList();

                // 按每两个字符一组，空格分隔
                var formatted = string.Join(" ",
                    Enumerable.Range(0, hexChars.Count)
                        .GroupBy(i => i / 2)
                        .Select(g => string.Concat(g.Select(i => hexChars[i]))));

                if (textBox.Text != formatted)
                {
                    // 记录格式化前的光标位置左侧纯 hex 字符数
                    var hexBeforeCaret = textBox.Text.Substring(0, Math.Min(caretIndex, textBox.Text.Length))
                        .Count(c => IsValidChar(c) && c != ' ');

                    textBox.Text = formatted;

                    // 恢复光标位置（按 hex 字符位置映射回格式化后的位置）
                    var newCaret = 0;
                    var hexCount = 0;
                    for (var i = 0; i < formatted.Length && hexCount < hexBeforeCaret; i++)
                    {
                        newCaret = i + 1;
                        if (formatted[i] != ' ')
                            hexCount++;
                    }
                    textBox.CaretIndex = newCaret;
                }
            }
            finally
            {
                _isProcessing = false;
            }
        }

        /// <summary>
        /// 判断字符是否为有效的十六进制输入字符（0-9、A-F、a-f、空格）
        /// </summary>
        private static bool IsValidChar(char c)
        {
            return c == ' ' || (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f');
        }
    }
}
