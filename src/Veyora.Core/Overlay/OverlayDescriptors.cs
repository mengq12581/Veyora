using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

using Veyora.Core.Geometry;
using Veyora.Core.Roi;

namespace Veyora.Core.Overlay
{
    /// <summary>
    /// 无界面叠加图层分类；顺序与渲染层次保持一致。
    /// </summary>
    public enum OverlayLayer
    {
        SearchRoi = 0,
        Caliper = 1,
        FeaturePoint = 2,
        ResultContour = 3,
        ReferenceDatum = 4,
        Annotation = 5
    }

    /// <summary>
    /// 无界面形状叠加描述符：可同时携带 ROI 几何与折线点列（轮廓或十字点）。
    /// </summary>
    public sealed class OverlayShapeDescriptor
    {
        private readonly ReadOnlyCollection<ImageCoordinate> _polylinePointsPx;

        /// <summary>
        /// 初始化叠加形状描述符；几何与折线至少提供一项。
        /// </summary>
        /// <param name="layer">叠加图层。</param>
        /// <param name="colorHex">颜色十六进制文本（#RRGGBB 或 #AARRGGBB）。</param>
        /// <param name="lineWidthPx">绘制线宽（单位：px）。</param>
        /// <param name="geometry">ROI 几何（可选）。</param>
        /// <param name="polylinePointsPx">折线点列（可选，构造时深拷贝）。</param>
        public OverlayShapeDescriptor(
            OverlayLayer layer,
            string colorHex,
            double lineWidthPx,
            RoiShape geometry,
            IReadOnlyList<ImageCoordinate> polylinePointsPx = null)
        {
            if (!Enum.IsDefined(typeof(OverlayLayer), layer))
            {
                throw new ArgumentOutOfRangeException(nameof(layer), layer, "未定义的叠加图层。");
            }

            OverlayArgumentGuard.RequireColorHex(colorHex);
            OverlayArgumentGuard.RequirePositiveFinite(lineWidthPx, nameof(lineWidthPx), "叠加线宽");

            ImageCoordinate[] points;
            if (polylinePointsPx == null)
            {
                points = new ImageCoordinate[0];
            }
            else
            {
                points = new ImageCoordinate[polylinePointsPx.Count];
                for (int index = 0; index < points.Length; index++)
                {
                    ImageCoordinate point = polylinePointsPx[index];
                    OverlayArgumentGuard.RequireFinite(point.RowPx, nameof(polylinePointsPx), "折线点 RowPx");
                    OverlayArgumentGuard.RequireFinite(point.ColumnPx, nameof(polylinePointsPx), "折线点 ColumnPx");
                    points[index] = point;
                }
            }

            if (geometry == null && points.Length == 0)
            {
                throw new ArgumentException("叠加描述符必须提供几何形状或非空折线点列。", nameof(polylinePointsPx));
            }

            Layer = layer;
            ColorHex = colorHex;
            LineWidthPx = lineWidthPx;
            Geometry = geometry;
            _polylinePointsPx = Array.AsReadOnly(points);
        }

        /// <summary>叠加图层。</summary>
        public OverlayLayer Layer { get; }

        /// <summary>颜色十六进制文本，如 "#00FF7F"。</summary>
        public string ColorHex { get; }

        /// <summary>绘制线宽（单位：px）。</summary>
        public double LineWidthPx { get; }

        /// <summary>ROI 几何；仅折线叠加时为 null。</summary>
        public RoiShape Geometry { get; }

        /// <summary>轮廓/十字点列（单位：px）；无折线时为空只读集合。</summary>
        public IReadOnlyList<ImageCoordinate> PolylinePointsPx => _polylinePointsPx;
    }

    /// <summary>
    /// 无界面文本叠加描述符（像素坐标与字号）。
    /// </summary>
    public sealed class OverlayTextDescriptor
    {
        /// <summary>
        /// 初始化文本叠加描述符。
        /// </summary>
        /// <param name="rowPx">文本锚点行坐标（单位：px）。</param>
        /// <param name="columnPx">文本锚点列坐标（单位：px）。</param>
        /// <param name="text">文本内容，不能为空白。</param>
        /// <param name="colorHex">颜色十六进制文本（#RRGGBB 或 #AARRGGBB）。</param>
        /// <param name="fontSizePt">字号（单位：pt）。</param>
        public OverlayTextDescriptor(
            double rowPx,
            double columnPx,
            string text,
            string colorHex,
            double fontSizePt)
        {
            OverlayArgumentGuard.RequireFinite(rowPx, nameof(rowPx), "文本行坐标");
            OverlayArgumentGuard.RequireFinite(columnPx, nameof(columnPx), "文本列坐标");
            if (string.IsNullOrWhiteSpace(text))
            {
                throw new ArgumentException("叠加文本不能为空。", nameof(text));
            }

            OverlayArgumentGuard.RequireColorHex(colorHex);
            OverlayArgumentGuard.RequirePositiveFinite(fontSizePt, nameof(fontSizePt), "字号");

            RowPx = rowPx;
            ColumnPx = columnPx;
            Text = text;
            ColorHex = colorHex;
            FontSizePt = fontSizePt;
        }

        /// <summary>文本锚点行坐标（单位：px）。</summary>
        public double RowPx { get; }

        /// <summary>文本锚点列坐标（单位：px）。</summary>
        public double ColumnPx { get; }

        /// <summary>文本内容。</summary>
        public string Text { get; }

        /// <summary>颜色十六进制文本。</summary>
        public string ColorHex { get; }

        /// <summary>字号（单位：pt）。</summary>
        public double FontSizePt { get; }
    }

    /// <summary>
    /// 叠加描述符参数守卫：颜色格式与数值有限性在契约层拦截，避免渲染层静默失败。
    /// </summary>
    internal static class OverlayArgumentGuard
    {
        public static void RequireColorHex(string colorHex)
        {
            if (string.IsNullOrWhiteSpace(colorHex))
            {
                throw new ArgumentException("颜色必须为 #RRGGBB 或 #AARRGGBB 十六进制文本。", nameof(colorHex));
            }

            if (colorHex[0] != '#' || (colorHex.Length != 7 && colorHex.Length != 9))
            {
                throw new ArgumentException("颜色必须为 #RRGGBB 或 #AARRGGBB 十六进制文本。", nameof(colorHex));
            }

            for (int index = 1; index < colorHex.Length; index++)
            {
                char current = colorHex[index];
                bool isHexDigit = (current >= '0' && current <= '9')
                    || (current >= 'a' && current <= 'f')
                    || (current >= 'A' && current <= 'F');
                if (!isHexDigit)
                {
                    throw new ArgumentException("颜色文本包含非十六进制字符。", nameof(colorHex));
                }
            }
        }

        public static void RequireFinite(double value, string paramName, string label)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                throw new ArgumentOutOfRangeException(paramName, value, label + "必须是有限数值。");
            }
        }

        public static void RequirePositiveFinite(double value, string paramName, string label)
        {
            RequireFinite(value, paramName, label);
            if (value <= 0.0)
            {
                throw new ArgumentOutOfRangeException(paramName, value, label + "必须大于 0。");
            }
        }
    }
}
