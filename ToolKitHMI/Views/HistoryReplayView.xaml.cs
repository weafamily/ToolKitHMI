using System.Windows.Controls;

namespace ToolKitHMI.Views
{
    /// <summary>
    /// HistoryReplayView — C 头文件枚举解析工具
    /// 交互逻辑已全部迁移至 XAML 中的 Microsoft.Xaml.Behaviors 行为，
    /// 业务逻辑位于 HistoryReplayViewModel；此处仅保留分部类初始化入口。
    /// </summary>
    public partial class HistoryReplayView : UserControl
    {
        public HistoryReplayView()
        {
            InitializeComponent();
        }
    }
}
