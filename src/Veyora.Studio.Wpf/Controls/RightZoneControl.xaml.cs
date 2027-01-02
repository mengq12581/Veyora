using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

using Veyora.Core.Roi;
using Veyora.Halcon;
using Veyora.Studio.Wpf.ViewModels;
using Veyora.Wpf.Common.Canvas;

namespace Veyora.Studio.Wpf.Controls
{
    /// <summary>
    /// 右侧图像与结果区代码后置：按布局模式（均衡编辑 / 大图调试）调整行列排布与边框；
    /// 监听视图模型显示帧版本，将选源控制器生成的独立显示副本以 <c>SetFrame(copy, takeOwnership: true)</c>
    /// 喂入公共 <c>VisionCanvasControl</c>（空态自动调用 <c>SetFrame(null, false)</c>）；
    /// 业务状态全部由 <see cref="StudioWindowViewModel"/> 承载。
    /// </summary>
    public partial class RightZoneControl : UserControl
    {
        private const double DebugSidebarWidth = 300.0;
        private StudioWindowViewModel _viewModel;
        private bool _syncingCanvasFromViewModel;

        /// <summary>初始化右侧图像与结果区。</summary>
        public RightZoneControl()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            ImageViewer.RoiChanged += OnImageViewerRoiChanged;
            ImageViewer.CircleCaliperChanged += OnImageViewerCircleCaliperChanged;
        }

        /// <summary>
        /// 显式释放公共图像画布（由主窗口 <c>Closed</c> 调用）：清空当前帧并释放位图与 HALCON 句柄，
        /// 同时退订视图模型事件；重复调用安全。
        /// </summary>
        public void DisposeViewer()
        {
            DetachViewModel();
            if (ImageViewer != null)
            {
                try
                {
                    ImageViewer.RoiChanged -= OnImageViewerRoiChanged;
                    ImageViewer.CircleCaliperChanged -= OnImageViewerCircleCaliperChanged;
                    ImageViewer.SetFrame(null, false);
                    ImageViewer.Dispose();
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning("释放右侧图像画布失败：{0}", ex.Message);
                }
            }
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            // 控件卸载时已退订 ViewModel；重新挂载到视觉树后必须按当前 DataContext 重新订阅并同步当前布局模式与显示帧。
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

            ApplyLayoutMode();
            SyncDisplayFrame();
            SyncOverlayRenderOptions();
            SyncActiveRoiShape();
            SyncActiveCircleCaliper();
        }

        private void DetachViewModel()
        {
            if (_viewModel != null)
            {
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
                _viewModel = null;
            }
        }

        private void OnViewModelPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(StudioWindowViewModel.LayoutMode))
            {
                ApplyLayoutMode();
            }
            else if (e.PropertyName == nameof(StudioWindowViewModel.DisplayFrameVersion))
            {
                SyncDisplayFrame();
            }
            else if (e.PropertyName == nameof(StudioWindowViewModel.OverlayRenderOptions))
            {
                SyncOverlayRenderOptions();
            }
            else if (e.PropertyName == nameof(StudioWindowViewModel.ActiveRoiShape))
            {
                SyncActiveRoiShape();
            }
            else if (e.PropertyName == nameof(StudioWindowViewModel.ActiveCircleCaliper))
            {
                SyncActiveCircleCaliper();
            }
        }

        private void SyncOverlayRenderOptions()
        {
            if (ImageViewer == null)
            {
                return;
            }

            ImageViewer.OverlayRenderOptions = _viewModel != null
                ? _viewModel.OverlayRenderOptions ?? CanvasOverlayRenderOptions.Default
                : CanvasOverlayRenderOptions.Default;
        }

        private void SyncActiveRoiShape()
        {
            if (ImageViewer == null)
            {
                return;
            }

            RoiShape shape = _viewModel != null ? _viewModel.ActiveRoiShape : null;
            _syncingCanvasFromViewModel = true;
            try
            {
                if (shape == null)
                {
                    ImageViewer.ClearRois();
                }
                else
                {
                    ImageViewer.SetRois(new[] { shape });
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("同步编辑器 ROI 几何到画布失败：{0}", ex.Message);
            }
            finally
            {
                _syncingCanvasFromViewModel = false;
            }
        }

        private void SyncActiveCircleCaliper()
        {
            if (ImageViewer == null)
            {
                return;
            }

            CircleCaliperHandleModel caliper = _viewModel != null ? _viewModel.ActiveCircleCaliper : null;
            _syncingCanvasFromViewModel = true;
            try
            {
                if (caliper == null)
                {
                    ImageViewer.ClearCircleCaliper();
                }
                else
                {
                    ImageViewer.SetCircleCaliper(caliper);
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("同步编辑器圆卡尺几何到画布失败：{0}", ex.Message);
            }
            finally
            {
                _syncingCanvasFromViewModel = false;
            }
        }

        private void OnImageViewerRoiChanged(object sender, RoiChangedEventArgs e)
        {
            if (_syncingCanvasFromViewModel || _viewModel == null || e == null || e.Shape == null)
            {
                return;
            }

            _viewModel.NotifyCanvasRoiChanged(e.Shape);
        }

        private void OnImageViewerCircleCaliperChanged(object sender, CircleCaliperChangedEventArgs e)
        {
            if (_syncingCanvasFromViewModel || _viewModel == null || e == null || e.Caliper == null)
            {
                return;
            }

            _viewModel.NotifyCanvasCircleCaliperChanged(e.Caliper);
        }

        private void SyncDisplayFrame()
        {
            if (ImageViewer == null)
            {
                return;
            }

            VisionFrameSnapshot displayCopy;
            if (_viewModel != null && _viewModel.TryCreateDisplayFrameCopy(out displayCopy))
            {
                // 画布接管独立显示副本所有权；控制器持有的媒体快照原帧仍由控制器管理，二者生命周期 100% 隔离。
                ImageViewer.SetFrame(displayCopy, takeOwnership: true);
            }
            else
            {
                ImageViewer.SetFrame(null, false);
            }
        }

        private void ApplyLayoutMode()
        {
            bool debug = _viewModel != null && _viewModel.IsDebugMode;
            if (!debug)
            {
                ImageRow.Height = new GridLength(62, GridUnitType.Star);
                ResultsRow.Height = new GridLength(38, GridUnitType.Star);
                ImageCol.Width = new GridLength(1, GridUnitType.Star);
                SideCol.Width = new GridLength(0);
                Grid.SetRow(ResultsPane, 1);
                Grid.SetColumn(ResultsPane, 0);
                Grid.SetColumnSpan(ResultsPane, 2);
                ResultsPane.BorderThickness = new Thickness(0, 1, 0, 0);
                ImagePane.BorderThickness = new Thickness(0, 0, 0, 1);
            }
            else
            {
                ImageRow.Height = new GridLength(1, GridUnitType.Star);
                ResultsRow.Height = new GridLength(0);
                ImageCol.Width = new GridLength(1, GridUnitType.Star);
                SideCol.Width = new GridLength(DebugSidebarWidth);
                Grid.SetRow(ResultsPane, 0);
                Grid.SetColumn(ResultsPane, 1);
                Grid.SetColumnSpan(ResultsPane, 1);
                ResultsPane.BorderThickness = new Thickness(1, 0, 0, 0);
                ImagePane.BorderThickness = new Thickness(0);
            }
        }
    }
}
