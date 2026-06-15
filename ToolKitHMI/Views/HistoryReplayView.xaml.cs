using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ToolKitHMI.ViewModels;

namespace ToolKitHMI.Views
{
    /// <summary>
    /// HistoryReplayView — C 头文件枚举解析工具
    /// Code-behind 仅处理 WPF 拖拽事件（纯 UI 职责），业务逻辑委托给 ViewModel
    /// </summary>
    public partial class HistoryReplayView : UserControl
    {
        public HistoryReplayView()
        {
            InitializeComponent();

            // 注册拖拽事件（AllowDrop 在 XAML 中已设置为 True）
            DragOver  += OnDragOver;
            Drop      += OnDrop;
        }

        // ------------------------------------------------------------------ 拖拽处理

        private void OnDragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                bool hasH = files?.Any(f => f.EndsWith(".h", System.StringComparison.OrdinalIgnoreCase)) == true;
                e.Effects = hasH ? DragDropEffects.Copy : DragDropEffects.None;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }

            e.Handled = true;
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;

            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            string? hFile = files?.FirstOrDefault(f =>
                f.EndsWith(".h", System.StringComparison.OrdinalIgnoreCase));

            if (hFile != null && DataContext is HistoryReplayViewModel vm)
                vm.LoadFile(hFile);

            e.Handled = true;
        }

        // ------------------------------------------------------------------ 点击拖拽区 → 触发浏览文件

        private void DropZone_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (DataContext is HistoryReplayViewModel vm)
                vm.BrowseFileCommand.Execute();
        }
    }
}
