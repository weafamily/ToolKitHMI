using System.Collections.ObjectModel;
using Prism.Mvvm;

namespace ToolKitHMI.Models
{
    /// <summary>图标类型</summary>
    public enum MenuIconType
    {
        /// <summary>Path Geometry 数据</summary>
        Geometry,
        /// <summary>图片路径（pack:// 或相对路径）</summary>
        Image,
        /// <summary>字体图标（Segoe MDL2 Assets 等）</summary>
        FontIcon
    }

    /// <summary>
    /// 侧边栏菜单项模型
    /// </summary>
    public class MenuItemModel : BindableBase
    {
        private bool _isSelected;
        private bool _isExpanded = true;

        /// <summary>菜单标题</summary>
        public string Title { get; set; } = string.Empty;

        /// <summary>图标类型</summary>
        public MenuIconType IconKind { get; set; } = MenuIconType.FontIcon;

        /// <summary>图标数据（Geometry 路径 / 图片 URI / 字体字符）</summary>
        public string? Icon { get; set; }

        /// <summary>PRISM 导航目标视图名称</summary>
        public string? TargetView { get; set; }

        /// <summary>是否为分组标题（不可点击导航）</summary>
        public bool IsGroup { get; set; }

        /// <summary>当前项是否高亮选中</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        /// <summary>分组是否展开</summary>
        public bool IsExpanded
        {
            get => _isExpanded;
            set => SetProperty(ref _isExpanded, value);
        }

        /// <summary>子菜单集合</summary>
        public ObservableCollection<MenuItemModel> Children { get; set; } = new();

        /// <summary>
        /// 是否为持久化页面。
        /// true  — 切换视图时不销毁（保留 ViewModel 实例和资源），适用于需要持续运行或缓存数据的页面（如实时监控）。
        /// false — 切换视图时销毁，下次进入重新创建，适用于轻量级或一次性页面（如设置页）。
        /// 默认 false。
        /// </summary>
        public bool IsPersistent { get; set; }
    }
}