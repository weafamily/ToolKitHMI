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
        /// <summary>最大字节数限制，默认 256，可在 XAML 中配置</summary>
        public int MaxBytes { get; set; } = 256;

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
        /// 文本变更后自动格式化：去除无效字符，每行每两个 hex 字符后加空格，保留换行
        /// </summary>
        private void OnTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isProcessing) return;
            _isProcessing = true;

            try
            {
                var textBox = AssociatedObject;
                var caretIndex = textBox.CaretIndex;

                // 按行分割，格式化每行，保留换行符
                var lines = textBox.Text.Replace("\r\n", "\n").Split('\n');

                var totalHexCount = 0;
                var formattedLines = lines.Select((line, idx) =>
                {
                    // 提取该行的有效 hex 字符
                    var hexChars = line
                        .Where(c => IsValidChar(c) && c != ' ')
                        .ToList();

                    // 全局字节数限制
                    var remaining = MaxBytes * 2 - totalHexCount;
                    if (remaining <= 0) return string.Empty;
                    if (hexChars.Count > remaining)
                        hexChars = hexChars.Take(remaining).ToList();

                    totalHexCount += hexChars.Count;

                    // 每两个字符一组，空格分隔
                    return string.Join(" ",
                        Enumerable.Range(0, hexChars.Count)
                            .GroupBy(i => i / 2)
                            .Select(g => string.Concat(g.Select(i => hexChars[i]))));
                }).ToList();

                var formatted = string.Join("\r\n", formattedLines);

                if (textBox.Text != formatted)
                {
                    // 记录光标前纯 hex 字符数
                    var hexBeforeCaret = textBox.Text.Substring(0, Math.Min(caretIndex, textBox.Text.Length))
                        .Count(c => IsValidChar(c) && c != ' ' && c != '\r' && c != '\n');

                    textBox.Text = formatted;

                    // 恢复光标位置
                    var newCaret = 0;
                    var hexCount = 0;
                    for (var i = 0; i < formatted.Length && hexCount < hexBeforeCaret; i++)
                    {
                        newCaret = i + 1;
                        if (formatted[i] != ' ' && formatted[i] != '\r' && formatted[i] != '\n')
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
        /// 判断字符是否为有效的十六进制输入字符（0-9、A-F、a-f、空格、换行）
        /// </summary>
        private static bool IsValidChar(char c)
        {
            return c == ' ' || c == '\r' || c == '\n' || (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f');
        }
    }
}
