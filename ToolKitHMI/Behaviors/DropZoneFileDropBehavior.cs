using System;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using Microsoft.Xaml.Behaviors;

namespace ToolKitHMI.Behaviors
{
    /// <summary>
    /// 拖拽区文件拖放行为：封装 DragOver + Drop 事件，
    /// 将拖入的 .h/.c 文件路径数组通过 Command 传递给 ViewModel。
    ///
    /// 处理 .h 头文件和 .c 源文件，其它类型文件 Effects 显示为 None。
    /// 使用方式：
    /// <![CDATA[
    /// <Border AllowDrop="True">
    ///     <b:Interaction.Behaviors>
    ///         <behaviors:DropZoneFileDropBehavior Command="{Binding DropFilesCommand}" />
    ///     </b:Interaction.Behaviors>
    /// </Border>
    /// ]]>
    /// </summary>
    public class DropZoneFileDropBehavior : Behavior<UIElement>
    {
        /// <summary>
        /// 拖放完成时执行的命令，参数为筛选后的 .h/.c 文件路径数组（string[]）。
        /// </summary>
        public static readonly DependencyProperty CommandProperty =
            DependencyProperty.Register(
                nameof(Command),
                typeof(ICommand),
                typeof(DropZoneFileDropBehavior),
                new PropertyMetadata(null));

        /// <summary>拖放完成时执行的命令。</summary>
        public ICommand Command
        {
            get => (ICommand)GetValue(CommandProperty);
            set => SetValue(CommandProperty, value);
        }

        protected override void OnAttached()
        {
            base.OnAttached();
            AssociatedObject.AllowDrop = true;
            AssociatedObject.DragOver += OnDragOver;
            AssociatedObject.Drop     += OnDrop;
        }

        protected override void OnDetaching()
        {
            AssociatedObject.DragOver -= OnDragOver;
            AssociatedObject.Drop     -= OnDrop;
            base.OnDetaching();
        }

        private static string[]? GetCFiles(IDataObject data)
        {
            if (!data.GetDataPresent(DataFormats.FileDrop)) return null;
            var files = data.GetData(DataFormats.FileDrop) as string[];
            return files?
                .Where(f => f.EndsWith(".h", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".c", StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }

        private void OnDragOver(object sender, DragEventArgs e)
        {
            bool hasC = GetCFiles(e.Data)?.Length > 0;
            e.Effects = hasC ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            var cFiles = GetCFiles(e.Data);
            if (cFiles != null && cFiles.Length > 0
                && Command != null && Command.CanExecute(cFiles))
            {
                Command.Execute(cFiles);
            }
            e.Handled = true;
        }
    }
}
