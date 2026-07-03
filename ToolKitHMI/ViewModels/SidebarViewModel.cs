using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Navigation.Regions;
using ToolKitHMI.Constants;
using ToolKitHMI.Models;
using ToolKitHMI.Services;

namespace ToolKitHMI.ViewModels
{
    /// <summary>
    /// 侧边栏导航 ViewModel
    /// 负责菜单数据初始化、导航命令处理、侧边栏展开/折叠控制。
    /// </summary>
    public class SidebarViewModel : BindableBase
    {
        private readonly IRegionManager _regionManager;
        private readonly ILogService _log;
        private MenuItemModel? _selectedItem;
        private bool _isSidebarExpanded = false;

        public SidebarViewModel(IRegionManager regionManager, ILogService log)
        {
            _regionManager = regionManager;
            _log = log;

            // 初始化命令
            NavigateCommand = new DelegateCommand<MenuItemModel?>(OnNavigate);
            ToggleSidebarCommand = new DelegateCommand(ToggleSidebar);
            ToggleGroupCommand = new DelegateCommand<MenuItemModel?>(ToggleGroup);
            SelectItemCommand = new DelegateCommand<MenuItemModel?>(SelectItem);

            _log.Info($"[{nameof(SidebarViewModel)}] 初始化侧边栏导航");
            InitializeMenu();
        }

        /// <summary>菜单树（扁平分组 + 子项）</summary>
        public ObservableCollection<MenuItemModel> MenuItems { get; } = new();

        /// <summary>当前选中项</summary>
        public MenuItemModel? SelectedItem
        {
            get => _selectedItem;
            set
            {
                if (SetProperty(ref _selectedItem, value) && value != null && !value.IsGroup)
                {
                    OnNavigate(value);
                }
            }
        }

        /// <summary>侧边栏是否展开</summary>
        public bool IsSidebarExpanded
        {
            get => _isSidebarExpanded;
            set => SetProperty(ref _isSidebarExpanded, value);
        }

        /// <summary>导航命令 — 由 MenuItem 的 MouseLeftButtonDown 行为触发</summary>
        public ICommand NavigateCommand { get; }

        /// <summary>切换侧边栏展开/折叠</summary>
        public ICommand ToggleSidebarCommand { get; }

        /// <summary>切换分组展开/折叠</summary>
        public ICommand ToggleGroupCommand { get; }

        /// <summary>选中菜单项（由行为绑定触发）</summary>
        public ICommand SelectItemCommand { get; }

        #region 命令处理

        /// <summary>切换侧边栏展开/折叠状态</summary>
        private void ToggleSidebar()
        {
            IsSidebarExpanded = !IsSidebarExpanded;
            _log.Info($"侧边栏 {(IsSidebarExpanded ? "展开" : "折叠")}");
        }

        /// <summary>切换分组展开/折叠状态</summary>
        private void ToggleGroup(MenuItemModel? group)
        {
            if (group != null && group.IsGroup)
                group.IsExpanded = !group.IsExpanded;
        }

        /// <summary>选中菜单项并触发导航</summary>
        private void SelectItem(MenuItemModel? item)
        {
            if (item != null && !item.IsGroup)
                SelectedItem = item;
        }

        #endregion

        #region 菜单初始化

