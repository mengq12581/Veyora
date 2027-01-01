using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Veyora.Studio.Wpf.Controls
{
    /// <summary>
    /// 矢量图标控件：按 <see cref="IconKey"/> 从资源词典查找 <c>Studio.Icon.&lt;Key&gt;</c> 几何图形，
    /// 模板以描边 Path 渲染（无字体依赖，缩放清晰）。
    /// </summary>
    public sealed class StudioIcon : Control
    {
        /// <summary>图标键依赖属性（对应资源键 Studio.Icon.&lt;Key&gt;）。</summary>
        public static readonly DependencyProperty IconKeyProperty = DependencyProperty.Register(
            nameof(IconKey),
            typeof(string),
            typeof(StudioIcon),
            new PropertyMetadata(null, OnIconKeyChanged));

        /// <summary>已解析的几何图形依赖属性（模板绑定 Path.Data）。</summary>
        public static readonly DependencyProperty IconGeometryProperty = DependencyProperty.Register(
            nameof(IconGeometry),
            typeof(Geometry),
            typeof(StudioIcon),
            new PropertyMetadata(null));

        /// <summary>初始化图标控件并在加载后刷新几何图形（资源可能尚未就绪）。</summary>
        public StudioIcon()
        {
            Focusable = false;
            IsHitTestVisible = false;
            Loaded += OnLoaded;
        }

        /// <summary>资源键后缀，例如 "Save" 对应 Studio.Icon.Save。</summary>
        public string IconKey
        {
            get => (string)GetValue(IconKeyProperty);
            set => SetValue(IconKeyProperty, value);
        }

        /// <summary>解析后的几何图形。</summary>
        public Geometry IconGeometry
        {
            get => (Geometry)GetValue(IconGeometryProperty);
            private set => SetValue(IconGeometryProperty, value);
        }

        private static void OnIconKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((StudioIcon)d).UpdateGeometry();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            UpdateGeometry();
        }

        private void UpdateGeometry()
        {
            string key = IconKey;
            Geometry geometry = null;
            if (!string.IsNullOrEmpty(key))
            {
                geometry = TryFindResource("Studio.Icon." + key) as Geometry;
            }

            IconGeometry = geometry;
        }
    }
}
