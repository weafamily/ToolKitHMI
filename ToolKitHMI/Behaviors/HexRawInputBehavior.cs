using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Xaml.Behaviors;

namespace ToolKitHMI.Behaviors
{
    public class HexRawInputBehavior : Behavior<TextBox>
    {
        public static readonly DependencyProperty MaxLengthProperty =
            DependencyProperty.Register(nameof(MaxLength), typeof(int), typeof(HexRawInputBehavior), new PropertyMetadata(6));

        public int MaxLength
        {
            get => (int)GetValue(MaxLengthProperty);
            set => SetValue(MaxLengthProperty, value);
        }

        private bool _isProcessing;

        protected override void OnAttached()
        {
            base.OnAttached();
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

        private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            if (_isProcessing) return;

            var textBox = AssociatedObject;
            foreach (var c in e.Text)
            {
                if (!IsValidHexChar(c))
                {
                    e.Handled = true;
                    return;
                }

                if ((c == 'x' || c == 'X') && !IsValidXPosition(textBox, textBox.CaretIndex))
                {
                    e.Handled = true;
                    return;
                }
            }

            var maxHexDigits = MaxLength - 2;
            var currentHexCount = GetValidHexDigitCount(textBox.Text);
            var newHexCount = e.Text.Count(ch => IsValidHexChar(ch) && ch != 'x' && ch != 'X');
            if (currentHexCount + newHexCount > maxHexDigits)
            {
                e.Handled = true;
            }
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

            var result = new System.Text.StringBuilder();
            var hexCount = 0;
            var maxHexDigits = MaxLength - 2;

            for (var i = 0; i < clipText.Length && result.Length < MaxLength; i++)
            {
                var c = clipText[i];
                if (c == 'x' || c == 'X')
                {
                    if (result.Length == 1 && result[0] == '0')
                    {
                        result.Append(c);
                    }
                }
                else if (IsValidHexChar(c))
                {
                    if (hexCount < maxHexDigits)
                    {
                        result.Append(c);
                        hexCount++;
                    }
                }
            }

            if (result.Length == 0) return;

            var caretIndex = textBox.CaretIndex;
            var oldText = textBox.Text;
            var prefix = oldText.Substring(0, Math.Min(caretIndex, oldText.Length));
            var suffix = oldText.Substring(Math.Min(caretIndex, oldText.Length));

            var inserted = result.ToString();
            textBox.Text = prefix + inserted + suffix;
            textBox.CaretIndex = prefix.Length + inserted.Length;
        }

        private void OnTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isProcessing) return;
            _isProcessing = true;

            try
            {
                var textBox = AssociatedObject;
                var caretIndex = textBox.CaretIndex;

                var filtered = new System.Text.StringBuilder();
                var hasPrefix = false;

                for (var i = 0; i < textBox.Text.Length; i++)
                {
                    var c = textBox.Text[i];
                    if (c == 'x' || c == 'X')
                    {
                        if (filtered.Length == 1 && filtered[0] == '0')
                        {
                            filtered.Append(c);
                            hasPrefix = true;
                        }
                    }
                    else if (IsValidHexChar(c))
                    {
                        filtered.Append(c);
                    }
                }

                var maxHexDigits = MaxLength - 2;
                var hexDigitCount = GetValidHexDigitCount(filtered.ToString());
                if (hexDigitCount > maxHexDigits)
                {
                    var truncated = filtered.ToString();
                    if (hasPrefix)
                    {
                        truncated = "0x" + truncated.Substring(2).Substring(0, maxHexDigits);
                    }
                    else
                    {
                        truncated = truncated.Substring(0, maxHexDigits);
                    }
                    filtered.Clear();
                    filtered.Append(truncated);
                }

                var formatted = filtered.ToString();

                if (textBox.Text != formatted)
                {
                    var hexBeforeCaret = GetValidHexDigitCount(textBox.Text.Substring(0, Math.Min(caretIndex, textBox.Text.Length)));
                    var xBeforeCaret = textBox.Text.Substring(0, Math.Min(caretIndex, textBox.Text.Length)).Count(ch => ch == 'x' || ch == 'X');

                    textBox.Text = formatted;

                    var newCaret = 0;
                    var currentHex = 0;
                    var currentX = 0;
                    for (var i = 0; i < formatted.Length && (currentHex < hexBeforeCaret || currentX < xBeforeCaret); i++)
                    {
                        newCaret = i + 1;
                        if (formatted[i] == 'x' || formatted[i] == 'X')
                            currentX++;
                        else if (IsValidHexChar(formatted[i]))
                            currentHex++;
                    }
                    textBox.CaretIndex = Math.Min(newCaret, formatted.Length);
                }
            }
            finally
            {
                _isProcessing = false;
            }
        }

        private bool IsValidXPosition(TextBox textBox, int position)
        {
            if (position != 1) return false;
            if (textBox.Text.Length == 0) return false;
            return textBox.Text[0] == '0';
        }

        private int GetValidHexDigitCount(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;

            if (text.Length >= 2 && text[0] == '0' && (text[1] == 'x' || text[1] == 'X'))
            {
                return text.Substring(2).Count(IsValidHexChar);
            }

            if (text == "0") return 0;

            return text.Count(ch => IsValidHexChar(ch) && ch != 'x' && ch != 'X');
        }

        private static bool IsValidHexChar(char c)
        {
            return (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f') || c == 'x' || c == 'X';
        }
    }
}
