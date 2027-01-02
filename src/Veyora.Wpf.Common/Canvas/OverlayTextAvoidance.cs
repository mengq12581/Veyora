using System;
using System.Collections.Generic;
using System.Windows;

namespace Veyora.Wpf.Common.Canvas
{
    /// <summary>
    /// 文本标注避让纯数学工具：拖动 ROI 或圆卡尺手柄期间，将与活跃手柄碰撞的文本包围盒平移出端点禁区，
    /// 保证活跃手柄点到文本轴对齐包围盒的净距不小于 <see cref="MinClearanceDip"/>（默认 14 DIP）。
    /// 避让仅在调用方传入非空活跃手柄点时生效；松手后调用方传入空集合即可按原始锚点恢复绘制。
    /// </summary>
    public static class OverlayTextAvoidance
    {
        /// <summary>文本包围盒与活跃手柄之间的最小净距（单位：DIP）。</summary>
        public const double MinClearanceDip = 14.0;

        private const double SafetyEpsilonDip = 1e-6;
        private const double DefaultFontSizePt = 12.0;
        private const double MinFontSizePt = 8.0;
        private const double MaxFontSizePt = 72.0;
        private const double PointsToDipFactor = 96.0 / 72.0;
        private const double LineHeightFactor = 1.32;
        private const double NarrowCharWidthFactor = 0.58;
        private const double WideCharWidthFactor = 1.0;
        private const int MaxMultiHandlePasses = 4;

        /// <summary>
        /// 按字号与字符脚本估算文本包围盒尺寸（单位：DIP，左上角锚点绘制语义），供无文本排版引擎环境下稳定计算。
        /// 中日韩等全角字符按 1.0 em 估算，其余半角字符按 0.58 em 估算，行高按 1.32 em 估算。
        /// </summary>
        public static Size EstimateTextSizeDip(string text, double fontSizePt)
        {
            double fontSizePtClamped = ClampFontSizePt(fontSizePt);
            double emDip = fontSizePtClamped * PointsToDipFactor;
            double widthFactor = 0.0;
            if (!string.IsNullOrEmpty(text))
            {
                for (int i = 0; i < text.Length; i++)
                {
                    widthFactor += IsWideChar(text[i]) ? WideCharWidthFactor : NarrowCharWidthFactor;
                }
            }

            if (widthFactor <= 0.0)
            {
                widthFactor = 1.0;
            }

            return new Size(widthFactor * emDip, emDip * LineHeightFactor);
        }

