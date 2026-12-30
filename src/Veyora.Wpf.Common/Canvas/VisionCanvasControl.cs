using System.Windows;
using System.Windows.Controls;

namespace Veyora.Wpf.Common.Canvas
{
    /// <summary>
    /// 视觉画布容器占位控件。
    /// 后续阶段将在本命名空间下挂载 HALCON <c>HSmartWindowControlWPF</c> 与交互 ROI 图层。
    /// </summary>
    public class VisionCanvasControl : ContentControl
    {
        /// <summary>
        /// 画布标题依赖属性。
        /// </summary>
        public static readonly DependencyProperty CanvasTitleProperty = DependencyProperty.Register(
            nameof(CanvasTitle),
            typeof(string),
            typeof(VisionCanvasControl),
            new PropertyMetadata("Vision Canvas"));

        /// <summary>
        /// 当前画布标题。
        /// </summary>
        public string CanvasTitle
        {
            get => (string)GetValue(CanvasTitleProperty);
            set => SetValue(CanvasTitleProperty, value);
        }
    }
}
