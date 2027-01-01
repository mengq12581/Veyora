using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

using Veyora.Studio.Wpf.Editing.Drop;
using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.Studio.Wpf
{
    /// <summary>
    /// Veyora Vision Studio 主窗口代码后置：仅处理窗口框体（自绘标题栏、最小化/最大化/关闭、关闭前脏状态确认）、
    /// 分区比例与分隔条拖拽、分类悬停浮层的打开/延时关闭、工具卡拖入的指针跟踪与预览、Esc 取消与快捷键等视图交互；
    /// 业务状态与工程操作全部由 <see cref="StudioWindowViewModel"/> 承载，工具卡拖入的校验与节点创建
    /// 全部委托给纯逻辑 <see cref="ToolDropController"/> / <see cref="ToolNodeCreationService"/>。
    /// </summary>
    public partial class MainWindow : Window
    {
        private readonly DispatcherTimer _toolFlyoutCloseTimer;
        private readonly ToolDropController _toolDropController;
        private StudioWindowViewModel _viewModel;
        private FrameworkElement _pressedToolCard;
        private ToolCardViewModel _pressedTool;

        /// <summary>使用工作台视图模型初始化主窗口（工具卡拖入使用真实平台目录构造节点创建服务）。</summary>
        public MainWindow(StudioWindowViewModel viewModel)
            : this(viewModel, new ToolNodeCreationService(StudioAppComposition.LoadPlatformToolDescriptors()))
        {
        }

        /// <summary>使用指定节点创建服务初始化主窗口（集成或测试可注入由真实平台目录构造的服务）。</summary>
        public MainWindow(StudioWindowViewModel viewModel, ToolNodeCreationService dropService)
        {
            if (dropService == null)
            {
                throw new ArgumentNullException(nameof(dropService));
            }

            InitializeComponent();
            NodeCreationService = dropService;
            _toolDropController = new ToolDropController(dropService);
            _toolDropController.DragStarted += OnToolDragStarted;
            _toolDropController.DragMoved += OnToolDragMoved;
            _toolDropController.DropCompleted += OnToolDropCompleted;
            _toolDropController.DropRejected += OnToolDropRejected;
            _toolDropController.DragCanceled += OnToolDragCanceled;

            _toolFlyoutCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
            _toolFlyoutCloseTimer.Tick += OnToolFlyoutCloseTimerTick;
            DataContextChanged += OnDataContextChanged;
            Closed += OnWindowClosed;
            DataContext = viewModel;
        }

        /// <summary>当前绑定的工作台视图模型（测试与宿主只读使用）。</summary>
        public StudioWindowViewModel ViewModel => _viewModel;

        /// <summary>节点创建服务（真实平台目录默认参数 + 永久 ID + studio.layout 布局），供集成层复用同一业务入口。</summary>
        public ToolNodeCreationService NodeCreationService { get; }

        /// <summary>
        /// 工具卡在画布内成功释放并创建节点后触发：强类型结果携带新建节点、真实目录描述、归属流程与落点坐标，
        /// 供集成层同步 <see cref="StudioWindowViewModel"/>（加入节点视图模型、刷新脏状态/计数/日志并选中新节点）。
        /// </summary>
        public event EventHandler<ToolNodeDropEventArgs> ToolNodeDropped;

        /// <summary>工具卡在画布内释放但被只读保护、工程状态、当前流程或工具目录校验拒绝时触发，文档未被修改。</summary>
        public event EventHandler<ToolNodeDropEventArgs> ToolNodeDropRejected;

        /// <summary>工具卡拖拽被 Esc、画布外释放、丢失捕获或未超过拖动阈值取消时触发，文档未被修改。</summary>
        public event EventHandler<ToolDragCanceledEventArgs> ToolCardDragCanceled;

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
            if (_toolDropController.IsActive)
            {
                _toolDropController.Cancel(ToolDragCancelReason.Aborted);
            }

            _toolDropController.DragStarted -= OnToolDragStarted;
            _toolDropController.DragMoved -= OnToolDragMoved;
            _toolDropController.DropCompleted -= OnToolDropCompleted;
            _toolDropController.DropRejected -= OnToolDropRejected;
            _toolDropController.DragCanceled -= OnToolDragCanceled;
            ReleasePressedToolCard();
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
            if (_toolDropController.IsActive)
            {
                // 关闭前先取消进行中的拖拽并释放鼠标捕获，避免关闭确认框弹出时仍占用鼠标。
                _toolDropController.Cancel(ToolDragCancelReason.Aborted);
            }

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

            if (_toolDropController.IsActive)
            {
                // Esc 优先取消进行中的工具卡拖拽，不关闭工具浮层或参数浮窗。
                _toolDropController.Cancel(ToolDragCancelReason.Escape);
                e.Handled = true;
                return;
            }

            if (FlowCanvas != null && FlowCanvas.TryCancelActiveLinkDrag())
            {
                // Esc 取消进行中的手动连线拖拽，不关闭参数浮窗或工具浮层。
                e.Handled = true;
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
            if (_toolDropController.IsActive)
            {
                return;
            }

            ScheduleToolFlyoutClose();
        }

        private void OnToolFlyoutMouseEnter(object sender, MouseEventArgs e)
        {
            _toolFlyoutCloseTimer.Stop();
        }

        private void OnToolFlyoutMouseLeave(object sender, MouseEventArgs e)
        {
            if (_toolDropController.IsActive)
            {
                // 拖拽期间鼠标移出浮层是正常过程：保持浮层可见与卡片捕获，待拖拽结束后再关闭。
                return;
            }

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
            if (_toolDropController.IsActive)
            {
                return;
            }

            if (_viewModel != null)
            {
                _viewModel.CloseToolFlyout();
            }
        }

        #region 工具卡拖入创建节点（拖拽态与取消语义由 ToolDropController 决定）

        private void OnToolCardPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_viewModel == null || _toolDropController.IsActive || e.ChangedButton != MouseButton.Left)
            {
                return;
            }

            var element = sender as FrameworkElement;
            var card = element != null ? element.DataContext as ToolCardViewModel : null;
            if (element == null || card == null)
            {
                return;
            }

            DropSurface startSurface;
            if (!TryGetDropSurface(e.GetPosition(FlowCanvas), out startSurface))
            {
                return;
            }

            if (!element.CaptureMouse())
            {
                return;
            }

            if (!_toolDropController.BeginDrag(card.ToolTypeId, startSurface))
            {
                element.ReleaseMouseCapture();
                return;
            }

            _toolFlyoutCloseTimer.Stop();
            _pressedToolCard = element;
            _pressedTool = card;
            e.Handled = true;
        }

        private void OnToolCardPreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (_viewModel == null || _pressedTool == null || !_toolDropController.IsActive)
            {
                return;
            }

            if (e.LeftButton != MouseButtonState.Pressed)
            {
                // 按键已松开却未收到抬起事件（如被系统吞掉）：按丢失捕获取消，绝不创建节点。
                _toolDropController.Cancel(ToolDragCancelReason.LostMouseCapture);
                return;
            }

            DropSurface surface;
            if (!TryGetDropSurface(e.GetPosition(FlowCanvas), out surface))
            {
                return;
            }

            _toolDropController.Move(surface);
            if (_toolDropController.IsDragging)
            {
                UpdateToolDragGhostPosition(e.GetPosition(RootGrid));
            }

            e.Handled = true;
        }

        private void OnToolCardPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_pressedTool == null || !_toolDropController.IsActive)
            {
                return;
            }

            DropSurface surface;
            if (!TryGetDropSurface(e.GetPosition(FlowCanvas), out surface))
            {
                _toolDropController.Cancel(ToolDragCancelReason.Aborted);
                e.Handled = true;
                return;
            }

            var session = _viewModel != null ? _viewModel.Session : null;
            var selectedFlow = _viewModel != null ? _viewModel.SelectedFlow : null;
            var currentFlow = selectedFlow != null ? selectedFlow.Flow : null;
            try
            {
                _toolDropController.Complete(surface, session, currentFlow);
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                // 输入事件入口兜底：意外异常不得击穿 Dispatcher；先恢复拖拽视觉与鼠标捕获，再显式报告失败并刷新脏状态。
                EndToolDragVisual();
                if (_viewModel != null)
                {
                    _viewModel.ReportFailure("工具卡拖入处理失败", ex);
                }
            }

            e.Handled = true;
        }

        private void OnToolCardLostMouseCapture(object sender, MouseEventArgs e)
        {
            if (_toolDropController.IsActive)
            {
                _toolDropController.Cancel(ToolDragCancelReason.LostMouseCapture);
            }
        }

        private void OnToolDragStarted(object sender, ToolDragEventArgs e)
        {
            if (_pressedTool != null)
            {
                ToolDragGhostIcon.IconKey = _pressedTool.IconKey;
                ToolDragGhostTitle.Text = _pressedTool.DisplayName;
            }

            ToolDragGhost.Visibility = Visibility.Visible;
            UpdateToolDragHint(e.IsInsideCanvas);
        }

        private void OnToolDragMoved(object sender, ToolDragEventArgs e)
        {
            UpdateToolDragHint(e.IsInsideCanvas);
        }

        private void OnToolDropCompleted(object sender, ToolNodeDropEventArgs e)
        {
            EndToolDragVisual();
            if (_viewModel != null)
            {
                // 真实工作台接线：创建成功后立即把新节点同步到画布/选中/浮窗/脏状态，再通知外部订阅方。
                // ApplyDroppedNode 返回 false（流程已切换/已同步）或抛异常时，文档已被创建服务修改，必须显式报告同步失败并保持脏状态。
                bool applied = false;
                Exception syncFailure = null;
                try
                {
                    applied = _viewModel.ApplyDroppedNode(e.Result);
                }
                catch (Exception ex) when (IsRecoverable(ex))
                {
                    syncFailure = ex;
                }

                if (!applied)
                {
                    _viewModel.ReportDropSyncFailure(e.Result, syncFailure);
                }
            }

            EventHandler<ToolNodeDropEventArgs> handler = ToolNodeDropped;
            if (handler != null)
            {
                handler(this, e);
            }
        }

        private void OnToolDropRejected(object sender, ToolNodeDropEventArgs e)
        {
            EndToolDragVisual();
            if (_viewModel != null)
            {
                _viewModel.ReportDropRejected(e.Result);
            }

            EventHandler<ToolNodeDropEventArgs> handler = ToolNodeDropRejected;
            if (handler != null)
            {
                handler(this, e);
            }
        }

        private void OnToolDragCanceled(object sender, ToolDragCanceledEventArgs e)
        {
            EndToolDragVisual();
            if (_viewModel != null)
            {
                _viewModel.ReportDropCancelled(e.Reason, e.ToolTypeId);
            }

            EventHandler<ToolDragCanceledEventArgs> handler = ToolCardDragCanceled;
            if (handler != null)
            {
                handler(this, e);
            }
        }

        private bool TryGetDropSurface(Point pointRelativeToCanvas, out DropSurface surface)
        {
            surface = default(DropSurface);
            return FlowCanvas != null && FlowCanvas.TryGetDropSurface(pointRelativeToCanvas, out surface);
        }

        private bool CanAcceptDrop()
        {
            // 仅用于拖拽过程中的落点提示文案；是否真正可创建由 ToolNodeCreationService 的完整校验决定，不在此重复业务规则。
            return _viewModel != null && _viewModel.CanEdit && _viewModel.SelectedFlow != null;
        }

        private void UpdateToolDragHint(bool isInsideCanvas)
        {
            bool canDrop = CanAcceptDrop();
            if (!isInsideCanvas)
            {
                ToolDragGhostHint.Text = "拖入流程画布后释放；Esc 取消";
            }
            else if (canDrop)
            {
                ToolDragGhostHint.Text = "释放以在当前流程创建节点；Esc 取消";
            }
            else
            {
                ToolDragGhostHint.Text = "当前工程不可编辑（未打开工程或只读保护）";
            }

            FlowCanvas.SetDropCue(isInsideCanvas, canDrop);
        }

        private void UpdateToolDragGhostPosition(Point rootPoint)
        {
            if (ToolDragGhost.Visibility != Visibility.Visible
                || !DropPointMapper.IsFinite(rootPoint.X)
                || !DropPointMapper.IsFinite(rootPoint.Y))
            {
                return;
            }

            double ghostWidth = Math.Max(ToolDragGhost.ActualWidth, 120.0);
            double ghostHeight = Math.Max(ToolDragGhost.ActualHeight, 40.0);
            double maxX = Math.Max(0.0, RootGrid.ActualWidth - ghostWidth - 4.0);
            double maxY = Math.Max(0.0, RootGrid.ActualHeight - ghostHeight - 4.0);
            ToolDragGhostTransform.X = Math.Min(Math.Max(0.0, rootPoint.X + 14.0), maxX);
            ToolDragGhostTransform.Y = Math.Min(Math.Max(0.0, rootPoint.Y + 12.0), maxY);
        }

        private void EndToolDragVisual()
        {
            ToolDragGhost.Visibility = Visibility.Collapsed;
            FlowCanvas.SetDropCue(false, false);
            ReleasePressedToolCard();
            if (_viewModel != null && _viewModel.IsToolFlyoutOpen && ToolFlyout != null && !ToolFlyout.IsMouseOver)
            {
                ScheduleToolFlyoutClose();
            }
        }

        private void ReleasePressedToolCard()
        {
            FrameworkElement card = _pressedToolCard;
            _pressedToolCard = null;
            _pressedTool = null;
            if (card != null && card.IsMouseCaptured)
            {
                card.ReleaseMouseCapture();
            }
        }

        private static bool IsRecoverable(Exception ex)
        {
            return !(ex is OutOfMemoryException || ex is StackOverflowException || ex is AccessViolationException);
        }

        #endregion
    }
}
