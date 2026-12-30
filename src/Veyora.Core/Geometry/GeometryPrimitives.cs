using System;

namespace Veyora.Core.Geometry
{
    /// <summary>
    /// 图像像素坐标系下的二维点（行、列，单位：px）。
    /// 与机械/物理坐标系 <see cref="Point2D"/> 严格区分，禁止混用。
    /// </summary>
    public struct ImageCoordinate : IEquatable<ImageCoordinate>
    {
        /// <summary>
        /// 初始化图像像素坐标。
        /// </summary>
        /// <param name="rowPx">图像行坐标（垂直向下为正，单位：px）。</param>
        /// <param name="columnPx">图像列坐标（水平向右为正，单位：px）。</param>
        public ImageCoordinate(double rowPx, double columnPx)
        {
            RowPx = rowPx;
            ColumnPx = columnPx;
        }

        /// <summary>
        /// 图像行坐标（单位：px）。
        /// </summary>
        public double RowPx { get; }

        /// <summary>
        /// 图像列坐标（单位：px）。
        /// </summary>
        public double ColumnPx { get; }

        /// <inheritdoc />
        public bool Equals(ImageCoordinate other)
        {
            return RowPx.Equals(other.RowPx) && ColumnPx.Equals(other.ColumnPx);
        }

        /// <inheritdoc />
        public override bool Equals(object obj)
        {
            return obj is ImageCoordinate other && Equals(other);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                return (RowPx.GetHashCode() * 397) ^ ColumnPx.GetHashCode();
            }
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return $"Row={RowPx:F3} px, Col={ColumnPx:F3} px";
        }
    }

    /// <summary>
    /// 物理/机械坐标系下的二维点（X、Y，单位：mm）。
    /// </summary>
    public struct Point2D : IEquatable<Point2D>
    {
        /// <summary>
        /// 初始化物理坐标点。
        /// </summary>
        /// <param name="xMm">X 坐标（单位：mm）。</param>
        /// <param name="yMm">Y 坐标（单位：mm）。</param>
        public Point2D(double xMm, double yMm)
        {
            XMm = xMm;
            YMm = yMm;
        }

        /// <summary>
        /// X 坐标（单位：mm）。
        /// </summary>
        public double XMm { get; }

        /// <summary>
        /// Y 坐标（单位：mm）。
        /// </summary>
        public double YMm { get; }

        /// <inheritdoc />
        public bool Equals(Point2D other)
        {
            return XMm.Equals(other.XMm) && YMm.Equals(other.YMm);
        }

        /// <inheritdoc />
        public override bool Equals(object obj)
        {
            return obj is Point2D other && Equals(other);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                return (XMm.GetHashCode() * 397) ^ YMm.GetHashCode();
            }
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return $"X={XMm:F3} mm, Y={YMm:F3} mm";
        }
    }

    /// <summary>
    /// 图像像素坐标系下的轴对齐矩形区域（单位：px）。
    /// </summary>
    public struct ImageRectanglePx
    {
        /// <summary>
        /// 初始化图像矩形区域。
        /// </summary>
        public ImageRectanglePx(double row1Px, double column1Px, double row2Px, double column2Px)
        {
            Row1Px = row1Px;
            Column1Px = column1Px;
            Row2Px = row2Px;
            Column2Px = column2Px;
        }

        /// <summary>
        /// 左上角行坐标（单位：px）。
        /// </summary>
        public double Row1Px { get; }

        /// <summary>
        /// 左上角列坐标（单位：px）。
        /// </summary>
        public double Column1Px { get; }

        /// <summary>
        /// 右下角行坐标（单位：px）。
        /// </summary>
        public double Row2Px { get; }

        /// <summary>
        /// 右下角列坐标（单位：px）。
        /// </summary>
        public double Column2Px { get; }

        /// <summary>
        /// 矩形宽度（单位：px）。
        /// </summary>
        public double WidthPx => Math.Max(0.0, Column2Px - Column1Px);

        /// <summary>
        /// 矩形高度（单位：px）。
        /// </summary>
        public double HeightPx => Math.Max(0.0, Row2Px - Row1Px);
    }
}
