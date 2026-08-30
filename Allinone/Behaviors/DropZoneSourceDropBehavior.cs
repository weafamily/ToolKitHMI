using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using Microsoft.Xaml.Behaviors;

namespace Allinone.Behaviors
{
    /// <summary>
    /// 源文件 / 文件夹拖放行为。
    /// <para>在 <see cref="DropZoneFileDropBehavior"/> 基础上扩展支持<b>文件夹</b>：拖入的
    /// <c>.c</c> / <c>.h</c> 文件与文件夹路径一并通过 <see cref="Command"/> 传出（<c>string[]</c>），
    /// 由 ViewModel 负责递归展开文件夹为源码文件。</para>
    /// <para>使用方式：</para>
    /// <![CDATA[
    /// <Border AllowDrop="True">
    ///     <b:Interaction.Behaviors>
    ///         <behaviors:DropZoneSourceDropBehavior Command="{Binding DropSourcesCommand}" />
    ///     </b:Interaction.Behaviors>
    /// </Border>
    /// ]]>
    /// </summary>
    public class DropZoneSourceDropBehavior : Behavior<UIElement>
    {
        /// <summary>拖放完成时执行的命令，参数为筛选后的路径数组（string[]，含 .c/.h 文件与文件夹）。</summary>
        public static readonly DependencyProperty CommandProperty =
            DependencyProperty.Register(
                nameof(Command),
                typeof(ICommand),
                typeof(DropZoneSourceDropBehavior),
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
            AssociatedObject.Drop += OnDrop;
        }

        protected override void OnDetaching()
        {
            AssociatedObject.DragOver -= OnDragOver;
            AssociatedObject.Drop -= OnDrop;
            base.OnDetaching();
        }

        /// <summary>从拖拽数据中提取 .c/.h 文件与文件夹路径。</summary>
        private static string[]? GetAllowedPaths(IDataObject data)
        {
            if (!data.GetDataPresent(DataFormats.FileDrop)) return null;
            var files = data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length == 0) return null;

            return files
                .Where(f => Directory.Exists(f)
                            || f.EndsWith(".c", StringComparison.OrdinalIgnoreCase)
                            || f.EndsWith(".h", StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }

        private void OnDragOver(object sender, DragEventArgs e)
        {
            bool hasMatch = GetAllowedPaths(e.Data)?.Length > 0;
            e.Effects = hasMatch ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            var allowed = GetAllowedPaths(e.Data);
            if (allowed != null && allowed.Length > 0
                && Command != null && Command.CanExecute(allowed))
            {
                Command.Execute(allowed);
            }
            e.Handled = true;
        }
    }
}
