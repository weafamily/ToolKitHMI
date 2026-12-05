using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FluentAssertions;
using Microsoft.Xaml.Behaviors;
using Allinone.Behaviors;
using Allinone.Globals;
using Allinone.Tests.TestInfrastructure;
using Xunit;

namespace Allinone.Tests.Behaviors
{
    /// <summary>
    /// <see cref="CanIdFrameIdValidationBehavior"/> 单元测试：
    /// 输入过滤（非 hex 键入拦截 / 前缀位置校验 / hex 长度 ≤ 3 / 粘贴清洗截断）+
    /// 值校验（不可解析/超出 0x000–0x7FF 标红；合法清除本地值交还触发器；分离清除错误视觉）。
    /// WPF 控件具线程亲和性：创建/操作/断言全部经 DispatcherHelper 在 UI 线程内完成。
    /// </summary>
    [Collection("WpfDispatcher")]
    public class CanIdFrameIdValidationBehaviorTests
    {
        private static readonly SolidColorBrush ErrorBrush = new(Color.FromRgb(0xE5, 0x39, 0x35));

        /// <summary>在 UI 线程上创建挂接了验证行为的 TextBox（WPF 线程亲和：控件只能在其创建线程上访问）</summary>
        private static Task<TextBox> CreateAttachedAsync(string text, string? toolTip = null) =>
            DispatcherHelper.InvokeAsync(() =>
            {
                var textBox = new TextBox { Text = text };
                if (toolTip != null)
                    textBox.ToolTip = toolTip;
                var behavior = new CanIdFrameIdValidationBehavior { ErrorBrush = ErrorBrush };
                Interaction.GetBehaviors(textBox).Add(behavior);
                return textBox;
            });

        /// <summary>模拟键入一个字符（绕过真实键盘栈，直接触发 PreviewTextInput 过滤链）：
        /// 过滤放行时由测试执行 TextBox 键入语义（光标处插入、插入后光标移至新文本末尾，无选区残留），
        /// 拦截时文本不变</summary>
        private static void SimulateTextInput(TextBox textBox, string input)
        {
            var args = new TextCompositionEventArgs(
                Keyboard.PrimaryDevice,
                new TextComposition(InputManager.Current, textBox, input))
            {
                RoutedEvent = TextCompositionManager.PreviewTextInputEvent,
            };
            textBox.RaiseEvent(args);
            if (!args.Handled)
            {
                int caretAfterInsert = textBox.SelectionStart + input.Length;
                textBox.SelectedText = input; // 光标处插入（替换既有选区），与真实键入一致
                textBox.SelectionStart = caretAfterInsert; // 清除插入后遗留的选区，光标移至末尾
            }
        }

        /// <summary>粘贴路径直测：注入剪贴板替身并调用行为真实的 PasteHexOnly（Ctrl+V 按键链的清洗入口），
        /// 覆盖 ContainsText/GetText → 清洗 → 截断的完整路径，不触碰系统剪贴板</summary>
        private static void SimulatePaste(TextBox textBox)
        {
            var behavior = Interaction.GetBehaviors(textBox).OfType<CanIdFrameIdValidationBehavior>().Single();
            PrivateMethodInvoker.InvokeInstance<object>(behavior, "PasteHexOnly");
        }

        /// <summary>在 UI 线程上创建注入剪贴板替身的 TextBox</summary>
        private static Task<TextBox> CreateAttachedWithClipboardAsync(string clipText, string initialText = "") =>
            DispatcherHelper.InvokeAsync(() =>
            {
                var textBox = new TextBox { Text = initialText };
                var behavior = new CanIdFrameIdValidationBehavior(new FakeClipboardService(clipText))
                {
                    ErrorBrush = ErrorBrush
                };
                Interaction.GetBehaviors(textBox).Add(behavior);
                return textBox;
            });

