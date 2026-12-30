using System;
using System.Windows.Input;

namespace Veyora.Wpf.Common.Canvas
{
    /// <summary>
    /// 某一交互模式下的纯 WPF 互斥交互行为配置快照。
    /// </summary>
    public sealed class CanvasInteractionProfile
    {
        /// <summary>
        /// 初始化交互模式配置快照。
        /// </summary>
        public CanvasInteractionProfile(
            CanvasInteractionMode mode,
            bool allowLeftDragPan,
            bool allowWheelZoom,
            bool allowDoubleClickFit,
            bool allowRoiDirectDrag,
            bool allowBrushPaint,
            Cursor suggestedCursor)
        {
            Mode = mode;
            AllowLeftDragPan = allowLeftDragPan;
            AllowWheelZoom = allowWheelZoom;
            AllowDoubleClickFit = allowDoubleClickFit;
            AllowRoiDirectDrag = allowRoiDirectDrag;
            AllowBrushPaint = allowBrushPaint;
            SuggestedCursor = suggestedCursor;
        }

        /// <summary>对应画布交互模式。</summary>
        public CanvasInteractionMode Mode { get; }

        /// <summary>是否允许鼠标左键拖拽平移底图。</summary>
        public bool AllowLeftDragPan { get; }

        /// <summary>是否允许鼠标滚轮缩放。</summary>
        public bool AllowWheelZoom { get; }

        /// <summary>是否允许左键双击自适应窗口。</summary>
        public bool AllowDoubleClickFit { get; }

        /// <summary>是否允许鼠标左键直接拖拽/缩放 ROI 控制点。</summary>
        public bool AllowRoiDirectDrag { get; }

        /// <summary>是否允许鼠标左键执行掩膜笔刷涂抹/擦除。</summary>
        public bool AllowBrushPaint { get; }

        /// <summary>该模式建议的画布光标形态。</summary>
        public Cursor SuggestedCursor { get; }
    }

    /// <summary>
    /// 三态互斥交互状态机控制器，确保 ROI 拖拽或掩膜涂抹时底图绝不跟随平移。
    /// </summary>
    public sealed class CanvasInteractionController
    {
        private static readonly CanvasInteractionProfile PanZoomProfile = new CanvasInteractionProfile(
            CanvasInteractionMode.PanZoom,
            allowLeftDragPan: true,
            allowWheelZoom: true,
            allowDoubleClickFit: true,
            allowRoiDirectDrag: false,
            allowBrushPaint: false,
            suggestedCursor: Cursors.SizeAll);

        private static readonly CanvasInteractionProfile EditRoiProfile = new CanvasInteractionProfile(
            CanvasInteractionMode.EditRoi,
            allowLeftDragPan: false,
            allowWheelZoom: true,
            allowDoubleClickFit: false,
            allowRoiDirectDrag: true,
            allowBrushPaint: false,
            suggestedCursor: Cursors.Arrow);

        private static readonly CanvasInteractionProfile BrushMaskProfile = new CanvasInteractionProfile(
            CanvasInteractionMode.BrushMask,
            allowLeftDragPan: false,
            allowWheelZoom: true,
            allowDoubleClickFit: false,
            allowRoiDirectDrag: false,
            allowBrushPaint: true,
            suggestedCursor: Cursors.None);

        private static readonly CanvasInteractionProfile EditRoiTemporaryPanProfile = new CanvasInteractionProfile(
            CanvasInteractionMode.EditRoi,
            allowLeftDragPan: true,
            allowWheelZoom: true,
            allowDoubleClickFit: false,
            allowRoiDirectDrag: false,
            allowBrushPaint: false,
            suggestedCursor: Cursors.Hand);

        /// <summary>
        /// 获取指定交互模式的标准互斥行为配置。
        /// </summary>
        public CanvasInteractionProfile GetProfile(CanvasInteractionMode mode, bool isTemporaryPanOverride = false)
        {
            switch (mode)
            {
                case CanvasInteractionMode.PanZoom:
                    return PanZoomProfile;

                case CanvasInteractionMode.EditRoi:
                    return isTemporaryPanOverride ? EditRoiTemporaryPanProfile : EditRoiProfile;

                case CanvasInteractionMode.BrushMask:
                    return BrushMaskProfile;

                default:
                    throw new ArgumentOutOfRangeException(nameof(mode), mode, "未定义的画布交互模式。");
            }
        }
    }
}
