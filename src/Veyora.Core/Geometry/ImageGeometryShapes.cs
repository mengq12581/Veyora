using System;

namespace Veyora.Core.Geometry
{
    /// <summary>
    /// 图像像素坐标系下的二维位姿（行、列、弧度）。
    /// </summary>
    public struct ImagePosePx : IEquatable<ImagePosePx>
    {
        /// <summary>
        /// 初始化图像像素位姿。
        /// </summary>
        /// <param name="rowPx">行坐标（单位：px）。</param>
        /// <param name="columnPx">列坐标（单位：px）。</param>
        /// <param name="angleRad">姿态角（单位：rad）。</param>
        public ImagePosePx(double rowPx, double columnPx, double angleRad)
        {
            RowPx = rowPx;
            ColumnPx = columnPx;
            AngleRad = angleRad;
        }

        /// <summary>
        /// 行坐标（单位：px）。
        /// </summary>
        public double RowPx { get; }

        /// <summary>
        /// 列坐标（单位：px）。
        /// </summary>
        public double ColumnPx { get; }

        /// <summary>
        /// 姿态角（单位：rad）。
        /// </summary>
        public double AngleRad { get; }

        /// <summary>
        /// 姿态角（单位：deg）。
        /// </summary>
        public double AngleDeg => AngleRad * (180.0 / Math.PI);

        /// <inheritdoc />
        public bool Equals(ImagePosePx other)
        {
            return RowPx.Equals(other.RowPx) && ColumnPx.Equals(other.ColumnPx) && AngleRad.Equals(other.AngleRad);
        }