        [Fact]
        public async Task Attach_InvalidFormatText_AppliesErrorVisuals()
        {
            // Arrange / Act：挂接时即校验初始文本（"GG" 不可解析为十六进制）
            await DispatcherHelper.InvokeAsync(() =>
            {
                var textBox = new TextBox { Text = "GG" };
                var behavior = new CanIdFrameIdValidationBehavior { ErrorBrush = ErrorBrush };
                Interaction.GetBehaviors(textBox).Add(behavior);

                // Assert：本地值标红底线与文字 + 错误提示
                textBox.BorderBrush.Should().BeSameAs(ErrorBrush);
                textBox.Foreground.Should().BeSameAs(ErrorBrush);
                textBox.ToolTip.Should().Be("帧 ID 需为 0x000 – 0x7FF 范围内的十六进制值");
            });
        }

        [Fact]
        public async Task Attach_OutOfRangeText_AppliesErrorVisuals()
        {
            // Act：0x800 可解析但超出 11 位上限 0x7FF
            await DispatcherHelper.InvokeAsync(() =>
            {
                var textBox = new TextBox { Text = "0x800" };
                var behavior = new CanIdFrameIdValidationBehavior { ErrorBrush = ErrorBrush };
                Interaction.GetBehaviors(textBox).Add(behavior);

                // Assert
                textBox.BorderBrush.Should().BeSameAs(ErrorBrush);
                textBox.Foreground.Should().BeSameAs(ErrorBrush);
            });
        }

        [Fact]
        public async Task Attach_ValidText_KeepsOriginalToolTipWithoutLocalValues()
        {
            await DispatcherHelper.InvokeAsync(() =>
            {
                // Arrange / Act：合法初始文本
                var textBox = new TextBox { Text = "0x5FF", ToolTip = "手动修正该帧 CAN ID" };
                var behavior = new CanIdFrameIdValidationBehavior { ErrorBrush = ErrorBrush };
                Interaction.GetBehaviors(textBox).Add(behavior);

                // Assert：未注入任何错误本地值；原始 ToolTip 保持
                textBox.ReadLocalValue(TextBox.BorderBrushProperty).Should().Be(DependencyProperty.UnsetValue);
                textBox.ReadLocalValue(TextBox.ForegroundProperty).Should().Be(DependencyProperty.UnsetValue);
                textBox.ToolTip.Should().Be("手动修正该帧 CAN ID");
            });
        }

        [Fact]
        public async Task TextChanged_FromInvalidToValid_ClearsLocalValuesAndRestoresToolTip()
        {
            var textBox = await CreateAttachedAsync("GG", toolTip: "手动修正该帧 CAN ID");

            await DispatcherHelper.InvokeAsync(() =>
            {
                textBox.BorderBrush.Should().BeSameAs(ErrorBrush, "前置：非法文本已标红");

                // Act：改为合法值
                textBox.Text = "0x5FA";

                // Assert：本地值清除（交还聚焦蓝/手动蓝触发器）、原始 ToolTip 恢复
                textBox.ReadLocalValue(TextBox.BorderBrushProperty).Should().Be(DependencyProperty.UnsetValue);
                textBox.ReadLocalValue(TextBox.ForegroundProperty).Should().Be(DependencyProperty.UnsetValue);
                textBox.ToolTip.Should().Be("手动修正该帧 CAN ID");
            });
        }

        [Fact]
        public async Task TextChanged_FromValidToInvalid_AppliesErrorVisuals()
        {
            var textBox = await CreateAttachedAsync("0x5FF");

            await DispatcherHelper.InvokeAsync(() =>
            {
                // Act：改为非法值（纯数字但按十六进制解析超范围：0x800）
                textBox.Text = "800";

                // Assert
                textBox.BorderBrush.Should().BeSameAs(ErrorBrush);
                textBox.ToolTip.Should().Be("帧 ID 需为 0x000 – 0x7FF 范围内的十六进制值");
            });
        }

        [Fact]
        public async Task Detach_WhileInvalid_ClearsErrorVisuals()
        {
            var textBox = await CreateAttachedAsync("GG");

            await DispatcherHelper.InvokeAsync(() =>
            {
                textBox.BorderBrush.Should().BeSameAs(ErrorBrush, "前置：非法文本已标红");

                // Act：分离行为
                var behaviors = Interaction.GetBehaviors(textBox);
                behaviors.Remove(behaviors.OfType<CanIdFrameIdValidationBehavior>().Single());

                // Assert：错误本地值清除，控件视觉交还样式
                textBox.ReadLocalValue(TextBox.BorderBrushProperty).Should().Be(DependencyProperty.UnsetValue);
                textBox.ReadLocalValue(TextBox.ForegroundProperty).Should().Be(DependencyProperty.UnsetValue);
            });
        }

