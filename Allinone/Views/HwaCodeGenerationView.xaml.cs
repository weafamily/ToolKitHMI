using System.Windows.Controls;

namespace Allinone.Views
{
    /// <summary>
    /// HwaCodeGenerationView — C 头文件枚举解析工具（AGENTS 13.5：纯 MVVM 绑定）。
    /// 拖拽区 I/O 交互在 XAML 中通过 Behavior 绑定 DropFilesCommand 处理；
    /// 右侧 CAN ID 配置面板常驻展开，宽度经 GridSplitter 鼠标拖拽调节。
    /// 本 code-behind 仅保留 InitializeComponent()。
    /// </summary>
    public partial class HwaCodeGenerationView : UserControl
    {
        public HwaCodeGenerationView()
        {
            InitializeComponent();
        }
    }
}
