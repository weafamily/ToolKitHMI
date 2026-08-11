using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Xaml.Behaviors;

namespace ToolKitHMI.Behaviors
{
    /// <summary>
    /// CAN 数据输入行为（CanToolView 专用）：限制十六进制字符输入，自动空格分隔格式化，
    /// 禁用 IME，支持 <see cref="MaxBytes"/> 绑定到 ViewModel（如 SendDataMaxBytes）。
    /// <para>超限时显示红色边框 + ToolTip 提示。</para>
    /// <para>与 <see cref="HexByteInputBehavior"/> 功能相同但 MaxBytes 为 DependencyProperty，支持动态绑定。</para>
    /// </summary>
    public class CanDataHexInputBehavior : Behavior<TextBox>
    {
        /// <summary>最大字节数限制，支持 XAML 绑定</summary>
        public static readonly DependencyProperty MaxBytesProperty =
            DependencyProperty.Register(
                nameof(MaxBytes),
                typeof(int),
                typeof(CanDataHexInputBehavior),
                new PropertyMetadata(64, OnMaxBytesChanged));

        public int MaxBytes
        {
            get => (int)GetValue(MaxBytesProperty);
            set => SetValue(MaxBytesProperty, value);
        }

        private static void OnMaxBytesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((CanDataHexInputBehavior)d).ValidateByteCount();
        }

        private bool _isProcessing;
        private bool _isValid = true;
        private Brush? _originalBorderBrush;

        protected override void OnAttached()
        {
            base.OnAttached();

            InputMethod.SetIsInputMethodEnabled(AssociatedObject, false);

            _originalBorderBrush = AssociatedObject.BorderBrush;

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

        private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            e.Handled = !e.Text.All(c => IsValidChar(c));
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                e.Handled = true;
                PasteHexOnly();
            }
        }

        private void PasteHexOnly()
        {
            var textBox = AssociatedObject;
            if (!Clipboard.ContainsText()) return;

            var clipText = Clipboard.GetText();
            if (string.IsNullOrEmpty(clipText)) return;

            var hexChars = clipText.Where(IsValidChar).Where(c => c != ' ').Take(MaxBytes * 2).ToList();
            if (hexChars.Count == 0) return;

            var caretIndex = textBox.CaretIndex;
            var inserted = string.Join(" ",
                Enumerable.Range(0, hexChars.Count)
                    .GroupBy(i => i / 2)
                    .Select(g => string.Concat(g.Select(i => hexChars[i]))));

            var oldText = textBox.Text;
            var prefix = oldText.Substring(0, Math.Min(caretIndex, oldText.Length));
            var suffix = oldText.Substring(Math.Min(caretIndex, oldText.Length));

            var needsLeadingSpace = prefix.Length > 0 && !prefix.EndsWith(" ");
            var needsTrailingSpace = suffix.Length > 0 && !suffix.StartsWith(" ");

            var mid = (needsLeadingSpace ? " " : "") + inserted + (needsTrailingSpace ? " " : "");
            textBox.Text = prefix + mid + suffix;
            textBox.CaretIndex = prefix.Length + mid.Length;
        }

        private void OnTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isProcessing) return;
            _isProcessing = true;

            try
            {
                var textBox = AssociatedObject;
                var caretIndex = textBox.CaretIndex;
                var maxBytes = MaxBytes;

                var lines = textBox.Text.Replace("\r\n", "\n").Split('\n');

                var totalHexCount = 0;
                var formattedLines = lines.Select((line, idx) =>
                {
                    var hexChars = line.Where(c => IsValidChar(c) && c != ' ').ToList();

                    var remaining = maxBytes * 2 - totalHexCount;
                    if (remaining <= 0) return string.Empty;
                    if (hexChars.Count > remaining)
                        hexChars = hexChars.Take(remaining).ToList();

                    totalHexCount += hexChars.Count;

                    return string.Join(" ",
                        Enumerable.Range(0, hexChars.Count)
                            .GroupBy(i => i / 2)
                            .Select(g => string.Concat(g.Select(i => hexChars[i]))));
                }).ToList();

                var formatted = string.Join("\r\n", formattedLines);

                if (textBox.Text != formatted)
                {
                    var hexBeforeCaret = textBox.Text.Substring(0, Math.Min(caretIndex, textBox.Text.Length))
                        .Count(c => IsValidChar(c) && c != ' ' && c != '\r' && c != '\n');

                    textBox.Text = formatted;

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

            ValidateByteCount();
        }

        private void ValidateByteCount()
        {
            if (AssociatedObject == null) return;

            var text = AssociatedObject.Text ?? string.Empty;
            var hexCount = text.Count(c => IsValidChar(c) && c != ' ' && c != '\r' && c != '\n');
            var byteCount = hexCount / 2;

            SetValidState(byteCount <= MaxBytes);
        }

        private void SetValidState(bool isValid)
        {
            if (_isValid == isValid) return;
            _isValid = isValid;

            AssociatedObject.BorderBrush = isValid
                ? _originalBorderBrush
                : new SolidColorBrush(Color.FromRgb(0xF4, 0x43, 0x36));
            AssociatedObject.ToolTip = isValid ? null : $"最大 {MaxBytes} 字节";
        }

        private static bool IsValidChar(char c)
        {
            return c == ' ' || c == '\r' || c == '\n'
                || (c >= '0' && c <= '9')
                || (c >= 'A' && c <= 'F')
                || (c >= 'a' && c <= 'f');
        }
    }
}
