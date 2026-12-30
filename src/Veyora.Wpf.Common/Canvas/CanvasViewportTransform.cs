using System;
using System.Windows;

namespace Veyora.Wpf.Common.Canvas
{
    /// <summary>
    /// 图像像素坐标系 (RowPx, ColumnPx) 与 WPF 逻辑 DIP 坐标系 (X, Y) 的纯数学双向变换。
    /// 完全基于逻辑视口 <see cref="ImagePart"/> 与控件逻辑尺寸 <see cref="ViewportSizeDip"/>，
    /// 在 100% / 125% / 150% DPI 下天然保持亚像素对齐（误差 &lt; 0.01 px）。
    /// </summary>
    public sealed class CanvasViewportTransform
    {
        /// <summary>最小缩放倍数（防止无限缩小）。</summary>
        public const double MinZoomScale = 0.05;

        /// <summary>最大缩放倍数（防止无限放大导致浮点精度丢失）。</summary>
        public const double MaxZoomScale = 64.0;

        /// <summary>
        /// 视口坐标变换空实例（未就绪态）。
        /// </summary>
        public static readonly CanvasViewportTransform Empty = new CanvasViewportTransform(Rect.Empty, Size.Empty);

        /// <summary>
        /// 使用当前视口覆盖的图像区域（X=col1, Y=row1, Width=colSpan, Height=rowSpan）与控件逻辑尺寸构造变换。
        /// </summary>
        public CanvasViewportTransform(Rect imagePart, Size viewportSizeDip)
        {
            ImagePart = imagePart;
            ViewportSizeDip = viewportSizeDip;
        }

        /// <summary>
        /// 当前视口覆盖的图像区域（单位：px）。
        /// </summary>
        public Rect ImagePart { get; }

        /// <summary>
        /// 控件当前逻辑渲染区域尺寸（单位：WPF DIP）。
        /// </summary>
        public Size ViewportSizeDip { get; }

        /// <summary>
        /// 当前变换是否有效可执行双向映射。
        /// </summary>
        public bool IsValid
        {
            get
            {
                return !ImagePart.IsEmpty
                    && !ViewportSizeDip.IsEmpty
                    && IsPositiveFinite(ImagePart.Width)
                    && IsPositiveFinite(ImagePart.Height)
                    && IsFinite(ImagePart.X)
                    && IsFinite(ImagePart.Y)
                    && IsPositiveFinite(ViewportSizeDip.Width)
                    && IsPositiveFinite(ViewportSizeDip.Height);
            }
        }

        /// <summary>
        /// 将图像像素坐标 (RowPx, ColumnPx) 映射为控件内 WPF 逻辑坐标 (DIP)。
        /// </summary>
        public bool TryImageToDip(double rowPx, double columnPx, out Point dipPoint)
        {
            dipPoint = new Point(double.NaN, double.NaN);
            if (!IsValid || !IsFinite(rowPx) || !IsFinite(columnPx))
            {
                return false;
            }

            double dipX = (columnPx - ImagePart.X) / ImagePart.Width * ViewportSizeDip.Width;
            double dipY = (rowPx - ImagePart.Y) / ImagePart.Height * ViewportSizeDip.Height;
            if (!IsFinite(dipX) || !IsFinite(dipY))
            {
                return false;
            }

            dipPoint = new Point(dipX, dipY);
            return true;
        }

        /// <summary>
        /// 将控件内 WPF 逻辑坐标 (DIP) 反算为图像像素坐标 (RowPx, ColumnPx)。
        /// </summary>
        public bool TryDipToImage(Point dipPoint, out double rowPx, out double columnPx)
        {
            rowPx = double.NaN;
            columnPx = double.NaN;
            if (!IsValid || !IsFinite(dipPoint.X) || !IsFinite(dipPoint.Y))
            {
                return false;
            }

            double col = ImagePart.X + (dipPoint.X / ViewportSizeDip.Width) * ImagePart.Width;
            double row = ImagePart.Y + (dipPoint.Y / ViewportSizeDip.Height) * ImagePart.Height;
            if (!IsFinite(row) || !IsFinite(col))
            {
                return false;
            }

            rowPx = row;
            columnPx = col;
            return true;
        }

        /// <summary>
        /// 计算当前视口相对于 1:1（1 图像像素 = 1 DIP）的缩放百分比。
        /// </summary>
        public double ComputeZoomPercent()
        {
            if (!IsValid)
            {
                return 100.0;
            }

            double scaleX = ViewportSizeDip.Width / ImagePart.Width;
            double scaleY = ViewportSizeDip.Height / ImagePart.Height;
            double zoom = Math.Min(scaleX, scaleY) * 100.0;
            return IsPositiveFinite(zoom) ? zoom : 100.0;
        }