        /// <summary>
        /// 初始化菜单树结构。
        /// 每个菜单项通过 IsPersistent 属性控制页面生命周期：
        ///   - IsPersistent = true  → 持久化页面，切换时不销毁 ViewModel
        ///   - IsPersistent = false → 非持久化页面，切换时销毁 ViewModel
        /// </summary>
        private void InitializeMenu()
        {
            // ========== 数据监控分组 ==========
            MenuItems.Add(new MenuItemModel
            {
                Title = "输入采集输出控制",
                IsGroup = true,
                IsExpanded = true,
                Children =
                {
                    // INPUT采集驱动 — 持久化：需要持续采集数据，切换页面时不销毁
                    new MenuItemModel
                    {
                        Title = "INPUT",
                        IconKind = MenuIconType.FontIcon,
                        Icon = "\uE7B5",
                        TargetView = "InputDataView",
                        IsPersistent = true
                    },
                    // OUTPUT输出驱动 — 持久化：保留已加载的历史数据缓存
                    new MenuItemModel
                    {
                        Title = "OUTPUT",
                        IconKind = MenuIconType.FontIcon,
                        Icon = "\uE7B7",
                        TargetView = "OutputDataView",
                        IsPersistent = true
                    } ,
                    // ANALOG模拟采集 — 持久化：保留已加载的历史数据缓存
                    new MenuItemModel
                    {
                        Title = "ANALOG",
                        IconKind = MenuIconType.FontIcon,
                        Icon = "\uE974",
                        TargetView = "AnalogDataView",
                        IsPersistent = true
                    }
                }
            });

            // ========== 诊断工具分组 ==========
            MenuItems.Add(new MenuItemModel
            {
                Title = "通信工具",
                IsGroup = true,
                IsExpanded = true,
                Children =
                {
                    // CAN 工具 — 非持久化：轻量级工具，切换时销毁
                    new MenuItemModel
                    {
                        Title = "CAN",
                        IconKind = MenuIconType.FontIcon,
                        Icon = "\uE916",
                        TargetView = "CanToolView",
                        IsPersistent = false
                    },
                    // LIN 工具 — 非持久化：轻量级工具，切换时销毁
                    new MenuItemModel
                    {
                        Title = "LIN",
                        IconKind = MenuIconType.FontIcon,
                        Icon = "\uE805",
                        TargetView = "LinToolView",
                        IsPersistent = false
                    },
                    // SerialPort 工具 — 非持久化：轻量级工具，切换时销毁
                    new MenuItemModel
                    {
                        Title = "SerialPort",
                        IconKind = MenuIconType.FontIcon,
                        Icon = "\uE909",
                        TargetView = "LinToolView",
                        IsPersistent = false
                    },
                    // UDS 工具 — 非持久化：轻量级工具，切换时销毁
                    new MenuItemModel
                    {
                        Title = "UDS",
                        IconKind = MenuIconType.FontIcon,
                        Icon = "\uE840",
                        TargetView = "UdsToolView",
                        IsPersistent = false
                    }
                }
            });

            // ========== 系统配置分组 ==========
            MenuItems.Add(new MenuItemModel
            {
                Title = "系统配置",
                IsGroup = true,
                IsExpanded = true,
                Children =
                {
                    // 参数设置 — 非持久化：每次进入重新加载配置
                    new MenuItemModel
                    {
                        Title = "参数设置",
                        IconKind = MenuIconType.FontIcon,
                        Icon = "\uE713",
                        TargetView = "SettingsView",
                        IsPersistent = false
                    },
                    // HWA测试代码生成器 — 非持久化：每次进入重新加载配置
                    new MenuItemModel
                    {
                        Title = "枚举类型解析器",
                        IconKind = MenuIconType.FontIcon,
                        Icon = "\uE7B7",
                        TargetView = "HwaCodeGenerationView",
                        IsPersistent = false
                    },
                    // Excel解析器 — 非持久化：每次进入重新加载配置
                    new MenuItemModel
                    {
                        Title = "Excel解析器",
                        IconKind = MenuIconType.FontIcon,
                        Icon = "\uE86F",
                        TargetView = "ExcelParserView",
                        IsPersistent = false
                    } 
                }
            });

            // 默认选中第一项并导航
            var firstItem = MenuItems.SelectMany(g => g.Children).FirstOrDefault();
            if (firstItem != null)
            {
                firstItem.IsSelected = true;
                SelectedItem = firstItem;
                _log.Info($"默认选中: {firstItem.Title} (持久化={firstItem.IsPersistent})");
            }
        }

        #endregion

        #region 导航逻辑

        /// <summary>
        /// 执行 PRISM 导航到目标视图。
        /// 持久化页面通过 INavigationAware 控制生命周期，Region 会缓存其 View/ViewModel 实例。
        /// 非持久化页面在切换时会被销毁，下次进入重新创建。
        /// </summary>
        private void OnNavigate(MenuItemModel? item)
        {
            if (item == null || item.IsGroup || string.IsNullOrEmpty(item.TargetView))
                return;

            _log.Info($"导航到: {item.Title} ({item.TargetView}) [持久化={item.IsPersistent}]");

            // 更新所有菜单项的选中高亮状态
            foreach (var menuItem in MenuItems.SelectMany(g => g.Children))
            {
                menuItem.IsSelected = menuItem == item;
            }

            // 使用 PRISM 导航到目标视图
            // 持久化页面的 ViewModel 会被 Region 缓存，不会触发 Destruct()
            // 非持久化页面的 ViewModel 会在切换时触发 Destruct() 销毁
            _regionManager.RequestNavigate(RegionNames.ContentRegion, item.TargetView);
        }

        #endregion
    }
}