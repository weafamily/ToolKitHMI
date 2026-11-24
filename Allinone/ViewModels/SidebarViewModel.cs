using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Navigation.Regions;
using Allinone.Constants;
using Allinone.Models;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.ViewModels
{
    /// <summary>
    /// 侧边栏导航 ViewModel
    /// 负责菜单数据初始化、导航命令处理、侧边栏展开/折叠控制。
    /// <para>
    /// 首次导航不在构造函数内执行：视图加载后由 <see cref="InitializeCommand"/> 触发，
    /// 避免依赖 Region 创建时序，并允许纯单测直接驱动。
    /// </para>
    /// </summary>
    public class SidebarViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime
    {
        private readonly IRegionManager _regionManager;
        private readonly ILogService _log;
        private MenuItemModel? _selectedItem;
        private bool _isSidebarExpanded = false;
        private bool _isInitialized;
        private string _navigationError = string.Empty;

        private void LogDebug(string message) => _log.Debug(message);
        private void LogInfo(string message) => _log.Info(message);
        private void LogWarn(string message) => _log.Warn(message);
        private void LogError(string message) => _log.Error(message);

        /// <summary>构造侧边栏 ViewModel：仅构建菜单，不发起导航</summary>
        public SidebarViewModel(IRegionManager regionManager, ILogService log)
        {
            // 构造函数参数非空校验
            _regionManager = regionManager ?? throw new ArgumentNullException(nameof(regionManager));
            _log = log ?? throw new ArgumentNullException(nameof(log));

            // 初始化命令
            ToggleSidebarCommand = new DelegateCommand(ToggleSidebar);
            ToggleGroupCommand = new DelegateCommand<MenuItemModel?>(ToggleGroup);
            SelectItemCommand = new DelegateCommand<MenuItemModel?>(SelectItem);
            InitializeCommand = new DelegateCommand(Initialize);

            LogInfo($"[{nameof(SidebarViewModel)}] 初始化侧边栏导航");
            InitializeMenu();
        }

        /// <summary>菜单树（扁平分组 + 子项）</summary>
        public ObservableCollection<MenuItemModel> MenuItems { get; } = new();

        /// <summary>
        /// 当前选中项（外部只读）。
        /// 变更由 <see cref="SelectItemCommand"/> 驱动，setter 不再触发导航。
        /// </summary>
        public MenuItemModel? SelectedItem
        {
            get => _selectedItem;
            private set => SetProperty(ref _selectedItem, value);
        }

        /// <summary>导航失败提示文本（空串表示无错误）</summary>
        public string NavigationError
        {
            get => _navigationError;
            private set
            {
                if (SetProperty(ref _navigationError, value))
                    RaisePropertyChanged(nameof(HasNavigationError));
            }
        }

        /// <summary>是否存在导航失败提示</summary>
        public bool HasNavigationError => !string.IsNullOrEmpty(NavigationError);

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

        /// <summary>视图加载后执行首次导航（幂等：重复触发只生效一次）</summary>
        public ICommand InitializeCommand { get; }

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
                SelectAndNavigate(item);
        }

        /// <summary>首次导航：默认选中第一个子项（仅执行一次）</summary>
        private void Initialize()
        {
            if (_isInitialized)
                return;

            _isInitialized = true;

            var firstItem = MenuItems.SelectMany(group => group.Children).FirstOrDefault();
            if (firstItem == null)
            {
                LogWarn("菜单为空，跳过默认导航");
                return;
            }

            LogInfo($"默认选中: {firstItem.Title} ({firstItem.TargetView})");
            SelectAndNavigate(firstItem);
        }

        #endregion

        #region 菜单初始化

        /// <summary>
        /// 初始化菜单树结构。
        /// 页面生命周期由各目标 ViewModel 的 <see cref="IRegionMemberLifetime.KeepAlive"/> 决定，
        /// 侧边栏仅承载导航入口，不参与页面缓存/销毁策略。
        /// </summary>
        private void InitializeMenu()
        {
            // ========== 通信工具分组 ==========
            MenuItems.Add(new MenuItemModel
            {
                Title = "通信工具",
                IsGroup = true,
                IsExpanded = true,
                Children =
                {
                    // CAN 页面 KeepAlive=true（常驻）
                    new MenuItemModel
                    {
                        Title = "CAN调试",
                        IconKind = MenuIconType.Image,
                        Icon = "/Allinone;component/Assets/canoe.png",
                        TargetView = "CanToolView"
                    },
                    // UDS 页面 KeepAlive=true（常驻）
                    new MenuItemModel
                    {
                        Title = "UDS诊断",
                        IconKind = MenuIconType.Image,
                        Icon = "/Allinone;component/Assets/iso.png",
                        TargetView = "UdsToolView"
                    }
                }
            });

            // ========== 输入采集输出控制分组 ==========
            MenuItems.Add(new MenuItemModel
            {
                Title = "输入采集输出控制",
                IsGroup = true,
                IsExpanded = true,
                Children =
                {
                    // INPUT 页面 KeepAlive=false（离开即销毁）
                    new MenuItemModel
                    {
                        Title = "INPUT",
                        IconKind = MenuIconType.Image,
                        Icon = "/Allinone;component/Assets/input.png",
                        TargetView = "InputDataView"
                    },
                    // OUTPUT 页面 KeepAlive=false（离开即销毁）
                    new MenuItemModel
                    {
                        Title = "OUTPUT",
                        IconKind = MenuIconType.Image,
                        Icon = "/Allinone;component/Assets/output.png",
                        TargetView = "OutputDataView"
                    },
                    // ANALOG 页面 KeepAlive=false（离开即销毁）
                    new MenuItemModel
                    {
                        Title = "ANALOG",
                        IconKind = MenuIconType.Image,
                        Icon = "/Allinone;component/Assets/analog.png",
                        TargetView = "AnalogDataView"
                    }
                }
            });

            // ========== 开发工具箱分组 ==========
            MenuItems.Add(new MenuItemModel
            {
                Title = "开发工具箱",
                IsGroup = true,
                IsExpanded = true,
                Children =
                {
                    // 解析源代码导出 JSON 配置 — KeepAlive=false
                    new MenuItemModel
                    {
                        Title = "解析源代码导出JSON文件",
                        IconKind = MenuIconType.Image,
                        Icon = "/Allinone;component/Assets/json.png",
                        TargetView = "HwaJsonGenerationView"
                    },
                    // 解析枚举成员生成测试代码 — KeepAlive=false
                    new MenuItemModel
                    {
                        Title = "生成IO测试代码",
                        IconKind = MenuIconType.Image,
                        Icon = "/Allinone;component/Assets/enum.png",
                        TargetView = "HwaCodeGenerationView"
                    },
                    // EPRM 信号Mapping工具 — KeepAlive=false
                    new MenuItemModel
                    {
                        Title = "EPRM接口自动Mapping",
                        IconKind = MenuIconType.Image,
                        Icon = "/Allinone;component/Assets/xlsx.png",
                        TargetView = "EprmSignalMappingView"
                    },
                    // 模块信号拆分 + 源文件映射 — KeepAlive=false
                    new MenuItemModel
                    {
                        Title = "RTE接口映射检查",
                        IconKind = MenuIconType.Image,
                        Icon = "/Allinone;component/Assets/check.png",
                        TargetView = "CddSignalMappingView"
                    }
                }
            });
        }

        #endregion

        #region 导航逻辑

        /// <summary>
        /// 选中并导航到目标视图。
        /// 先更新高亮再发起导航；失败时回滚到上一选中项并写入 <see cref="NavigationError"/>。
        /// </summary>
        /// <param name="item">目标子项（非分组且 TargetView 非空）</param>
        private void SelectAndNavigate(MenuItemModel item)
        {
            if (ReferenceEquals(_selectedItem, item))
                return;

            var targetView = item.TargetView!;

            var previousItem = _selectedItem;
            if (previousItem != null)
                previousItem.IsSelected = false;

            item.IsSelected = true;
            SelectedItem = item;
            NavigationError = string.Empty;

            LogInfo($"导航到: {item.Title} ({targetView})");

            _regionManager.RequestNavigate(RegionNames.ContentRegion, targetView, result =>
            {
                if (result is { Success: true })
                {
                    // 仅成功打开才累计次数：失败回滚不计入角标
                    item.OpenCount++;
                    return;
                }

                var error = result?.Exception?.Message ?? "未知原因";
                LogError($"导航失败: {targetView} — {error}");

                // 用户已在回调前切换到其他页时不回滚，避免旧回调覆盖新选中状态
                if (!ReferenceEquals(_selectedItem, item))
                    return;

                item.IsSelected = false;
                if (previousItem != null)
                    previousItem.IsSelected = true;
                SelectedItem = previousItem;
                NavigationError = $"无法打开「{item.Title}」：{error}";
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