        // ---------------------------------------------------------- 输入过滤（事前拦截）

        [Fact]
        public async Task TextInput_NonHexCharacter_IsRejected()
        {
            var textBox = await CreateAttachedAsync("");

            await DispatcherHelper.InvokeAsync(() =>
            {
                // Act：依次尝试键入非 hex 字符
                SimulateTextInput(textBox, "G");
                SimulateTextInput(textBox, "Z");
                SimulateTextInput(textBox, "中");
                SimulateTextInput(textBox, "!");
                SimulateTextInput(textBox, "7");

                // Assert：仅 "7" 放行，其余全部被拦截
                textBox.Text.Should().Be("7");
            });
        }

        [Fact]
        public async Task TextInput_HexDigitsBeyondMaxHexDigits_LengthCappedAtThree()
        {
            var textBox = await CreateAttachedAsync("");

            await DispatcherHelper.InvokeAsync(() =>
            {
                // Act：连续键入 5 个 hex 字符，仅前 3 位放行
                foreach (var c in "5FAB2")
                    SimulateTextInput(textBox, c.ToString());

                // Assert：长度封顶 3 位且值合法（不标红）
                textBox.Text.Should().Be("5FA");
                textBox.ReadLocalValue(TextBox.BorderBrushProperty)
                    .Should().Be(DependencyProperty.UnsetValue, "0x5FA 合法，无错误视觉");
            });
        }

        [Fact]
        public async Task TextInput_PrefixCharAtIllegalPosition_IsRejected()
        {
            var textBox = await CreateAttachedAsync("");

            await DispatcherHelper.InvokeAsync(() =>
            {
                // Act：首位键入 'x'（非法前缀位置：前一位必须是 '0'）
                SimulateTextInput(textBox, "x");
                textBox.Text.Should().BeEmpty("首位 x 不是合法前缀位置，被拦截");

                // Act：合法 "0x" 前缀后键入 'x'（第三位，非法）
                SimulateTextInput(textBox, "0");
                SimulateTextInput(textBox, "x");
                SimulateTextInput(textBox, "x");
                textBox.Text.Should().Be("0x", "第二个 x 被前缀位置校验拦截");
            });
        }

        [Fact]
        public async Task Paste_MixedText_KeepsHexOnlyAndTruncates()
        {
            var textBox = await CreateAttachedWithClipboardAsync("0x5GZ-89ABC");

            await DispatcherHelper.InvokeAsync(() =>
            {
                // Act：粘贴混合文本（含非 hex 字符与 0x 前缀、超长 hex）
                SimulatePaste(textBox);

                // Assert：非 hex 剔除、hex 截断至 3 位、前缀保留
                textBox.Text.Should().Be("0x589");
            });
        }

        [Fact]
        public async Task Paste_PureHexWithoutPrefix_TruncatesToThreeDigits()
        {
            var textBox = await CreateAttachedWithClipboardAsync("7FFABC");

            await DispatcherHelper.InvokeAsync(() =>
            {
                // Act：粘贴无前缀超长 hex
                SimulatePaste(textBox);

                // Assert：截断至 3 位
                textBox.Text.Should().Be("7FF");
            });
        }

        [Fact]
        public async Task Paste_ClipboardUnavailable_KeepsTextUnchanged()
        {
            var textBox = await CreateAttachedWithClipboardAsync(string.Empty, "0x5FF");

            await DispatcherHelper.InvokeAsync(() =>
            {
                // Act：剪贴板无文本
                SimulatePaste(textBox);

                // Assert：粘贴被忽略，原文本不变
                textBox.Text.Should().Be("0x5FF");
            });
        }

        /// <summary>剪贴板服务替身：按构造文本返回固定内容</summary>
        private sealed class FakeClipboardService : IClipboardService
        {
            private readonly string _text;

            public FakeClipboardService(string text) => _text = text;

            public bool ContainsText() => !string.IsNullOrEmpty(_text);

            public string GetText() => _text;
        }
    }
}
