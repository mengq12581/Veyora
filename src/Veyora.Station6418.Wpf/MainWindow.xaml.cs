using System.Windows;

using Veyora.Station6418.Wpf.ViewModels;

namespace Veyora.Station6418.Wpf
{
    /// <summary>
    /// 6418 产线操作端主窗口代码后置（严守 MVVM 边界，不承载业务逻辑）。
    /// </summary>
    public partial class MainWindow : Window
    {
        /// <summary>
        /// 初始化主窗口并绑定默认视图模型。
        /// </summary>
        public MainWindow()
        {
            InitializeComponent();
            DataContext = new MainWindowViewModel();
        }
    }
}
