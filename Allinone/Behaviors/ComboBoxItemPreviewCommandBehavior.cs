using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Xaml.Behaviors;

namespace Allinone.Behaviors
{
    /// <summary>
    /// ComboBoxItem 预览鼠标左键按下时执行命令。
    /// 不设置 e.Handled，保留 ComboBox 的正常选中与下拉收起行为；
    /// 适用于“点击某一项立即执行动作，同时该项仍可被选中”的场景。
    /// </summary>
    public sealed class ComboBoxItemPreviewCommandBehavior : Behavior<ComboBoxItem>
    {
        /// <summary>鼠标左键按下时执行的命令。</summary>
        public static readonly DependencyProperty CommandProperty =
            DependencyProperty.Register(
                nameof(Command),
                typeof(ICommand),
                typeof(ComboBoxItemPreviewCommandBehavior),
                new PropertyMetadata(null));

        /// <summary>鼠标左键按下时执行的命令。</summary>
        public ICommand Command
        {
            get => (ICommand)GetValue(CommandProperty);
            set => SetValue(CommandProperty, value);
        }

        protected override void OnAttached()
        {
            base.OnAttached();
            AssociatedObject.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
        }

        protected override void OnDetaching()
        {
            AssociatedObject.PreviewMouseLeftButtonDown -= OnPreviewMouseLeftButtonDown;
            base.OnDetaching();
        }

        private void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (Command != null && Command.CanExecute(null))
                Command.Execute(null);

            // 不设置 e.Handled：让 ComboBox 继续完成选中、关闭下拉等默认行为。
        }
    }
}
