using System;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using Microsoft.Xaml.Behaviors;

namespace ToolKitHMI.Behaviors
{
    /// <summary>
    /// 拖拽区文件拖放行为：封装 DragOver + Drop 事件，
    /// 将拖入的指定扩展名文件路径数组通过 Command 传递给 ViewModel。
    ///
    /// 默认筛选 .h / .c 文件，可通过 <see cref="AllowedExtensions"/> 属性自定义。
    /// 使用方式：
    /// <![CDATA[
    /// <!-- 默认：C 头文件/源文件 -->
    /// <Border AllowDrop="True">
    ///     <b:Interaction.Behaviors>
    ///         <behaviors:DropZoneFileDropBehavior Command="{Binding DropFilesCommand}" />
    ///     </b:Interaction.Behaviors>
    /// </Border>
    ///
    /// <!-- 自定义：Excel 文件 -->
    /// <Border AllowDrop="True">
    ///     <b:Interaction.Behaviors>
    ///         <behaviors:DropZoneFileDropBehavior Command="{Binding DropFilesCommand}"
    ///                                              AllowedExtensions=".xlsx;.xls" />
    ///     </b:Interaction.Behaviors>
    /// </Border>
    /// ]]>
    /// </summary>
    public class DropZoneFileDropBehavior : Behavior<UIElement>
    {
        /// <summary>
        /// 拖放完成时执行的命令，参数为筛选后的文件路径数组（string[]）。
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

        /// <summary>
        /// 允许拖放的文件扩展名列表，用分号分隔，如 ".xlsx;.xls"。
        /// <para>默认值为 ".h;.c"（兼容旧行为）。</para>
        /// <para>比较时不区分大小写，自动补全缺失的点号。</para>
        /// </summary>
        public static readonly DependencyProperty AllowedExtensionsProperty =
            DependencyProperty.Register(
                nameof(AllowedExtensions),
                typeof(string),
                typeof(DropZoneFileDropBehavior),
                new PropertyMetadata(".h;.c"));

        /// <summary>允许拖放的文件扩展名列表，用分号分隔。</summary>
        public string AllowedExtensions
        {
            get => (string)GetValue(AllowedExtensionsProperty);
            set => SetValue(AllowedExtensionsProperty, value);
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

        /// <summary>
        /// 从拖拽数据中提取符合扩展名要求的文件列表。
        /// </summary>
        private string[]? GetAllowedFiles(IDataObject data)
        {
            if (!data.GetDataPresent(DataFormats.FileDrop)) return null;
            var files = data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length == 0) return null;

            // 解析允许的扩展名列表
            string? allowedRaw = AllowedExtensions;
            if (string.IsNullOrWhiteSpace(allowedRaw)) return files;

            var allowedExts = allowedRaw.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(ext =>
                {
                    ext = ext.Trim();
                    if (!ext.StartsWith(".")) ext = "." + ext;
                    return ext;
                })
                .ToArray();

            if (allowedExts.Length == 0) return files;

            return files
                .Where(f => allowedExts.Any(ext =>
                    f.EndsWith(ext, StringComparison.OrdinalIgnoreCase)))
                .ToArray();
        }

        private void OnDragOver(object sender, DragEventArgs e)
        {
            bool hasMatch = GetAllowedFiles(e.Data)?.Length > 0;
            e.Effects = hasMatch ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            var allowedFiles = GetAllowedFiles(e.Data);
            if (allowedFiles != null && allowedFiles.Length > 0
                && Command != null && Command.CanExecute(allowedFiles))
            {
                Command.Execute(allowedFiles);
            }
            e.Handled = true;
        }
    }
}