        /// <inheritdoc />
        public override bool Equals(object obj)
        {
            return obj is ImagePosePx other && Equals(other);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                int hashCode = RowPx.GetHashCode();
                hashCode = (hashCode * 397) ^ ColumnPx.GetHashCode();
                hashCode = (hashCode * 397) ^ AngleRad.GetHashCode();
                return hashCode;
            }
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return $"Row={RowPx:F3} px, Col={ColumnPx:F3} px, Angle={AngleDeg:F3} deg";
        }
    }

    /// <summary>
    /// 图像像素坐标系下的圆（圆心行列与半径，单位：px）。
    /// </summary>
    public struct ImageCirclePx : IEquatable<ImageCirclePx>
    {
        /// <summary>
        /// 初始化像素圆。
        /// </summary>
        /// <param name="centerRowPx">圆心行坐标（单位：px）。</param>
        /// <param name="centerColumnPx">圆心列坐标（单位：px）。</param>
        /// <param name="radiusPx">半径（单位：px）。</param>
        public ImageCirclePx(double centerRowPx, double centerColumnPx, double radiusPx)
        {
            CenterRowPx = centerRowPx;
            CenterColumnPx = centerColumnPx;
            RadiusPx = radiusPx;
        }

        /// <summary>
        /// 圆心行坐标（单位：px）。
        /// </summary>
        public double CenterRowPx { get; }

        /// <summary>
        /// 圆心列坐标（单位：px）。
        /// </summary>
        public double CenterColumnPx { get; }

        /// <summary>
        /// 半径（单位：px）。
        /// </summary>
        public double RadiusPx { get; }

        /// <summary>
        /// 指示圆心与半径是否为有限数值且半径大于 0。
        /// </summary>
        public bool IsValid => !double.IsNaN(CenterRowPx) && !double.IsInfinity(CenterRowPx)
            && !double.IsNaN(CenterColumnPx) && !double.IsInfinity(CenterColumnPx)
            && !double.IsNaN(RadiusPx) && !double.IsInfinity(RadiusPx) && RadiusPx > 0.0;

        /// <inheritdoc />
        public bool Equals(ImageCirclePx other)
        {
            return CenterRowPx.Equals(other.CenterRowPx)
                && CenterColumnPx.Equals(other.CenterColumnPx)
                && RadiusPx.Equals(other.RadiusPx);
        }

        /// <inheritdoc />
        public override bool Equals(object obj)
        {
            return obj is ImageCirclePx other && Equals(other);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                int hashCode = CenterRowPx.GetHashCode();
                hashCode = (hashCode * 397) ^ CenterColumnPx.GetHashCode();
                hashCode = (hashCode * 397) ^ RadiusPx.GetHashCode();
                return hashCode;
            }
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return $"Row={CenterRowPx:F3} px, Col={CenterColumnPx:F3} px, R={RadiusPx:F3} px";
        }
    }

    /// <summary>
    /// 图像像素坐标系下的线段（单位：px）。
    /// </summary>
    public struct ImageLinePx : IEquatable<ImageLinePx>
    {
        /// <summary>
        /// 初始化像素线段。
        /// </summary>
        /// <param name="startRowPx">起点行坐标（单位：px）。</param>
        /// <param name="startColumnPx">起点列坐标（单位：px）。</param>
        /// <param name="endRowPx">终点行坐标（单位：px）。</param>
        /// <param name="endColumnPx">终点列坐标（单位：px）。</param>
        public ImageLinePx(double startRowPx, double startColumnPx, double endRowPx, double endColumnPx)
        {
            StartRowPx = startRowPx;
            StartColumnPx = startColumnPx;
            EndRowPx = endRowPx;
            EndColumnPx = endColumnPx;
        }

        /// <summary>
        /// 起点行坐标（单位：px）。
        /// </summary>
        public double StartRowPx { get; }

        /// <summary>
        /// 起点列坐标（单位：px）。
        /// </summary>
        public double StartColumnPx { get; }

        /// <summary>
        /// 终点行坐标（单位：px）。
        /// </summary>
        public double EndRowPx { get; }

        /// <summary>
        /// 终点列坐标（单位：px）。
        /// </summary>
        public double EndColumnPx { get; }

        /// <inheritdoc />
        public bool Equals(ImageLinePx other)
        {
            return StartRowPx.Equals(other.StartRowPx)
                && StartColumnPx.Equals(other.StartColumnPx)
                && EndRowPx.Equals(other.EndRowPx)
                && EndColumnPx.Equals(other.EndColumnPx);
        }

        /// <inheritdoc />
        public override bool Equals(object obj)
        {
            return obj is ImageLinePx other && Equals(other);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                int hashCode = StartRowPx.GetHashCode();
                hashCode = (hashCode * 397) ^ StartColumnPx.GetHashCode();
                hashCode = (hashCode * 397) ^ EndRowPx.GetHashCode();
                hashCode = (hashCode * 397) ^ EndColumnPx.GetHashCode();
                return hashCode;
            }
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return $"({StartRowPx:F3}, {StartColumnPx:F3}) -> ({EndRowPx:F3}, {EndColumnPx:F3}) px";
        }
    }

    /// <summary>
    /// 图像像素坐标系下的旋转矩形（对齐 HALCON rectangle2：中心行列、弧度、半长1、半长2）。
    /// </summary>
    public struct ImageRotatedRectPx : IEquatable<ImageRotatedRectPx>
    {
        /// <summary>
        /// 初始化像素旋转矩形。
        /// </summary>
        /// <param name="centerRowPx">中心行坐标（单位：px）。</param>
        /// <param name="centerColumnPx">中心列坐标（单位：px）。</param>
        /// <param name="phiRad">旋转角（单位：rad）。</param>
        /// <param name="halfLength1Px">半长1（单位：px）。</param>
        /// <param name="halfLength2Px">半长2（单位：px）。</param>
        public ImageRotatedRectPx(
            double centerRowPx,
            double centerColumnPx,
            double phiRad,
            double halfLength1Px,
            double halfLength2Px)
        {
            CenterRowPx = centerRowPx;
            CenterColumnPx = centerColumnPx;
            PhiRad = phiRad;
            HalfLength1Px = halfLength1Px;
            HalfLength2Px = halfLength2Px;
        }

        /// <summary>
        /// 中心行坐标（单位：px）。
        /// </summary>
        public double CenterRowPx { get; }

        /// <summary>
        /// 中心列坐标（单位：px）。
        /// </summary>
        public double CenterColumnPx { get; }

        /// <summary>
        /// 旋转角（单位：rad）。
        /// </summary>
        public double PhiRad { get; }

        /// <summary>
        /// 半长1（单位：px）。
        /// </summary>
        public double HalfLength1Px { get; }

        /// <summary>
        /// 半长2（单位：px）。
        /// </summary>
        public double HalfLength2Px { get; }

        /// <inheritdoc />
        public bool Equals(ImageRotatedRectPx other)
        {
            return CenterRowPx.Equals(other.CenterRowPx)
                && CenterColumnPx.Equals(other.CenterColumnPx)
                && PhiRad.Equals(other.PhiRad)
                && HalfLength1Px.Equals(other.HalfLength1Px)
                && HalfLength2Px.Equals(other.HalfLength2Px);
        }

        /// <inheritdoc />
        public override bool Equals(object obj)
        {
            return obj is ImageRotatedRectPx other && Equals(other);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                int hashCode = CenterRowPx.GetHashCode();
                hashCode = (hashCode * 397) ^ CenterColumnPx.GetHashCode();
                hashCode = (hashCode * 397) ^ PhiRad.GetHashCode();
                hashCode = (hashCode * 397) ^ HalfLength1Px.GetHashCode();
                hashCode = (hashCode * 397) ^ HalfLength2Px.GetHashCode();
                return hashCode;
            }
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return $"Row={CenterRowPx:F3} px, Col={CenterColumnPx:F3} px, Phi={PhiRad:F5} rad, L1={HalfLength1Px:F3} px, L2={HalfLength2Px:F3} px";
        }
    }
}
