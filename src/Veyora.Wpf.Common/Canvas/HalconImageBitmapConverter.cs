using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

using HalconDotNet;

using Veyora.Halcon;

namespace Veyora.Wpf.Common.Canvas
{
    /// <summary>
    /// HALCON 18.11 图像/掩膜区域与纯 WPF <see cref="WriteableBitmap"/> 的零依赖直读转换器。
    /// 直接通过 <c>GetImagePointer1</c> / <c>GetImagePointer3</c> 与 <c>GetRegionRuns</c> 完成像素传输，
    /// 不依赖 <c>hcanvas.dll</c> 与任何 Win32 窗口句柄；降域/旋转图自动通过 <c>FullDomain()</c> 展开显示副本防黑屏。
    /// </summary>
    internal static class HalconImageBitmapConverter
    {
        private const double StandardDpi = 96.0;

        /// <summary>
        /// 将 <see cref="VisionFrameSnapshot"/> 转换为冻结的纯 WPF <see cref="WriteableBitmap"/>，
        /// 并返回是否触发了降域 <c>FullDomain()</c> 展开。
        /// </summary>
        public static WriteableBitmap ConvertSnapshotToBitmap(VisionFrameSnapshot snapshot, out bool domainWasExpanded)
        {
            HalconRuntime.EnsureInitialized();
            if (snapshot == null)
            {
                throw new ArgumentNullException(nameof(snapshot));
            }

            HImage sourceImage = snapshot.Image;
            if (sourceImage == null || !sourceImage.IsInitialized())
            {
                throw new ArgumentException("帧快照中的 HImage 未初始化。", nameof(snapshot));
            }

            domainWasExpanded = snapshot.HasReducedDomain || IsDomainReduced(sourceImage, snapshot.WidthPx, snapshot.HeightPx);

            HImage expandedCopy = null;
            HImage byteCopy = null;
            try
            {
                HImage working = sourceImage;
                if (domainWasExpanded)
                {
                    expandedCopy = sourceImage.FullDomain();
                    working = expandedCopy;
                }

                int channels = working.CountChannels().I;
                if (channels <= 1)
                {
                    string pixelType;
                    int width;
                    int height;
                    IntPtr ptr = working.GetImagePointer1(out pixelType, out width, out height);
                    if (!string.Equals(pixelType, "byte", StringComparison.OrdinalIgnoreCase))
                    {
                        byteCopy = working.ConvertImageType("byte");
                        ptr = byteCopy.GetImagePointer1(out pixelType, out width, out height);
                    }

                    return CreateGray8Bitmap(ptr, width, height);
                }

                IntPtr ptrR;
                IntPtr ptrG;
                IntPtr ptrB;
                string rgbType;
                int rgbWidth;
                int rgbHeight;
                working.GetImagePointer3(out ptrR, out ptrG, out ptrB, out rgbType, out rgbWidth, out rgbHeight);
                if (!string.Equals(rgbType, "byte", StringComparison.OrdinalIgnoreCase))
                {
                    byteCopy = working.ConvertImageType("byte");
                    byteCopy.GetImagePointer3(out ptrR, out ptrG, out ptrB, out rgbType, out rgbWidth, out rgbHeight);
                }

                return CreateBgra32BitmapFromPlanarRgb(ptrR, ptrG, ptrB, rgbWidth, rgbHeight);
            }
            finally
            {
                byteCopy?.Dispose();
                expandedCopy?.Dispose();
            }
        }

        /// <summary>
        /// 将 HALCON <see cref="HRegion"/> 掩膜转换为半透明红色 <c>Bgra32</c> <see cref="WriteableBitmap"/> 叠加层。
        /// 无有效掩膜或尺寸非法时返回 null。
        /// </summary>
        public static WriteableBitmap CreateMaskOverlayBitmap(HRegion maskRegion, int imageWidthPx, int imageHeightPx)
        {
            HalconRuntime.EnsureInitialized();
            if (maskRegion == null || !maskRegion.IsInitialized() || imageWidthPx <= 0 || imageHeightPx <= 0)
            {
                return null;
            }

            HTuple rows;
            HTuple colBegins;
            HTuple colEnds;
            maskRegion.GetRegionRuns(out rows, out colBegins, out colEnds);
            using (rows)
            using (colBegins)
            using (colEnds)
            {
                if (rows == null || rows.Length == 0)
                {
                    return null;
                }

                int stride = imageWidthPx * 4;
                byte[] pixels = new byte[stride * imageHeightPx];
                bool hasAnyPixel = false;

                // 半透明工业警示红 (BGRA: B=68, G=68, R=239, A=110)
                const byte maskB = 68;
                const byte maskG = 68;
                const byte maskR = 239;
                const byte maskA = 110;

                for (int i = 0; i < rows.Length; i++)
                {
                    int r = rows[i].I;
                    if (r < 0 || r >= imageHeightPx)
                    {
                        continue;
                    }

                    int c1 = Math.Max(0, colBegins[i].I);
                    int c2 = Math.Min(imageWidthPx - 1, colEnds[i].I);
                    if (c1 > c2)
                    {
                        continue;
                    }

                    int rowOffset = r * stride;
                    for (int c = c1; c <= c2; c++)
                    {
                        int offset = rowOffset + (c * 4);
                        pixels[offset] = maskB;
                        pixels[offset + 1] = maskG;
                        pixels[offset + 2] = maskR;
                        pixels[offset + 3] = maskA;
                        hasAnyPixel = true;
                    }
                }

                if (!hasAnyPixel)
                {
                    return null;
                }

                WriteableBitmap bitmap = new WriteableBitmap(imageWidthPx, imageHeightPx, StandardDpi, StandardDpi, PixelFormats.Bgra32, null);
                bitmap.WritePixels(new Int32Rect(0, 0, imageWidthPx, imageHeightPx), pixels, stride, 0);
                bitmap.Freeze();
                return bitmap;
            }
        }

