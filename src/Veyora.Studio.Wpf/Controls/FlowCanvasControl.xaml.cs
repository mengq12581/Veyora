using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.Studio.Wpf.Controls
{
    /// <summary>
    /// 流程画布代码后置：仅处理画布缩放/平移、节点拖拽、参数浮窗拖动与边界夹取等视图交互，
    /// 全部业务状态与文档写入均委托给 <see cref="StudioWindowViewModel"/>。
    /// </summary>
    public partial class FlowCanvasControl : UserControl
    {
        private StudioWindowViewModel _viewModel;

        private FlowNodeViewModel _dragNode;
        private FrameworkElement _nodeCapture;
        private Point _dragStartPoint;
        private double _dragOriginX;
        private double _dragOriginY;
        private bool _isDraggingNode;

        private bool _isPanArmed;
        private bool _isPanning;
        private Point _panStartPoint;
        private double _panOriginOffsetX;
        private double _panOriginOffsetY;

        private bool _isPopupDragArmed;
        private Point _popupDragStartPoint;
        private double _popupDragOriginX;
        private double _popupDragOriginY;

        /// <summary>初始化流程画布控件。</summary>
        public FlowCanvasControl()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            // 控件卸载时已退订 ViewModel；重新挂载到视觉树后必须按当前 DataContext 重新订阅，否则缩放/拖动/浮窗夹取全部失效。
            AttachViewModel(DataContext as StudioWindowViewModel);
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (IsLoaded)
            {
                AttachViewModel(e.NewValue as StudioWindowViewModel);
            }
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            DetachViewModel();
        }

        private void AttachViewModel(StudioWindowViewModel viewModel)
        {
            if (ReferenceEquals(_viewModel, viewModel))
            {
                return;
            }

            DetachViewModel();
            _viewModel = viewModel;
            if (_viewModel != null)
            {
                _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            }
        }

        private void DetachViewModel()
        {
            if (_viewModel != null)
            {
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
                _viewModel = null;
            }

            EndNodeDrag(false);
            EndPan(false);
            EndPopupDrag();
        }

        private void OnViewModelPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(StudioWindowViewModel.IsParameterPopupVisible) && _viewModel != null && _viewModel.IsParameterPopupVisible)
            {
                // 等布局完成后再按真实浮窗尺寸夹取到画布可见范围内。
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(ClampPopupIntoHost));
            }
        }

        private void OnHostSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_viewModel != null && _viewModel.IsParameterPopupVisible)
            {
                ClampPopupIntoHost();
            }
        }

        private void ClampPopupIntoHost()
        {
            if (_viewModel == null || !_viewModel.IsParameterPopupVisible)
            {
                return;
            }

            double popupWidth = PopupBorder.ActualWidth > 0 ? PopupBorder.ActualWidth : 340.0;
            double popupHeight = PopupBorder.ActualHeight > 0 ? PopupBorder.ActualHeight : 320.0;
            _viewModel.MoveParameterPopup(_viewModel.ParameterPopupX, _viewModel.ParameterPopupY, HostGrid.ActualWidth, HostGrid.ActualHeight, popupWidth, popupHeight);
        }

        #region 画布平移与缩放

        private void OnHostMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_viewModel == null)
            {
                return;
            }

            // 节点与浮窗已在预览事件中处理并标记 Handled，此处只会收到空白画布点击。
            _isPanArmed = true;
            _isPanning = false;
            _panStartPoint = e.GetPosition(HostGrid);
            _panOriginOffsetX = _viewModel.ViewportOffsetX;
            _panOriginOffsetY = _viewModel.ViewportOffsetY;
            HostGrid.CaptureMouse();
            e.Handled = true;
        }

        private void OnHostMouseMove(object sender, MouseEventArgs e)
        {
            if (_viewModel == null || !_isPanArmed || e.LeftButton != MouseButtonState.Pressed)
            {
                return;
            }

            Point current = e.GetPosition(HostGrid);
            double deltaX = current.X - _panStartPoint.X;
            double deltaY = current.Y - _panStartPoint.Y;
            if (!_isPanning && (Math.Abs(deltaX) > 3.0 || Math.Abs(deltaY) > 3.0))
            {
                _isPanning = true;
            }

            if (_isPanning)
            {
                _viewModel.SetViewportLive(_panOriginOffsetX + deltaX, _panOriginOffsetY + deltaY, _viewModel.ViewportZoom);
            }
        }

        private void OnHostMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_viewModel == null || !_isPanArmed)
            {
                return;
            }

            bool wasPanning = _isPanning;
            EndPan(true);
            if (wasPanning)
            {
                _viewModel.CommitViewport(_viewModel.ViewportOffsetX, _viewModel.ViewportOffsetY, _viewModel.ViewportZoom);
            }
            else
            {
                _viewModel.ClearSelectionCommand.Execute(null);
            }

            e.Handled = true;
        }

        private void EndPan(bool releaseCapture)
        {
            if (releaseCapture && HostGrid.IsMouseCaptured)
            {
                HostGrid.ReleaseMouseCapture();
            }

            _isPanArmed = false;
            _isPanning = false;
        }

        private void OnHostMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_viewModel == null || e.Delta == 0)
            {
                return;
            }

            Point pointer = e.GetPosition(HostGrid);
            double oldZoom = _viewModel.ViewportZoom;
            double factor = e.Delta > 0 ? 1.1 : 1.0 / 1.1;
            double newZoom = Math.Max(StudioCanvasMetrics.MinZoom, Math.Min(StudioCanvasMetrics.MaxZoom, oldZoom * factor));
            if (Math.Abs(newZoom - oldZoom) < 1e-6)
            {
                e.Handled = true;
                return;
            }

            double worldX = (pointer.X - _viewModel.ViewportOffsetX) / oldZoom;
            double worldY = (pointer.Y - _viewModel.ViewportOffsetY) / oldZoom;
            double newOffsetX = pointer.X - worldX * newZoom;
            double newOffsetY = pointer.Y - worldY * newZoom;
            _viewModel.CommitViewport(newOffsetX, newOffsetY, newZoom);
            e.Handled = true;
        }

        #endregion

        #region 节点选择、双击与拖动

        private void OnNodePreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_viewModel == null)
            {
                return;
            }

            var element = sender as FrameworkElement;
            var node = element != null ? element.DataContext as FlowNodeViewModel : null;
            if (node == null)
            {
                return;
            }

            if (e.ClickCount == 2)
            {
                _viewModel.OpenParameterPopup(node);
                e.Handled = true;
                return;
            }

            EndPan(false);
            _dragNode = node;
            _nodeCapture = element;
            _dragStartPoint = e.GetPosition(HostGrid);
            _dragOriginX = node.X;
            _dragOriginY = node.Y;
            _isDraggingNode = false;
            element.CaptureMouse();
            e.Handled = true;
        }

        private void OnNodeMouseMove(object sender, MouseEventArgs e)
        {
            if (_viewModel == null || _dragNode == null || e.LeftButton != MouseButtonState.Pressed)
            {
                return;
            }

            Point current = e.GetPosition(HostGrid);
            double deltaX = current.X - _dragStartPoint.X;
            double deltaY = current.Y - _dragStartPoint.Y;
            if (!_isDraggingNode && (Math.Abs(deltaX) > 3.0 || Math.Abs(deltaY) > 3.0))
            {
                _isDraggingNode = true;
            }

            if (_isDraggingNode)
            {
                double zoom = Math.Max(0.01, _viewModel.ViewportZoom);
                _viewModel.DragNode(_dragNode, _dragOriginX + deltaX / zoom, _dragOriginY + deltaY / zoom);
            }

            e.Handled = true;
        }

        private void OnNodePreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_viewModel == null || _dragNode == null)
            {
                return;
            }

            bool wasDragging = _isDraggingNode;
            FlowNodeViewModel node = _dragNode;
            EndNodeDrag(true);
            if (wasDragging)
            {
                _viewModel.CommitNodePosition(node);
            }
            else
            {
                _viewModel.SelectNode(node);
            }

            e.Handled = true;
        }

        private void EndNodeDrag(bool releaseCapture)
        {
            if (releaseCapture && _nodeCapture != null && _nodeCapture.IsMouseCaptured)
            {
                _nodeCapture.ReleaseMouseCapture();
            }

            _nodeCapture = null;
            _dragNode = null;
            _isDraggingNode = false;
        }

        #endregion

        #region 参数浮窗拖动

        private void OnPopupHeaderMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_viewModel == null || !_viewModel.IsParameterPopupVisible)
            {
                return;
            }

            if (IsWithinButton(e.OriginalSource as DependencyObject))
            {
                // 让标题栏内的关闭按钮正常接收点击，不启动浮窗拖动。
                return;
            }

            _isPopupDragArmed = true;
            _popupDragStartPoint = e.GetPosition(HostGrid);
            _popupDragOriginX = _viewModel.ParameterPopupX;
            _popupDragOriginY = _viewModel.ParameterPopupY;
            if (sender is FrameworkElement)
            {
                ((FrameworkElement)sender).CaptureMouse();
            }

            e.Handled = true;
        }

        private void OnPopupBodyMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // 阻止参数浮窗内的点击冒泡到画布空白区（避免误触发平移或取消节点选择）；按钮点击已由 ButtonBase 自行处理。
            if (e.Handled)
            {
                return;
            }

            e.Handled = true;
        }

        private static bool IsWithinButton(DependencyObject source)
        {
            DependencyObject current = source;
            while (current != null)
            {
                if (current is System.Windows.Controls.Primitives.ButtonBase)
                {
                    return true;
                }

                current = System.Windows.Media.VisualTreeHelper.GetParent(current);
            }

            return false;
        }

        private void OnPopupHeaderMouseMove(object sender, MouseEventArgs e)
        {
            if (_viewModel == null || !_isPopupDragArmed || e.LeftButton != MouseButtonState.Pressed)
            {
                return;
            }

            Point current = e.GetPosition(HostGrid);
            double newX = _popupDragOriginX + (current.X - _popupDragStartPoint.X);
            double newY = _popupDragOriginY + (current.Y - _popupDragStartPoint.Y);
            double popupWidth = PopupBorder.ActualWidth > 0 ? PopupBorder.ActualWidth : 340.0;
            double popupHeight = PopupBorder.ActualHeight > 0 ? PopupBorder.ActualHeight : 320.0;
            _viewModel.MoveParameterPopup(newX, newY, HostGrid.ActualWidth, HostGrid.ActualHeight, popupWidth, popupHeight);
            e.Handled = true;
        }

        private void OnPopupHeaderMouseUp(object sender, MouseButtonEventArgs e)
        {
            EndPopupDrag();
            e.Handled = true;
        }

        private void EndPopupDrag()
        {
            if (Mouse.Captured is FrameworkElement)
            {
                ((FrameworkElement)Mouse.Captured).ReleaseMouseCapture();
            }

            _isPopupDragArmed = false;
        }

        #endregion
    }
}
