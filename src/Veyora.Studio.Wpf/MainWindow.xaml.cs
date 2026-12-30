using System.Windows;

using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.Studio.Wpf
{
    /// <summary>
    /// Veyora 工程师编辑端主窗口代码后置（严守 MVVM 边界，不承载业务逻辑）。
    /// </summary>
    public partial class MainWindow : Window
    {
        /// <summary>
        /// 初始化 Studio 主窗口并绑定默认视图模型。
        /// </summary>
        public MainWindow()
        {
            InitializeComponent();
            DataContext = new StudioWindowViewModel();
        }
    }
}
