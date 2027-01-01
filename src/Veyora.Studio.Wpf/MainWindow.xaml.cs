using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.Studio.Wpf
{
    /// <summary>
    /// Veyora Vision Studio 主窗口代码后置：仅处理窗口框体（自绘标题栏、最小化/最大化/关闭、关闭前脏状态确认）、
    /// 分区比例与分隔条拖拽、分类悬停浮层的打开/延时关闭与快捷键等视图交互；
    /// 业务状态与工程操作全部由 <see cref="StudioWindowViewModel"/> 承载。
    /// </summary>
    public partial class MainWindow : Window
    {
        private readonly DispatcherTimer _toolFlyoutCloseTimer;
        private StudioWindowViewModel _viewModel;

        /// <summary>使用工作台视图模型初始化主窗口。</summary>
        public MainWindow(StudioWindowViewModel viewModel)
        {
            InitializeComponent();
            _toolFlyoutCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
            _toolFlyoutCloseTimer.Tick += OnToolFlyoutCloseTimerTick;
            DataContextChanged += OnDataContextChanged;
            Closed += OnWindowClosed;
            DataContext = viewModel;
        }

        /// <summary>当前绑定的工作台视图模型（测试与宿主只读使用）。</summary>
        public StudioWindowViewModel ViewModel => _viewModel;

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_viewModel != null)
            {
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            }

            _viewModel = e.NewValue as StudioWindowViewModel;
            if (_viewModel != null)
            {
                _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            }

            ApplySplitRatio();
        }

        private void OnWindowClosed(object sender, EventArgs e)
        {
            _toolFlyoutCloseTimer.Stop();
            if (_viewModel != null)
            {
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            }
        }

        private void OnViewModelPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(StudioWindowViewModel.SplitRatio))
            {
                ApplySplitRatio();
            }
        }

        private void ApplySplitRatio()
        {
            if (_viewModel == null)
            {
                return;
            }

            double ratio = Math.Max(
                StudioCanvasMetrics.MinSplitRatio,
                Math.Min(StudioCanvasMetrics.MaxSplitRatio, _viewModel.SplitRatio));
            FlowColumn.Width = new GridLength(ratio, GridUnitType.Star);
            RightColumn.Width = new GridLength(1.0 - ratio, GridUnitType.Star);
        }

        private void SyncSplitRatioFromColumns()
        {
            if (_viewModel == null)
            {
                return;
            }

            double flow = FlowColumn.ActualWidth;
            double right = RightColumn.ActualWidth;
            double total = flow + right;
            if (total > 0.0)
            {
                _viewModel.SetSplitRatio(flow / total);
            }
        }

        private void OnSplitterDragCompleted(object sender, DragCompletedEventArgs e)
        {
            SyncSplitRatioFromColumns();
        }

        private void OnSplitterKeyUp(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Left || e.Key == Key.Right)
            {
                SyncSplitRatioFromColumns();
            }
        }

        private void OnSplitterMouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (_viewModel != null)
            {
                _viewModel.ResetSplitCommand.Execute(null);
            }

            e.Handled = true;
        }

        private void OnWindowClosing(object sender, CancelEventArgs e)
        {
            if (_viewModel != null && !_viewModel.TryClose())
            {
                e.Cancel = true;
            }
        }

        private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_viewModel == null || e.Key != Key.Escape)
            {
                return;
            }

            if (_viewModel.IsParameterPopupVisible)
            {
                _viewModel.CloseParameterPopup();
                e.Handled = true;
            }
            else if (_viewModel.IsToolFlyoutOpen)
            {
                _viewModel.CloseToolFlyout();
                e.Handled = true;
            }
        }

        private void OnMinimizeClick(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void OnMaximizeRestoreClick(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void OnWindowStateChanged(object sender, EventArgs e)
        {
            if (MaxRestoreIcon != null)
            {
                MaxRestoreIcon.IconKey = WindowState == WindowState.Maximized ? "Restore" : "Maximize";
            }
        }

        private void OnExitMenuClick(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void OnRailButtonMouseEnter(object sender, MouseEventArgs e)
        {
            if (_viewModel == null)
            {
                return;
            }

            var element = sender as FrameworkElement;
            var category = element != null ? element.Tag as ToolCategoryViewModel : null;
            if (category == null)
            {
                return;
            }

            _toolFlyoutCloseTimer.Stop();
            _viewModel.OpenToolFlyout(category);
        }

        private void OnRailButtonMouseLeave(object sender, MouseEventArgs e)
        {
            ScheduleToolFlyoutClose();
        }

        private void OnToolFlyoutMouseEnter(object sender, MouseEventArgs e)
        {
            _toolFlyoutCloseTimer.Stop();
        }

        private void OnToolFlyoutMouseLeave(object sender, MouseEventArgs e)
        {
            ScheduleToolFlyoutClose();
        }

        private void ScheduleToolFlyoutClose()
        {
            if (_viewModel == null)
            {
                return;
            }

            _toolFlyoutCloseTimer.Stop();
            _toolFlyoutCloseTimer.Start();
        }

        private void OnToolFlyoutCloseTimerTick(object sender, EventArgs e)
        {
            _toolFlyoutCloseTimer.Stop();
            if (_viewModel != null)
            {
                _viewModel.CloseToolFlyout();
            }
        }
    }
}
