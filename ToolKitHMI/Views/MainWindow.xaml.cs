using System.Windows;
using System.Windows.Interop;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.ViewModels;

namespace ToolKitHMI.Views
{
    public partial class MainWindow : Window
    {
        private readonly IHardwareDeviceMonitor _deviceMonitor;

        public MainWindow(MainWindowViewModel viewModel, IHardwareDeviceMonitor deviceMonitor)
        {
            InitializeComponent();
            DataContext = viewModel;
            _deviceMonitor = deviceMonitor ?? throw new System.ArgumentNullException(nameof(deviceMonitor));
        }

        // 纯 UI 句柄挂接（13.4 允许）：窗口句柄创建后将设备热插拔监视器挂接到窗口过程。
        // 监视器单例由 DI 注入；业务逻辑（重扫描）在 CanToolViewModel 订阅 DeviceChanged 中处理。
        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var handle = new WindowInteropHelper(this).Handle;
            if (HwndSource.FromHwnd(handle) is HwndSource source)
            {
                _deviceMonitor.Attach(source);
            }
        }
    }
}