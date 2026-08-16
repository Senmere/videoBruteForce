using System.Windows;

namespace videoBruteForce.UI
{
    /// <summary>
    /// MainWindow 代码后置：仅负责绑定 ViewModel，XAML 已承载全部 UI。
    /// </summary>
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();
            DataContext = new MainWindowViewModel();
        }
    }
}
