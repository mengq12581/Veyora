using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

using Veyora.Core.Geometry;
using Veyora.Core.Overlay;
using Veyora.Core.Roi;

namespace Veyora.Wpf.Common.Canvas
{
    /// <summary>
    /// 100% 纯 WPF 硬件加速视觉画布渲染表面（零 Win32 HWND、零 Airspace 遮挡、零 <c>hcanvas.dll</c>）。
    /// 在单次 <see cref="OnRender"/> 通路中按层绘制：底图 <see cref="WriteableBitmap"/>、掩膜叠加位图、
    /// 排序叠加几何/文本、可交互 6 种 <see cref="RoiShape"/> 与手柄、中心十字准星及实时笔刷光标；
    /// 并提供完全同源的 <see cref="RenderToBitmap"/> 供视图截图与像素级非黑屏验收。
    /// </summary>
    internal sealed class CanvasDrawingSurface : FrameworkElement
    {
        private static readonly Brush CanvasBackdropBrush = CreateFrozenBrush(Color.FromRgb(0x09, 0x0D, 0x14));
        private static readonly Brush CrosshairBrush = CreateFrozenBrush(Color.FromArgb(215, 56, 189, 248));
        private static readonly Brush RoiHandleFillBrush = CreateFrozenBrush(Color.FromRgb(0xF8, 0xFA, 0xFC));
        private static readonly Brush RoiSelectedStrokeBrush = CreateFrozenBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
        private static readonly Brush RoiCircleStrokeBrush = CreateFrozenBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
        private static readonly Brush RoiRectStrokeBrush = CreateFrozenBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
        private static readonly Brush RoiLineStrokeBrush = CreateFrozenBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
        private static readonly Brush BrushAddStrokeBrush = CreateFrozenBrush(Color.FromArgb(230, 239, 68, 68));
        private static readonly Brush BrushAddFillBrush = CreateFrozenBrush(Color.FromArgb(95, 239, 68, 68));
        private static readonly Brush BrushEraseStrokeBrush = CreateFrozenBrush(Color.FromArgb(230, 96, 165, 250));
        private static readonly Brush BrushEraseFillBrush = CreateFrozenBrush(Color.FromArgb(85, 96, 165, 250));
        private static readonly Brush CaliperHandleHaloBrush = CreateFrozenBrush(Color.FromArgb(90, 56, 189, 248));
        private static readonly Typeface OverlayTypeface = new Typeface("Segoe UI");

        private const string CaliperBandDefaultColorHex = "#FACC15";
        private const string CaliperFrameDefaultColorHex = "#38BDF8";
        private const string CaliperEndpointDefaultColorHex = "#FACC15";
        private const double TwoPi = Math.PI * 2.0;
        private const double CaliperGeometryEpsilon = 1e-6;
        private const double CaliperBandFillAlpha = 46.0;
        private const double CaliperInnerEndpointRadiusDip = 4.8;
        private const double CaliperOuterEndpointRadiusDip = 5.6;
        private const double ActiveHandleHighlightRadiusDip = 8.6;
        private const double ActiveHandleMatchToleranceDip = 0.75;

        private WriteableBitmap _imageBitmap;
        private WriteableBitmap _maskOverlayBitmap;
        private int _imageWidthPx;
        private int _imageHeightPx;
        private CanvasViewportTransform _transform = CanvasViewportTransform.Empty;
        private IReadOnlyList<OverlayShapeDescriptor> _overlays = Array.Empty<OverlayShapeDescriptor>();
        private IReadOnlyList<OverlayTextDescriptor> _texts = Array.Empty<OverlayTextDescriptor>();
        private IReadOnlyList<RoiShape> _interactiveRois = Array.Empty<RoiShape>();
        private CanvasOverlayRenderOptions _overlayRenderOptions = CanvasOverlayRenderOptions.Default;
        private CircleCaliperHandleModel _circleCaliper;
        private IReadOnlyList<Point> _activeHandlePointsDip = Array.Empty<Point>();
        private string _selectedRoiId;
        private bool _showCrosshair;
        private bool _showBrushCursor;
        private BrushMaskAction _brushAction;
        private double _brushRadiusPx = BrushMaskController.DefaultBrushRadiusPx;
        private bool _hasCursorImagePos;
        private double _cursorRowPx;
        private double _cursorColPx;
        private bool _isBrushStrokeActive;
        private IReadOnlyList<ImageCoordinate> _activeBrushStrokePoints = Array.Empty<ImageCoordinate>();

