using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using System.Diagnostics;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Navigation.Regions;
using Allinone.Constants;
using Allinone.Models;
using Allinone.Services;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.ViewModels
{
    /// <summary>
    /// 侧边栏导航 ViewModel
    /// 负责菜单数据初始化、导航命令处理、侧边栏展开/折叠控制。
    /// </summary>
    public class SidebarViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime
    {
        private readonly IRegionManager _regionManager;
        private readonly ILogService _log;
        private MenuItemModel? _selectedItem;
        private bool _isSidebarExpanded = false;

        [Conditional("ENABLE_LOG_SIDEBAR")]
        private void LogDebug(string message) => _log.Debug(message);
        [Conditional("ENABLE_LOG_SIDEBAR")]
        private void LogInfo(string message) => _log.Info(message);
        [Conditional("ENABLE_LOG_SIDEBAR")]
        private void LogWarn(string message) => _log.Warn(message);
        private void LogError(string message) => _log.Error(message);
        private void LogError(Exception ex, string message) => _log.Error(ex, message);

        public SidebarViewModel(IRegionManager regionManager, ILogService log)
        {
            // P2-5：构造函数参数非空校验（AGENTS 2.4）
            _regionManager = regionManager ?? throw new ArgumentNullException(nameof(regionManager));
            _log = log ?? throw new ArgumentNullException(nameof(log));

            // 初始化命令
            ToggleSidebarCommand = new DelegateCommand(ToggleSidebar);
            ToggleGroupCommand = new DelegateCommand<MenuItemModel?>(ToggleGroup);
            SelectItemCommand = new DelegateCommand<MenuItemModel?>(SelectItem);

            LogInfo($"[{nameof(SidebarViewModel)}] 初始化侧边栏导航");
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
            LogInfo($"侧边栏 {(IsSidebarExpanded ? "展开" : "折叠")}");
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
        /// 注：IsPersistent 字段当前为设计意图标记，实际生命周期由各 ViewModel 的
        /// IsNavigationTarget 返回值决定（当前均返回 true，即所有页面均被 Region 缓存复用）。
        /// </summary>
        private void InitializeMenu()
        {
            

            // ========== 诊断工具分组 ==========
            MenuItems.Add(new MenuItemModel
            {
                Title = "通信工具",
                IsGroup = true,
                IsExpanded = true,
                Children =
                {
                    // CAN 工具 — 持久化
                    new MenuItemModel
                    {
                        Title = "CAN",
                        IconKind = MenuIconType.Image,
                        Icon = "/Allinone;component/Assets/canoe.png",
                        TargetView = "CanToolView",
                        IsPersistent = true
                    },
                    // UDS 工具 — 持久化
                    new MenuItemModel
                    {
                        Title = "UDS",
                        IconKind = MenuIconType.Image,
                        Icon = "/Allinone;component/Assets/iso.png",
                        TargetView = "UdsToolView",
                        IsPersistent = true
                    }
                }
            });

            // ========== 数据监控分组 ==========
            MenuItems.Add(new MenuItemModel
            {
                Title = "输入采集输出控制",
                IsGroup = true,
                IsExpanded = true,
                Children =
                {
                    // INPUT采集驱动 — 非持久化
                    new MenuItemModel
                    {
                        Title = "INPUT",
                        IconKind = MenuIconType.Image,
                        Icon = "/Allinone;component/Assets/input.png",
                        TargetView = "InputDataView",
                        IsPersistent = false
                    },
                    // OUTPUT输出驱动 — 非持久化
                    new MenuItemModel
                    {
                        Title = "OUTPUT",
                        IconKind = MenuIconType.Image,
                        Icon = "/Allinone;component/Assets/output.png",
                        TargetView = "OutputDataView",
                        IsPersistent = false
                    } ,
                    // ANALOG模拟采集 — 非持久化
                    new MenuItemModel
                    {
                        Title = "ANALOG",
                        IconKind = MenuIconType.Image,
                        Icon = "/Allinone;component/Assets/analog.png",
                        TargetView = "AnalogDataView",
                        IsPersistent = false
                    }
                }
            });

            // ========== 系统配置分组 ==========
            MenuItems.Add(new MenuItemModel
            {
                Title = "开发工具箱",
                IsGroup = true,
                IsExpanded = true,
                Children =
                {
                    // 参数设置 — 非持久化
                    new MenuItemModel
                    {
                        Title = "解析源代码导出JSON配置",
                        IconKind = MenuIconType.Image,
                        Icon = "/Allinone;component/Assets/json.png",
                        TargetView = "HwaJsonGenerationView",
                        IsPersistent = false
                    },
                    // HWA测试代码生成器 — 非持久化
                    new MenuItemModel
                    {
                        Title = "解析枚举成员生成测试代码",
                        IconKind = MenuIconType.Image,
                        Icon = "/Allinone;component/Assets/enum.png",
                        TargetView = "HwaCodeGenerationView",
                        IsPersistent = false
                    },
                    // Excel→Nvm信号提取 — 非持久化
                    new MenuItemModel
                    {
                        Title = "EPRM信号提取工具",
                        IconKind = MenuIconType.Image,
                        Icon = "/Allinone;component/Assets/xlsx.png",
                        TargetView = "Excel2NvmSignalView",
                        IsPersistent = false
                    },
                    // CDD模块信号拆分 + 源文件映射 — 非持久化
                    new MenuItemModel
                    {
                        Title = "CDD信号映射检查",
                        IconKind = MenuIconType.Image,
                        Icon = "/Allinone;component/Assets/check.png",
                        TargetView = "CddSignalMappingView",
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
                LogInfo($"默认选中: {firstItem.Title} (持久化={firstItem.IsPersistent})");
            }
        }

        #endregion

        #region 导航逻辑

        /// <summary>
        /// 执行 PRISM 导航到目标视图。
        /// 当前所有页面通过 IsNavigationTarget=true 被 Region 缓存复用，
        /// 切换页面不会销毁 ViewModel 实例。
        /// </summary>
        private void OnNavigate(MenuItemModel? item)
        {
            if (item == null || item.IsGroup || string.IsNullOrEmpty(item.TargetView))
                return;

            LogInfo($"导航到: {item.Title} ({item.TargetView}) [持久化={item.IsPersistent}]");

            // 更新所有菜单项的选中高亮状态
            foreach (var menuItem in MenuItems.SelectMany(g => g.Children))
            {
                menuItem.IsSelected = menuItem == item;
            }

            // 使用 PRISM 导航到目标视图，通过回调捕获导航失败并记录日志
            _regionManager.RequestNavigate(RegionNames.ContentRegion, item.TargetView, result =>
            {
                // Prism 9.0: INavigationResult 属性为 Success / Exception（非 Result / Error）
                if (result == null || !result.Success)
                {
                    var error = result?.Exception?.Message ?? "未知原因";
                    LogError($"导航失败: {item.TargetView} — {error}");
                }
            });
        }

        #endregion

        // ──────────────────────────────────────────────────────────────── INavigationAware

        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            LogDebug($"[{nameof(SidebarViewModel)}] OnNavigatedTo");
        }

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;

        public void OnNavigatedFrom(NavigationContext navigationContext)
        {
            LogDebug($"[{nameof(SidebarViewModel)}] OnNavigatedFrom");
        }

        // ──────────────────────────────────────────────────────────────── IRegionMemberLifetime

        /// <summary>侧边栏随应用生命周期持续存在，不随导航销毁</summary>
        public bool KeepAlive => true;

        // ──────────────────────────────────────────────────────────────── IDestructible

        public void Destroy()
        {
            // 侧边栏无 Timer/CTS/订阅需清理，Destroy 为空实现满足接口契约
            LogDebug($"[{nameof(SidebarViewModel)}] Destroy");
        }
    }
}