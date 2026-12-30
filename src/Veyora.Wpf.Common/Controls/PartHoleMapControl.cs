using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Veyora.Wpf.Common.Models;
using WpfCanvas = System.Windows.Controls.Canvas;

namespace Veyora.Wpf.Common.Controls
{
    /// <summary>孔位点击路由事件参数。</summary>
    public sealed class HoleClickedEventArgs : RoutedEventArgs
    {
        /// <summary>创建孔位点击事件参数。</summary>
        public HoleClickedEventArgs(RoutedEvent routedEvent, object source, HoleMapItem hole)
            : base(routedEvent, source)
        {
            Hole = hole;
        }

        /// <summary>被点击的孔位节点。</summary>
        public HoleMapItem Hole { get; }
    }

    /// <summary>
    /// A/B 面工件孔位分布可视化控件：纯矢量渲染单件 27 孔或双件 54 孔工件的 A/B 面孔位状态图。
    /// 仅消费 <see cref="HoleMapItem"/> 纯视图模型，零算法 / 领域依赖；支持点击联动、双向选中与键盘方向键导航。
    /// 模板位于 Themes/Controls/PartHoleMapControl.xaml（PART_HoleCanvas + PART_EmptyText）。
    /// </summary>
    public class PartHoleMapControl : Control
    {
        /// <summary>孔位点击冒泡路由事件。</summary>
        public static readonly RoutedEvent HoleClickedEvent = EventManager.RegisterRoutedEvent(
            "HoleClicked",
            RoutingStrategy.Bubble,
            typeof(EventHandler<HoleClickedEventArgs>),
            typeof(PartHoleMapControl));

        /// <summary>孔位数据源依赖属性。</summary>
        public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
            nameof(ItemsSource),
            typeof(IEnumerable<HoleMapItem>),
            typeof(PartHoleMapControl),
            new PropertyMetadata(null, OnItemsSourceChanged));

        /// <summary>选中孔位联合键依赖属性（双向绑定）。</summary>
        public static readonly DependencyProperty SelectedHoleKeyProperty = DependencyProperty.Register(
            nameof(SelectedHoleKey),
            typeof(string),
            typeof(PartHoleMapControl),
            new FrameworkPropertyMetadata(
                null,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnSelectedHoleKeyChanged));

        /// <summary>选中孔位对象依赖属性（双向绑定）。</summary>
        public static readonly DependencyProperty SelectedHoleProperty = DependencyProperty.Register(
            nameof(SelectedHole),
            typeof(HoleMapItem),
            typeof(PartHoleMapControl),
            new FrameworkPropertyMetadata(
                null,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnSelectedHoleChanged));

        /// <summary>面过滤依赖属性：null / "" 显示全部分面双栏 A|B；"A" / "B" 聚焦单面。</summary>
        public static readonly DependencyProperty ActiveFaceFilterProperty = DependencyProperty.Register(
            nameof(ActiveFaceFilter),
            typeof(string),
            typeof(PartHoleMapControl),
            new PropertyMetadata(null, OnLayoutInputChanged));

        /// <summary>双件模式依赖属性：true 时按 PartSlot 左右并排渲染双件 54 孔。</summary>
        public static readonly DependencyProperty IsDualPartModeProperty = DependencyProperty.Register(
            nameof(IsDualPartMode),
            typeof(bool),
            typeof(PartHoleMapControl),
            new PropertyMetadata(false, OnLayoutInputChanged));

        /// <summary>孔位点击命令依赖属性，参数为被点击的 <see cref="HoleMapItem"/>。</summary>
        public static readonly DependencyProperty HoleClickedCommandProperty = DependencyProperty.Register(
            nameof(HoleClickedCommand),
            typeof(ICommand),
            typeof(PartHoleMapControl),
            new PropertyMetadata(null));

        private WpfCanvas _canvas;
        private TextBlock _emptyText;
        private HoleMapLayoutResult _lastLayout = new HoleMapLayoutResult(new List<HoleMapNodeLayout>(), new List<HoleMapFrameLayout>());
        private readonly Dictionary<HoleMapItem, HoleNodeVisual> _nodeVisuals = new Dictionary<HoleMapItem, HoleNodeVisual>();
        private readonly List<HoleMapItem> _subscribedItems = new List<HoleMapItem>();
        private INotifyCollectionChanged _subscribedCollection;
        private bool _isSyncingSelection;