        /// <summary>
        /// 初始化纯 WPF 画布绘制表面。
        /// </summary>
        public CanvasDrawingSurface()
        {
            ClipToBounds = true;
            SnapsToDevicePixels = true;
        }

        /// <summary>
        /// 更新本帧显示数据并触发单次重绘。
        /// </summary>
        public void UpdateScene(
            WriteableBitmap imageBitmap,
            WriteableBitmap maskOverlayBitmap,
            int imageWidthPx,
            int imageHeightPx,
            CanvasViewportTransform transform,
            IReadOnlyList<OverlayShapeDescriptor> overlays,
            IReadOnlyList<OverlayTextDescriptor> texts,
            IReadOnlyList<RoiShape> interactiveRois,
            string selectedRoiId,
            bool showCrosshair,
            bool showBrushCursor,
            BrushMaskAction brushAction,
            double brushRadiusPx,
            bool hasCursorImagePos,
            double cursorRowPx,
            double cursorColPx,
            bool isBrushStrokeActive,
            IReadOnlyList<ImageCoordinate> activeBrushStrokePoints,
            CanvasOverlayRenderOptions overlayRenderOptions,
            CircleCaliperHandleModel circleCaliper,
            IReadOnlyList<Point> activeHandlePointsDip)
        {
            _imageBitmap = imageBitmap;
            _maskOverlayBitmap = maskOverlayBitmap;
            _imageWidthPx = imageWidthPx;
            _imageHeightPx = imageHeightPx;
            _transform = transform ?? CanvasViewportTransform.Empty;
            _overlays = overlays ?? Array.Empty<OverlayShapeDescriptor>();
            _texts = texts ?? Array.Empty<OverlayTextDescriptor>();
            _interactiveRois = interactiveRois ?? Array.Empty<RoiShape>();
            _overlayRenderOptions = overlayRenderOptions ?? CanvasOverlayRenderOptions.Default;
            _circleCaliper = circleCaliper;
            _activeHandlePointsDip = activeHandlePointsDip ?? Array.Empty<Point>();
            _selectedRoiId = selectedRoiId;
            _showCrosshair = showCrosshair;
            _showBrushCursor = showBrushCursor;
            _brushAction = brushAction;
            _brushRadiusPx = brushRadiusPx;
            _hasCursorImagePos = hasCursorImagePos;
            _cursorRowPx = cursorRowPx;
            _cursorColPx = cursorColPx;
            _isBrushStrokeActive = isBrushStrokeActive;
            _activeBrushStrokePoints = activeBrushStrokePoints ?? Array.Empty<ImageCoordinate>();

            InvalidateVisual();
        }

        /// <summary>
        /// 离屏将当前完整画布视口（底图 + 掩膜 + 叠加层 + ROI + 十字）渲染为 <see cref="RenderTargetBitmap"/>。
        /// </summary>
        public RenderTargetBitmap RenderToBitmap()
        {
            double width = ActualWidth > 1.0 ? ActualWidth : (_imageWidthPx > 0 ? _imageWidthPx : 320.0);
            double height = ActualHeight > 1.0 ? ActualHeight : (_imageHeightPx > 0 ? _imageHeightPx : 240.0);
            int pixelWidth = Math.Max(1, (int)Math.Round(width));
            int pixelHeight = Math.Max(1, (int)Math.Round(height));

            Size renderSize = new Size(pixelWidth, pixelHeight);
            CanvasViewportTransform effectiveTransform = _transform.IsValid
                ? _transform
                : (_imageWidthPx > 0 && _imageHeightPx > 0
                    ? new CanvasViewportTransform(
                        CanvasViewportTransform.ComputeFitImagePart(_imageWidthPx, _imageHeightPx, renderSize),
                        renderSize)
                    : CanvasViewportTransform.Empty);

            DrawingVisual visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                RenderSceneInternal(dc, renderSize, effectiveTransform, includeTransientCursor: false);
            }

            RenderTargetBitmap rtb = new RenderTargetBitmap(pixelWidth, pixelHeight, 96.0, 96.0, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();
            return rtb;
        }

