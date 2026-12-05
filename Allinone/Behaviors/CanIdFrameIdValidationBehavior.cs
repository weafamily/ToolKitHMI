using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Xaml.Behaviors;
using Allinone.Globals;
using Allinone.Services.HwaIoGen;

namespace Allinone.Behaviors
{
    /// <summary>
    /// 帧映射手动修正单元格的帧 ID 输入验证行为，两层防护：
    /// 1) 输入过滤（事前拦截）：仅允许十六进制字符（可选 0x/&amp;h 前缀）、
    ///    hex 部分长度 ≤ <see cref="MaxHexDigits"/>（0x7FF = 3 位）、Ctrl+V 粘贴仅保留合法字符并截断超长；
    /// 2) 值校验（事后反馈）：文本变更时校验可解析且位于 [0x000, 0x7FF]
    ///    （校验口径复用 <see cref="HwaCanIdConfig"/> 的解析与常量，与 Model 层 <c>IsValid</c> 单一同源）。
    /// 非法时以 <see cref="ErrorBrush"/> 标红底线与文字并给出 <see cref="ErrorTooltip"/>；
    /// 合法时清除本地值（ClearValue），交还样式/模板触发器（聚焦蓝、手动修正蓝）继续生效。
    /// </summary>
    public class CanIdFrameIdValidationBehavior : Behavior<TextBox>
    {
        private readonly IClipboardService _clipboardService;

        /// <summary>XAML 默认构造：使用系统剪贴板实现。</summary>
        public CanIdFrameIdValidationBehavior() : this(SystemClipboardService.Instance)
        {
        }

        /// <summary>注入构造：测试可传入剪贴板替身。</summary>
        public CanIdFrameIdValidationBehavior(IClipboardService clipboardService)
        {
            ArgumentNullException.ThrowIfNull(clipboardService);
            _clipboardService = clipboardService;
        }

        /// <summary>非法输入时的错误画刷（XAML 经 {StaticResource CanIdError} 注入；未注入时以系统红兜底）</summary>
        public Brush ErrorBrush { get; set; } = Brushes.Red;

        /// <summary>非法输入时的悬浮提示文本</summary>
        public string ErrorTooltip { get; set; } = "帧 ID 需为 0x000 – 0x7FF 范围内的十六进制值";

        /// <summary>允许的最大 CAN ID 值（11 位标准帧上限，与 HwaCanIdConfig.MaxCanId 同源）</summary>
        public int MaxValue { get; set; } = HwaCanIdConfig.MaxCanId;

        /// <summary>允许的最小 CAN ID 值（与 HwaCanIdConfig.MinCanId 同源）</summary>
        public int MinValue { get; set; } = HwaCanIdConfig.MinCanId;

        /// <summary>hex 部分最大字符数（由 MaxValue 推导：0x7FF = 3 位）</summary>
        private int MaxHexDigits => MaxValue.ToString("X", CultureInfo.InvariantCulture).Length;

        /// <summary>挂接时控件自带的原始 ToolTip（合法状态下恢复，避免吞掉 XAML 上的静态提示）</summary>
        private object? _originalToolTip;

        protected override void OnAttached()
        {
            base.OnAttached();
            // 帧 ID 仅 ASCII 十六进制，禁用输入法避免中文/全角字符进入
            InputMethod.SetIsInputMethodEnabled(AssociatedObject, false);

            _originalToolTip = AssociatedObject.ToolTip;
            AssociatedObject.PreviewTextInput += OnPreviewTextInput;
            AssociatedObject.PreviewKeyDown += OnPreviewKeyDown;
            AssociatedObject.TextChanged += OnTextChanged;
            Validate();
        }

        protected override void OnDetaching()
        {
            AssociatedObject.PreviewTextInput -= OnPreviewTextInput;
            AssociatedObject.PreviewKeyDown -= OnPreviewKeyDown;
            AssociatedObject.TextChanged -= OnTextChanged;
            ClearErrorVisuals();
            base.OnDetaching();
        }

        // ---------------------------------------------------------- 输入过滤（事前拦截）

        /// <summary>键入过滤：仅允许 hex 字符；x/X 仅限 "0x" 前缀位置；长度不超过 MaxHexDigits</summary>
        private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            var textBox = AssociatedObject;

            // 计算输入后的完整文本
            var newText = textBox.Text.Substring(0, textBox.SelectionStart)
                        + e.Text
                        + textBox.Text.Substring(textBox.SelectionStart + textBox.SelectionLength);

            if (e.Text.Length == 1 && (e.Text[0] == 'x' || e.Text[0] == 'X' || e.Text[0] == 'h' || e.Text[0] == 'H'))
            {
                // 前缀字符仅在合法前缀位置（"0x"/"0h" 的第二位）放行
                if (!IsValidPrefix(newText))
                    e.Handled = true;
                return;
            }

