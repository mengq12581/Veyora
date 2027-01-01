using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;

using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.Studio.Wpf.Controls
{
    /// <summary>
    /// 流程画布缩略导航：按节点世界坐标比例绘制节点块与当前视口范围（只读概览，不拦截输入）。
    /// 仅在控件位于活动视觉树（Loaded）期间订阅节点集合/坐标变化，Unloaded 时立即退订，
    /// 避免已卸载或已关闭窗口的控件继续被旧工程对象持有。
    /// </summary>
    public sealed class FlowMinimap : FrameworkElement
    {
        /// <summary>节点集合依赖属性。</summary>
        public static readonly DependencyProperty NodesProperty = DependencyProperty.Register(
            nameof(Nodes),
            typeof(IEnumerable),
            typeof(FlowMinimap),
            new PropertyMetadata(null, OnNodesChanged));

        /// <summary>当前选中节点依赖属性。</summary>
        public static readonly DependencyProperty SelectedNodeProperty = DependencyProperty.Register(
            nameof(SelectedNode),
            typeof(object),
            typeof(FlowMinimap),
            new PropertyMetadata(null, OnVisualPropertyChanged));

        private readonly List<FlowNodeViewModel> _subscribed = new List<FlowNodeViewModel>();
        private INotifyCollectionChanged _observedCollection;
        private bool _isLoaded;

        private static readonly Brush NodeBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xC9, 0xD2, 0xDB)));
        private static readonly Brush SelectedBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF0, 0xB0, 0x5C)));
        private static readonly Pen FramePen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(0xE5, 0x9A, 0x3C))), 1.0));

        /// <summary>初始化缩略导航（只读概览）。</summary>
        public FlowMinimap()
        {
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        /// <summary>节点集合（FlowNodeViewModel 序列）。</summary>
        public IEnumerable Nodes
        {
            get => (IEnumerable)GetValue(NodesProperty);
            set => SetValue(NodesProperty, value);
        }

        /// <summary>当前选中节点（高亮显示）。</summary>
        public object SelectedNode
        {
            get => GetValue(SelectedNodeProperty);
            set => SetValue(SelectedNodeProperty, value);
        }

        private static void OnNodesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((FlowMinimap)d).Rehook();
        }

        private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((FlowMinimap)d).InvalidateVisual();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _isLoaded = true;
            Rehook();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _isLoaded = false;
            Detach();
        }

        /// <summary>集合或节点来源变化时重建订阅；未加载状态下只刷新显示，不保留任何事件引用。</summary>
        private void Rehook()
        {
            Detach();
            if (_isLoaded)
            {
                Attach();
            }

            InvalidateVisual();
        }

        private void Attach()
        {
            IEnumerable nodes = Nodes;
            _observedCollection = nodes as INotifyCollectionChanged;
            if (_observedCollection != null)
            {
                _observedCollection.CollectionChanged += OnCollectionChanged;
            }

            if (nodes == null)
            {
                return;
            }

            foreach (object item in nodes)
            {
                var node = item as FlowNodeViewModel;
                if (node != null)
                {
                    node.PropertyChanged += OnNodePropertyChanged;
                    _subscribed.Add(node);
                }
            }
        }

        private void Detach()
        {
            if (_observedCollection != null)
            {
                _observedCollection.CollectionChanged -= OnCollectionChanged;
                _observedCollection = null;
            }

            foreach (FlowNodeViewModel node in _subscribed)
            {
                node.PropertyChanged -= OnNodePropertyChanged;
            }

            _subscribed.Clear();
        }

        private void OnCollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            Rehook();
        }

        private void OnNodePropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(FlowNodeViewModel.X) || e.PropertyName == nameof(FlowNodeViewModel.Y))
            {
                InvalidateVisual();
            }
        }

        /// <inheritdoc />
        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);
            IEnumerable nodes = Nodes;
            if (nodes == null)
            {
                return;
            }

            var list = new List<FlowNodeViewModel>();
            double minX = double.MaxValue;
            double minY = double.MaxValue;
            double maxX = double.MinValue;
            double maxY = double.MinValue;
            foreach (object item in nodes)
            {
                var node = item as FlowNodeViewModel;
                if (node == null)
                {
                    continue;
                }

                list.Add(node);
                minX = Math.Min(minX, node.X);
                minY = Math.Min(minY, node.Y);
                maxX = Math.Max(maxX, node.X + StudioCanvasMetrics.NodeWidth);
                maxY = Math.Max(maxY, node.Y + StudioCanvasMetrics.NodeHeight);
            }

            if (list.Count == 0)
            {
                return;
            }

            double width = Math.Max(1.0, ActualWidth);
            double height = Math.Max(1.0, ActualHeight);
            const double padding = 6.0;
            double spanX = Math.Max(1.0, maxX - minX);
            double spanY = Math.Max(1.0, maxY - minY);
            double scale = Math.Min((width - padding * 2.0) / spanX, (height - padding * 2.0) / spanY);
            if (scale <= 0)
            {
                return;
            }

            double offsetX = padding + ((width - padding * 2.0) - spanX * scale) / 2.0;
            double offsetY = padding + ((height - padding * 2.0) - spanY * scale) / 2.0;
            var selected = SelectedNode as FlowNodeViewModel;
            foreach (FlowNodeViewModel node in list)
            {
                double x = offsetX + (node.X - minX) * scale;
                double y = offsetY + (node.Y - minY) * scale;
                double w = Math.Max(18.0, StudioCanvasMetrics.NodeWidth * scale);
                double h = Math.Max(5.0, StudioCanvasMetrics.NodeHeight * scale);
                drawingContext.DrawRoundedRectangle(
                    ReferenceEquals(node, selected) ? SelectedBrush : NodeBrush,
                    null,
                    new Rect(x, y, w, h),
                    1.5,
                    1.5);
            }

            drawingContext.DrawRectangle(null, FramePen, new Rect(0.5, 0.5, Math.Max(0.0, width - 1.0), Math.Max(0.0, height - 1.0)));
        }

        private static T Freeze<T>(T freezable) where T : Freezable
        {
            freezable.Freeze();
            return freezable;
        }
    }
}
