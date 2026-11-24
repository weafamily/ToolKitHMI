using System.Collections.ObjectModel;
using Prism.Mvvm;

namespace Allinone.Models
{
    /// <summary>
    /// 侧边栏菜单项模型
    /// </summary>
    public class MenuItemModel : BindableBase
    {
        private bool _isSelected;
        private bool _isExpanded = true;
        private int _openCount;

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

        /// <summary>页面被成功打开的次数（图标左上角角标数据源，0 时角标隐藏）</summary>
        public int OpenCount
        {
            get => _openCount;
            set => SetProperty(ref _openCount, value);
        }

        /// <summary>子菜单集合</summary>
        public ObservableCollection<MenuItemModel> Children { get; set; } = new();
    }
}