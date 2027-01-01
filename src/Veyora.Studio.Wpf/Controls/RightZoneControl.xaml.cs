using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.Studio.Wpf.Controls
{
    /// <summary>
    /// 右侧图像与结果区代码后置：仅负责按布局模式（均衡编辑 / 大图调试）调整行列排布与边框，
    /// 业务状态全部由 <see cref="StudioWindowViewModel"/> 承载。
    /// </summary>
    public partial class RightZoneControl : UserControl
    {
        private const double DebugSidebarWidth = 300.0;
        private StudioWindowViewModel _viewModel;

        /// <summary>初始化右侧图像与结果区。</summary>
        public RightZoneControl()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            // 控件卸载时已退订 ViewModel；重新挂载到视觉树后必须按当前 DataContext 重新订阅并同步当前布局模式。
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
