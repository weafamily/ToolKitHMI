using System.Windows;
using System.Windows.Input;
using Microsoft.Xaml.Behaviors;

namespace ToolKitHMI.Behaviors
{
    /// <summary>
    /// 鼠标左键按下触发命令行为：将 UIElement 的 MouseLeftButtonDown 事件
    /// 转换为 Command 调用，无需在 code-behind 中编写事件处理。
    ///
    /// 使用方式：
    /// <![CDATA[
    /// <Border>
    ///     <b:Interaction.Behaviors>
    ///         <behaviors:MouseLeftButtonDownCommandBehavior Command="{Binding BrowseFileCommand}" />
    ///     </b:Interaction.Behaviors>
    /// </Border>
    /// ]]>
    /// </summary>
    public class MouseLeftButtonDownCommandBehavior : Behavior<UIElement>
    {
        /// <summary>鼠标左键按下时执行的命令。</summary>
        public static readonly DependencyProperty CommandProperty =
            DependencyProperty.Register(
                nameof(Command),
                typeof(ICommand),
                typeof(MouseLeftButtonDownCommandBehavior),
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
            AssociatedObject.MouseLeftButtonDown += OnMouseLeftButtonDown;
        }

        protected override void OnDetaching()
        {
            AssociatedObject.MouseLeftButtonDown -= OnMouseLeftButtonDown;
            base.OnDetaching();
        }

        private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (Command != null && Command.CanExecute(null))
                Command.Execute(null);
            e.Handled = true;
        }
    }
}
