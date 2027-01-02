using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

using Veyora.Studio.Wpf.Editing.Drop;
using Veyora.Studio.Wpf.Editing.Links;
using Veyora.Studio.Wpf.Editing.Nodes;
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

        private FlowNodeViewModel _linkSourceNode;
        private FrameworkElement _linkCapture;
        private bool _isLinkDragging;
        private string _linkCueCachedFromKey;
        private string _linkCueCachedToKey;
        private StudioLinkPrecheckResult _linkCueCachedPrecheck;
        private bool _linkCueHasCache;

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
            SetDropCue(false, false);
            HideLinkCue();
        }

        // B-2.0 总装：参数编辑浮窗主体已替换为 OperatorEditorHostControl（绑定视图模型 ActiveEditorHost），
        // 外层 PopupBorder 保留标题栏拖动与 ClampPopupIntoHost() 边界夹取。

        /// <summary>Esc 取消进行中的手动连线拖拽（由主窗口快捷键转发）；无进行中的连线拖拽时返回 false。</summary>
        public bool TryCancelActiveLinkDrag()
        {
            if (!_isLinkDragging && _linkSourceNode == null)
            {
                return false;
            }

            CancelLinkDrag(true);
            if (_viewModel != null)
            {
                _viewModel.ReportLinkCancelled("已取消手动连线（Esc）");
            }

            return true;
        }

        /// <summary>
        /// 把画布控件坐标系的点换算为流程画布宿主网格坐标，并附带宿主当前尺寸与当前流程视口参数；
        /// 仅做视图坐标采集，世界坐标换算与内外判定由纯逻辑 <see cref="DropPointMapper"/> 完成。
        /// 宿主网格尚未创建时返回 false。
        /// </summary>
        public bool TryGetDropSurface(Point pointRelativeToCanvas, out DropSurface surface)
        {
            surface = default(DropSurface);
            if (HostGrid == null)
            {
                return false;
            }

            Point hostPoint = TranslatePoint(pointRelativeToCanvas, HostGrid);
            double offsetX = 0.0;
            double offsetY = 0.0;
            double zoom = 1.0;
            if (_viewModel != null)
            {
                offsetX = _viewModel.ViewportOffsetX;
                offsetY = _viewModel.ViewportOffsetY;
                zoom = _viewModel.ViewportZoom;
            }

            surface = new DropSurface(
                hostPoint.X,
                hostPoint.Y,
                HostGrid.ActualWidth,
                HostGrid.ActualHeight,
                offsetX,
                offsetY,
                zoom);
            return true;
        }

        /// <summary>显示或隐藏工具卡拖入落点提示：画布外隐藏；画布内按当前工程是否允许创建区分强调/警告两态。</summary>
        public void SetDropCue(bool isInsideCanvas, bool isDropAllowed)
        {
            if (DropCueBorder == null)
            {
                return;
            }

            if (!isInsideCanvas)
            {
                DropCueBorder.Visibility = Visibility.Collapsed;
                return;
            }

            DropCueBorder.BorderBrush = (Brush)FindResource(isDropAllowed ? "Studio.Brush.Accent" : "Studio.Brush.Warn");
            DropCueBorder.Background = (Brush)FindResource(isDropAllowed ? "Studio.Brush.AccentDim" : "Studio.Brush.WarnDim");
            DropCueText.Text = isDropAllowed
                ? "释放以在当前流程创建节点（Esc 取消）"
                : "当前工程不可编辑，无法创建节点（Esc 取消）";
            DropCueBorder.Visibility = Visibility.Visible;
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

            EndNodeDrag(false, true);
            EndPan(false);
            EndPopupDrag();
            CancelLinkDrag(false);
            HideLinkCue();
        }

        private void OnViewModelPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            bool visibilityChanged = e.PropertyName == nameof(StudioWindowViewModel.IsParameterPopupVisible);
            bool hostChanged = e.PropertyName == nameof(StudioWindowViewModel.ActiveEditorHost);
            if ((visibilityChanged || hostChanged) && _viewModel != null && _viewModel.IsParameterPopupVisible)
            {
                // 等布局完成后再按真实浮窗尺寸夹取到画布可见范围内（切换编辑会话后浮窗尺寸也会变化）。
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(ClampPopupIntoHost));
            }
        }

        private void OnPopupEditorHostCloseRequested(object sender, EventArgs e)
        {
            // 内嵌编辑器宿主控件（Esc / 取消）统一交由视图模型经协调器执行脏草稿确认与零脏写关闭。
            if (_viewModel != null)
            {
                _viewModel.RequestCloseActiveEditor();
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

            if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
            {
                // Shift + 拖动节点：开始手动连线手势（源节点 → 目标节点），释放时经视图模型预检并确认顺序调整。
                TryBeginLinkDrag(node, element);
                e.Handled = true;
                return;
            }

            if (e.ClickCount == 2)
            {
                _viewModel.OpenParameterPopup(node);
                e.Handled = true;
                return;
            }

            TryBeginNodeDrag(node, element, () => e.GetPosition(HostGrid));
            e.Handled = true;
        }

        /// <summary>
        /// 开始普通节点拖动：先清理其它手势，再尝试获取鼠标捕获；捕获失败时只选中节点，不进入拖动状态（不写入拖拽残留）。
        /// 真实鼠标路径与离屏回归共用同一入口，捕获结果完全以 <see cref="UIElement.CaptureMouse"/> 返回值为准。
        /// </summary>
        internal bool TryBeginNodeDrag(FlowNodeViewModel node, FrameworkElement element, Func<Point> pointerPositionProvider)
        {
            if (_viewModel == null || node == null || element == null)
            {
                return false;
            }

            EndPan(false);
            EndLinkDragIfAny(true);
            EndNodeDrag(true, true);
            if (!element.CaptureMouse())
            {
                // 捕获失败时只完成选中，不写入 _dragNode/_nodeCapture，避免残留拖拽态在后续鼠标事件中被误提交。
                _viewModel.SelectNode(node);
                return false;
            }

            Point startPoint = pointerPositionProvider != null ? pointerPositionProvider() : new Point(0.0, 0.0);
            BeginNodeDragState(node, element, startPoint);
            return true;
        }

        /// <summary>已获得鼠标捕获（或离屏回归直接建立状态）后写入节点拖动状态；调用方负责保证之前的手势已清理。</summary>
        internal void BeginNodeDragState(FlowNodeViewModel node, FrameworkElement element, Point pointerPosition)
        {
            _dragNode = node;
            _nodeCapture = element;
            _dragStartPoint = pointerPosition;
            _dragOriginX = node.X;
            _dragOriginY = node.Y;
            _isDraggingNode = false;
        }

        /// <summary>
        /// 开始 Shift 手动连线拖动：先清理其它手势并选中源节点，再尝试获取鼠标捕获；
        /// 捕获失败时只保留选中并隐藏提示，不进入连线状态（不留下 _linkSourceNode/_isLinkDragging 残留）。
        /// </summary>
        internal bool TryBeginLinkDrag(FlowNodeViewModel node, FrameworkElement element)
        {
            if (_viewModel == null || node == null || element == null)
            {
                return false;
            }

            EndPan(false);
            EndNodeDrag(true, true);
            EndLinkDragIfAny(true);
            _viewModel.SelectNode(node);
            if (!element.CaptureMouse())
            {
                // 捕获失败时不得进入连线拖拽态，否则残留的 _linkSourceNode/_isLinkDragging 会吞掉后续鼠标事件或误触发连线。
                HideLinkCue();
                return false;
            }

            BeginLinkDragState(node, element);
            return true;
        }

        /// <summary>已获得鼠标捕获（或离屏回归直接建立状态）后写入连线拖动状态并显示提示层。</summary>
        internal void BeginLinkDragState(FlowNodeViewModel node, FrameworkElement element)
        {
            _linkSourceNode = node;
            _linkCapture = element;
            _isLinkDragging = true;
            ResetLinkPrecheckCache();
            UpdateLinkCue(null);
        }

        private void OnNodeMouseMove(object sender, MouseEventArgs e)
        {
            if (_isLinkDragging && _linkSourceNode != null)
            {
                if (e.LeftButton != MouseButtonState.Pressed)
                {
                    CancelLinkDrag(false);
                    if (_viewModel != null)
                    {
                        _viewModel.ReportLinkCancelled("已取消手动连线（按键已松开）");
                    }

                    e.Handled = true;
                    return;
                }

                UpdateLinkCue(FindNodeAt(e.GetPosition(HostGrid)));
                e.Handled = true;
                return;
            }

            if (_viewModel == null || _dragNode == null || e.LeftButton != MouseButtonState.Pressed)
            {
                return;
            }

            UpdateNodeDrag(e.GetPosition(HostGrid));
            e.Handled = true;
        }

        /// <summary>
        /// 按指针位置更新进行中的节点拖动：位移超过阈值后进入拖动并通过视图模型实时移动节点（不写文档、不标脏）。
        /// 真实鼠标移动与离屏回归共用；指针位置由调用方按宿主网格坐标给出。
        /// </summary>
        internal void UpdateNodeDrag(Point current)
        {
            if (_viewModel == null || _dragNode == null)
            {
                return;
            }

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
        }

        private void OnNodePreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_isLinkDragging && _linkSourceNode != null)
            {
                FlowNodeViewModel source = _linkSourceNode;
                FlowNodeViewModel target = FindNodeAt(e.GetPosition(HostGrid));
                CancelLinkDrag(true);
                if (_viewModel != null)
                {
                    if (target != null && !ReferenceEquals(source, target))
                    {
                        _viewModel.RequestLinkNodes(source, target);
                    }
                    else
                    {
                        _viewModel.ReportLinkCancelled(target == null
                            ? "已取消手动连线（未落在目标节点上）"
                            : "已取消手动连线（源与目标相同）");
                    }
                }

                e.Handled = true;
                return;
            }

            if (_viewModel == null || _dragNode == null)
            {
                return;
            }

            CompleteNodeDragGesture(true);
            e.Handled = true;
        }

        /// <summary>
        /// 完成进行中的节点拖动/按下手势：先清理状态与捕获，再按是否真正拖动提交布局或仅选中节点。
        /// 真实鼠标抬起与离屏回归共用；无活动拖动时不做任何事。
        /// </summary>
        internal void CompleteNodeDragGesture(bool releaseCapture)
        {
            if (_viewModel == null || _dragNode == null)
            {
                return;
            }

            bool wasDragging = _isDraggingNode;
            FlowNodeViewModel node = _dragNode;
            EndNodeDrag(releaseCapture);
            if (wasDragging)
            {
                _viewModel.CommitNodePosition(node);
            }
            else
            {
                _viewModel.SelectNode(node);
            }
        }

        private void OnNodeLostMouseCapture(object sender, MouseEventArgs e)
        {
            HandleNodeCaptureLost(sender as FrameworkElement);
        }

        /// <summary>
        /// 节点元素丢失鼠标捕获时的真实处理逻辑：进行中的连线拖动立即取消并清提示；进行中的节点拖动回滚到按下前原点并清理状态。
        /// 两者均不写文档、不标脏；真实 WPF LostMouseCapture 事件与离屏回归均进入本入口。
        /// </summary>
        internal void HandleNodeCaptureLost(FrameworkElement source)
        {
            if (_isLinkDragging && ReferenceEquals(source, _linkCapture))
            {
                CancelLinkDrag(false);
                if (_viewModel != null)
                {
                    _viewModel.ReportLinkCancelled("已取消手动连线（丢失鼠标捕获）");
                }

                return;
            }

            if (_dragNode != null && ReferenceEquals(source, _nodeCapture))
            {
                // 节点拖动中途丢失捕获（窗口切换/外部抢占）：取消本次拖动并恢复原位，清理残留拖拽态，避免后续鼠标事件误提交未确认位移。
                FlowNodeViewModel interrupted = _dragNode;
                bool wasDragging = _isDraggingNode;
                double originX = _dragOriginX;
                double originY = _dragOriginY;
                EndNodeDrag(false);
                if (wasDragging && interrupted != null)
                {
                    interrupted.X = originX;
                    interrupted.Y = originY;
                }
            }
        }

        private void OnNodePreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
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

            EndPan(false);
            EndNodeDrag(true, true);
            EndLinkDragIfAny(true);
            _viewModel.SelectNode(node);
            NodeEditMenu menu = _viewModel.BuildNodeContextMenu(node);
            if (menu == null || menu.Items.Count == 0)
            {
                e.Handled = true;
                return;
            }

            ContextMenu contextMenu = BuildNodeContextMenu(node, menu);
            contextMenu.PlacementTarget = element;
            contextMenu.Placement = PlacementMode.MousePoint;
            contextMenu.IsOpen = true;
            e.Handled = true;
        }

        private void EndNodeDrag(bool releaseCapture, bool rollbackMovedNode = false)
        {
            // 先清状态再释放捕获：ReleaseMouseCapture 会同步触发 LostMouseCapture，避免重入时把正常释放误判为丢失捕获而回滚位置。
            FrameworkElement capture = _nodeCapture;
            FlowNodeViewModel node = _dragNode;
            bool wasDragging = _isDraggingNode;
            double originX = _dragOriginX;
            double originY = _dragOriginY;
            _nodeCapture = null;
            _dragNode = null;
            _isDraggingNode = false;
            if (rollbackMovedNode && wasDragging && node != null)
            {
                // R-03：非典型序列中断（开始新手势/右键/卸载等）统一回滚已移动坐标到按下前原点，不写文档不标脏。
                node.X = originX;
                node.Y = originY;
            }

            if (releaseCapture && capture != null && capture.IsMouseCaptured)
            {
                capture.ReleaseMouseCapture();
            }
        }

        private ContextMenu BuildNodeContextMenu(FlowNodeViewModel node, NodeEditMenu menu)
        {
            var contextMenu = new ContextMenu
            {
                Style = TryFindResource("Studio.ContextMenuStyle") as Style,
                Background = (Brush)FindResource("Studio.Brush.PopupBg"),
                BorderBrush = (Brush)FindResource("Studio.Brush.LineStrong"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(4),
                Foreground = (Brush)FindResource("Studio.Brush.Text")
            };
            var itemStyle = TryFindResource("Studio.SubMenuItemStyle") as Style;
            for (int i = 0; i < menu.Items.Count; i++)
            {
                NodeEditMenuItem model = menu.Items[i];
                if (model == null)
                {
                    continue;
                }

                var item = new MenuItem
                {
                    Header = model.Label,
                    IsEnabled = model.IsAvailable,
                    Style = itemStyle
                };
                if (!model.IsAvailable && !string.IsNullOrWhiteSpace(model.UnavailableReason))
                {
                    item.ToolTip = model.UnavailableReason;
                }

                if (model.IsAvailable && model.Request != null)
                {
                    // 捕获本次菜单项的快照（含剪贴板）与目标节点；点击时交给视图模型统一执行与刷新。
                    NodeEditMenuItem capturedItem = model;
                    FlowNodeViewModel capturedNode = node;
                    item.Click += (clickSender, clickArgs) =>
                    {
                        if (_viewModel != null)
                        {
                            _viewModel.RequestNodeEdit(capturedNode, capturedItem);
                        }
                    };
                }

                contextMenu.Items.Add(item);
            }

            return contextMenu;
        }

        private void EndLinkDragIfAny(bool releaseCapture)
        {
            if (_isLinkDragging || _linkSourceNode != null)
            {
                CancelLinkDrag(releaseCapture);
            }
        }

        private void CancelLinkDrag(bool releaseCapture)
        {
            FrameworkElement capture = _linkCapture;
            _isLinkDragging = false;
            _linkSourceNode = null;
            _linkCapture = null;
            ResetLinkPrecheckCache();
            if (releaseCapture && capture != null && capture.IsMouseCaptured)
            {
                capture.ReleaseMouseCapture();
            }

            HideLinkCue();
        }

        private void ResetLinkPrecheckCache()
        {
            _linkCueCachedFromKey = null;
            _linkCueCachedToKey = null;
            _linkCueCachedPrecheck = null;
            _linkCueHasCache = false;
        }

        private static string GetLinkCacheKey(FlowNodeViewModel node)
        {
            if (node == null)
            {
                return string.Empty;
            }

            return node.NodeId.Length > 0 ? node.NodeId : node.Name;
        }

        private FlowNodeViewModel FindNodeAt(Point hostPoint)
        {
            if (HostGrid == null)
            {
                return null;
            }

            var hit = HostGrid.InputHitTest(hostPoint) as DependencyObject;
            while (hit != null)
            {
                var element = hit as FrameworkElement;
                FlowNodeViewModel node = element != null ? element.DataContext as FlowNodeViewModel : null;
                if (node == null)
                {
                    var contentElement = hit as FrameworkContentElement;
                    if (contentElement != null)
                    {
                        node = contentElement.DataContext as FlowNodeViewModel;
                    }
                }

                if (node != null && _viewModel != null && _viewModel.Nodes.Contains(node))
                {
                    return node;
                }

                hit = GetParentSafely(hit);
            }

            return null;
        }

        private static DependencyObject GetParentSafely(DependencyObject current)
        {
            if (current is Visual || current is Visual3D)
            {
                return VisualTreeHelper.GetParent(current);
            }

            if (current is FrameworkContentElement)
            {
                // InputHitTest 可能命中 Run/Inline 等非 Visual 的 FrameworkContentElement：必须走逻辑树，直接 VisualTreeHelper.GetParent 会抛 InvalidOperationException。
                return LogicalTreeHelper.GetParent(current);
            }

            return null;
        }

        private void UpdateLinkCue(FlowNodeViewModel target)
        {
            if (LinkCueBorder == null || LinkCueText == null)
            {
                return;
            }

            if (!_isLinkDragging || _linkSourceNode == null)
            {
                HideLinkCue();
                return;
            }

            if (target == null)
            {
                ShowLinkCue(true, "手动连线：按住 Shift 拖到目标节点后释放（Esc 取消）");
                return;
            }

            if (ReferenceEquals(target, _linkSourceNode))
            {
                ShowLinkCue(true, "手动连线：请拖到另一节点（不能连接自身，Esc 取消）");
                return;
            }

            // S-07：同一拖拽内按 (源节点键, 目标节点键) 缓存最近一次预检结果，避免每次 MouseMove 重复全流程预检。
            string fromKey = GetLinkCacheKey(_linkSourceNode);
            string toKey = GetLinkCacheKey(target);
            StudioLinkPrecheckResult precheck;
            if (_linkCueHasCache
                && string.Equals(_linkCueCachedFromKey, fromKey, StringComparison.Ordinal)
                && string.Equals(_linkCueCachedToKey, toKey, StringComparison.Ordinal))
            {
                precheck = _linkCueCachedPrecheck;
            }
            else
            {
                precheck = _viewModel != null ? _viewModel.PreviewLinkNodes(_linkSourceNode, target) : null;
                _linkCueCachedFromKey = fromKey;
                _linkCueCachedToKey = toKey;
                _linkCueCachedPrecheck = precheck;
                _linkCueHasCache = true;
            }

            if (precheck == null)
            {
                // 预检异常已在视图模型转为显式 Rejected(PrecheckFailed)，这里 null 只代表当前工程不可编辑或节点已不在当前流程。
                string reason = _viewModel != null && !_viewModel.CanEdit
                    ? "当前工程不可编辑"
                    : "节点不在当前流程或不可预检";
                ShowLinkCue(false, "手动连线：" + reason + "，无法建立连线（Esc 取消）");
                return;
            }

            if (!precheck.CanApply)
            {
                string reason = string.IsNullOrWhiteSpace(precheck.ErrorMessage) ? precheck.ErrorCode : precheck.ErrorMessage;
                ShowLinkCue(false, "不可连线：" + reason);
                return;
            }

            if (precheck.Plan == null || precheck.Plan.IsNoOp)
            {
                ShowLinkCue(true, "「" + target.Name + "」已紧随「" + _linkSourceNode.Name + "」之后，无需调整执行顺序");
                return;
            }

            ShowLinkCue(true, "松开后把「" + target.Name + "」移到「" + _linkSourceNode.Name + "」之后（会改变执行顺序，需确认；Esc 取消）");
        }

        private void ShowLinkCue(bool isAllowed, string text)
        {
            if (LinkCueBorder == null || LinkCueText == null)
            {
                return;
            }

            LinkCueBorder.BorderBrush = (Brush)FindResource(isAllowed ? "Studio.Brush.Accent" : "Studio.Brush.Warn");
            LinkCueBorder.Background = (Brush)FindResource(isAllowed ? "Studio.Brush.AccentDim" : "Studio.Brush.WarnDim");
            LinkCueText.Text = text ?? string.Empty;
            LinkCueBorder.Visibility = Visibility.Visible;
        }

        private void HideLinkCue()
        {
            if (LinkCueBorder != null)
            {
                LinkCueBorder.Visibility = Visibility.Collapsed;
            }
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
