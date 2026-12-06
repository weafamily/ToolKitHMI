using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Allinone.Services.Uds.Common;

namespace Allinone.Views
{
    /// <summary>
    /// 破坏性 UDS 服务确认窗口（仅 UI 交互，无业务逻辑）。
    /// 默认焦点在“取消”，必须勾选风险确认后“确认执行”才可用。
    /// </summary>
    public sealed class UdsDestructiveActionWindow : Window
    {
        private readonly CheckBox _acknowledgement;
        private readonly Button _confirmButton;

        private UdsDestructiveActionWindow(UdsDestructiveActionInfo action)
        {
            Title = "危险操作确认";
            Width = 520;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Background = Brushes.White;

            var root = new StackPanel { Margin = new Thickness(20) };

            root.Children.Add(new TextBlock
            {
                Text = "危险操作确认",
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.DarkRed
            });

            root.Children.Add(new TextBlock
            {
                Text = action.ServiceName,
                Margin = new Thickness(0, 12, 0, 4),
                FontWeight = FontWeights.SemiBold
            });

            root.Children.Add(new TextBlock
            {
                Text = action.Warning,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });

            root.Children.Add(new TextBlock
            {
                Text = "请求预览",
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 4)
            });

            root.Children.Add(new TextBox
            {
                Text = action.RequestPreview,
                IsReadOnly = true,
                FontFamily = new FontFamily("Consolas"),
                Padding = new Thickness(6, 4, 6, 4),
                Background = new SolidColorBrush(Color.FromRgb(0xF5, 0xF5, 0xF5)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xCC)),
                BorderThickness = new Thickness(1)
            });

            _acknowledgement = new CheckBox
            {
                Content = "我已确认上述风险，并理解该操作可能不可恢复。",
                Margin = new Thickness(0, 14, 0, 0),
                IsChecked = false
            };
            _acknowledgement.Checked += OnAcknowledgementChanged;
            _acknowledgement.Unchecked += OnAcknowledgementChanged;
            root.Children.Add(_acknowledgement);

            var buttonPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 18, 0, 0)
            };

            var cancelButton = new Button
            {
                Content = "取消",
                Width = 90,
                IsCancel = true,
                Margin = new Thickness(0, 0, 8, 0)
            };
            cancelButton.Click += (_, _) => DialogResult = false;

            _confirmButton = new Button
            {
                Content = "确认执行",
                Width = 100,
                IsEnabled = false,
                IsDefault = false
            };
            _confirmButton.Click += (_, _) => DialogResult = true;

            buttonPanel.Children.Add(cancelButton);
            buttonPanel.Children.Add(_confirmButton);
            root.Children.Add(buttonPanel);

            Content = root;
            Loaded += (_, _) => cancelButton.Focus();
        }

        private void OnAcknowledgementChanged(object sender, RoutedEventArgs e)
            => _confirmButton.IsEnabled = _acknowledgement.IsChecked == true;

        /// <summary>
        /// 在 UI 线程展示确认窗口；返回 true 表示用户勾选风险并点击“确认执行”。
        /// 无 WPF Application（如无界面测试环境）时安全返回 false。
        /// </summary>
        public static bool Confirm(UdsDestructiveActionInfo action)
        {
            var application = Application.Current;
            if (application == null)
                return false;

            if (!application.Dispatcher.CheckAccess())
                return application.Dispatcher.Invoke(() => ShowCore(action));

            return ShowCore(action);
        }

        private static bool ShowCore(UdsDestructiveActionInfo action)
        {
            var window = new UdsDestructiveActionWindow(action);
            if (Application.Current?.MainWindow is { } owner && !ReferenceEquals(owner, window))
                window.Owner = owner;

            return window.ShowDialog() == true;
        }
    }
}