        /// <summary>
        /// 计算点到轴对齐矩形的最小欧氏距离（点在矩形内或边界上时为 0）。
        /// </summary>
        public static double DistanceFromPointToRect(Point point, Rect rect)
        {
            double nearestX = Clamp(point.X, rect.Left, rect.Right);
            double nearestY = Clamp(point.Y, rect.Top, rect.Bottom);
            double dx = point.X - nearestX;
            double dy = point.Y - nearestY;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>
        /// 计算单个文本包围盒避开单个活跃手柄（默认最小净距 <see cref="MinClearanceDip"/>）后的左上角锚点（单位：DIP）。
        /// 若原锚点与手柄净距已达标则原样返回且 <paramref name="wasShifted"/> 为 false；
        /// 否则沿远离手柄方向（手柄位于文本内时沿最近边界方向）平移至净距不小于最小净距。
        /// </summary>
        public static Point ComputeAvoidedPosition(
            Point textAnchorDip,
            Size textSizeDip,
            Point activeHandleDip,
            out bool wasShifted)
        {
            return ComputeAvoidedPosition(textAnchorDip, textSizeDip, activeHandleDip, MinClearanceDip, out wasShifted);
        }

        /// <summary>
        /// 计算单个文本包围盒避开单个活跃手柄后的左上角锚点（单位：DIP），可指定最小净距。
        /// </summary>
        public static Point ComputeAvoidedPosition(
            Point textAnchorDip,
            Size textSizeDip,
            Point activeHandleDip,
            double minClearanceDip,
            out bool wasShifted)
        {
            ValidateMinClearance(minClearanceDip);
            wasShifted = false;
            if (!IsFinite(textAnchorDip.X) || !IsFinite(textAnchorDip.Y)
                || !IsFinite(activeHandleDip.X) || !IsFinite(activeHandleDip.Y))
            {
                return textAnchorDip;
            }

            double width = SanitizeExtent(textSizeDip.Width);
            double height = SanitizeExtent(textSizeDip.Height);
            double x = textAnchorDip.X;
            double y = textAnchorDip.Y;
            double px = activeHandleDip.X;
            double py = activeHandleDip.Y;

            double nearestX = Clamp(px, x, x + width);
            double nearestY = Clamp(py, y, y + height);
            double dx = px - nearestX;
            double dy = py - nearestY;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            if (distance >= minClearanceDip)
            {
                return textAnchorDip;
            }

            wasShifted = true;
            if (distance > 1e-9)
            {
                // 手柄位于文本包围盒之外：沿「手柄 -> 最近点」方向平移，使净距精确达到最小净距。
                double ux = (nearestX - px) / distance;
                double uy = (nearestY - py) / distance;
                double shift = (minClearanceDip - distance) + SafetyEpsilonDip;
                return new Point(x + ux * shift, y + uy * shift);
            }

            // 手柄位于文本包围盒内部或边界上：选择最近边界方向整体推开文本。
            double shiftRight = (px - x) + minClearanceDip + SafetyEpsilonDip;
            double shiftLeft = ((x + width) - px) + minClearanceDip + SafetyEpsilonDip;
            double shiftDown = (py - y) + minClearanceDip + SafetyEpsilonDip;
            double shiftUp = ((y + height) - py) + minClearanceDip + SafetyEpsilonDip;
            double minimum = Math.Min(Math.Min(shiftRight, shiftLeft), Math.Min(shiftDown, shiftUp));
            if (minimum == shiftRight)
            {
                return new Point(x + shiftRight, y);
            }

            if (minimum == shiftLeft)
            {
                return new Point(x - shiftLeft, y);
            }

            if (minimum == shiftDown)
            {
                return new Point(x, y + shiftDown);
            }

            return new Point(x, y - shiftUp);
        }

        /// <summary>
        /// 计算单个文本包围盒避开一组活跃手柄（默认最小净距 <see cref="MinClearanceDip"/>）后的左上角锚点（单位：DIP）。
        /// </summary>
        public static Point ComputeAvoidedPosition(
            Point textAnchorDip,
            Size textSizeDip,
            IReadOnlyList<Point> activeHandlePointsDip,
            out bool wasShifted)
        {
            return ComputeAvoidedPosition(textAnchorDip, textSizeDip, activeHandlePointsDip, MinClearanceDip, out wasShifted);
        }

        /// <summary>
        /// 计算单个文本包围盒避开一组活跃手柄后的左上角锚点（单位：DIP），可指定最小净距；手柄列表为空时原样返回。
        /// </summary>
        public static Point ComputeAvoidedPosition(
            Point textAnchorDip,
            Size textSizeDip,
            IReadOnlyList<Point> activeHandlePointsDip,
            double minClearanceDip,
            out bool wasShifted)
        {
            ValidateMinClearance(minClearanceDip);
            wasShifted = false;
            if (activeHandlePointsDip == null || activeHandlePointsDip.Count == 0)
            {
                return textAnchorDip;
            }

            Point current = textAnchorDip;
            bool shifted = false;
            for (int pass = 0; pass < MaxMultiHandlePasses; pass++)
            {
                bool passShifted = false;
                for (int i = 0; i < activeHandlePointsDip.Count; i++)
                {
                    bool singleShifted;
                    Point next = ComputeAvoidedPosition(
                        current,
                        textSizeDip,
                        activeHandlePointsDip[i],
                        minClearanceDip,
                        out singleShifted);
                    if (singleShifted)
                    {
                        current = next;
                        passShifted = true;
                        shifted = true;
                    }
                }

                if (!passShifted)
                {
                    break;
                }
            }

            wasShifted = shifted;
            return current;
        }

        private static void ValidateMinClearance(double minClearanceDip)
        {
            if (!IsFinite(minClearanceDip) || minClearanceDip < 0.0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(minClearanceDip),
                    minClearanceDip,
                    "文本避让最小净距必须是大于等于 0 的有限数值。");
            }
        }

        private static double ClampFontSizePt(double fontSizePt)
        {
            if (double.IsNaN(fontSizePt) || double.IsInfinity(fontSizePt))
            {
                return DefaultFontSizePt;
            }

            return Math.Max(MinFontSizePt, Math.Min(MaxFontSizePt, fontSizePt));
        }

        private static bool IsWideChar(char value)
        {
            return value >= 0x2E80;
        }

        private static double SanitizeExtent(double extent)
        {
            if (double.IsNaN(extent) || double.IsInfinity(extent) || extent < 0.0)
            {
                return 0.0;
            }

            return extent;
        }

        private static double Clamp(double value, double min, double max)
        {
            if (value < min)
            {
                return min;
            }

            if (value > max)
            {
                return max;
            }

            return value;
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }
}