        /// <summary>
        /// 以指定光标位置（DIP）为锚点执行等比缩放，确保光标下的图像像素保持原地不动。
        /// </summary>
        /// <param name="anchorDip">缩放锚点（单位：DIP）。</param>
        /// <param name="zoomFactor">缩放因子（&gt; 1 表示放大，&lt; 1 表示缩小）。</param>
        public CanvasViewportTransform ZoomAtDipPoint(Point anchorDip, double zoomFactor)
        {
            if (!IsValid || !IsPositiveFinite(zoomFactor) || !IsFinite(anchorDip.X) || !IsFinite(anchorDip.Y))
            {
                return this;
            }

            double currentScale = ViewportSizeDip.Width / ImagePart.Width;
            double targetScale = currentScale * zoomFactor;
            if (targetScale < MinZoomScale)
            {
                targetScale = MinZoomScale;
            }
            else if (targetScale > MaxZoomScale)
            {
                targetScale = MaxZoomScale;
            }

            double effectiveFactor = targetScale / currentScale;
            if (Math.Abs(effectiveFactor - 1.0) < 1e-6)
            {
                return this;
            }

            double anchorRow;
            double anchorCol;
            if (!TryDipToImage(anchorDip, out anchorRow, out anchorCol))
            {
                return this;
            }

            double newWidth = ImagePart.Width / effectiveFactor;
            double newHeight = ImagePart.Height / effectiveFactor;
            double ratioX = anchorDip.X / ViewportSizeDip.Width;
            double ratioY = anchorDip.Y / ViewportSizeDip.Height;

            double newX = anchorCol - ratioX * newWidth;
            double newY = anchorRow - ratioY * newHeight;
            return new CanvasViewportTransform(new Rect(newX, newY, newWidth, newHeight), ViewportSizeDip);
        }

        /// <summary>
        /// 按鼠标拖拽位移（DIP）平移当前视口。
        /// </summary>
        public CanvasViewportTransform PanByDipDelta(double deltaDipX, double deltaDipY)
        {
            if (!IsValid || !IsFinite(deltaDipX) || !IsFinite(deltaDipY))
            {
                return this;
            }

            double deltaCol = -(deltaDipX / ViewportSizeDip.Width) * ImagePart.Width;
            double deltaRow = -(deltaDipY / ViewportSizeDip.Height) * ImagePart.Height;
            return new CanvasViewportTransform(
                new Rect(ImagePart.X + deltaCol, ImagePart.Y + deltaRow, ImagePart.Width, ImagePart.Height),
                ViewportSizeDip);
        }

        /// <summary>
        /// 控件尺寸变化后保持当前中心像素与缩放倍率不变，仅按新视口逻辑尺寸重算 <see cref="ImagePart"/>。
        /// </summary>
        public CanvasViewportTransform ResizePreservingCenterAndZoom(Size newViewportSizeDip)
        {
            if (!IsValid
                || !IsPositiveFinite(newViewportSizeDip.Width)
                || !IsPositiveFinite(newViewportSizeDip.Height))
            {
                return this;
            }

            double scale = ViewportSizeDip.Width / ImagePart.Width;
            double centerCol = ImagePart.X + ImagePart.Width * 0.5;
            double centerRow = ImagePart.Y + ImagePart.Height * 0.5;
            double newPartWidth = newViewportSizeDip.Width / scale;
            double newPartHeight = newViewportSizeDip.Height / scale;
            return new CanvasViewportTransform(
                new Rect(centerCol - newPartWidth * 0.5, centerRow - newPartHeight * 0.5, newPartWidth, newPartHeight),
                newViewportSizeDip);
        }

        /// <summary>
        /// 计算 1:1 居中视口对应的 <c>ImagePart</c>（1 图像像素对应 1 逻辑 DIP）。
        /// </summary>
        public static Rect Compute1To1ImagePart(int imageWidthPx, int imageHeightPx, Size viewportSizeDip)
        {
            if (imageWidthPx <= 0 || imageHeightPx <= 0
                || !IsPositiveFinite(viewportSizeDip.Width)
                || !IsPositiveFinite(viewportSizeDip.Height))
            {
                return Rect.Empty;
            }

            double centerCol = imageWidthPx * 0.5;
            double centerRow = imageHeightPx * 0.5;
            double col1 = centerCol - viewportSizeDip.Width * 0.5;
            double row1 = centerRow - viewportSizeDip.Height * 0.5;
            return new Rect(col1, row1, viewportSizeDip.Width, viewportSizeDip.Height);
        }

        /// <summary>
        /// 计算等比自适应居中视口对应的 <c>ImagePart</c>。
        /// </summary>
        public static Rect ComputeFitImagePart(int imageWidthPx, int imageHeightPx, Size viewportSizeDip)
        {
            if (imageWidthPx <= 0 || imageHeightPx <= 0
                || !IsPositiveFinite(viewportSizeDip.Width)
                || !IsPositiveFinite(viewportSizeDip.Height))
            {
                return Rect.Empty;
            }

            double imageAspect = (double)imageWidthPx / imageHeightPx;
            double viewAspect = viewportSizeDip.Width / viewportSizeDip.Height;
            double partWidth;
            double partHeight;
            if (viewAspect >= imageAspect)
            {
                partHeight = imageHeightPx;
                partWidth = imageHeightPx * viewAspect;
            }
            else
            {
                partWidth = imageWidthPx;
                partHeight = imageWidthPx / viewAspect;
            }

            double col1 = (imageWidthPx - partWidth) * 0.5;
            double row1 = (imageHeightPx - partHeight) * 0.5;
            return new Rect(col1, row1, partWidth, partHeight);
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static bool IsPositiveFinite(double value)
        {
            return IsFinite(value) && value > 0.0;
        }
    }
}
