using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

using CommunityToolkit.Mvvm.Input;

using HalconDotNet;

using Microsoft.Win32;

using Veyora.Core;
using Veyora.Core.Overlay;
using Veyora.Core.Roi;
using Veyora.Halcon;

namespace Veyora.Wpf.Common.Canvas
{
    /// <summary>
    /// 100% 纯 WPF 视觉画布与 ROI/掩膜交互引擎（Lookless <see cref="ContentControl"/>）。
    /// 直接将 HALCON 18.11 <see cref="HImage"/> 零拷贝式转换为 WPF <see cref="WriteableBitmap"/>，
    /// 配合纯托管 WPF 矢量交互层实现 6 种 <see cref="RoiShape"/>、叠加几何/文本、非阻塞 <see cref="BrushMaskController"/>、
    /// 高 DPI 亚像素映射、70 ms 帧合并节流、未初始化首帧缓存、降域全定义域展开以及瞬态卸载/终态四步清理；
    /// 零 Win32 HWND、零 Airspace 遮挡、零 <c>hcanvas.dll</c> 依赖、零非托管回调 GC 崩溃风险。
    /// </summary>
    [TemplatePart(Name = PartSurfaceHostName, Type = typeof(Border))]
    [TemplatePart(Name = PartEmptyPlaceholderName, Type = typeof(ContentPresenter))]
    public class VisionCanvasControl : ContentControl, IDisposable
    {
        private const string PartSurfaceHostName = "PART_SurfaceHost";
        private const string PartEmptyPlaceholderName = "PART_EmptyPlaceholder";
        private const string StandaloneTemplateUriString = "/Veyora.Wpf.Common;component/Themes/Controls/VisionCanvas.xaml";
        private const int ResizeDebounceMs = 50;
        private const double WheelZoomStepFactor = 1.25;

        private readonly CanvasInteractionController _interactionController = new CanvasInteractionController();
        private readonly FrameThrottleGate _throttleGate;
        private readonly RoiOverlayController _roiController;
        private readonly CircleCaliperController _circleCaliperController;
        private readonly BrushMaskController _brushMaskController;
        private readonly DispatcherTimer _throttleTimer;
        private readonly DispatcherTimer _resizeDebounceTimer;
        private readonly IHalconImageService _imageService = new HalconImageService();

        private Border _surfaceHost;
        private CanvasDrawingSurface _drawingSurface;
        private Window _hostWindow;

        private VisionFrameSnapshot _pendingInitFrame;
        private bool _pendingInitOwnsSnapshot;

        private VisionFrameSnapshot _currentFrame;
        private bool _ownsCurrentFrame;
        private HImage _currentExpandedDisplayImage;
        private WriteableBitmap _currentImageBitmap;
        private WriteableBitmap _currentMaskBitmap;
        private bool _lastFrameExpandedDomain;

        private CanvasViewportTransform _viewportTransform = CanvasViewportTransform.Empty;
        private bool _isAutoFitActive = true;
        private bool _isTemporaryPanOverride;
        private bool _isPanning;
        private Point _lastPanDipPoint;
        private bool _hasLastCursorImagePos;
        private double _lastCursorRowPx;
        private double _lastCursorColumnPx;
        private bool _isUpdatingFrameSnapshotDpInternally;
        private string _activeRoiHandleId;
        private RoiHandleRole _activeRoiHandleRole = RoiHandleRole.None;
        private IReadOnlyList<Point> _lastActiveHandlePointsDip = Array.Empty<Point>();
        private int _disposed;

        /// <summary>
        /// 注册 Lookless 默认样式键。
        /// </summary>
        static VisionCanvasControl()
        {
            DefaultStyleKeyProperty.OverrideMetadata(
                typeof(VisionCanvasControl),
                new FrameworkPropertyMetadata(typeof(VisionCanvasControl)));
        }

        /// <summary>
        /// 初始化纯 WPF 视觉画布控件。
        /// </summary>
        public VisionCanvasControl()
            : this(FrameThrottleGate.DefaultRenderThrottleMs, null)
        {
        }

        /// <summary>
        /// 允许内部单元测试注入自定义节流周期与时钟的构造函数。
        /// </summary>
        internal VisionCanvasControl(int throttleIntervalMs, Func<long> clockMs)
        {
            HalconRuntime.EnsureInitialized();
            _throttleGate = new FrameThrottleGate(throttleIntervalMs, clockMs);
            _roiController = new RoiOverlayController();
            _circleCaliperController = new CircleCaliperController();
            _brushMaskController = new BrushMaskController();

            _roiController.RoiChanged += OnControllerRoiChanged;
            _roiController.RoiSelected += OnControllerRoiSelected;
            _circleCaliperController.CaliperChanged += OnControllerCaliperChanged;
            _brushMaskController.MaskChanged += OnControllerBrushMaskChanged;

            _throttleTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(throttleIntervalMs)
            };
            _throttleTimer.Tick += OnThrottleTimerTick;

            _resizeDebounceTimer = new DispatcherTimer(DispatcherPriority.Loaded, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(ResizeDebounceMs)
            };
            _resizeDebounceTimer.Tick += OnResizeDebounceTick;

            FitCommand = new RelayCommand(FitToWindow, () => !IsDisposed);
            Zoom1To1Command = new RelayCommand(Zoom1To1, () => !IsDisposed);
            ToggleCrosshairCommand = new RelayCommand(ToggleCrosshair, () => !IsDisposed);
            ClearBrushMaskCommand = new RelayCommand(ClearBrushMask, () => !IsDisposed);
            SetInteractionModeCommand = new RelayCommand<CanvasInteractionMode>(mode => InteractionMode = mode, _ => !IsDisposed);
            SetBrushActionCommand = new RelayCommand<BrushMaskAction>(action => BrushAction = action, _ => !IsDisposed);
            SaveOriginalImageCommand = new RelayCommand(SaveOriginalImageViaDialog, () => !IsDisposed);
            SaveRenderedViewCommand = new RelayCommand(SaveRenderedViewViaDialog, () => !IsDisposed);

            Loaded += OnControlLoaded;
            Unloaded += OnControlUnloaded;
            SizeChanged += OnControlSizeChanged;
            PreviewKeyDown += OnControlPreviewKeyDown;
            PreviewKeyUp += OnControlPreviewKeyUp;

            EnsureDefaultTemplateResourcesLoaded();
        }

        #region Dependency Properties

        /// <summary>画布标题依赖属性（兼容 Phase 0 骨架）。</summary>
        public static readonly DependencyProperty CanvasTitleProperty = DependencyProperty.Register(
            nameof(CanvasTitle),
            typeof(string),
            typeof(VisionCanvasControl),
            new PropertyMetadata("Vision Canvas"));

        /// <summary>帧快照依赖属性（通过 XAML 绑定传入时自动创建独立显示副本，绝不释放 ViewModel 原始快照）。</summary>
        public static readonly DependencyProperty FrameSnapshotProperty = DependencyProperty.Register(
            nameof(FrameSnapshot),
            typeof(VisionFrameSnapshot),
            typeof(VisionCanvasControl),
            new PropertyMetadata(null, OnFrameSnapshotPropertyChanged));

        /// <summary>画布交互模式依赖属性。</summary>
        public static readonly DependencyProperty InteractionModeProperty = DependencyProperty.Register(
            nameof(InteractionMode),
            typeof(CanvasInteractionMode),
            typeof(VisionCanvasControl),
            new PropertyMetadata(CanvasInteractionMode.PanZoom, OnInteractionModePropertyChanged));

        /// <summary>是否显示中心十字准星。</summary>
        public static readonly DependencyProperty ShowCrosshairProperty = DependencyProperty.Register(
            nameof(ShowCrosshair),
            typeof(bool),
            typeof(VisionCanvasControl),
            new PropertyMetadata(false, OnSceneVisualPropertyChanged));

        /// <summary>是否显示顶部半透明浮层工具条。</summary>
        public static readonly DependencyProperty ShowOverlayToolbarProperty = DependencyProperty.Register(
            nameof(ShowOverlayToolbar),
            typeof(bool),
            typeof(VisionCanvasControl),
            new PropertyMetadata(true));

        /// <summary>是否显示底部半透明像素坐标与灰度状态条。</summary>
        public static readonly DependencyProperty ShowStatusBarProperty = DependencyProperty.Register(
            nameof(ShowStatusBar),
            typeof(bool),
            typeof(VisionCanvasControl),
            new PropertyMetadata(true));

        /// <summary>掩膜笔刷半径依赖属性（单位：px，范围 [2, 200]）。</summary>
        public static readonly DependencyProperty BrushRadiusPxProperty = DependencyProperty.Register(
            nameof(BrushRadiusPx),
            typeof(double),
            typeof(VisionCanvasControl),
            new PropertyMetadata(
                BrushMaskController.DefaultBrushRadiusPx,
                OnSceneVisualPropertyChanged,
                CoerceBrushRadiusPx));

        /// <summary>掩膜笔刷动作依赖属性（涂抹/擦除）。</summary>
        public static readonly DependencyProperty BrushActionProperty = DependencyProperty.Register(
            nameof(BrushAction),
            typeof(BrushMaskAction),
            typeof(VisionCanvasControl),
            new PropertyMetadata(BrushMaskAction.Add, OnSceneVisualPropertyChanged));