        /// <summary>
        /// 将 WPF 渲染输出位图（如 <see cref="RenderTargetBitmap"/>）无损转换为 3 通道 RGB <see cref="HImage"/>，
        /// 供 <see cref="VisionCanvasControl.DumpRenderedViewImage"/> 输出与像素级非黑屏校验。
        /// </summary>
        public static HalconObjectGuard<HImage> ConvertBitmapSourceToHImage(BitmapSource source)
        {
            HalconRuntime.EnsureInitialized();
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            BitmapSource bgraSource = source.Format == PixelFormats.Bgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0.0);

            int width = bgraSource.PixelWidth;
            int height = bgraSource.PixelHeight;
            if (width <= 0 || height <= 0)
            {
                throw new ArgumentException("源位图尺寸无效。", nameof(source));
            }

            int stride = width * 4;
            byte[] bgra = new byte[stride * height];
            bgraSource.CopyPixels(bgra, stride, 0);

            int pixelCount = width * height;
            byte[] planeR = new byte[pixelCount];
            byte[] planeG = new byte[pixelCount];
            byte[] planeB = new byte[pixelCount];

            for (int i = 0, src = 0; i < pixelCount; i++, src += 4)
            {
                planeB[i] = bgra[src];
                planeG[i] = bgra[src + 1];
                planeR[i] = bgra[src + 2];
            }

            GCHandle handleR = GCHandle.Alloc(planeR, GCHandleType.Pinned);
            GCHandle handleG = GCHandle.Alloc(planeG, GCHandleType.Pinned);
            GCHandle handleB = GCHandle.Alloc(planeB, GCHandleType.Pinned);
            HImage image = null;
            try
            {
                image = new HImage();
                image.GenImage3(
                    "byte",
                    width,
                    height,
                    handleR.AddrOfPinnedObject(),
                    handleG.AddrOfPinnedObject(),
                    handleB.AddrOfPinnedObject());
                HalconObjectGuard<HImage> guard = new HalconObjectGuard<HImage>(image);
                image = null;
                return guard;
            }
            catch
            {
                image?.Dispose();
                throw;
            }
            finally
            {
                handleR.Free();
                handleG.Free();
                handleB.Free();
            }
        }

        /// <summary>
        /// 检测图像当前定义域是否小于完整图像面积（例如旋转校正后的降域图）。
        /// </summary>
        internal static bool IsDomainReduced(HImage image, int widthPx, int heightPx)
        {
            HalconRuntime.EnsureInitialized();
            long expectedArea = (long)widthPx * heightPx;
            if (expectedArea <= 0L)
            {
                return false;
            }

            using (HRegion domain = image.GetDomain())
            using (HTuple area = domain.Area)
            {
                if (area == null || area.Length == 0)
                {
                    return true;
                }

                long domainArea = (long)Math.Round(area.D);
                return domainArea < expectedArea;
            }
        }

        private static WriteableBitmap CreateGray8Bitmap(IntPtr ptr, int width, int height)
        {
            WriteableBitmap bitmap = new WriteableBitmap(width, height, StandardDpi, StandardDpi, PixelFormats.Gray8, null);
            bitmap.WritePixels(new Int32Rect(0, 0, width, height), ptr, width * height, width);
            bitmap.Freeze();
            return bitmap;
        }

        private static WriteableBitmap CreateBgra32BitmapFromPlanarRgb(
            IntPtr ptrR,
            IntPtr ptrG,
            IntPtr ptrB,
            int width,
            int height)
        {
            int pixelCount = width * height;
            byte[] planeR = new byte[pixelCount];
            byte[] planeG = new byte[pixelCount];
            byte[] planeB = new byte[pixelCount];
            Marshal.Copy(ptrR, planeR, 0, pixelCount);
            Marshal.Copy(ptrG, planeG, 0, pixelCount);
            Marshal.Copy(ptrB, planeB, 0, pixelCount);

            int stride = width * 4;
            byte[] bgra = new byte[stride * height];
            for (int i = 0, dst = 0; i < pixelCount; i++, dst += 4)
            {
                bgra[dst] = planeB[i];
                bgra[dst + 1] = planeG[i];
                bgra[dst + 2] = planeR[i];
                bgra[dst + 3] = 255;
            }

            WriteableBitmap bitmap = new WriteableBitmap(width, height, StandardDpi, StandardDpi, PixelFormats.Bgra32, null);
            bitmap.WritePixels(new Int32Rect(0, 0, width, height), bgra, stride, 0);
            bitmap.Freeze();
            return bitmap;
        }
    }
}
