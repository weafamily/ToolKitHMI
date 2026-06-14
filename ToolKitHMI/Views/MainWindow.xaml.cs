using System.Windows;
using ToolKitHMI.ViewModels;

namespace ToolKitHMI.Views
{
    public partial class MainWindow : Window
    {
        public MainWindow(MainWindowViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}