        /// <summary>
        /// 叠加图层渲染配置依赖属性（图层显隐 + 样式覆写 + OK/NG 语义色）；变更仅触发重绘，绝不触发算法重跑或改变画布帧所有权。
        /// </summary>
        public static readonly DependencyProperty OverlayRenderOptionsProperty = DependencyProperty.Register(
            nameof(OverlayRenderOptions),
            typeof(CanvasOverlayRenderOptions),
            typeof(VisionCanvasControl),
            new PropertyMetadata(
                CanvasOverlayRenderOptions.Default,
                OnOverlayRenderOptionsPropertyChanged,
                CoerceOverlayRenderOptions));

        /// <summary>卸载时是否立即终态释放（默认 false，保障 TabControl 切换保活，Window.Closed 仍自动终态释放）。</summary>
        public static readonly DependencyProperty AutoDisposeOnUnloadProperty = DependencyProperty.Register(
            nameof(AutoDisposeOnUnload),
            typeof(bool),
            typeof(VisionCanvasControl),
            new PropertyMetadata(false));

        private static readonly DependencyPropertyKey PixelProbePropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(PixelProbe),
            typeof(CanvasPixelProbeInfo),
            typeof(VisionCanvasControl),
            new PropertyMetadata(CanvasPixelProbeInfo.Outside));

        /// <summary>只读像素探针依赖属性。</summary>
        public static readonly DependencyProperty PixelProbeProperty = PixelProbePropertyKey.DependencyProperty;

        private static readonly DependencyPropertyKey ZoomPercentPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(ZoomPercent),
            typeof(double),
            typeof(VisionCanvasControl),
            new PropertyMetadata(100.0));

        /// <summary>当前缩放百分比依赖属性。</summary>
        public static readonly DependencyProperty ZoomPercentProperty = ZoomPercentPropertyKey.DependencyProperty;

        private static readonly DependencyPropertyKey ImageWidthPxPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(ImageWidthPx),
            typeof(int),
            typeof(VisionCanvasControl),
            new PropertyMetadata(0));

        /// <summary>当前图像宽度（单位：px）。</summary>
        public static readonly DependencyProperty ImageWidthPxProperty = ImageWidthPxPropertyKey.DependencyProperty;

        private static readonly DependencyPropertyKey ImageHeightPxPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(ImageHeightPx),
            typeof(int),
            typeof(VisionCanvasControl),
            new PropertyMetadata(0));

        /// <summary>当前图像高度（单位：px）。</summary>
        public static readonly DependencyProperty ImageHeightPxProperty = ImageHeightPxPropertyKey.DependencyProperty;

        private static readonly DependencyPropertyKey IsHalconInitializedPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(IsHalconInitialized),
            typeof(bool),
            typeof(VisionCanvasControl),
            new PropertyMetadata(false));

        /// <summary>视觉画布渲染表面是否已初始化就绪。</summary>
        public static readonly DependencyProperty IsHalconInitializedProperty = IsHalconInitializedPropertyKey.DependencyProperty;

        private static readonly DependencyPropertyKey HasFramePropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(HasFrame),
            typeof(bool),
            typeof(VisionCanvasControl),
            new PropertyMetadata(false));

        /// <summary>当前是否已载入有效帧（用于自动显隐空态占位层）。</summary>
        public static readonly DependencyProperty HasFrameProperty = HasFramePropertyKey.DependencyProperty;

        private static readonly DependencyPropertyKey HasBrushMaskPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(HasBrushMask),
            typeof(bool),
            typeof(VisionCanvasControl),
            new PropertyMetadata(false));

        /// <summary>当前是否存在非空掩膜笔刷区域。</summary>
        public static readonly DependencyProperty HasBrushMaskProperty = HasBrushMaskPropertyKey.DependencyProperty;

        private static readonly DependencyPropertyKey ImageResolutionTextPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(ImageResolutionText),
            typeof(string),
            typeof(VisionCanvasControl),
            new PropertyMetadata("无图像"));

        /// <summary>底部状态条分辨率展示文本。</summary>
        public static readonly DependencyProperty ImageResolutionTextProperty = ImageResolutionTextPropertyKey.DependencyProperty;

        private static readonly DependencyPropertyKey ZoomPercentTextPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(ZoomPercentText),
            typeof(string),
            typeof(VisionCanvasControl),
            new PropertyMetadata("100%"));

        /// <summary>底部状态条缩放百分比展示文本。</summary>
        public static readonly DependencyProperty ZoomPercentTextProperty = ZoomPercentTextPropertyKey.DependencyProperty;

        private static readonly DependencyPropertyKey PixelProbeTextPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(PixelProbeText),
            typeof(string),
            typeof(VisionCanvasControl),
            new PropertyMetadata("Row: —  Col: —  Gray: —"));

        /// <summary>底部状态条实时像素探针展示文本。</summary>
        public static readonly DependencyProperty PixelProbeTextProperty = PixelProbeTextPropertyKey.DependencyProperty;

        #endregion

        #region Events

        /// <summary>ROI 被拖拽/缩放/旋转或联动调整后触发。</summary>
        public event EventHandler<RoiChangedEventArgs> RoiChanged;

        /// <summary>ROI 被选中后触发。</summary>
        public event EventHandler<RoiSelectedEventArgs> RoiSelected;

        /// <summary>掩膜笔刷区域变更后触发。</summary>
        public event EventHandler<BrushMaskChangedEventArgs> BrushMaskChanged;

        /// <summary>画布内部渲染或图像转换异常显式上报事件。</summary>
        public event EventHandler<CanvasErrorEventArgs> CanvasError;

        /// <summary>圆卡尺几何因手柄拖拽或程序化更新发生变更后触发。</summary>
        public event EventHandler<CircleCaliperChangedEventArgs> CircleCaliperChanged;

        #endregion

        #region Properties & Commands

        /// <summary>当前画布标题。</summary>
        public string CanvasTitle
        {
            get => (string)GetValue(CanvasTitleProperty);
            set => SetValue(CanvasTitleProperty, value);
        }

        /// <summary>当前绑定的帧快照。</summary>
        public VisionFrameSnapshot FrameSnapshot
        {
            get => (VisionFrameSnapshot)GetValue(FrameSnapshotProperty);
            set => SetValue(FrameSnapshotProperty, value);
        }

        /// <summary>当前交互模式。</summary>
        public CanvasInteractionMode InteractionMode
        {
            get => (CanvasInteractionMode)GetValue(InteractionModeProperty);
            set => SetValue(InteractionModeProperty, value);
        }

        /// <summary>是否显示中心十字准星。</summary>
        public bool ShowCrosshair
        {
            get => (bool)GetValue(ShowCrosshairProperty);
            set => SetValue(ShowCrosshairProperty, value);
        }

        /// <summary>是否显示顶部半透明浮层工具条。</summary>
        public bool ShowOverlayToolbar
        {
            get => (bool)GetValue(ShowOverlayToolbarProperty);
            set => SetValue(ShowOverlayToolbarProperty, value);
        }

        /// <summary>是否显示底部半透明像素状态条。</summary>
        public bool ShowStatusBar
        {
            get => (bool)GetValue(ShowStatusBarProperty);
            set => SetValue(ShowStatusBarProperty, value);
        }

        /// <summary>掩膜笔刷半径（单位：px，范围 [2, 200]）。</summary>
        public double BrushRadiusPx
        {
            get => (double)GetValue(BrushRadiusPxProperty);
            set => SetValue(BrushRadiusPxProperty, value);
        }

        /// <summary>掩膜笔刷动作类型。</summary>
        public BrushMaskAction BrushAction
        {
            get => (BrushMaskAction)GetValue(BrushActionProperty);
            set => SetValue(BrushActionProperty, value);
        }

        /// <summary>
        /// 叠加图层渲染配置快照（不可变；变更仅触发重绘，不触发算法重跑或改变画布帧所有权）。
        /// </summary>
        public CanvasOverlayRenderOptions OverlayRenderOptions
        {
            get => (CanvasOverlayRenderOptions)GetValue(OverlayRenderOptionsProperty) ?? CanvasOverlayRenderOptions.Default;
            set => SetValue(OverlayRenderOptionsProperty, value);
        }

        /// <summary>是否在 <c>Unloaded</c> 时立即执行终态释放（默认 false 以支持 Tab 切换保活）。</summary>
        public bool AutoDisposeOnUnload
        {
            get => (bool)GetValue(AutoDisposeOnUnloadProperty);
            set => SetValue(AutoDisposeOnUnloadProperty, value);
        }

        /// <summary>当前鼠标像素探针信息。</summary>
        public CanvasPixelProbeInfo PixelProbe => (CanvasPixelProbeInfo)GetValue(PixelProbeProperty);

        /// <summary>当前缩放百分比。</summary>
        public double ZoomPercent => (double)GetValue(ZoomPercentProperty);

        /// <summary>当前图像宽度（单位：px）。</summary>
        public int ImageWidthPx => (int)GetValue(ImageWidthPxProperty);

        /// <summary>当前图像高度（单位：px）。</summary>
        public int ImageHeightPx => (int)GetValue(ImageHeightPxProperty);

        /// <summary>视觉画布渲染表面是否已就绪。</summary>
        public bool IsHalconInitialized => (bool)GetValue(IsHalconInitializedProperty);

        /// <summary>当前是否存在已渲染图像帧。</summary>
        public bool HasFrame => (bool)GetValue(HasFrameProperty);

        /// <summary>当前是否存在有效掩膜笔刷区域。</summary>
        public bool HasBrushMask => (bool)GetValue(HasBrushMaskProperty);

        /// <summary>底部状态条分辨率文本。</summary>
        public string ImageResolutionText => (string)GetValue(ImageResolutionTextProperty);

        /// <summary>底部状态条缩放比文本。</summary>
        public string ZoomPercentText => (string)GetValue(ZoomPercentTextProperty);

        /// <summary>底部状态条实时像素探针文本。</summary>
        public string PixelProbeText => (string)GetValue(PixelProbeTextProperty);

        /// <summary>自适应窗口命令。</summary>
        public ICommand FitCommand { get; }

        /// <summary>1:1 比例显示命令。</summary>
        public ICommand Zoom1To1Command { get; }

        /// <summary>切换中心十字准星命令。</summary>
        public ICommand ToggleCrosshairCommand { get; }

        /// <summary>清空掩膜笔刷命令。</summary>
        public ICommand ClearBrushMaskCommand { get; }

        /// <summary>切换画布交互模式命令（供 HUD 工具条按钮绑定）。</summary>
        public ICommand SetInteractionModeCommand { get; }

        /// <summary>切换掩膜笔刷动作命令（涂抹/擦除）。</summary>
        public ICommand SetBrushActionCommand { get; }

        /// <summary>保存当前原始图像为无损 PNG 命令。</summary>
        public ICommand SaveOriginalImageCommand { get; }

        /// <summary>保存当前叠加渲染视图为 PNG 截图命令。</summary>
        public ICommand SaveRenderedViewCommand { get; }

        /// <summary>内部诊断：当前是否已执行终态释放。</summary>
        internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        /// <summary>内部诊断：当前是否有初始化前缓存的待命首帧。</summary>
        internal bool HasPendingInitFrame => _pendingInitFrame != null;

        /// <summary>内部诊断：最近一次渲染是否触发了降域 FullDomain 展开。</summary>
        internal bool LastBatchExpandedDomain => _lastFrameExpandedDomain;

        /// <summary>内部诊断：当前生效的互斥交互配置。</summary>
        internal CanvasInteractionProfile ActiveInteractionProfile =>
            _interactionController.GetProfile(InteractionMode, _isTemporaryPanOverride);

        /// <summary>内部诊断：节流器实例。</summary>
        internal FrameThrottleGate ThrottleGate => _throttleGate;

        /// <summary>内部诊断：ROI 控制器实例。</summary>
        internal RoiOverlayController RoiController => _roiController;

        /// <summary>内部诊断：笔刷控制器实例。</summary>
        internal BrushMaskController BrushController => _brushMaskController;

        /// <summary>内部诊断：圆卡尺控制器实例。</summary>
        internal CircleCaliperController CircleCaliperController => _circleCaliperController;

        /// <summary>内部诊断：最近一次场景推送使用的活跃手柄点（单位：DIP，用于文本避让验证）。</summary>
        internal IReadOnlyList<Point> LastActiveHandlePointsDip => _lastActiveHandlePointsDip;

        /// <summary>内部诊断：纯 WPF 绘制表面。</summary>
        internal CanvasDrawingSurface DrawingSurface => _drawingSurface;

        #endregion

        #region Public API

        /// <summary>
        /// 应用模板并挂载纯 WPF <see cref="CanvasDrawingSurface"/>。
        /// </summary>
        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            DetachSurfaceEvents(_drawingSurface);

            if (_surfaceHost != null)
            {
                _surfaceHost.Child = null;
            }

            _surfaceHost = GetTemplateChild(PartSurfaceHostName) as Border;
            if (_surfaceHost != null && !IsDisposed)
            {
                if (_drawingSurface == null)
                {
                    _drawingSurface = new CanvasDrawingSurface();
                }

                _surfaceHost.Child = _drawingSurface;
                AttachSurfaceEvents(_drawingSurface);
                ApplyInteractionCursor();

                if (IsLoaded)
                {
                    MarkSurfaceInitializedAndFlushPending();
                }
            }

            // 模板应用后双保险刷新全部 RelayCommand 可用态，防止带枚举参数按钮在绑定顺序变化时滞留禁用态。
            NotifyAllCommandsCanExecuteChanged();
        }

        private void NotifyAllCommandsCanExecuteChanged()
        {
            (FitCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (Zoom1To1Command as IRelayCommand)?.NotifyCanExecuteChanged();
            (ToggleCrosshairCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (ClearBrushMaskCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (SetInteractionModeCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (SetBrushActionCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (SaveOriginalImageCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (SaveRenderedViewCommand as IRelayCommand)?.NotifyCanExecuteChanged();
        }

        /// <summary>
        /// 向画布提交一帧显示快照，自动经过未初始化首帧缓存与 60–80ms 帧合并节流管线。
        /// </summary>
        /// <param name="snapshot">帧快照；传入 null 清空当前画面。</param>
        /// <param name="takeOwnership">为 true 时画布接管并在切帧/被节流覆盖/销毁时负责释放该快照。</param>
        public void SetFrame(VisionFrameSnapshot snapshot, bool takeOwnership = true)
        {
            if (IsDisposed)
            {
                if (takeOwnership && snapshot != null)
                {
                    DisposeSnapshotSafely(snapshot);
                }

                return;
            }

            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(
                    DispatcherPriority.Normal,
                    new Action(() => SetFrame(snapshot, takeOwnership)));
                return;
            }

            if (!IsHalconInitialized)
            {
                StorePendingInitFrame(snapshot, takeOwnership);
                return;
            }

            long delayRemainingMs;
            FrameSubmitDecision decision = _throttleGate.Submit(snapshot, takeOwnership, out delayRemainingMs);
            if (decision == FrameSubmitDecision.RejectedDisposed)
            {
                return;
            }

            if (decision == FrameSubmitDecision.Deferred)
            {
                ScheduleThrottleFlush(delayRemainingMs);
                return;
            }

            _throttleTimer.Stop();
            RenderFrameNow(snapshot, takeOwnership);
        }

        /// <summary>
        /// 异步向画布推送一帧显示快照（安全从后台线程切回 UI Dispatcher 并走节流管线）。
        /// </summary>
        public Task PushFrameAsync(VisionFrameSnapshot snapshot, bool takeOwnership = true)
        {
            if (IsDisposed)
            {
                if (takeOwnership && snapshot != null)
                {
                    DisposeSnapshotSafely(snapshot);
                }

                return Task.CompletedTask;
            }

            if (Dispatcher.CheckAccess())
            {
                SetFrame(snapshot, takeOwnership);
                return Task.CompletedTask;
            }

            return Dispatcher.InvokeAsync(() => SetFrame(snapshot, takeOwnership), DispatcherPriority.Normal).Task;
        }

        /// <summary>
        /// 将当前图像等比自适应铺满画布视口。
        /// </summary>
        public void FitToWindow()
        {
            if (IsDisposed || !IsHalconInitialized || _currentFrame == null)
            {
                return;
            }

            _isAutoFitActive = true;
            Size viewport = GetCurrentViewportSizeDip();
            if (viewport.IsEmpty)
            {
                return;
            }

            Rect fitPart = CanvasViewportTransform.ComputeFitImagePart(_currentFrame.WidthPx, _currentFrame.HeightPx, viewport);
            if (fitPart.IsEmpty)
            {
                return;
            }

            _viewportTransform = new CanvasViewportTransform(fitPart, viewport);
            UpdateZoomReadoutAndScene();
        }

        /// <summary>
        /// 按 1:1 比例（1 图像像素对应 1 逻辑 DIP）居中显示当前图像。
        /// </summary>
        public void Zoom1To1()
        {
            if (IsDisposed || !IsHalconInitialized || _currentFrame == null)
            {
                return;
            }

            Size viewport = GetCurrentViewportSizeDip();
            if (viewport.IsEmpty)
            {
                return;
            }

            Rect part = CanvasViewportTransform.Compute1To1ImagePart(_currentFrame.WidthPx, _currentFrame.HeightPx, viewport);
            if (part.IsEmpty)
            {
                return;
            }

            _isAutoFitActive = false;
            _viewportTransform = new CanvasViewportTransform(part, viewport);
            UpdateZoomReadoutAndScene();
        }

        /// <summary>
        /// 使用指定集合替换当前全部交互式 ROI。
        /// </summary>
        public OperationResult SetRois(IEnumerable<RoiShape> shapes)
        {
            if (IsDisposed)
            {
                return OperationResult.Fail(OperationFailureKind.ValidationError, "CANVAS_DISPOSED", "画布已释放。");
            }

            OperationResult result = _roiController.SetRois(shapes);
            if (result.IsSuccess)
            {
                PushSceneToSurface();
            }

            return result;
        }

        /// <summary>
        /// 添加单个交互式 ROI；若画布尚未初始化将自动暂存并在就绪后补挂载。
        /// </summary>
        public OperationResult<RoiShape> AddRoi(RoiShape shape)
        {
            if (IsDisposed)
            {
                return OperationResult<RoiShape>.Fail(OperationFailureKind.ValidationError, "CANVAS_DISPOSED", "画布已释放。");
            }

            OperationResult<RoiShape> result = _roiController.AddRoi(shape);
            if (result.IsSuccess)
            {
                PushSceneToSurface();
            }

            return result;
        }

        /// <summary>
        /// 按标识移除指定 ROI。
        /// </summary>
        public bool RemoveRoi(string roiId)
        {
            if (IsDisposed)
            {
                return false;
            }

            bool removed = _roiController.RemoveRoi(roiId);
            if (removed)
            {
                PushSceneToSurface();
            }

            return removed;
        }

        /// <summary>
        /// 清空当前全部交互式 ROI。
        /// </summary>
        public void ClearRois()
        {
            if (IsDisposed)
            {
                return;
            }

            _roiController.ClearRois();
            ClearActiveRoiHandle();
            PushSceneToSurface();
        }

        /// <summary>
        /// 获取当前全部 ROI 的只读不可变几何快照列表。
        /// </summary>
        public IReadOnlyList<RoiShape> GetRois()
        {
            return _roiController.GetRois();
        }

        /// <summary>
        /// 仅修改单个叠加图层的显隐并触发重绘（不触发算法重跑，不改变画布帧所有权）。
        /// </summary>
        public void SetLayerVisibility(OverlayLayer layer, bool isVisible)
        {
            if (IsDisposed)
            {
                return;
            }

            CanvasOverlayRenderOptions current = OverlayRenderOptions;
            if (current.IsLayerVisible(layer) == isVisible)
            {
                return;
            }

            OverlayRenderOptions = current.WithLayerVisibility(layer, isVisible);
        }

        /// <summary>
        /// 仅修改单个叠加图层的样式覆写并触发重绘（传入 null 或空覆写表示清除该图层覆写）。
        /// </summary>
        public void SetLayerStyleOverride(OverlayLayer layer, OverlayLayerStyleOverride styleOverride)
        {
            if (IsDisposed)
            {
                return;
            }

            CanvasOverlayRenderOptions current = OverlayRenderOptions;
            OverlayLayerStyleOverride existing = current.GetStyleOverride(layer);
            bool incomingEmpty = styleOverride == null || styleOverride.IsEmpty;
            if (incomingEmpty)
            {
                if (existing == null)
                {
                    return;
                }
            }
            else if (styleOverride.Equals(existing))
            {
                return;
            }

            OverlayRenderOptions = current.WithLayerStyleOverride(layer, styleOverride);
        }

        /// <summary>
        /// 程序化设置或替换当前可交互圆卡尺模型并触发重绘（传入 null 等价于 <see cref="ClearCircleCaliper"/>；不触发 <see cref="CircleCaliperChanged"/>）。
        /// </summary>
        public void SetCircleCaliper(CircleCaliperHandleModel caliper)
        {
            if (IsDisposed)
            {
                return;
            }

            if (caliper == null)
            {
                ClearCircleCaliper();
                return;
            }

            _circleCaliperController.SetCaliper(caliper);
            PushSceneToSurface();
        }

        /// <summary>
        /// 清空当前可交互圆卡尺模型、取消进行中的手柄拖拽并触发重绘。
        /// </summary>
        public void ClearCircleCaliper()
        {
            if (IsDisposed)
            {
                return;
            }

            _circleCaliperController.ClearCaliper();
            PushSceneToSurface();
        }

        /// <summary>
        /// 获取当前可交互圆卡尺不可变模型；未设置时返回 null。
        /// </summary>
        public CircleCaliperHandleModel GetCircleCaliper()
        {
            return _circleCaliperController.GetCaliper();
        }

        /// <summary>
        /// 深拷贝导出当前掩膜笔刷区域，并以 <see cref="HalconObjectGuard{TObject}"/> 移交独立所有权。
        /// </summary>
        public OperationResult<HalconObjectGuard<HRegion>> ExportBrushMaskRegion()
        {
            if (IsDisposed)
            {
                return OperationResult<HalconObjectGuard<HRegion>>.Fail(
                    OperationFailureKind.ValidationError,
                    "CANVAS_DISPOSED",
                    "画布已释放，无法导出掩膜区域。");
            }

            return _brushMaskController.ExportMaskRegion();
        }

        /// <summary>
        /// 清空当前掩膜笔刷区域并刷新画布显示。
        /// </summary>
        public void ClearBrushMask()
        {
            if (IsDisposed)
            {
                return;
            }

            _brushMaskController.Clear();
            _currentMaskBitmap = null;
            SetValue(HasBrushMaskPropertyKey, false);
            PushSceneToSurface();
        }

        /// <summary>
        /// 导出当前纯 WPF 渲染视口的合成图像副本，以 <see cref="HalconObjectGuard{TObject}"/> 移交所有权（用于存图与非黑屏校验）。
        /// </summary>
        public OperationResult<HalconObjectGuard<HImage>> DumpRenderedViewImage()
        {
            if (IsDisposed)
            {
                return OperationResult<HalconObjectGuard<HImage>>.Fail(
                    OperationFailureKind.ValidationError,
                    "CANVAS_DISPOSED",
                    "画布已释放，无法导出视图图像。");
            }

            if (!IsHalconInitialized || _drawingSurface == null)
            {
                return OperationResult<HalconObjectGuard<HImage>>.Fail(
                    OperationFailureKind.ValidationError,
                    "CANVAS_NOT_INITIALIZED",
                    "视觉画布尚未初始化，无法导出视图图像。");
            }

            try
            {
                PushSceneToSurface();
                RenderTargetBitmap rendered = _drawingSurface.RenderToBitmap();
                HalconObjectGuard<HImage> guard = HalconImageBitmapConverter.ConvertBitmapSourceToHImage(rendered);
                return OperationResult<HalconObjectGuard<HImage>>.Ok(guard);
            }
            catch (Exception ex)
            {
                return OperationResult<HalconObjectGuard<HImage>>.FromException(ex, "导出渲染视图图像");
            }
        }

        /// <summary>
        /// 将图像像素坐标 (RowPx, ColumnPx) 转换为控件逻辑坐标 (DIP)。
        /// </summary>
        public bool TryImageToDip(double rowPx, double columnPx, out Point dipPoint)
        {
            return _viewportTransform.TryImageToDip(rowPx, columnPx, out dipPoint);
        }

        /// <summary>
        /// 将控件逻辑坐标 (DIP) 反算为图像像素坐标 (RowPx, ColumnPx)。
        /// </summary>
        public bool TryDipToImage(Point dipPoint, out double rowPx, out double columnPx)
        {
            return _viewportTransform.TryDipToImage(dipPoint, out rowPx, out columnPx);
        }

        /// <summary>
        /// 终态四步释放（幂等安全）：
        /// 1. 停接收与定时器 → 2. 清在途待命帧与笔刷区域 → 3. 退订全部事件与释放 ROI → 4. 释放位图、显示展开副本与帧快照。
        /// </summary>
        public void Dispose()
        {
            // Step 1: 停接收，原子状态切换并立即停止定时器。
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _throttleTimer.Stop();
            _throttleTimer.Tick -= OnThrottleTimerTick;
            _resizeDebounceTimer.Stop();
            _resizeDebounceTimer.Tick -= OnResizeDebounceTick;

            // Step 2: 清在途（待命首帧、节流待命帧、笔刷区域）。
            ClearPendingInitFrame();
            _throttleGate.Dispose();
            _brushMaskController.MaskChanged -= OnControllerBrushMaskChanged;
            _brushMaskController.Dispose();

            // Step 3: 退订全部事件、宿主管线回调与释放 ROI 控制器。
            Loaded -= OnControlLoaded;
            Unloaded -= OnControlUnloaded;
            SizeChanged -= OnControlSizeChanged;
            PreviewKeyDown -= OnControlPreviewKeyDown;
            PreviewKeyUp -= OnControlPreviewKeyUp;

            UnhookHostWindow();
            DetachSurfaceEvents(_drawingSurface);

            _roiController.RoiChanged -= OnControllerRoiChanged;
            _roiController.RoiSelected -= OnControllerRoiSelected;
            _roiController.Dispose();

            _circleCaliperController.CaliperChanged -= OnControllerCaliperChanged;
            _circleCaliperController.Dispose();
            ClearActiveRoiHandle();
            _lastActiveHandlePointsDip = Array.Empty<Point>();

            // Step 4: 释放全部图像资源与绘制表面引用。
            if (_drawingSurface != null)
            {
                _drawingSurface.ClearScene();
                _drawingSurface = null;
            }

            if (_surfaceHost != null)
            {
                _surfaceHost.Child = null;
                _surfaceHost = null;
            }

            _currentImageBitmap = null;
            _currentMaskBitmap = null;
            DisposeExpandedDisplayImage();

            VisionFrameSnapshot currentFrame = _currentFrame;
            bool ownsCurrentFrame = _ownsCurrentFrame;
            _currentFrame = null;
            _ownsCurrentFrame = false;
            if (ownsCurrentFrame && currentFrame != null)
            {
                DisposeSnapshotSafely(currentFrame);
            }

            _viewportTransform = CanvasViewportTransform.Empty;

            if (Dispatcher.CheckAccess())
            {
                SetValue(IsHalconInitializedPropertyKey, false);
                SetValue(HasFramePropertyKey, false);
                SetValue(HasBrushMaskPropertyKey, false);
                SetValue(PixelProbePropertyKey, CanvasPixelProbeInfo.Outside);
                SetValue(PixelProbeTextPropertyKey, CanvasPixelProbeInfo.Outside.FormatDisplayText());
            }
        }

        #endregion

        #region DependencyProperty Callbacks

        private static void OnFrameSnapshotPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            VisionCanvasControl control = d as VisionCanvasControl;
            if (control == null || control._isUpdatingFrameSnapshotDpInternally || control.IsDisposed)
            {
                return;
            }

            VisionFrameSnapshot incoming = e.NewValue as VisionFrameSnapshot;
            if (incoming == null)
            {
                control.SetFrame(null, false);
                return;
            }

            // 通过 XAML FrameSnapshot 依赖属性绑定时，创建画布独立显示副本，绝不释放外部 ViewModel 引用的原快照。
            OperationResult<VisionFrameSnapshot> copyResult = VisionFrameSnapshot.CreateOwnedCopy(
                incoming.Image,
                incoming.SourceNodeName,
                incoming.Overlays,
                incoming.Texts,
                normalizeDisplayDomain: true,
                scaleXPxToMm: incoming.ScaleXPxToMm,
                scaleYPxToMm: incoming.ScaleYPxToMm);

            if (!copyResult.IsSuccess)
            {
                control.RaiseCanvasError("FrameSnapshotBinding", copyResult.ErrorCode, copyResult.Message, null);
                return;
            }

            control.SetFrame(copyResult.Value, true);
        }

        private static void OnInteractionModePropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            VisionCanvasControl control = d as VisionCanvasControl;
            if (control == null || control.IsDisposed)
            {
                return;
            }

            CanvasInteractionMode nextMode = (CanvasInteractionMode)e.NewValue;
            if (nextMode != CanvasInteractionMode.BrushMask && control._brushMaskController.IsStrokeActive)
            {
                control._brushMaskController.CancelActiveStroke();
                control.RefreshMaskOverlayBitmap();
            }

            if (nextMode != CanvasInteractionMode.EditRoi && control._roiController.IsDragging)
            {
                control._roiController.EndInteractiveDrag();
            }

            if (nextMode != CanvasInteractionMode.EditRoi && control._circleCaliperController.IsInteracting)
            {
                control._circleCaliperController.EndInteraction();
            }

            if (nextMode != CanvasInteractionMode.EditRoi)
            {
                control.ClearActiveRoiHandle();
            }

            control._isPanning = false;
            control._isTemporaryPanOverride = false;
            control.ApplyInteractionCursor();
            control.PushSceneToSurface();
        }

        private static void OnSceneVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            VisionCanvasControl control = d as VisionCanvasControl;
            if (control == null || control.IsDisposed)
            {
                return;
            }

            control.PushSceneToSurface();
        }

        private static void OnOverlayRenderOptionsPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            VisionCanvasControl control = d as VisionCanvasControl;
            if (control == null || control.IsDisposed)
            {
                return;
            }

            // 仅触发画布重绘，绝不触发算法重跑或改变画布帧所有权。
            control.PushSceneToSurface();
        }

        private static object CoerceOverlayRenderOptions(DependencyObject d, object baseValue)
        {
            return baseValue as CanvasOverlayRenderOptions ?? CanvasOverlayRenderOptions.Default;
        }

        private static object CoerceBrushRadiusPx(DependencyObject d, object baseValue)
        {
            double value = baseValue is double ? (double)baseValue : BrushMaskController.DefaultBrushRadiusPx;
            return BrushMaskController.ClampRadiusPx(value);
        }

        #endregion

        #region Lifecycle & Mouse Interaction

        private void EnsureDefaultTemplateResourcesLoaded()
        {
            // 若 Generic.xaml 尚未合并 VisionCanvas.xaml（例如 Slice 2A/2B 并行期），按需幂等合并到控件本地词典。
            if (TryFindResource(typeof(VisionCanvasControl)) != null)
            {
                return;
            }

            for (int i = 0; i < Resources.MergedDictionaries.Count; i++)
            {
                Uri existingSource = Resources.MergedDictionaries[i].Source;
                if (existingSource != null
                    && string.Equals(existingSource.OriginalString, StandaloneTemplateUriString, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            try
            {
                ResourceDictionary fallbackDictionary = new ResourceDictionary
                {
                    Source = new Uri(StandaloneTemplateUriString, UriKind.Relative)
                };
                Resources.MergedDictionaries.Add(fallbackDictionary);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("按需加载独立 VisionCanvas.xaml 模板兜底失败：{0}", ex);
            }
        }

        private void OnControlLoaded(object sender, RoutedEventArgs e)
        {
            if (IsDisposed)
            {
                return;
            }

            HookHostWindow();
            ApplyTemplate();

            if (_drawingSurface != null && !IsHalconInitialized)
            {
                MarkSurfaceInitializedAndFlushPending();
            }

            // TabControl 切换返回后，如节流队列中仍有待刷帧立即补绘。
            if (IsHalconInitialized && _throttleGate.HasPendingFrame)
            {
                FlushThrottledPendingFrame();
            }

            if (IsHalconInitialized && ActualWidth > 1.0 && ActualHeight > 1.0)
            {
                RestartResizeDebounce();
            }
        }

        private void OnControlUnloaded(object sender, RoutedEventArgs e)
        {
            if (IsDisposed)
            {
                return;
            }

            if (AutoDisposeOnUnload)
            {
                Dispose();
                return;
            }

            // 瞬态 Unloaded（如 TabControl 切页）：仅暂停定时器与进行中交互，保留底图与状态。
            _throttleTimer.Stop();
            _resizeDebounceTimer.Stop();
            _isPanning = false;
            _isTemporaryPanOverride = false;
            _roiController.EndInteractiveDrag();
            ClearActiveRoiHandle();
            _circleCaliperController.EndInteraction();
            if (_brushMaskController.IsStrokeActive)
            {
                _brushMaskController.CancelActiveStroke();
            }
        }

        private void OnControlSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (IsDisposed || !IsHalconInitialized)
            {
                return;
            }

            if (ActualWidth <= 1.0 || ActualHeight <= 1.0)
            {
                return;
            }

            RestartResizeDebounce();
        }

        private void OnControlPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (IsDisposed || InteractionMode != CanvasInteractionMode.EditRoi)
            {
                return;
            }

            if (e.Key == Key.Space && !_isTemporaryPanOverride)
            {
                _isTemporaryPanOverride = true;
                ApplyInteractionCursor();
            }
        }

        private void OnControlPreviewKeyUp(object sender, KeyEventArgs e)
        {
            if (IsDisposed || !_isTemporaryPanOverride)
            {
                return;
            }

            if (e.Key == Key.Space)
            {
                _isTemporaryPanOverride = false;
                _isPanning = false;
                ApplyInteractionCursor();
            }
        }

        private void HookHostWindow()
        {
            Window window = Window.GetWindow(this);
            if (ReferenceEquals(window, _hostWindow))
            {
                return;
            }

            UnhookHostWindow();
            _hostWindow = window;
            if (_hostWindow != null)
            {
                _hostWindow.Closed += OnHostWindowClosed;
            }
        }

        private void UnhookHostWindow()
        {
            if (_hostWindow != null)
            {
                _hostWindow.Closed -= OnHostWindowClosed;
                _hostWindow = null;
            }
        }

        private void OnHostWindowClosed(object sender, EventArgs e)
        {
            Dispose();
        }

        private void AttachSurfaceEvents(CanvasDrawingSurface surface)
        {
            if (surface == null)
            {
                return;
            }

            surface.MouseMove += OnSurfaceMouseMove;
            surface.MouseDown += OnSurfaceMouseDown;
            surface.MouseUp += OnSurfaceMouseUp;
            surface.MouseWheel += OnSurfaceMouseWheel;
            surface.MouseLeave += OnSurfaceMouseLeave;
        }

        private void DetachSurfaceEvents(CanvasDrawingSurface surface)
        {
            if (surface == null)
            {
                return;
            }

            surface.MouseMove -= OnSurfaceMouseMove;
            surface.MouseDown -= OnSurfaceMouseDown;
            surface.MouseUp -= OnSurfaceMouseUp;
            surface.MouseWheel -= OnSurfaceMouseWheel;
            surface.MouseLeave -= OnSurfaceMouseLeave;
        }

        private void MarkSurfaceInitializedAndFlushPending()
        {
            if (IsDisposed || _drawingSurface == null)
            {
                return;
            }

            if (!IsHalconInitialized)
            {
                SetValue(IsHalconInitializedPropertyKey, true);
            }

            _roiController.MarkSurfaceReady();
            ApplyInteractionCursor();

            // 补绘初始化前到达的 PendingFrame，100% 不丢首帧。
            VisionFrameSnapshot pending = _pendingInitFrame;
            bool ownsPending = _pendingInitOwnsSnapshot;
            _pendingInitFrame = null;
            _pendingInitOwnsSnapshot = false;

            if (pending != null)
            {
                RenderFrameNow(pending, ownsPending);
            }
            else
            {
                PushSceneToSurface();
            }
        }

        private void OnSurfaceMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (IsDisposed || _drawingSurface == null || e == null)
            {
                return;
            }

            Focus();
            Point dipPoint = e.GetPosition(_drawingSurface);
            CanvasInteractionProfile profile = ActiveInteractionProfile;

            // 中键在 EditRoi 模式下临时平移
            if (e.ChangedButton == MouseButton.Middle && InteractionMode == CanvasInteractionMode.EditRoi)
            {
                _isTemporaryPanOverride = true;
                _isPanning = true;
                _lastPanDipPoint = dipPoint;
                _drawingSurface.CaptureMouse();
                ApplyInteractionCursor();
                e.Handled = true;
                return;
            }

            if (e.ChangedButton != MouseButton.Left)
            {
                return;
            }

            // 双击自适应（仅 PanZoom 模式）
            if (e.ClickCount >= 2 && profile.AllowDoubleClickFit)
            {
                FitToWindow();
                e.Handled = true;
                return;
            }

            // 1. 掩膜笔刷模式（纯事件驱动，绝不阻塞 UI 线程）
            if (profile.AllowBrushPaint)
            {
                double rowPx;
                double colPx;
                if (_viewportTransform.TryDipToImage(dipPoint, out rowPx, out colPx))
                {
                    _brushMaskController.BeginStroke(rowPx, colPx, BrushRadiusPx, BrushAction);
                    _drawingSurface.CaptureMouse();
                    PushSceneToSurface();
                    e.Handled = true;
                }

                return;
            }

            // 2. 交互编辑（EditRoi 模式，或 PanZoom 下按住 Shift 修饰键防误触）：圆卡尺手柄优先，其次 6 种 ROI
            bool allowRoiNow = profile.AllowRoiDirectDrag
                || (InteractionMode == CanvasInteractionMode.PanZoom && (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift);
            if (allowRoiNow && _circleCaliperController.TryBeginInteraction(dipPoint, _viewportTransform))
            {
                ClearActiveRoiHandle();
                _drawingSurface.CaptureMouse();
                PushSceneToSurface();
                e.Handled = true;
                return;
            }

            if (allowRoiNow && _roiController.TryBeginInteractiveDrag(dipPoint, _viewportTransform))
            {
                CaptureActiveRoiHandle(dipPoint);
                _drawingSurface.CaptureMouse();
                PushSceneToSurface();
                e.Handled = true;
                return;
            }

            // 3. 底图漫游平移
            if (profile.AllowLeftDragPan)
            {
                _isPanning = true;
                _isAutoFitActive = false;
                _lastPanDipPoint = dipPoint;
                _drawingSurface.CaptureMouse();
                e.Handled = true;
            }
        }

        private void OnSurfaceMouseMove(object sender, MouseEventArgs e)
        {
            if (IsDisposed || _drawingSurface == null || e == null)
            {
                return;
            }

            Point dipPoint = e.GetPosition(_drawingSurface);
            double rowPx;
            double colPx;
            bool mapped = _viewportTransform.TryDipToImage(dipPoint, out rowPx, out colPx);
            _hasLastCursorImagePos = mapped;
            if (mapped)
            {
                _lastCursorRowPx = rowPx;
                _lastCursorColumnPx = colPx;
                UpdatePixelProbeFromImage(rowPx, colPx);
            }
            else
            {
                UpdatePixelProbe(CanvasPixelProbeInfo.Outside);
            }

            if (_isPanning && _viewportTransform.IsValid)
            {
                double dx = dipPoint.X - _lastPanDipPoint.X;
                double dy = dipPoint.Y - _lastPanDipPoint.Y;
                _lastPanDipPoint = dipPoint;
                _viewportTransform = _viewportTransform.PanByDipDelta(dx, dy);
                PushSceneToSurface();
                return;
            }

            if (_circleCaliperController.IsInteracting)
            {
                _circleCaliperController.UpdateInteraction(dipPoint, _viewportTransform);
                PushSceneToSurface();
                return;
            }

            if (_roiController.IsDragging && mapped)
            {
                _roiController.UpdateInteractiveDrag(rowPx, colPx);
                PushSceneToSurface();
                return;
            }

            if (InteractionMode == CanvasInteractionMode.BrushMask)
            {
                if (_brushMaskController.IsStrokeActive && mapped)
                {
                    _brushMaskController.ContinueStroke(rowPx, colPx);
                }

                PushSceneToSurface();
            }
        }

        private void OnSurfaceMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (IsDisposed || _drawingSurface == null || e == null)
            {
                return;
            }

            if (e.ChangedButton == MouseButton.Middle && _isTemporaryPanOverride)
            {
                _isTemporaryPanOverride = false;
                _isPanning = false;
                ReleaseSurfaceCapture();
                ApplyInteractionCursor();
                return;
            }

            if (_isPanning)
            {
                _isPanning = false;
                ReleaseSurfaceCapture();
                return;
            }

            if (_circleCaliperController.IsInteracting)
            {
                _circleCaliperController.EndInteraction();
                ReleaseSurfaceCapture();
                PushSceneToSurface();
                return;
            }

            if (_roiController.IsDragging)
            {
                _roiController.EndInteractiveDrag();
                ClearActiveRoiHandle();
                ReleaseSurfaceCapture();
                PushSceneToSurface();
                return;
            }

            if (_brushMaskController.IsStrokeActive)
            {
                _brushMaskController.EndStroke();
                ReleaseSurfaceCapture();
                RefreshMaskOverlayBitmap();
                PushSceneToSurface();
            }
        }

        private void OnSurfaceMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (IsDisposed || _drawingSurface == null || e == null || !_viewportTransform.IsValid)
            {
                return;
            }

            if (!ActiveInteractionProfile.AllowWheelZoom)
            {
                return;
            }

            Point anchorDip = e.GetPosition(_drawingSurface);
            double factor = e.Delta > 0 ? WheelZoomStepFactor : (1.0 / WheelZoomStepFactor);
            _isAutoFitActive = false;
            _viewportTransform = _viewportTransform.ZoomAtDipPoint(anchorDip, factor);
            UpdateZoomReadoutAndScene();
            e.Handled = true;
        }

        private void OnSurfaceMouseLeave(object sender, MouseEventArgs e)
        {
            if (IsDisposed)
            {
                return;
            }

            _hasLastCursorImagePos = false;
            UpdatePixelProbe(CanvasPixelProbeInfo.Outside);

            if (_brushMaskController.IsStrokeActive)
            {
                _brushMaskController.CancelActiveStroke();
                ReleaseSurfaceCapture();
                RefreshMaskOverlayBitmap();
            }

            PushSceneToSurface();
        }

        private void OnThrottleTimerTick(object sender, EventArgs e)
        {
            _throttleTimer.Stop();
            if (IsDisposed)
            {
                return;
            }

            FlushThrottledPendingFrame();
        }

        private void OnResizeDebounceTick(object sender, EventArgs e)
        {
            _resizeDebounceTimer.Stop();
            if (IsDisposed || !IsHalconInitialized || ActualWidth <= 1.0 || ActualHeight <= 1.0)
            {
                return;
            }

            if (_currentFrame == null)
            {
                return;
            }

            if (_isAutoFitActive)
            {
                FitToWindow();
            }
            else
            {
                Size newViewport = GetCurrentViewportSizeDip();
                if (!newViewport.IsEmpty && _viewportTransform.IsValid)
                {
                    _viewportTransform = _viewportTransform.ResizePreservingCenterAndZoom(newViewport);
                    UpdateZoomReadoutAndScene();
                }
            }
        }

        private void OnControllerRoiChanged(object sender, RoiChangedEventArgs e)
        {
            RoiChanged?.Invoke(this, e);
        }

        private void OnControllerCaliperChanged(object sender, CircleCaliperChangedEventArgs e)
        {
            if (IsDisposed)
            {
                return;
            }

            PushSceneToSurface();
            CircleCaliperChanged?.Invoke(this, e);
        }

        private void OnControllerRoiSelected(object sender, RoiSelectedEventArgs e)
        {
            RoiSelected?.Invoke(this, e);
        }

        private void OnControllerBrushMaskChanged(object sender, BrushMaskChangedEventArgs e)
        {
            if (IsDisposed)
            {
                return;
            }

            SetValue(HasBrushMaskPropertyKey, e.HasMask);
            RefreshMaskOverlayBitmap();
            PushSceneToSurface();
            BrushMaskChanged?.Invoke(this, e);
        }

        #endregion

        #region Rendering & Viewport Helpers

        private void StorePendingInitFrame(VisionFrameSnapshot snapshot, bool takeOwnership)
        {
            VisionFrameSnapshot previous = _pendingInitFrame;
            bool previousOwned = _pendingInitOwnsSnapshot;

            _pendingInitFrame = snapshot;
            _pendingInitOwnsSnapshot = takeOwnership;

            if (previousOwned && previous != null && !ReferenceEquals(previous, snapshot))
            {
                DisposeSnapshotSafely(previous);
            }
        }

        private void ClearPendingInitFrame()
        {
            VisionFrameSnapshot previous = _pendingInitFrame;
            bool previousOwned = _pendingInitOwnsSnapshot;
            _pendingInitFrame = null;
            _pendingInitOwnsSnapshot = false;

            if (previousOwned && previous != null)
            {
                DisposeSnapshotSafely(previous);
            }
        }

        private void ScheduleThrottleFlush(long delayRemainingMs)
        {
            long safeMs = Math.Max(1L, delayRemainingMs);
            _throttleTimer.Stop();
            _throttleTimer.Interval = TimeSpan.FromMilliseconds(safeMs);
            _throttleTimer.Start();
        }

        private void FlushThrottledPendingFrame()
        {
            VisionFrameSnapshot snapshot;
            bool ownsSnapshot;
            if (_throttleGate.TryTakePending(out snapshot, out ownsSnapshot))
            {
                RenderFrameNow(snapshot, ownsSnapshot);
            }
        }

        private void RenderFrameNow(VisionFrameSnapshot snapshot, bool takeOwnership)
        {
            if (IsDisposed)
            {
                if (takeOwnership && snapshot != null)
                {
                    DisposeSnapshotSafely(snapshot);
                }

                return;
            }

            if (snapshot == null)
            {
                ClearCurrentDisplayFrame();
                return;
            }

            int previousWidth = _currentFrame != null ? _currentFrame.WidthPx : 0;
            int previousHeight = _currentFrame != null ? _currentFrame.HeightPx : 0;
            bool sizeChanged = previousWidth != snapshot.WidthPx || previousHeight != snapshot.HeightPx;

            WriteableBitmap nextBitmap;
            bool domainExpanded;
            HImage nextExpandedImage = null;
            try
            {
                nextBitmap = HalconImageBitmapConverter.ConvertSnapshotToBitmap(snapshot, out domainExpanded);
                if (domainExpanded)
                {
                    nextExpandedImage = snapshot.Image.FullDomain();
                }
            }
            catch (Exception ex)
            {
                nextExpandedImage?.Dispose();
                if (takeOwnership)
                {
                    DisposeSnapshotSafely(snapshot);
                }

                RaiseCanvasError("ConvertFrameToBitmap", "CANVAS_BITMAP_CONVERT_FAILED", "转换帧为 WPF 位图失败：" + ex.Message, ex);
                return;
            }

            VisionFrameSnapshot oldFrame = _currentFrame;
            bool oldOwnsFrame = _ownsCurrentFrame;
            HImage oldExpanded = _currentExpandedDisplayImage;

            _currentFrame = snapshot;
            _ownsCurrentFrame = takeOwnership;
            _currentImageBitmap = nextBitmap;
            _currentExpandedDisplayImage = nextExpandedImage;
            _lastFrameExpandedDomain = domainExpanded;

            try
            {
                if (sizeChanged || _isAutoFitActive || !_viewportTransform.IsValid)
                {
                    _isAutoFitActive = true;
                    Size viewport = GetCurrentViewportSizeDip();
                    if (!viewport.IsEmpty)
                    {
                        Rect fitPart = CanvasViewportTransform.ComputeFitImagePart(snapshot.WidthPx, snapshot.HeightPx, viewport);
                        _viewportTransform = new CanvasViewportTransform(fitPart, viewport);
                    }
                }

                if (_brushMaskController.HasMask)
                {
                    RefreshMaskOverlayBitmap();
                }

                UpdateFrameMetadata(snapshot);
                UpdateZoomReadoutAndScene();
                SyncFrameSnapshotDpReference(snapshot);
            }
            finally
            {
                oldExpanded?.Dispose();
                if (oldOwnsFrame && oldFrame != null && !ReferenceEquals(oldFrame, snapshot))
                {
                    DisposeSnapshotSafely(oldFrame);
                }
            }
        }

        private void ClearCurrentDisplayFrame()
        {
            VisionFrameSnapshot oldFrame = _currentFrame;
            bool oldOwnsFrame = _ownsCurrentFrame;

            _currentFrame = null;
            _ownsCurrentFrame = false;
            _currentImageBitmap = null;
            _currentMaskBitmap = null;
            _lastFrameExpandedDomain = false;
            DisposeExpandedDisplayImage();

            if (oldOwnsFrame && oldFrame != null)
            {
                DisposeSnapshotSafely(oldFrame);
            }

            SetValue(HasFramePropertyKey, false);
            SetValue(ImageWidthPxPropertyKey, 0);
            SetValue(ImageHeightPxPropertyKey, 0);
            SetValue(ImageResolutionTextPropertyKey, "无图像");
            UpdatePixelProbe(CanvasPixelProbeInfo.Outside);
            _viewportTransform = CanvasViewportTransform.Empty;
            PushSceneToSurface();
            SyncFrameSnapshotDpReference(null);
        }

        private void RefreshMaskOverlayBitmap()
        {
            if (_currentFrame == null || !_brushMaskController.HasMask)
            {
                _currentMaskBitmap = null;
                return;
            }

            HRegion maskCopy;
            if (!_brushMaskController.TryCreateDisplayRegionCopy(out maskCopy))
            {
                _currentMaskBitmap = null;
                return;
            }

            using (maskCopy)
            {
                _currentMaskBitmap = HalconImageBitmapConverter.CreateMaskOverlayBitmap(
                    maskCopy,
                    _currentFrame.WidthPx,
                    _currentFrame.HeightPx);
            }
        }

        private void RestartResizeDebounce()
        {
            _resizeDebounceTimer.Stop();
            _resizeDebounceTimer.Start();
        }

        private Size GetCurrentViewportSizeDip()
        {
            if (_drawingSurface != null && _drawingSurface.ActualWidth > 1.0 && _drawingSurface.ActualHeight > 1.0)
            {
                return new Size(_drawingSurface.ActualWidth, _drawingSurface.ActualHeight);
            }

            if (ActualWidth > 1.0 && ActualHeight > 1.0)
            {
                return new Size(ActualWidth, ActualHeight);
            }

            if (_currentFrame != null && _currentFrame.WidthPx > 0 && _currentFrame.HeightPx > 0)
            {
                return new Size(_currentFrame.WidthPx, _currentFrame.HeightPx);
            }

            return Size.Empty;
        }

        private void UpdateZoomReadoutAndScene()
        {
            if (IsDisposed)
            {
                return;
            }

            double zoom = _viewportTransform.ComputeZoomPercent();
            SetValue(ZoomPercentPropertyKey, zoom);
            SetValue(ZoomPercentTextPropertyKey, string.Format(CultureInfo.InvariantCulture, "{0:F0}%", zoom));
            PushSceneToSurface();
        }

        private void PushSceneToSurface()
        {
            if (_drawingSurface == null || IsDisposed)
            {
                return;
            }

            IReadOnlyList<OverlayShapeDescriptor> overlays = _currentFrame != null ? _currentFrame.Overlays : Array.Empty<OverlayShapeDescriptor>();
            IReadOnlyList<OverlayTextDescriptor> texts = _currentFrame != null ? _currentFrame.Texts : Array.Empty<OverlayTextDescriptor>();
            IReadOnlyList<Point> activeHandlePointsDip = ComputeActiveHandlePointsDip();
            _lastActiveHandlePointsDip = activeHandlePointsDip;

            _drawingSurface.UpdateScene(
                _currentImageBitmap,
                _currentMaskBitmap,
                _currentFrame != null ? _currentFrame.WidthPx : 0,
                _currentFrame != null ? _currentFrame.HeightPx : 0,
                _viewportTransform,
                overlays,
                texts,
                _roiController.GetRois(),
                _roiController.SelectedRoiId,
                ShowCrosshair,
                InteractionMode == CanvasInteractionMode.BrushMask,
                BrushAction,
                BrushRadiusPx,
                _hasLastCursorImagePos,
                _lastCursorRowPx,
                _lastCursorColumnPx,
                _brushMaskController.IsStrokeActive,
                _brushMaskController.ActiveStrokePoints,
                OverlayRenderOptions,
                _circleCaliperController.Current,
                activeHandlePointsDip);
        }

        /// <summary>
        /// 计算当前拖拽中的活跃手柄屏幕坐标（单位：DIP），用于文本标注避让；无拖拽时返回空集合。
        /// </summary>
        internal IReadOnlyList<Point> ComputeActiveHandlePointsDip()
        {
            List<Point> points = null;
            if (_circleCaliperController.IsDragging)
            {
                double rowPx;
                double columnPx;
                Point caliperHandleDip;
                if (_circleCaliperController.TryGetActiveHandleImagePoint(out rowPx, out columnPx)
                    && _viewportTransform.TryImageToDip(rowPx, columnPx, out caliperHandleDip))
                {
                    points = new List<Point>(2);
                    points.Add(caliperHandleDip);
                }
            }

            if (_roiController.IsDragging
                && !string.IsNullOrEmpty(_activeRoiHandleId)
                && _activeRoiHandleRole != RoiHandleRole.None)
            {
                Point roiHandleDip;
                if (TryGetActiveRoiHandleDip(out roiHandleDip))
                {
                    if (points == null)
                    {
                        points = new List<Point>(2);
                    }

                    points.Add(roiHandleDip);
                }
            }

            return points != null ? (IReadOnlyList<Point>)points.AsReadOnly() : Array.Empty<Point>();
        }

        /// <summary>
        /// 在 ROI 拖拽开始后记录活跃控制点角色（与 <see cref="RoiOverlayController"/> 命中顺序保持一致），用于拖动期文本避让。
        /// </summary>
        private void CaptureActiveRoiHandle(Point dipPoint)
        {
            string selectedRoiId = _roiController.SelectedRoiId;
            if (string.IsNullOrEmpty(selectedRoiId))
            {
                ClearActiveRoiHandle();
                return;
            }

            RoiShape selectedShape = null;
            IReadOnlyList<RoiShape> shapes = _roiController.GetRois();
            for (int i = 0; i < shapes.Count; i++)
            {
                RoiShape shape = shapes[i];
                if (shape != null && string.Equals(shape.Id, selectedRoiId, StringComparison.Ordinal))
                {
                    selectedShape = shape;
                    break;
                }
            }

            if (selectedShape == null)
            {
                ClearActiveRoiHandle();
                return;
            }

            RoiHandleRole activeRole = FindActiveRoiHandleRole(selectedShape, dipPoint, _viewportTransform);
            if (activeRole == RoiHandleRole.None)
            {
                ClearActiveRoiHandle();
                return;
            }

            _activeRoiHandleId = selectedRoiId;
            _activeRoiHandleRole = activeRole;
        }

        private void ClearActiveRoiHandle()
        {
            _activeRoiHandleId = null;
            _activeRoiHandleRole = RoiHandleRole.None;
        }

        private bool TryGetActiveRoiHandleDip(out Point handleDip)
        {
            handleDip = default(Point);
            IReadOnlyList<RoiShape> shapes = _roiController.GetRois();
            for (int i = 0; i < shapes.Count; i++)
            {
                RoiShape shape = shapes[i];
                if (shape == null || !string.Equals(shape.Id, _activeRoiHandleId, StringComparison.Ordinal))
                {
                    continue;
                }

                IReadOnlyList<RoiHandleDescriptor> handles = RoiOverlayController.GetHandles(shape);
                for (int h = 0; h < handles.Count; h++)
                {
                    if (handles[h].Role != _activeRoiHandleRole)
                    {
                        continue;
                    }

                    return _viewportTransform.TryImageToDip(handles[h].RowPx, handles[h].ColumnPx, out handleDip);
                }

                return false;
            }

            return false;
        }

        /// <summary>
        /// 按 <see cref="RoiOverlayController"/> 相同命中顺序解析给定 ROI 在鼠标按下点对应的控制点角色：
        /// 优先首个落在 9 DIP 命中半径内的显式手柄，否则回落到整体平移角色（MoveBody / PointAnchor）。
        /// </summary>
        internal static RoiHandleRole FindActiveRoiHandleRole(RoiShape shape, Point dipPoint, CanvasViewportTransform transform)
        {
            if (shape == null || transform == null || !transform.IsValid)
            {
                return RoiHandleRole.None;
            }

            IReadOnlyList<RoiHandleDescriptor> handles = RoiOverlayController.GetHandles(shape);
            double hitRadiusSq = RoiOverlayController.HandleHitRadiusDip * RoiOverlayController.HandleHitRadiusDip;
            for (int i = 0; i < handles.Count; i++)
            {
                Point handleDip;
                if (!transform.TryImageToDip(handles[i].RowPx, handles[i].ColumnPx, out handleDip))
                {
                    continue;
                }

                double dx = handleDip.X - dipPoint.X;
                double dy = handleDip.Y - dipPoint.Y;
                if (dx * dx + dy * dy <= hitRadiusSq)
                {
                    return handles[i].Role;
                }
            }

            for (int i = 0; i < handles.Count; i++)
            {
                if (handles[i].Role == RoiHandleRole.MoveBody || handles[i].Role == RoiHandleRole.PointAnchor)
                {
                    return handles[i].Role;
                }
            }

            return handles.Count > 0 ? handles[0].Role : RoiHandleRole.None;
        }

        private void UpdateFrameMetadata(VisionFrameSnapshot snapshot)
        {
            SetValue(HasFramePropertyKey, true);
            SetValue(ImageWidthPxPropertyKey, snapshot.WidthPx);
            SetValue(ImageHeightPxPropertyKey, snapshot.HeightPx);
            SetValue(
                ImageResolutionTextPropertyKey,
                string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} × {1} · {2}ch",
                    snapshot.WidthPx,
                    snapshot.HeightPx,
                    snapshot.ChannelCount));
        }

        private void SyncFrameSnapshotDpReference(VisionFrameSnapshot snapshot)
        {
            try
            {
                _isUpdatingFrameSnapshotDpInternally = true;
                SetCurrentValue(FrameSnapshotProperty, snapshot);
            }
            finally
            {
                _isUpdatingFrameSnapshotDpInternally = false;
            }
        }

        private void UpdatePixelProbeFromImage(double rowPx, double columnPx)
        {
            if (_currentFrame == null)
            {
                UpdatePixelProbe(CanvasPixelProbeInfo.Outside);
                return;
            }

            if (double.IsNaN(rowPx) || double.IsInfinity(rowPx) || double.IsNaN(columnPx) || double.IsInfinity(columnPx))
            {
                UpdatePixelProbe(CanvasPixelProbeInfo.Outside);
                return;
            }

            int intRow = (int)Math.Floor(rowPx);
            int intCol = (int)Math.Floor(columnPx);
            if (intRow < 0 || intRow >= _currentFrame.HeightPx || intCol < 0 || intCol >= _currentFrame.WidthPx)
            {
                UpdatePixelProbe(CanvasPixelProbeInfo.Outside);
                return;
            }

            HImage probeSource = _currentExpandedDisplayImage ?? _currentFrame.Image;
            string grayText = "—";
            try
            {
                using (HTuple gray = probeSource.GetGrayval(intRow, intCol))
                {
                    if (gray != null && gray.Length == 1)
                    {
                        grayText = FormatGrayComponent(gray[0]);
                    }
                    else if (gray != null && gray.Length >= 3)
                    {
                        grayText = string.Format(
                            CultureInfo.InvariantCulture,
                            "R:{0} G:{1} B:{2}",
                            FormatGrayComponent(gray[0]),
                            FormatGrayComponent(gray[1]),
                            FormatGrayComponent(gray[2]));
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("读取像素 ({0}, {1}) 灰度失败：{2}", intRow, intCol, ex.Message);
            }

            UpdatePixelProbe(new CanvasPixelProbeInfo(true, rowPx, columnPx, _currentFrame.ChannelCount, grayText));
        }

        private static string FormatGrayComponent(HTupleElements element)
        {
            if (element.Type == HTupleType.INTEGER)
            {
                return element.I.ToString(CultureInfo.InvariantCulture);
            }

            return Math.Round(element.D).ToString("F0", CultureInfo.InvariantCulture);
        }

        private void UpdatePixelProbe(CanvasPixelProbeInfo probe)
        {
            CanvasPixelProbeInfo safe = probe ?? CanvasPixelProbeInfo.Outside;
            SetValue(PixelProbePropertyKey, safe);
            SetValue(PixelProbeTextPropertyKey, safe.FormatDisplayText());
        }

        private void ApplyInteractionCursor()
        {
            if (_drawingSurface == null || IsDisposed)
            {
                return;
            }

            _drawingSurface.Cursor = ActiveInteractionProfile.SuggestedCursor;
        }

        private void ReleaseSurfaceCapture()
        {
            if (_drawingSurface != null && _drawingSurface.IsMouseCaptured)
            {
                _drawingSurface.ReleaseMouseCapture();
            }
        }

        private void DisposeExpandedDisplayImage()
        {
            HImage old = _currentExpandedDisplayImage;
            _currentExpandedDisplayImage = null;
            if (old == null)
            {
                return;
            }

            try
            {
                old.Dispose();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("释放全定义域显示副本 HImage 失败：{0}", ex);
            }
        }

        private void ToggleCrosshair()
        {
            ShowCrosshair = !ShowCrosshair;
        }

        private void SaveOriginalImageViaDialog()
        {
            if (IsDisposed || _currentFrame == null)
            {
                return;
            }

            SaveFileDialog dialog = new SaveFileDialog
            {
                Title = "保存原始图像",
                Filter = "PNG 无损图像 (*.png)|*.png",
                DefaultExt = ".png",
                FileName = "frame-original.png"
            };

            if (dialog.ShowDialog() != true)
            {
                return;
            }

            OperationResult result = _imageService.WriteLosslessPng(_currentFrame.Image, dialog.FileName);
            if (!result.IsSuccess)
            {
                RaiseCanvasError("SaveOriginalImage", result.ErrorCode, result.Message, null);
            }
        }

        private void SaveRenderedViewViaDialog()
        {
            if (IsDisposed || !IsHalconInitialized)
            {
                return;
            }

            SaveFileDialog dialog = new SaveFileDialog
            {
                Title = "保存叠加视图截图",
                Filter = "PNG 无损图像 (*.png)|*.png",
                DefaultExt = ".png",
                FileName = "frame-rendered.png"
            };

            if (dialog.ShowDialog() != true)
            {
                return;
            }

            OperationResult<HalconObjectGuard<HImage>> dumpResult = DumpRenderedViewImage();
            if (!dumpResult.IsSuccess)
            {
                RaiseCanvasError("SaveRenderedView", dumpResult.ErrorCode, dumpResult.Message, null);
                return;
            }

            using (HalconObjectGuard<HImage> guard = dumpResult.Value)
            {
                OperationResult saveResult = _imageService.WriteLosslessPng(guard.Value, dialog.FileName);
                if (!saveResult.IsSuccess)
                {
                    RaiseCanvasError("SaveRenderedView", saveResult.ErrorCode, saveResult.Message, null);
                }
            }
        }

        private void RaiseCanvasError(string context, string errorCode, string message, Exception ex)
        {
            Trace.TraceWarning("VisionCanvasControl [{0}/{1}] {2}", context, errorCode, message);
            CanvasError?.Invoke(this, new CanvasErrorEventArgs(context, errorCode, message, ex));
        }

        private static void DisposeSnapshotSafely(VisionFrameSnapshot snapshot)
        {
            if (snapshot == null)
            {
                return;
            }

            try
            {
                snapshot.Dispose();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("释放 VisionFrameSnapshot 失败：{0}", ex);
            }
        }

        #endregion
    }
}
