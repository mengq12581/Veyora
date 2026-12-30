using System;
using System.Windows;
using System.Windows.Controls;

using Veyora.Station6418.Wpf.ViewModels.Statistics;

namespace Veyora.Station6418.Wpf.Views.Statistics
{
    /// <summary>
    /// 生产统计页视图：纯 XAML 布局、4 张 KPI 卡、固定 6 个 TabItem 虚拟化 DataGrid 与导出进度条；
    /// Code-behind 仅负责宿主窗口关闭时释放 ViewModel，不含任何统计计算或写盘逻辑。
    /// </summary>
    public partial class StatisticsView : UserControl, IDisposable
    {
        private Window _hostWindow;
        private bool _disposed;

        /// <summary>初始化生产统计页。</summary>
        public StatisticsView()
        {
            InitializeComponent();
            Loaded += OnLoaded;
        }

        /// <summary>是否已执行终态释放。</summary>
        public bool IsDisposed
        {
            get { return _disposed; }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Loaded -= OnLoaded;
            DetachHostWindow();

            StatisticsViewModel vm = DataContext as StatisticsViewModel;
            if (vm != null)
            {
                vm.Dispose();
            }
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            Window window = Window.GetWindow(this);
            if (ReferenceEquals(window, _hostWindow))
            {
                return;
            }

            DetachHostWindow();
            _hostWindow = window;
            if (_hostWindow != null)
            {
                _hostWindow.Closed += OnHostWindowClosed;
            }
        }

        private void OnHostWindowClosed(object sender, EventArgs e)
        {
            Dispose();
        }

        private void DetachHostWindow()
        {
            if (_hostWindow != null)
            {
                _hostWindow.Closed -= OnHostWindowClosed;
                _hostWindow = null;
            }
        }
    }
}