        static PartHoleMapControl()
        {
            DefaultStyleKeyProperty.OverrideMetadata(
                typeof(PartHoleMapControl),
                new FrameworkPropertyMetadata(typeof(PartHoleMapControl)));
        }

        /// <summary>孔位点击冒泡事件。</summary>
        public event EventHandler<HoleClickedEventArgs> HoleClicked
        {
            add { AddHandler(HoleClickedEvent, value); }
            remove { RemoveHandler(HoleClickedEvent, value); }
        }

        /// <summary>孔位数据源。</summary>
        public IEnumerable<HoleMapItem> ItemsSource
        {
            get { return (IEnumerable<HoleMapItem>)GetValue(ItemsSourceProperty); }
            set { SetValue(ItemsSourceProperty, value); }
        }

        /// <summary>选中孔位联合键（双向绑定）。</summary>
        public string SelectedHoleKey
        {
            get { return (string)GetValue(SelectedHoleKeyProperty); }
            set { SetValue(SelectedHoleKeyProperty, value); }
        }

        /// <summary>选中孔位对象（双向绑定）。</summary>
        public HoleMapItem SelectedHole
        {
            get { return (HoleMapItem)GetValue(SelectedHoleProperty); }
            set { SetValue(SelectedHoleProperty, value); }
        }

        /// <summary>面过滤：null / "" 显示全部分面；"A" / "B" 聚焦单面。</summary>
        public string ActiveFaceFilter
        {
            get { return (string)GetValue(ActiveFaceFilterProperty); }
            set { SetValue(ActiveFaceFilterProperty, value); }
        }

        /// <summary>是否双件模式（左右并排 54 孔）。</summary>
        public bool IsDualPartMode
        {
            get { return (bool)GetValue(IsDualPartModeProperty); }
            set { SetValue(IsDualPartModeProperty, value); }
        }

        /// <summary>孔位点击命令。</summary>
        public ICommand HoleClickedCommand
        {
            get { return (ICommand)GetValue(HoleClickedCommandProperty); }
            set { SetValue(HoleClickedCommandProperty, value); }
        }

        /// <summary>当前一次布局结果（供宿主与自动化测试读取，不含视觉树依赖）。</summary>
        public HoleMapLayoutResult LastLayout
        {
            get { return _lastLayout; }
        }

        /// <summary>
        /// 选中指定孔位（双向同步 SelectedHole / SelectedHoleKey 与节点 IsSelected）。
        /// </summary>
        public void SelectHole(HoleMapItem item, bool raiseEvents)
        {
            SyncSelectionFromItem(item);
            if (raiseEvents && item != null)
            {
                RaiseEvent(new HoleClickedEventArgs(HoleClickedEvent, this, item));
                ICommand command = HoleClickedCommand;
                if (command != null && command.CanExecute(item))
                {
                    command.Execute(item);
                }
            }
        }

        /// <summary>清除当前选中。</summary>
        public void ClearSelection()
        {
            SyncSelectionFromItem(null);
        }