            // 普通字符：必须全部为 hex 字符
            if (!e.Text.All(IsHexChar))
            {
                e.Handled = true;
                return;
            }

            // 长度限制：hex 部分不得超过 MaxHexDigits
            if (HexPart(newText).Length > MaxHexDigits)
                e.Handled = true;
        }

        /// <summary>按键过滤：拦截 Ctrl+V，粘贴仅保留合法字符并截断超长</summary>
        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                e.Handled = true;
                PasteHexOnly();
            }
        }

        /// <summary>从剪贴板粘贴：提取合法字符（hex + 0x 前缀），hex 部分截断至 MaxHexDigits</summary>
        private void PasteHexOnly()
        {
            if (!_clipboardService.ContainsText())
                return;

            var clipText = _clipboardService.GetText();
            if (string.IsNullOrEmpty(clipText))
                return;

            // 剥离空白后提取合法字符流，并识别 0x/&h 前缀
            var cleaned = new string(clipText.Where(c => !char.IsWhiteSpace(c)).ToArray());
            int prefixLen = cleaned.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
                            cleaned.StartsWith("&h", StringComparison.OrdinalIgnoreCase) ? 2 : 0;
            var prefix = prefixLen == 2 ? "0x" : string.Empty;
            var hexPart = new string(cleaned.Skip(prefixLen).Where(IsHexChar).ToArray());
            if (hexPart.Length == 0 && prefixLen == 0)
                return;

            // hex 部分截断至最大位数（前缀不计入）
            if (hexPart.Length > MaxHexDigits)
                hexPart = hexPart.Substring(0, MaxHexDigits);

            var textBox = AssociatedObject;
            var caretIndex = textBox.CaretIndex;
            var oldText = textBox.Text;
            var head = oldText.Substring(0, Math.Min(caretIndex, oldText.Length));
            var tail = oldText.Substring(Math.Min(caretIndex, oldText.Length));

            var inserted = prefix + hexPart;
            var newText = head + inserted + tail;
            textBox.Text = newText;
            textBox.CaretIndex = (head + inserted).Length;
        }

        /// <summary>判断文本中的前缀字符（x/X/h）是否处于合法前缀位置（index=1 且 index=0 是 '0' 或 '&amp;'）</summary>
        private static bool IsValidPrefix(string newText)
        {
            int count = 0;
            bool ok = true;
            for (int i = 0; i < newText.Length; i++)
            {
                var c = newText[i];
                if (c is 'x' or 'X' or 'h' or 'H')
                {
                    count++;
                    // 合法位置："0x" 的 x（i==1 且前一位是 '0'）或 "&h" 的 h（i==1 且前一位是 '&'）
                    if (i != 1 || (newText[0] != '0' && newText[0] != '&'))
                        ok = false;
                }
            }
            return count == 1 && ok;
        }

        /// <summary>取文本的 hex 部分（剥除 0x/&amp;h 前缀；非法前缀字符视为 hex 一部分交由值校验判非法）</summary>
        private static string HexPart(string text)
        {
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("&h", StringComparison.OrdinalIgnoreCase))
                return text[2..];
            return text;
        }

        /// <summary>判断字符是否为十六进制数字（0-9, A-F, a-f），不含前缀字符</summary>
        private static bool IsHexChar(char c) =>
            (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f');

        // ---------------------------------------------------------- 值校验（事后反馈）

        private void OnTextChanged(object sender, TextChangedEventArgs e) => Validate();

        /// <summary>校验当前文本：非法 → 本地值标红；合法 → 清除本地值交还触发器</summary>
        private void Validate()
        {
            string text = AssociatedObject.Text;
            bool isValid = HwaCanIdConfig.TryParseCanIdHex(text, out int value) &&
                value >= MinValue && value <= MaxValue;

            if (isValid)
            {
                ClearErrorVisuals();
                return;
            }

            // 本地值优先级最高：覆盖样式 setter 与模板触发器（聚焦蓝/手动蓝）
            AssociatedObject.BorderBrush = ErrorBrush;
            AssociatedObject.Foreground = ErrorBrush;
            AssociatedObject.ToolTip = ErrorTooltip;
        }

        /// <summary>清除错误视觉的本地值，样式 setter（默认灰/次级文字色）与触发器（聚焦蓝/手动蓝）恢复生效</summary>
        private void ClearErrorVisuals()
        {
            AssociatedObject.ClearValue(TextBox.BorderBrushProperty);
            AssociatedObject.ClearValue(TextBox.ForegroundProperty);
            AssociatedObject.ToolTip = _originalToolTip;
        }
    }
}
