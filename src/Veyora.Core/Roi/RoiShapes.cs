using System;

namespace Veyora.Core.Roi
{
    /// <summary>
    /// ROI 强类型几何种类；数值与持久化/渲染映射保持稳定。
    /// </summary>
    public enum RoiShapeKind
    {
        Circle = 0,
        Annulus = 1,
        Rectangle1 = 2,
        Rectangle2 = 3,
        Line = 4,
        Point = 5
    }

    /// <summary>
    /// ROI 几何基类。坐标一律为图像像素坐标系（行、列，单位：px），构造时完成有限性与范围校验。
    /// </summary>
    public abstract class RoiShape
    {
        /// <summary>
        /// 初始化 ROI 基类信息。
        /// </summary>
        protected RoiShape(string id, RoiShapeKind kind)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new ArgumentException("ROI 标识不能为空。", nameof(id));
            }

            if (!Enum.IsDefined(typeof(RoiShapeKind), kind))
            {
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "未定义的 ROI 几何种类。");
            }

            Id = id;
            Kind = kind;
        }

        /// <summary>
        /// ROI 唯一标识。
        /// </summary>
        public string Id { get; }

        /// <summary>
        /// ROI 几何种类。
        /// </summary>
        public RoiShapeKind Kind { get; }
    }

    /// <summary>
    /// 像素坐标系下的圆 ROI。
    /// </summary>
    public sealed class CircleRoiShape : RoiShape
    {
        /// <summary>
        /// 初始化圆 ROI。
        /// </summary>
        public CircleRoiShape(string id, double centerRowPx, double centerColumnPx, double radiusPx)
            : base(id, RoiShapeKind.Circle)
        {
            RoiArgumentGuard.RequireFinite(centerRowPx, nameof(centerRowPx), "圆心行坐标");
            RoiArgumentGuard.RequireFinite(centerColumnPx, nameof(centerColumnPx), "圆心列坐标");
            RoiArgumentGuard.RequirePositiveFinite(radiusPx, nameof(radiusPx), "圆半径");
            CenterRowPx = centerRowPx;
            CenterColumnPx = centerColumnPx;
            RadiusPx = radiusPx;
        }

        /// <summary>圆心行坐标（单位：px）。</summary>
        public double CenterRowPx { get; }

        /// <summary>圆心列坐标（单位：px）。</summary>
        public double CenterColumnPx { get; }

        /// <summary>半径（单位：px）。</summary>
        public double RadiusPx { get; }
    }

    /// <summary>
    /// 像素坐标系下的同心圆环 ROI。
    /// </summary>
    public sealed class AnnulusRoiShape : RoiShape
    {
        /// <summary>
        /// 初始化圆环 ROI；内半径可为 0，外半径必须严格大于内半径。
        /// </summary>
        public AnnulusRoiShape(
            string id,
            double centerRowPx,
            double centerColumnPx,
            double innerRadiusPx,
            double outerRadiusPx)
            : base(id, RoiShapeKind.Annulus)
        {
            RoiArgumentGuard.RequireFinite(centerRowPx, nameof(centerRowPx), "圆心行坐标");
            RoiArgumentGuard.RequireFinite(centerColumnPx, nameof(centerColumnPx), "圆心列坐标");
            RoiArgumentGuard.RequireNonNegativeFinite(innerRadiusPx, nameof(innerRadiusPx), "内半径");
            RoiArgumentGuard.RequirePositiveFinite(outerRadiusPx, nameof(outerRadiusPx), "外半径");
            if (outerRadiusPx <= innerRadiusPx)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(outerRadiusPx), outerRadiusPx, "外半径必须严格大于内半径。");
            }

            CenterRowPx = centerRowPx;
            CenterColumnPx = centerColumnPx;
            InnerRadiusPx = innerRadiusPx;
            OuterRadiusPx = outerRadiusPx;
        }

        /// <summary>圆心行坐标（单位：px）。</summary>
        public double CenterRowPx { get; }

        /// <summary>圆心列坐标（单位：px）。</summary>
        public double CenterColumnPx { get; }

        /// <summary>内半径（单位：px）。</summary>
        public double InnerRadiusPx { get; }

        /// <summary>外半径（单位：px）。</summary>
        public double OuterRadiusPx { get; }
    }

    /// <summary>
    /// 像素坐标系下的轴对齐矩形 ROI（要求 Row2 &gt; Row1 且 Column2 &gt; Column1，不做静默交换）。
    /// </summary>
    public sealed class Rectangle1RoiShape : RoiShape
    {
        /// <summary>
        /// 初始化轴对齐矩形 ROI。
        /// </summary>
        public Rectangle1RoiShape(string id, double row1Px, double column1Px, double row2Px, double column2Px)
            : base(id, RoiShapeKind.Rectangle1)
        {
            RoiArgumentGuard.RequireFinite(row1Px, nameof(row1Px), "矩形行1");
            RoiArgumentGuard.RequireFinite(column1Px, nameof(column1Px), "矩形列1");
            RoiArgumentGuard.RequireFinite(row2Px, nameof(row2Px), "矩形行2");
            RoiArgumentGuard.RequireFinite(column2Px, nameof(column2Px), "矩形列2");
            if (row2Px <= row1Px)
            {
                throw new ArgumentOutOfRangeException(nameof(row2Px), row2Px, "矩形 Row2 必须严格大于 Row1。");
            }

            if (column2Px <= column1Px)
            {
                throw new ArgumentOutOfRangeException(nameof(column2Px), column2Px, "矩形 Column2 必须严格大于 Column1。");
            }

            Row1Px = row1Px;
            Column1Px = column1Px;
            Row2Px = row2Px;
            Column2Px = column2Px;
        }

        /// <summary>左上角行坐标（单位：px）。</summary>
        public double Row1Px { get; }

        /// <summary>左上角列坐标（单位：px）。</summary>
        public double Column1Px { get; }

        /// <summary>右下角行坐标（单位：px）。</summary>
        public double Row2Px { get; }

        /// <summary>右下角列坐标（单位：px）。</summary>
        public double Column2Px { get; }
    }

    /// <summary>
    /// 像素坐标系下的旋转矩形 ROI（对齐 HALCON rectangle2 参数顺序）。
    /// </summary>
    public sealed class Rectangle2RoiShape : RoiShape
    {
        /// <summary>
        /// 初始化旋转矩形 ROI；两个半长必须大于 0，旋转角必须为有限弧度值。
        /// </summary>
        public Rectangle2RoiShape(
            string id,
            double centerRowPx,
            double centerColumnPx,
            double phiRad,
            double halfLength1Px,
            double halfLength2Px)
            : base(id, RoiShapeKind.Rectangle2)
        {
            RoiArgumentGuard.RequireFinite(centerRowPx, nameof(centerRowPx), "中心行坐标");
            RoiArgumentGuard.RequireFinite(centerColumnPx, nameof(centerColumnPx), "中心列坐标");
            RoiArgumentGuard.RequireFinite(phiRad, nameof(phiRad), "旋转角");
            RoiArgumentGuard.RequirePositiveFinite(halfLength1Px, nameof(halfLength1Px), "半长1");
            RoiArgumentGuard.RequirePositiveFinite(halfLength2Px, nameof(halfLength2Px), "半长2");
            CenterRowPx = centerRowPx;
            CenterColumnPx = centerColumnPx;
            PhiRad = phiRad;
            HalfLength1Px = halfLength1Px;
            HalfLength2Px = halfLength2Px;
        }

        /// <summary>中心行坐标（单位：px）。</summary>
        public double CenterRowPx { get; }

        /// <summary>中心列坐标（单位：px）。</summary>
        public double CenterColumnPx { get; }

        /// <summary>旋转角（单位：rad）。</summary>
        public double PhiRad { get; }

        /// <summary>半长1（单位：px）。</summary>
        public double HalfLength1Px { get; }

        /// <summary>半长2（单位：px）。</summary>
        public double HalfLength2Px { get; }
    }

    /// <summary>
    /// 像素坐标系下的线段 ROI（起点与终点不得重合）。
    /// </summary>
    public sealed class LineRoiShape : RoiShape
    {
        /// <summary>
        /// 初始化线段 ROI。
        /// </summary>
        public LineRoiShape(
            string id,
            double startRowPx,
            double startColumnPx,
            double endRowPx,
            double endColumnPx)
            : base(id, RoiShapeKind.Line)
        {
            RoiArgumentGuard.RequireFinite(startRowPx, nameof(startRowPx), "起点行坐标");
            RoiArgumentGuard.RequireFinite(startColumnPx, nameof(startColumnPx), "起点列坐标");
            RoiArgumentGuard.RequireFinite(endRowPx, nameof(endRowPx), "终点行坐标");
            RoiArgumentGuard.RequireFinite(endColumnPx, nameof(endColumnPx), "终点列坐标");
            if (startRowPx == endRowPx && startColumnPx == endColumnPx)
            {
                throw new ArgumentOutOfRangeException(nameof(endRowPx), endRowPx, "线段起点与终点不能重合。");
            }

            StartRowPx = startRowPx;
            StartColumnPx = startColumnPx;
            EndRowPx = endRowPx;
            EndColumnPx = endColumnPx;
        }

        /// <summary>起点行坐标（单位：px）。</summary>
        public double StartRowPx { get; }

        /// <summary>起点列坐标（单位：px）。</summary>
        public double StartColumnPx { get; }

        /// <summary>终点行坐标（单位：px）。</summary>
        public double EndRowPx { get; }

        /// <summary>终点列坐标（单位：px）。</summary>
        public double EndColumnPx { get; }
    }

    /// <summary>
    /// 像素坐标系下的点 ROI。
    /// </summary>
    public sealed class PointRoiShape : RoiShape
    {
        /// <summary>
        /// 初始化点 ROI。
        /// </summary>
        public PointRoiShape(string id, double rowPx, double columnPx)
            : base(id, RoiShapeKind.Point)
        {
            RoiArgumentGuard.RequireFinite(rowPx, nameof(rowPx), "点行坐标");
            RoiArgumentGuard.RequireFinite(columnPx, nameof(columnPx), "点列坐标");
            RowPx = rowPx;
            ColumnPx = columnPx;
        }

        /// <summary>行坐标（单位：px）。</summary>
        public double RowPx { get; }

        /// <summary>列坐标（单位：px）。</summary>
        public double ColumnPx { get; }
    }

    /// <summary>
    /// ROI 数值参数边界守卫，避免 NaN/Infinity 或退化几何流入 HALCON 句柄层。
    /// </summary>
    internal static class RoiArgumentGuard
    {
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

        public static void RequireNonNegativeFinite(double value, string paramName, string label)
        {
            RequireFinite(value, paramName, label);
            if (value < 0.0)
            {
                throw new ArgumentOutOfRangeException(paramName, value, label + "不能小于 0。");
            }
        }
    }
}
