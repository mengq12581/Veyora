using System;
using System.Windows;
using System.Windows.Controls;

using Veyora.Station6418.Wpf.ViewModels.History;
using Veyora.Wpf.Common.Canvas;

namespace Veyora.Station6418.Wpf.Views.History
{
    /// <summary>
    /// 历史追溯页视图：纯 XAML 布局与绑定，Code-behind 仅负责焦点外生命周期适配：
    /// 宿主窗口关闭时释放双 <see cref="VisionCanvasControl"/> 画布与 ViewModel 快照，
    /// 不执行任何查询调度、指标计算或文件访问。
    /// </summary>
    public partial class HistoryView : UserControl, IDisposable
    {
        private VisionCanvasControl _preCanvas;
        private VisionCanvasControl _postCanvas;
        private Window _hostWindow;
        private bool _disposed;

        /// <summary>初始化历史追溯页。</summary>
        public HistoryView()
        {
            InitializeComponent();
            _preCanvas = FindName("PreCanvas") as VisionCanvasControl;
            _postCanvas = FindName("PostCanvas") as VisionCanvasControl;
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

            VisionCanvasControl pre = _preCanvas ?? (FindName("PreCanvas") as VisionCanvasControl);
            VisionCanvasControl post = _postCanvas ?? (FindName("PostCanvas") as VisionCanvasControl);
            _preCanvas = null;
            _postCanvas = null;
            if (pre != null)
            {
                pre.Dispose();
            }

            if (post != null)
            {
                post.Dispose();
            }

            HistoryViewModel vm = DataContext as HistoryViewModel;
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