        /// <summary>
        /// 清空引用以便终态释放。
        /// </summary>
        public void ClearScene()
        {
            _imageBitmap = null;
            _maskOverlayBitmap = null;
            _imageWidthPx = 0;
            _imageHeightPx = 0;
            _transform = CanvasViewportTransform.Empty;
            _overlays = Array.Empty<OverlayShapeDescriptor>();
            _texts = Array.Empty<OverlayTextDescriptor>();
            _interactiveRois = Array.Empty<RoiShape>();
            _overlayRenderOptions = CanvasOverlayRenderOptions.Default;
            _circleCaliper = null;
            _activeHandlePointsDip = Array.Empty<Point>();
            _activeBrushStrokePoints = Array.Empty<ImageCoordinate>();
            InvalidateVisual();
        }

        /// <inheritdoc />
        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);
            Size size = new Size(ActualWidth, ActualHeight);
            if (size.Width <= 0.0 || size.Height <= 0.0)
            {
                return;
            }

            RenderSceneInternal(drawingContext, size, _transform, includeTransientCursor: true);
        }

        private void RenderSceneInternal(
            DrawingContext dc,
            Size renderSize,
            CanvasViewportTransform transform,
            bool includeTransientCursor)
        {
            // 始终绘制命中透明背板与防眩深炭底色，保证鼠标事件全区域可命中。
            dc.DrawRectangle(CanvasBackdropBrush, null, new Rect(0.0, 0.0, renderSize.Width, renderSize.Height));

            if (_imageBitmap != null && _imageWidthPx > 0 && _imageHeightPx > 0 && transform.IsValid)
            {
                Point topLeft;
                Point bottomRight;
                if (transform.TryImageToDip(0.0, 0.0, out topLeft)
                    && transform.TryImageToDip(_imageHeightPx, _imageWidthPx, out bottomRight))
                {
                    Rect imageRect = new Rect(topLeft, bottomRight);
                    // 放大超过 200% 时使用最近邻显示清晰像素网格；常规缩放使用线性插值平滑显示。
                    BitmapScalingMode scalingMode = transform.ComputeZoomPercent() >= 200.0
                        ? BitmapScalingMode.NearestNeighbor
                        : BitmapScalingMode.Linear;
                    RenderOptions.SetBitmapScalingMode(this, scalingMode);

                    dc.DrawImage(_imageBitmap, imageRect);

                    if (_maskOverlayBitmap != null)
                    {
                        dc.DrawImage(_maskOverlayBitmap, imageRect);
                    }
                }
            }

            if (!transform.IsValid)
            {
                return;
            }

            CanvasOverlayRenderOptions renderOptions = _overlayRenderOptions ?? CanvasOverlayRenderOptions.Default;

            // 1. 静态结果叠加几何（按 OverlayLayer 排序；尊重图层显隐与样式覆写）
            if (_overlays.Count > 0)
            {
                foreach (OverlayShapeDescriptor descriptor in _overlays.OrderBy(o => o.Layer))
                {
                    if (descriptor == null || !renderOptions.IsLayerVisible(descriptor.Layer))
                    {
                        continue;
                    }

                    string colorHex = renderOptions.ResolveColorHex(descriptor.Layer, descriptor.ColorHex);
                    double lineWidthPx = renderOptions.ResolveLineWidthPx(descriptor.Layer, descriptor.LineWidthPx);
                    Pen pen = CreatePen(colorHex, lineWidthPx);
                    if (descriptor.Geometry != null)
                    {
                        DrawRoiGeometry(dc, descriptor.Geometry, transform, pen, descriptor.Layer == OverlayLayer.ResultContour);
                    }

                    DrawPolyline(dc, descriptor.PolylinePointsPx, transform, pen);
                }
            }

            // 2. 文本标注层（Annotation 图层显隐/颜色/字号覆写，并在拖拽期避开活跃手柄）
            if (_texts.Count > 0 && renderOptions.IsLayerVisible(OverlayLayer.Annotation))
            {
                double pixelsPerDip = GetPixelsPerDip();
                for (int i = 0; i < _texts.Count; i++)
                {
                    OverlayTextDescriptor text = _texts[i];
                    if (text == null)
                    {
                        continue;
                    }

                    Point anchorDip;
                    if (!transform.TryImageToDip(text.RowPx, text.ColumnPx, out anchorDip))
                    {
                        continue;
                    }

                    string textColorHex = renderOptions.ResolveColorHex(OverlayLayer.Annotation, text.ColorHex);
                    Brush textBrush = HalconColorNormalizer.CreateFrozenBrush(textColorHex, "#FFFFFF");
                    double fontSize = renderOptions.ResolveFontSizePt(OverlayLayer.Annotation, text.FontSizePt);
                    FormattedText formatted = new FormattedText(
                        text.Text,
                        CultureInfo.CurrentUICulture,
                        FlowDirection.LeftToRight,
                        OverlayTypeface,
                        fontSize,
                        textBrush,
                        pixelsPerDip);
                    if (_activeHandlePointsDip.Count > 0)
                    {
                        Size textSizeDip = new Size(
                            Math.Max(0.0, formatted.WidthIncludingTrailingWhitespace),
                            Math.Max(0.0, formatted.Height));
                        bool wasShifted;
                        anchorDip = OverlayTextAvoidance.ComputeAvoidedPosition(
                            anchorDip,
                            textSizeDip,
                            _activeHandlePointsDip,
                            out wasShifted);
                    }

                    dc.DrawText(formatted, anchorDip);
                }
            }

            // 3. 交互式 6 种 ROI 几何与拖拽控制点
            if (_interactiveRois.Count > 0)
            {
                for (int i = 0; i < _interactiveRois.Count; i++)
                {
                    RoiShape roi = _interactiveRois[i];
                    bool isSelected = string.Equals(roi.Id, _selectedRoiId, StringComparison.Ordinal);
                    Brush strokeBrush = GetInteractiveRoiBrush(roi, isSelected);
                    Pen pen = new Pen(strokeBrush, isSelected ? 2.2 : 1.6);
                    pen.Freeze();

                    DrawRoiGeometry(dc, roi, transform, pen, includeCenterCross: false);

                    IReadOnlyList<RoiHandleDescriptor> handles = RoiOverlayController.GetHandles(roi);
                    Pen handlePen = new Pen(strokeBrush, 1.5);
                    handlePen.Freeze();
                    for (int h = 0; h < handles.Count; h++)
                    {
                        Point handleDip;
                        if (transform.TryImageToDip(handles[h].RowPx, handles[h].ColumnPx, out handleDip))
                        {
                            double r = isSelected ? 4.5 : 3.5;
                            dc.DrawEllipse(RoiHandleFillBrush, handlePen, handleDip, r, r);
                        }
                    }
                }
            }

            // 4. 可交互圆卡尺：扇环搜索带 + 卡尺采样框 + 两端点手柄（尊重图层显隐与样式覆写）
            if (_circleCaliper != null)
            {
                DrawCircleCaliper(dc, _circleCaliper, transform, renderOptions, _activeHandlePointsDip);
            }

            // 5. 中心十字准星（纯 WPF 矢量，开关零位图重绘成本）
            if (_showCrosshair && _imageWidthPx > 0 && _imageHeightPx > 0)
            {
                Point centerDip;
                if (transform.TryImageToDip(_imageHeightPx * 0.5, _imageWidthPx * 0.5, out centerDip))
                {
                    Pen crossPen = new Pen(CrosshairBrush, 1.0)
                    {
                        DashStyle = new DashStyle(new double[] { 4.0, 4.0 }, 0.0)
                    };
                    crossPen.Freeze();

                    dc.DrawLine(crossPen, new Point(0.0, centerDip.Y), new Point(renderSize.Width, centerDip.Y));
                    dc.DrawLine(crossPen, new Point(centerDip.X, 0.0), new Point(centerDip.X, renderSize.Height));
                }
            }

            // 6. 掩膜笔刷实时笔划预览与圆形光标
            if (includeTransientCursor && _showBrushCursor)
            {
                double pxToDip = renderSize.Width / transform.ImagePart.Width;
                double radiusDip = Math.Max(2.0, _brushRadiusPx * pxToDip);
                Brush cursorStroke = _brushAction == BrushMaskAction.Add ? BrushAddStrokeBrush : BrushEraseStrokeBrush;
                Brush strokeFill = _brushAction == BrushMaskAction.Add ? BrushAddFillBrush : BrushEraseFillBrush;

                if (_isBrushStrokeActive && _activeBrushStrokePoints.Count > 0)
                {
                    Pen strokePen = new Pen(strokeFill, radiusDip * 2.0)
                    {
                        StartLineCap = PenLineCap.Round,
                        EndLineCap = PenLineCap.Round,
                        LineJoin = PenLineJoin.Round
                    };
                    strokePen.Freeze();

                    Point prev;
                    if (transform.TryImageToDip(_activeBrushStrokePoints[0].RowPx, _activeBrushStrokePoints[0].ColumnPx, out prev))
                    {
                        if (_activeBrushStrokePoints.Count == 1)
                        {
                            dc.DrawEllipse(strokeFill, null, prev, radiusDip, radiusDip);
                        }
                        else
                        {
                            for (int i = 1; i < _activeBrushStrokePoints.Count; i++)
                            {
                                Point next;
                                if (transform.TryImageToDip(_activeBrushStrokePoints[i].RowPx, _activeBrushStrokePoints[i].ColumnPx, out next))
                                {
                                    dc.DrawLine(strokePen, prev, next);
                                    prev = next;
                                }
                            }
                        }
                    }
                }

                if (_hasCursorImagePos)
                {
                    Point cursorDip;
                    if (transform.TryImageToDip(_cursorRowPx, _cursorColPx, out cursorDip))
                    {
                        Pen cursorPen = new Pen(cursorStroke, 1.5);
                        cursorPen.Freeze();
                        dc.DrawEllipse(strokeFill, cursorPen, cursorDip, radiusDip, radiusDip);
                    }
                }
            }
        }

        private static void DrawCircleCaliper(
            DrawingContext dc,
            CircleCaliperHandleModel caliper,
            CanvasViewportTransform transform,
            CanvasOverlayRenderOptions renderOptions,
            IReadOnlyList<Point> activeHandlePointsDip)
        {
            bool showSearchBand = renderOptions.IsLayerVisible(OverlayLayer.SearchRoi);
            bool showCaliperFrames = renderOptions.IsLayerVisible(OverlayLayer.Caliper);
            if (!showSearchBand && !showCaliperFrames)
            {
                return;
            }

            double scaleX = transform.ViewportSizeDip.Width / transform.ImagePart.Width;
            double scaleY = transform.ViewportSizeDip.Height / transform.ImagePart.Height;
            if (scaleX <= 0.0 || scaleY <= 0.0)
            {
                return;
            }

            double sweep = caliper.SweepRad;
            double innerRadiusPx = caliper.InnerRadiusPx;
            double outerRadiusPx = caliper.OuterRadiusPx;
            bool fullCircle = sweep >= TwoPi - CaliperGeometryEpsilon;

            // 4.1 扇环搜索带（SearchRoi 图层）
            if (showSearchBand)
            {
                string bandColorHex = renderOptions.ResolveColorHex(OverlayLayer.SearchRoi, CaliperBandDefaultColorHex);
                Color bandColor = HalconColorNormalizer.ParseWpfColorOrDefault(bandColorHex, CaliperBandDefaultColorHex);
                Brush bandFill = CreateFrozenBrush(Color.FromArgb(
                    (byte)CaliperBandFillAlpha,
                    bandColor.R,
                    bandColor.G,
                    bandColor.B));
                Pen bandPen = CreatePen(
                    bandColorHex,
                    renderOptions.ResolveLineWidthPx(OverlayLayer.SearchRoi, 1.6));

                Point centerDip;
                Point outerStart;
                Point outerEnd;
                Point innerStart;
                Point innerEnd;
                if (transform.TryImageToDip(caliper.CenterRowPx, caliper.CenterColumnPx, out centerDip)
                    && TryPolarToDip(caliper, outerRadiusPx, caliper.StartPhiRad, transform, out outerStart)
                    && TryPolarToDip(caliper, outerRadiusPx, caliper.StartPhiRad + sweep, transform, out outerEnd)
                    && TryPolarToDip(caliper, innerRadiusPx, caliper.StartPhiRad, transform, out innerStart)
                    && TryPolarToDip(caliper, innerRadiusPx, caliper.StartPhiRad + sweep, transform, out innerEnd))
                {
                    if (fullCircle)
                    {
                        EllipseGeometry outerEllipse = new EllipseGeometry(
                            centerDip,
                            outerRadiusPx * scaleX,
                            outerRadiusPx * scaleY);
                        if (innerRadiusPx > CaliperGeometryEpsilon)
                        {
                            EllipseGeometry innerEllipse = new EllipseGeometry(
                                centerDip,
                                innerRadiusPx * scaleX,
                                innerRadiusPx * scaleY);
                            CombinedGeometry ringGeometry = new CombinedGeometry(
                                GeometryCombineMode.Exclude,
                                outerEllipse,
                                innerEllipse);
                            dc.DrawGeometry(bandFill, bandPen, ringGeometry);
                        }
                        else
                        {
                            dc.DrawGeometry(bandFill, bandPen, outerEllipse);
                        }
                    }
                    else
                    {
                        bool isLargeArc = sweep > Math.PI;
                        StreamGeometry bandGeometry = new StreamGeometry();
                        using (StreamGeometryContext ctx = bandGeometry.Open())
                        {
                            ctx.BeginFigure(outerStart, true, true);
                            ctx.ArcTo(
                                outerEnd,
                                new Size(outerRadiusPx * scaleX, outerRadiusPx * scaleY),
                                0.0,
                                isLargeArc,
                                SweepDirection.Clockwise,
                                true,
                                false);
                            if (innerRadiusPx > CaliperGeometryEpsilon)
                            {
                                ctx.LineTo(innerEnd, true, false);
                                ctx.ArcTo(
                                    innerStart,
                                    new Size(innerRadiusPx * scaleX, innerRadiusPx * scaleY),
                                    0.0,
                                    isLargeArc,
                                    SweepDirection.Counterclockwise,
                                    true,
                                    false);
                            }
                            else
                            {
                                ctx.LineTo(centerDip, true, false);
                            }
                        }

                        bandGeometry.Freeze();
                        dc.DrawGeometry(bandFill, bandPen, bandGeometry);
                    }
                }
            }

            // 4.2 卡尺采样框（Caliper 图层）
            if (showCaliperFrames && caliper.CaliperCount > 0 && caliper.HalfLength2Px > 0.0)
            {
                string frameColorHex = renderOptions.ResolveColorHex(OverlayLayer.Caliper, CaliperFrameDefaultColorHex);
                Pen framePen = CreatePen(
                    frameColorHex,
                    renderOptions.ResolveLineWidthPx(OverlayLayer.Caliper, 1.2));
                double halfAngleRad = caliper.HalfLength2Px / Math.Max(caliper.RadiusPx, CaliperGeometryEpsilon);
                int count = caliper.CaliperCount;
                for (int i = 0; i < count; i++)
                {
                    double fraction = fullCircle
                        ? (i + 0.5) / count
                        : (count == 1 ? 0.5 : (double)i / (count - 1));
                    double angleRad = caliper.StartPhiRad + sweep * fraction;
                    Point innerStart;
                    Point outerStart;
                    Point outerEnd;
                    Point innerEnd;
                    if (!TryPolarToDip(caliper, innerRadiusPx, angleRad - halfAngleRad, transform, out innerStart)
                        || !TryPolarToDip(caliper, outerRadiusPx, angleRad - halfAngleRad, transform, out outerStart)
                        || !TryPolarToDip(caliper, outerRadiusPx, angleRad + halfAngleRad, transform, out outerEnd)
                        || !TryPolarToDip(caliper, innerRadiusPx, angleRad + halfAngleRad, transform, out innerEnd))
                    {
                        continue;
                    }

                    StreamGeometry frameGeometry = new StreamGeometry();
                    using (StreamGeometryContext ctx = frameGeometry.Open())
                    {
                        ctx.BeginFigure(innerStart, false, true);
                        ctx.LineTo(outerStart, true, false);
                        ctx.LineTo(outerEnd, true, false);
                        ctx.LineTo(innerEnd, true, false);
                    }

                    frameGeometry.Freeze();
                    dc.DrawGeometry(null, framePen, frameGeometry);
                }
            }

            // 4.3 两端点手柄（内径端点、外径端点；拖拽中手柄带高亮光环）
            if (showCaliperFrames)
            {
                string endpointColorHex = renderOptions.ResolveColorHex(OverlayLayer.Caliper, CaliperEndpointDefaultColorHex);
                Pen endpointPen = CreatePen(
                    endpointColorHex,
                    renderOptions.ResolveLineWidthPx(OverlayLayer.Caliper, 2.0));
                Point innerEndpointDip;
                Point outerEndpointDip;
                if (transform.TryImageToDip(caliper.InnerEndpointRowPx, caliper.InnerEndpointColumnPx, out innerEndpointDip))
                {
                    DrawCaliperEndpoint(dc, innerEndpointDip, CaliperInnerEndpointRadiusDip, endpointPen, activeHandlePointsDip);
                }

                if (transform.TryImageToDip(caliper.OuterEndpointRowPx, caliper.OuterEndpointColumnPx, out outerEndpointDip))
                {
                    DrawCaliperEndpoint(dc, outerEndpointDip, CaliperOuterEndpointRadiusDip, endpointPen, activeHandlePointsDip);
                }
            }
        }

        private static void DrawCaliperEndpoint(
            DrawingContext dc,
            Point endpointDip,
            double radiusDip,
            Pen endpointPen,
            IReadOnlyList<Point> activeHandlePointsDip)
        {
            if (IsActiveHandlePoint(endpointDip, activeHandlePointsDip))
            {
                Pen haloPen = new Pen(CaliperHandleHaloBrush, 2.0);
                haloPen.Freeze();
                dc.DrawEllipse(null, haloPen, endpointDip, ActiveHandleHighlightRadiusDip, ActiveHandleHighlightRadiusDip);
            }

            dc.DrawEllipse(RoiHandleFillBrush, endpointPen, endpointDip, radiusDip, radiusDip);
        }

        private static bool IsActiveHandlePoint(Point candidateDip, IReadOnlyList<Point> activeHandlePointsDip)
        {
            if (activeHandlePointsDip == null || activeHandlePointsDip.Count == 0)
            {
                return false;
            }

            double toleranceSq = ActiveHandleMatchToleranceDip * ActiveHandleMatchToleranceDip;
            for (int i = 0; i < activeHandlePointsDip.Count; i++)
            {
                double dx = activeHandlePointsDip[i].X - candidateDip.X;
                double dy = activeHandlePointsDip[i].Y - candidateDip.Y;
                if (dx * dx + dy * dy <= toleranceSq)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryPolarToDip(
            CircleCaliperHandleModel caliper,
            double radiusPx,
            double phiRad,
            CanvasViewportTransform transform,
            out Point dipPoint)
        {
            double rowPx = caliper.CenterRowPx + radiusPx * Math.Sin(phiRad);
            double columnPx = caliper.CenterColumnPx + radiusPx * Math.Cos(phiRad);
            return transform.TryImageToDip(rowPx, columnPx, out dipPoint);
        }

        private static void DrawRoiGeometry(
            DrawingContext dc,
            RoiShape shape,
            CanvasViewportTransform transform,
            Pen pen,
            bool includeCenterCross)
        {
            double scaleX = transform.ViewportSizeDip.Width / transform.ImagePart.Width;
            double scaleY = transform.ViewportSizeDip.Height / transform.ImagePart.Height;

            if (shape is CircleRoiShape circle)
            {
                Point center;
                if (transform.TryImageToDip(circle.CenterRowPx, circle.CenterColumnPx, out center))
                {
                    dc.DrawEllipse(null, pen, center, circle.RadiusPx * scaleX, circle.RadiusPx * scaleY);
                    if (includeCenterCross)
                    {
                        DrawCross(dc, center, 7.0, pen);
                    }
                }

                return;
            }

            if (shape is AnnulusRoiShape annulus)
            {
                Point center;
                if (transform.TryImageToDip(annulus.CenterRowPx, annulus.CenterColumnPx, out center))
                {
                    dc.DrawEllipse(null, pen, center, annulus.OuterRadiusPx * scaleX, annulus.OuterRadiusPx * scaleY);
                    if (annulus.InnerRadiusPx > 0.0)
                    {
                        dc.DrawEllipse(null, pen, center, annulus.InnerRadiusPx * scaleX, annulus.InnerRadiusPx * scaleY);
                    }
                }

                return;
            }

            if (shape is Rectangle1RoiShape rect1)
            {
                Point tl;
                Point br;
                if (transform.TryImageToDip(rect1.Row1Px, rect1.Column1Px, out tl)
                    && transform.TryImageToDip(rect1.Row2Px, rect1.Column2Px, out br))
                {
                    dc.DrawRectangle(null, pen, new Rect(tl, br));
                }

                return;
            }

            if (shape is Rectangle2RoiShape rect2)
            {
                double cos = Math.Cos(rect2.PhiRad);
                double sin = Math.Sin(rect2.PhiRad);
                double l1 = rect2.HalfLength1Px;
                double l2 = rect2.HalfLength2Px;

                Point[] corners = new Point[4];
                double[] sign1 = { 1.0, 1.0, -1.0, -1.0 };
                double[] sign2 = { -1.0, 1.0, 1.0, -1.0 };
                for (int i = 0; i < 4; i++)
                {
                    double col = rect2.CenterColumnPx + sign1[i] * l1 * cos + sign2[i] * l2 * sin;
                    double row = rect2.CenterRowPx + sign1[i] * l1 * sin - sign2[i] * l2 * cos;
                    if (!transform.TryImageToDip(row, col, out corners[i]))
                    {
                        return;
                    }
                }

                StreamGeometry geometry = new StreamGeometry();
                using (StreamGeometryContext ctx = geometry.Open())
                {
                    ctx.BeginFigure(corners[0], isFilled: false, isClosed: true);
                    ctx.LineTo(corners[1], isStroked: true, isSmoothJoin: false);
                    ctx.LineTo(corners[2], isStroked: true, isSmoothJoin: false);
                    ctx.LineTo(corners[3], isStroked: true, isSmoothJoin: false);
                }

                geometry.Freeze();
                dc.DrawGeometry(null, pen, geometry);
                return;
            }

            if (shape is LineRoiShape line)
            {
                Point p1;
                Point p2;
                if (transform.TryImageToDip(line.StartRowPx, line.StartColumnPx, out p1)
                    && transform.TryImageToDip(line.EndRowPx, line.EndColumnPx, out p2))
                {
                    dc.DrawLine(pen, p1, p2);
                }

                return;
            }

            if (shape is PointRoiShape point)
            {
                Point center;
                if (transform.TryImageToDip(point.RowPx, point.ColumnPx, out center))
                {
                    DrawCross(dc, center, 7.0, pen);
                    dc.DrawEllipse(null, pen, center, 4.0, 4.0);
                }
            }
        }

        private static void DrawPolyline(
            DrawingContext dc,
            IReadOnlyList<ImageCoordinate> points,
            CanvasViewportTransform transform,
            Pen pen)
        {
            if (points == null || points.Count == 0)
            {
                return;
            }

            if (points.Count == 1)
            {
                Point single;
                if (transform.TryImageToDip(points[0].RowPx, points[0].ColumnPx, out single))
                {
                    DrawCross(dc, single, 6.0, pen);
                }

                return;
            }

            Point prev;
            if (!transform.TryImageToDip(points[0].RowPx, points[0].ColumnPx, out prev))
            {
                return;
            }

            for (int i = 1; i < points.Count; i++)
            {
                Point next;
                if (transform.TryImageToDip(points[i].RowPx, points[i].ColumnPx, out next))
                {
                    dc.DrawLine(pen, prev, next);
                    prev = next;
                }
            }
        }

        private static void DrawCross(DrawingContext dc, Point center, double halfSizeDip, Pen pen)
        {
            dc.DrawLine(pen, new Point(center.X - halfSizeDip, center.Y), new Point(center.X + halfSizeDip, center.Y));
            dc.DrawLine(pen, new Point(center.X, center.Y - halfSizeDip), new Point(center.X, center.Y + halfSizeDip));
        }

        private static Brush GetInteractiveRoiBrush(RoiShape roi, bool isSelected)
        {
            if (isSelected)
            {
                return RoiSelectedStrokeBrush;
            }

            if (roi is CircleRoiShape || roi is AnnulusRoiShape)
            {
                return RoiCircleStrokeBrush;
            }

            if (roi is LineRoiShape || roi is PointRoiShape)
            {
                return RoiLineStrokeBrush;
            }

            return RoiRectStrokeBrush;
        }

        private static Pen CreatePen(string colorHex, double thickness)
        {
            Pen pen = new Pen(HalconColorNormalizer.CreateFrozenBrush(colorHex), thickness);
            pen.Freeze();
            return pen;
        }

        private double GetPixelsPerDip()
        {
            try
            {
                DpiScale dpi = VisualTreeHelper.GetDpi(this);
                return dpi.PixelsPerDip > 0.0 ? dpi.PixelsPerDip : 1.0;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("读取 VisualTreeHelper DPI 失败，回落 1.0：{0}", ex.Message);
                return 1.0;
            }
        }

        private static Brush CreateFrozenBrush(Color color)
        {
            SolidColorBrush brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }
}
