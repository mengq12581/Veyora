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
    /// 流程顺序连接线绘制层：按节点列表顺序绘制带箭头的连接线（真实顺序关系，不表示自由 DAG）。
    /// 订阅节点集合与坐标变化自动重绘，只负责显示，不参与命中测试；
    /// 仅在控件位于活动视觉树（Loaded）期间订阅，Unloaded 时立即退订，避免已卸载控件继续被旧工程对象持有。
    /// </summary>
    public sealed class FlowEdgeLayer : FrameworkElement
    {
        /// <summary>节点集合依赖属性（FlowNodeViewModel 序列）。</summary>
        public static readonly DependencyProperty NodesProperty = DependencyProperty.Register(
            nameof(Nodes),
            typeof(IEnumerable),
            typeof(FlowEdgeLayer),
            new PropertyMetadata(null, OnNodesChanged));

        private readonly List<FlowNodeViewModel> _subscribed = new List<FlowNodeViewModel>();
        private INotifyCollectionChanged _observedCollection;
        private bool _isLoaded;

        private static readonly Pen EdgePen = CreateFrozenPen(Color.FromRgb(0xE3, 0x9A, 0x3D), 2.0);
        private static readonly Brush ArrowBrush = CreateFrozenBrush(Color.FromRgb(0xE3, 0x9A, 0x3D));

        /// <summary>初始化连接线层（不参与命中）。</summary>
        public FlowEdgeLayer()
        {
            IsHitTestVisible = false;
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        /// <summary>节点集合（FlowNodeViewModel 序列）。</summary>
        public IEnumerable Nodes
        {
            get => (IEnumerable)GetValue(NodesProperty);
            set => SetValue(NodesProperty, value);
        }

        private static void OnNodesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((FlowEdgeLayer)d).Rehook();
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

            FlowNodeViewModel previous = null;
            foreach (object item in nodes)
            {
                var current = item as FlowNodeViewModel;
                if (current == null)
                {
                    continue;
                }

                if (previous != null)
                {
                    DrawConnector(drawingContext, previous, current);
                }

                previous = current;
            }
        }

        private static void DrawConnector(DrawingContext drawingContext, FlowNodeViewModel from, FlowNodeViewModel to)
        {
            double x1 = from.X + StudioCanvasMetrics.NodeWidth / 2.0;
            double y1 = from.Y + StudioCanvasMetrics.NodeHeight + 5.0;
            double x2 = to.X + StudioCanvasMetrics.NodeWidth / 2.0;
            double y2 = to.Y - 5.0;
            if (Math.Abs(x1 - x2) < 0.5 && y2 < y1)
            {
                // 目标位于来源上方时不画重叠箭头，仍保持顺序连线语义。
                return;
            }

            drawingContext.DrawLine(EdgePen, new Point(x1, y1), new Point(x2, y2));
            const double arrowSize = 5.5;
            double angle = Math.Atan2(y2 - y1, x2 - x1);
            var tip = new Point(x2, y2);
            var left = new Point(x2 - arrowSize * Math.Cos(angle - Math.PI / 6.0), y2 - arrowSize * Math.Sin(angle - Math.PI / 6.0));
            var right = new Point(x2 - arrowSize * Math.Cos(angle + Math.PI / 6.0), y2 - arrowSize * Math.Sin(angle + Math.PI / 6.0));
            var geometry = new StreamGeometry();
            using (StreamGeometryContext context = geometry.Open())
            {
                context.BeginFigure(tip, true, true);
                context.LineTo(left, true, false);
                context.LineTo(right, true, false);
            }

            geometry.Freeze();
            drawingContext.DrawGeometry(ArrowBrush, null, geometry);
        }

        private static Pen CreateFrozenPen(Color color, double thickness)
        {
            var pen = new Pen(CreateFrozenBrush(color), thickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            pen.Freeze();
            return pen;
        }

        private static Brush CreateFrozenBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }
}
