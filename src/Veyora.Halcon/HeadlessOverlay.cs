using System;
using System.IO;
using System.Linq;

using HalconDotNet;

using Veyora.Core;
using Veyora.Core.Overlay;
using Veyora.Core.Roi;

namespace Veyora.Halcon
{
    /// <summary>在离屏缓冲区合成图层并输出受尺寸限制的 JPEG。</summary>
    public sealed class HeadlessOverlayRenderer : IHeadlessOverlayRenderer
    {
        public OperationResult<HeadlessRenderResult> RenderAnnotatedJpeg(VisionFrameSnapshot snapshot, HeadlessRenderOptions options = null) => Kernel.Run("标注预览", () =>
        {
            var opt = options ?? new HeadlessRenderOptions();
            Kernel.Require(snapshot != null && opt.MaxWidthPx > 0 && opt.MaxHeightPx > 0, "帧或预览尺寸无效。");
            double scale = Math.Min(1, Math.Min((double)Math.Min(960, opt.MaxWidthPx) / snapshot.WidthPx, (double)Math.Min(720, opt.MaxHeightPx) / snapshot.HeightPx));
            int width = Math.Max(1, (int)(snapshot.WidthPx * scale)), height = Math.Max(1, (int)(snapshot.HeightPx * scale));
            using (var window = new HWindow())
            using (var full = snapshot.Image.FullDomain())
            {
                window.OpenWindow(0, 0, width, height, IntPtr.Zero, "buffer", "");
                window.SetPart(0, 0, snapshot.HeightPx - 1, snapshot.WidthPx - 1);
                window.DispObj(full);
                window.SetDraw("margin");
                foreach (var shape in snapshot.Overlays.OrderBy(s => s.Layer))
                    Draw(window, shape, opt.IsPass, scale);
                // SetTposition 使用由 SetPart 映射的图像坐标系（非窗口像素坐标），HALCON 自动按 scale 投射到缩放窗口。
                foreach (var label in snapshot.Texts)
                {
                    Color(window, label.ColorHex);
                    window.SetFont("-Arial-" + Math.Max(1, ClampToInt(label.FontSizePt)) + "-*-0-*-*-0-");
                    window.SetTposition(ClampToInt(label.RowPx), ClampToInt(label.ColumnPx));
                    window.WriteString(label.Text);
                }

                using (var output = window.DumpWindowImage())
                    return Encode(output, width, height);
            }
        });

        private static int ClampToInt(double value)
        {
            double rounded = Math.Round(value);
            if (rounded <= int.MinValue)
                return int.MinValue;
            if (rounded >= int.MaxValue)
                return int.MaxValue;
            return (int)rounded;
        }

        private static void Color(HWindow window, string hex)
        {
            if (hex.Length == 7)
                window.SetColor(hex);
            else if (hex.Length == 9)
                // HALCON buffer 窗口不支持 set_rgba（#5123），将 #AARRGGBB 剥离透明通道映射为 #RRGGBB。
                window.SetColor("#" + hex.Substring(3, 6));
            else
                throw new ArgumentException("颜色格式必须为 #RRGGBB 或 #AARRGGBB。");
        }

        private static void Draw(HWindow window, OverlayShapeDescriptor shape, bool? passed, double scale)
        {
            bool result = shape.Layer == OverlayLayer.ResultContour;
            Color(window, result && passed.HasValue ? (passed.Value ? "#00FF7F" : "#FF4500") : shape.ColorHex);
            window.SetLineWidth(Math.Max(1, Math.Round(shape.LineWidthPx)));
            if (shape.Geometry is CircleRoiShape c)
            {
                window.DispCircle(c.CenterRowPx, c.CenterColumnPx, c.RadiusPx);
                if (result)
                    window.DispCross(c.CenterRowPx, c.CenterColumnPx, 14 / scale, 0.0);
            }
            else if (shape.Geometry is PointRoiShape p)
                window.DispCross(p.RowPx, p.ColumnPx, 14 / scale, 0.0);
            else if (shape.Geometry != null)
            {
                using (var region = RoiCreationService.Region(shape.Geometry))
                    window.DispObj(region);
            }

            var points = shape.PolylinePointsPx;
            for (int i = 1; i < points.Count; i++)
                window.DispLine(points[i - 1].RowPx, points[i - 1].ColumnPx, points[i].RowPx, points[i].ColumnPx);
        }

        /// <summary>原生缓冲窗口完成合成，仅用框架编码器写内存 JPEG，位图借用像素直至编码结束。</summary>
        private static HeadlessRenderResult Encode(HImage output, int width, int height)
        {
            using (var rgb = output.CountChannels() == 1 ? output.Compose3(output, output) : null)
            using (var packed = (rgb ?? output).InterleaveChannels("argb", "match", 255))
            {
                var pointer = packed.GetImagePointer1(out string type, out int stride, out int rows);
                Kernel.Require(type == "byte" && rows == height && stride == width * 4, "窗口像素格式不匹配。");
                using (var bitmap = new System.Drawing.Bitmap(width, height, stride, System.Drawing.Imaging.PixelFormat.Format32bppRgb, pointer))
                using (var stream = new MemoryStream())
                {
                    bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Jpeg);
                    return new HeadlessRenderResult(stream.ToArray());
                }
            }
        }
    }
}