        /// <inheritdoc />
        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            _canvas = GetTemplateChild("PART_HoleCanvas") as WpfCanvas;
            _emptyText = GetTemplateChild("PART_EmptyText") as TextBlock;
            RebuildVisuals();
        }

        /// <inheritdoc />
        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            RebuildVisuals();
        }

        /// <inheritdoc />
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Left || e.Key == Key.Right || e.Key == Key.Up || e.Key == Key.Down)
            {
                if (MoveSelectionByDirection(e.Key))
                {
                    e.Handled = true;
                    return;
                }
            }
            else if (e.Key == Key.Enter || e.Key == Key.Space)
            {
                HoleMapItem current = SelectedHole;
                if (current != null)
                {
                    SelectHole(current, true);
                    e.Handled = true;
                    return;
                }
            }

            base.OnKeyDown(e);
        }

        private static void OnItemsSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            PartHoleMapControl control = (PartHoleMapControl)d;
            control.ResubscribeItems();
            control.SyncSelectionFromItems();
            control.RebuildVisuals();
        }

        private static void OnLayoutInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((PartHoleMapControl)d).RebuildVisuals();
        }

        private static void OnSelectedHoleKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            PartHoleMapControl control = (PartHoleMapControl)d;
            if (control._isSyncingSelection)
            {
                return;
            }

            string key = e.NewValue as string;
            if (string.IsNullOrEmpty(key))
            {
                control.SyncSelectionFromItem(null);
                return;
            }

            HoleMapItem match = control.FindItemByKey(key);
            control.SyncSelectionFromItem(match);
        }

        private static void OnSelectedHoleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            PartHoleMapControl control = (PartHoleMapControl)d;
            if (control._isSyncingSelection)
            {
                return;
            }

            HoleMapItem item = e.NewValue as HoleMapItem;
            control.SyncSelectionFromItem(item);
        }

        private void ResubscribeItems()
        {
            foreach (HoleMapItem item in _subscribedItems)
            {
                PropertyChangedEventManager.RemoveHandler(item, OnItemPropertyChanged, string.Empty);
            }

            _subscribedItems.Clear();

            if (_subscribedCollection != null)
            {
                CollectionChangedEventManager.RemoveHandler(_subscribedCollection, OnItemsCollectionChanged);
                _subscribedCollection = null;
            }

            IEnumerable<HoleMapItem> source = ItemsSource;
            if (source == null)
            {
                return;
            }

            foreach (HoleMapItem item in source)
            {
                if (item == null)
                {
                    continue;
                }

                PropertyChangedEventManager.AddHandler(item, OnItemPropertyChanged, string.Empty);
                _subscribedItems.Add(item);
            }

            INotifyCollectionChanged observable = source as INotifyCollectionChanged;
            if (observable != null)
            {
                CollectionChangedEventManager.AddHandler(observable, OnItemsCollectionChanged);
                _subscribedCollection = observable;
            }
        }

        private void OnItemsCollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            ResubscribeItems();
            SyncSelectionFromItems();
            RebuildVisuals();
        }

        private void OnItemPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            HoleMapItem item = sender as HoleMapItem;
            if (item == null)
            {
                return;
            }

            if (e.PropertyName == nameof(HoleMapItem.IsSelected))
            {
                if (!_isSyncingSelection && item.IsSelected)
                {
                    SyncSelectionFromItem(item);
                }

                return;
            }

            if (e.PropertyName == nameof(HoleMapItem.Status)
                || e.PropertyName == nameof(HoleMapItem.StatusCode)
                || e.PropertyName == nameof(HoleMapItem.TooltipSummary))
            {
                UpdateNodeVisual(item);
            }
        }

        private void SyncSelectionFromItems()
        {
            if (SelectedHole != null)
            {
                foreach (HoleMapItem item in EnumerateItems())
                {
                    if (ReferenceEquals(item, SelectedHole))
                    {
                        SyncSelectionFromItem(item);
                        return;
                    }
                }
            }

            if (!string.IsNullOrEmpty(SelectedHoleKey))
            {
                HoleMapItem match = FindItemByKey(SelectedHoleKey);
                if (match != null)
                {
                    SyncSelectionFromItem(match);
                    return;
                }
            }

            SyncSelectionFromItem(null);
        }

        private void SyncSelectionFromItem(HoleMapItem item)
        {
            _isSyncingSelection = true;
            try
            {
                foreach (HoleMapItem candidate in EnumerateItems())
                {
                    candidate.IsSelected = ReferenceEquals(candidate, item);
                }

                if (!ReferenceEquals(SelectedHole, item))
                {
                    SetCurrentValue(SelectedHoleProperty, item);
                }

                string key = item != null ? item.HoleKey : null;
                if (!string.Equals(SelectedHoleKey, key, StringComparison.Ordinal))
                {
                    SetCurrentValue(SelectedHoleKeyProperty, key);
                }
            }
            finally
            {
                _isSyncingSelection = false;
            }

            UpdateSelectionVisuals();
        }

        private HoleMapItem FindItemByKey(string key)
        {
            foreach (HoleMapItem item in EnumerateItems())
            {
                if (string.Equals(item.HoleKey, key, StringComparison.Ordinal))
                {
                    return item;
                }
            }

            return null;
        }

        private IEnumerable<HoleMapItem> EnumerateItems()
        {
            IEnumerable<HoleMapItem> source = ItemsSource;
            if (source == null)
            {
                yield break;
            }

            foreach (HoleMapItem item in source)
            {
                if (item != null)
                {
                    yield return item;
                }
            }
        }

        private void DetachNodeVisuals()
        {
            foreach (KeyValuePair<HoleMapItem, HoleNodeVisual> pair in _nodeVisuals)
            {
                pair.Value.Root.MouseLeftButtonDown -= OnNodeMouseLeftButtonDown;
                pair.Value.Root.KeyDown -= OnNodeKeyDown;
            }
        }

        private void RebuildVisuals()
        {
            if (_canvas == null)
            {
                return;
            }

            // 清节点前显式解绑每个节点的事件处理器，避免旧节点被 Canvas 释放后仍持有控件委托。
            DetachNodeVisuals();
            _canvas.Children.Clear();
            _nodeVisuals.Clear();

            double width = ActualWidth > 0.0 ? ActualWidth : 640.0;
            double height = ActualHeight > 0.0 ? ActualHeight : 360.0;
            HoleMapLayoutResult layout = HoleMapLayoutEngine.Compute(
                ItemsSource,
                IsDualPartMode,
                ActiveFaceFilter,
                width,
                height);
            _lastLayout = layout;

            foreach (HoleMapFrameLayout frame in layout.Frames)
            {
                _canvas.Children.Add(CreateFrameVisual(frame));
            }

            foreach (HoleMapNodeLayout node in layout.Nodes)
            {
                HoleNodeVisual visual = CreateNodeVisual(node);
                _nodeVisuals[node.Item] = visual;
                _canvas.Children.Add(visual.Root);
            }

            if (_emptyText != null)
            {
                _emptyText.Visibility = layout.Nodes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private FrameworkElement CreateFrameVisual(HoleMapFrameLayout frame)
        {
            Grid content = new Grid();
            if (frame.Label.Length > 0)
            {
                TextBlock label = new TextBlock
                {
                    Text = frame.Label,
                    FontSize = 11.0,
                    Margin = new Thickness(6.0, 2.0, 0.0, 0.0),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    IsHitTestVisible = false
                };
                label.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text.Muted");
                label.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Family.Ui");
                content.Children.Add(label);
            }

            Border border = new Border
            {
                Width = Math.Max(0.0, frame.Bounds.Width),
                Height = Math.Max(0.0, frame.Bounds.Height),
                CornerRadius = new CornerRadius(6.0),
                BorderThickness = new Thickness(frame.IsPartFrame ? 1.5 : 1.0),
                Background = Brushes.Transparent,
                IsHitTestVisible = false,
                Child = content
            };
            border.SetResourceReference(Border.BorderBrushProperty, frame.IsPartFrame ? "Brush.Border.Default" : "Brush.Border.Subtle");
            WpfCanvas.SetLeft(border, frame.Bounds.X);
            WpfCanvas.SetTop(border, frame.Bounds.Y);
            return border;
        }

        private HoleNodeVisual CreateNodeVisual(HoleMapNodeLayout layout)
        {
            HoleMapItem item = layout.Item;
            Rect bounds = layout.Bounds;

            Grid root = new Grid
            {
                Width = bounds.Width,
                Height = bounds.Height,
                // Grid 无背景时 WPF 不参与命中测试；必须显式透明背景，真实鼠标点击孔位才能命中。
                Background = Brushes.Transparent,
                Tag = item,
                Focusable = true,
                Cursor = Cursors.Hand,
                RenderTransformOrigin = new Point(0.5, 0.5),
                FocusVisualStyle = null,
                ToolTip = BuildTooltip(item)
            };
            KeyboardNavigation.SetIsTabStop(root, true);

            Ellipse ring = new Ellipse
            {
                StrokeThickness = 2.0,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };

            double bodySize = Math.Max(4.0, bounds.Width - 4.0);
            Ellipse body = new Ellipse
            {
                Width = bodySize,
                Height = bodySize,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                StrokeThickness = 2.0,
                IsHitTestVisible = false
            };

            TextBlock label = new TextBlock
            {
                Text = item.HoleLabel ?? string.Empty,
                FontSize = 11.0,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            label.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Family.Mono");

            root.Children.Add(ring);
            root.Children.Add(body);
            root.Children.Add(label);
            root.MouseLeftButtonDown += OnNodeMouseLeftButtonDown;
            root.KeyDown += OnNodeKeyDown;

            WpfCanvas.SetLeft(root, bounds.X);
            WpfCanvas.SetTop(root, bounds.Y);

            HoleNodeVisual visual = new HoleNodeVisual(root, ring, body, label);
            ApplyNodeVisual(visual, item, IsItemSelected(item));
            return visual;
        }

        private static string BuildTooltip(HoleMapItem item)
        {
            if (!string.IsNullOrWhiteSpace(item.TooltipSummary))
            {
                return item.TooltipSummary;
            }

            string code = string.IsNullOrWhiteSpace(item.StatusCode) ? item.Status.ToString() : item.StatusCode;
            return item.HoleKey + " · " + code;
        }

        private bool IsItemSelected(HoleMapItem item)
        {
            if (item == null)
            {
                return false;
            }

            if (ReferenceEquals(SelectedHole, item))
            {
                return true;
            }

            return item.IsSelected;
        }

        private void OnNodeMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            FrameworkElement root = sender as FrameworkElement;
            HoleMapItem item = root != null ? root.Tag as HoleMapItem : null;
            if (item == null)
            {
                return;
            }

            root.Focus();
            SelectHole(item, true);
            e.Handled = true;
        }

        private void OnNodeKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter && e.Key != Key.Space)
            {
                return;
            }

            FrameworkElement root = sender as FrameworkElement;
            HoleMapItem item = root != null ? root.Tag as HoleMapItem : null;
            if (item != null)
            {
                SelectHole(item, true);
                e.Handled = true;
            }
        }

        private void ApplyNodeVisual(HoleNodeVisual visual, HoleMapItem item, bool isSelected)
        {
            switch (item.Status)
            {
                case HoleMapStatus.Ok:
                    visual.Body.SetResourceReference(Shape.FillProperty, "Brush.Status.Ok.Solid");
                    visual.Body.SetResourceReference(Shape.StrokeProperty, "Brush.Status.Ok.Border");
                    visual.Label.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text.OnAccent");
                    visual.Body.StrokeDashArray = null;
                    visual.Body.StrokeThickness = 2.0;
                    break;
                case HoleMapStatus.Ng:
                    visual.Body.SetResourceReference(Shape.FillProperty, "Brush.Status.Ng.Solid");
                    visual.Body.SetResourceReference(Shape.StrokeProperty, "Brush.Status.Ng.Border");
                    visual.Label.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text.OnAccent");
                    visual.Body.StrokeDashArray = null;
                    visual.Body.StrokeThickness = 2.5;
                    break;
                case HoleMapStatus.Skip:
                    visual.Body.SetResourceReference(Shape.FillProperty, "Brush.Bg.Subtle");
                    visual.Body.SetResourceReference(Shape.StrokeProperty, "Brush.Status.Skip.Border");
                    visual.Label.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Status.Skip.Text");
                    visual.Body.StrokeDashArray = new DoubleCollection(new double[] { 2.0, 2.0 });
                    visual.Body.StrokeThickness = 2.0;
                    break;
                case HoleMapStatus.Running:
                    visual.Body.SetResourceReference(Shape.FillProperty, "Brush.Status.Info.SoftBg");
                    visual.Body.SetResourceReference(Shape.StrokeProperty, "Brush.Status.Info.Solid");
                    visual.Label.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Status.Info.Text");
                    visual.Body.StrokeDashArray = null;
                    visual.Body.StrokeThickness = 2.0;
                    break;
                default:
                    visual.Body.SetResourceReference(Shape.FillProperty, "Brush.Bg.Surface");
                    visual.Body.SetResourceReference(Shape.StrokeProperty, "Brush.Border.Strong");
                    visual.Label.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text.Secondary");
                    visual.Body.StrokeDashArray = null;
                    visual.Body.StrokeThickness = 2.0;
                    break;
            }

            if (isSelected)
            {
                visual.Ring.Visibility = Visibility.Visible;
                visual.Ring.SetResourceReference(Shape.StrokeProperty, "Brush.Border.Focus");
                visual.Ring.StrokeThickness = 2.5;
                visual.Root.RenderTransform = new ScaleTransform(1.12, 1.12);
                Panel.SetZIndex(visual.Root, 10);
            }
            else
            {
                visual.Root.RenderTransform = Transform.Identity;
                Panel.SetZIndex(visual.Root, 1);
                if (item.Status == HoleMapStatus.Ng)
                {
                    visual.Ring.Visibility = Visibility.Visible;
                    visual.Ring.SetResourceReference(Shape.StrokeProperty, "Brush.Status.Ng.Solid");
                    visual.Ring.StrokeThickness = 2.0;
                }
                else
                {
                    visual.Ring.Visibility = Visibility.Collapsed;
                }
            }
        }

        private void UpdateNodeVisual(HoleMapItem item)
        {
            HoleNodeVisual visual;
            if (item == null || !_nodeVisuals.TryGetValue(item, out visual))
            {
                return;
            }

            visual.Root.ToolTip = BuildTooltip(item);
            ApplyNodeVisual(visual, item, IsItemSelected(item));
        }

        private void UpdateSelectionVisuals()
        {
            foreach (KeyValuePair<HoleMapItem, HoleNodeVisual> pair in _nodeVisuals)
            {
                ApplyNodeVisual(pair.Value, pair.Key, IsItemSelected(pair.Key));
            }
        }

        private bool MoveSelectionByDirection(Key key)
        {
            IReadOnlyList<HoleMapNodeLayout> nodes = _lastLayout.Nodes;
            if (nodes.Count == 0)
            {
                return false;
            }

            HoleMapItem current = SelectedHole;
            if (current == null && !string.IsNullOrEmpty(SelectedHoleKey))
            {
                current = FindItemByKey(SelectedHoleKey);
            }

            if (current == null)
            {
                SelectHole(nodes[0].Item, false);
                FocusNode(nodes[0].Item);
                return true;
            }

            Point origin = new Point(double.NaN, double.NaN);
            foreach (HoleMapNodeLayout node in nodes)
            {
                if (ReferenceEquals(node.Item, current))
                {
                    origin = node.Center;
                    break;
                }
            }

            if (double.IsNaN(origin.X))
            {
                return false;
            }

            HoleMapNodeLayout best = null;
            double bestScore = double.MaxValue;
            foreach (HoleMapNodeLayout node in nodes)
            {
                if (ReferenceEquals(node.Item, current))
                {
                    continue;
                }

                double dx = node.Center.X - origin.X;
                double dy = node.Center.Y - origin.Y;
                double primary;
                double secondary;
                switch (key)
                {
                    case Key.Left:
                        if (dx >= -0.5)
                        {
                            continue;
                        }

                        primary = -dx;
                        secondary = Math.Abs(dy);
                        break;
                    case Key.Right:
                        if (dx <= 0.5)
                        {
                            continue;
                        }

                        primary = dx;
                        secondary = Math.Abs(dy);
                        break;
                    case Key.Up:
                        if (dy >= -0.5)
                        {
                            continue;
                        }

                        primary = -dy;
                        secondary = Math.Abs(dx);
                        break;
                    default:
                        if (dy <= 0.5)
                        {
                            continue;
                        }

                        primary = dy;
                        secondary = Math.Abs(dx);
                        break;
                }

                // 主方向距离优先，横向偏差作为惩罚，保证网格与坐标模式下都能直观移动。
                double score = primary + secondary * 2.0;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = node;
                }
            }

            if (best == null)
            {
                return false;
            }

            SelectHole(best.Item, false);
            FocusNode(best.Item);
            return true;
        }

        private void FocusNode(HoleMapItem item)
        {
            HoleNodeVisual visual;
            if (item != null && _nodeVisuals.TryGetValue(item, out visual))
            {
                visual.Root.Focus();
            }
        }

        private sealed class HoleNodeVisual
        {
            public HoleNodeVisual(Grid root, Ellipse ring, Ellipse body, TextBlock label)
            {
                Root = root;
                Ring = ring;
                Body = body;
                Label = label;
            }

            public Grid Root { get; }

            public Ellipse Ring { get; }

            public Ellipse Body { get; }

            public TextBlock Label { get; }
        }
    }
}
