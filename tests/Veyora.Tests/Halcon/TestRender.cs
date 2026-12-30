using System;
using System.IO;
using System.Linq;

using HalconDotNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core;
using Veyora.Core.Overlay;
using Veyora.Core.Roi;
using Veyora.Halcon;

namespace Veyora.Tests.Halcon
{
    public sealed partial class KernelTests
    {
        private readonly HeadlessOverlayRenderer _renderer = new HeadlessOverlayRenderer();

        [TestMethod]
        public void NativeBufferCapturesPixels()
        {
            using (var window = new HWindow())
            using (var source = Success(_images.CreateFromMono8Buffer(Enumerable.Repeat((byte)150, 40000).ToArray(), 200, 200)))
            {
                window.OpenWindow(0, 0, 200, 200, IntPtr.Zero, "buffer", "");
                window.SetPart(0, 0, 199, 199);
                window.DispObj(source.Value);
                using (var dump = window.DumpWindowImage())
                    Near(150, Pixel(dump, 100, 100));
            }
        }

        [TestMethod]
        public void RenderRejectsMissingFrame()
        {
            Assert.IsFalse(_renderer.RenderAnnotatedJpeg(null).IsSuccess);
        }

        [TestMethod]
        public void RenderRejectsClosedFrame()
        {
            using (var image = Sample())
            {
                var frame = Success(VisionFrameSnapshot.CreateOwnedCopy(image, "t"));
                frame.Dispose();
                Assert.IsFalse(_renderer.RenderAnnotatedJpeg(frame).IsSuccess);
            }
        }

        [TestMethod]
        public void RenderRejectsZeroLimit()
        {
            using (var image = Sample())
            using (var frame = Success(VisionFrameSnapshot.CreateOwnedCopy(image, "t")))
                Assert.IsFalse(_renderer.RenderAnnotatedJpeg(frame, new HeadlessRenderOptions(maxWidthPx: 0)).IsSuccess);
        }

        [DataTestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public void JpegHasStatusCross(bool ok)
        {
            using (var image = new HImage("byte", 1920, 1440))
            using (var frame = Success(VisionFrameSnapshot.CreateOwnedCopy(image, "t", new[] { new OverlayShapeDescriptor(OverlayLayer.ResultContour, "#FF00FFFF", 4, new CircleRoiShape("c", 720, 960, 100)) }, new[] { new OverlayTextDescriptor(20, 20, "Test", "#FFFFFF", 12) })))
            {
                var result = Success(_renderer.RenderAnnotatedJpeg(frame, new HeadlessRenderOptions(ok)));
                Assert.AreEqual(255, result.JpegBytes[0]);
                Assert.AreEqual(216, result.JpegBytes[1]);
                using (var stream = new MemoryStream(result.JpegBytes))
                using (var bitmap = new System.Drawing.Bitmap(stream))
                {
                    Assert.AreEqual(960, bitmap.Width);
                    Assert.AreEqual(720, bitmap.Height);
                    var color = bitmap.GetPixel(480, 360);
                    Assert.IsTrue(ok ? color.G > color.R + 40 : color.R > color.G + 40, color.ToString());
                }
            }
        }

        [TestMethod]
        public void PreviewExpandsReducedDomain()
        {
            using (var image = Success(_images.CreateFromMono8Buffer(Enumerable.Repeat((byte)210, 10000).ToArray(), 100, 100)))
            using (var region = new HRegion())
            {
                region.GenCircle(20d, 20d, 10d);
                using (var reduced = image.Value.ReduceDomain(region))
                using (var frame = Success(VisionFrameSnapshot.CreateOwnedCopy(reduced, "r")))
                using (var stream = new MemoryStream(Success(_renderer.RenderAnnotatedJpeg(frame)).JpegBytes))
                using (var bitmap = new System.Drawing.Bitmap(stream))
                    Assert.IsTrue(bitmap.GetPixel(80, 80).R > 190);
            }
        }

        [TestMethod]
        public void RenderPreservesRgbChannelsAndAllOverlayPrimitives()
        {
            var overlays = new[]
            {
                new OverlayShapeDescriptor(OverlayLayer.SearchRoi, "#FF0000", 3, new PointRoiShape("red", 60, 60)),
                new OverlayShapeDescriptor(OverlayLayer.Caliper, "#00FF00", 3, new PointRoiShape("green", 60, 160)),
                new OverlayShapeDescriptor(OverlayLayer.FeaturePoint, "#0000FF", 3, new PointRoiShape("blue", 60, 260)),
                new OverlayShapeDescriptor(OverlayLayer.ReferenceDatum, "#80FFFF00", 2, new Rectangle1RoiShape("r1", 100, 20, 140, 80)),
                new OverlayShapeDescriptor(OverlayLayer.ReferenceDatum, "#FF00FF", 2, new Rectangle2RoiShape("r2", 120, 150, 0.25, 25, 10)),
                new OverlayShapeDescriptor(OverlayLayer.ReferenceDatum, "#00FFFF", 2, new AnnulusRoiShape("ring", 120, 240, 10, 20)),
                new OverlayShapeDescriptor(
                    OverlayLayer.Annotation,
                    "#FFFFFF",
                    2,
                    new LineRoiShape("ln", 180, 20, 180, 120),
                    new[] { new Veyora.Core.Geometry.ImageCoordinate(200, 20), new Veyora.Core.Geometry.ImageCoordinate(210, 120) })
            };
            var texts = new[] { new OverlayTextDescriptor(15, 15, "A/01 OK", "#FFFFFF", 12) };

            using (var image = new HImage("byte", 320, 240))
            using (var frame = Success(VisionFrameSnapshot.CreateOwnedCopy(image, "rgb", overlays, texts)))
            {
                var rendered = Success(_renderer.RenderAnnotatedJpeg(frame, new HeadlessRenderOptions(null, 960, 720)));
                using (var stream = new MemoryStream(rendered.JpegBytes))
                using (var bitmap = new System.Drawing.Bitmap(stream))
                {
                    Assert.AreEqual(320, bitmap.Width);
                    Assert.AreEqual(240, bitmap.Height);
                    var red = bitmap.GetPixel(60, 60);
                    var green = bitmap.GetPixel(160, 60);
                    var blue = bitmap.GetPixel(260, 60);
                    Assert.IsTrue(red.R > 180 && red.G < 60 && red.B < 60, "Red mismatch: " + red);
                    Assert.IsTrue(green.G > 180 && green.R < 60 && green.B < 60, "Green mismatch: " + green);
                    Assert.IsTrue(blue.B > 180 && blue.R < 60 && blue.G < 60, "Blue mismatch: " + blue);
                }
            }
        }

        [TestMethod]
        public void Scaled1920x1440TextLandsAtImageCoordinatePosition()
        {
            var texts = new[]
            {
                new OverlayTextDescriptor(200, 300, "TOP", "#FFFFFF", 18),
                new OverlayTextDescriptor(1000, 1400, "BOTTOM", "#FFFFFF", 18)
            };

            using (var image = new HImage("byte", 1920, 1440))
            using (var frame = Success(VisionFrameSnapshot.CreateOwnedCopy(image, "scaled-text", texts: texts)))
            {
                var rendered = Success(_renderer.RenderAnnotatedJpeg(frame, new HeadlessRenderOptions(null, 960, 720)));
                using (var stream = new MemoryStream(rendered.JpegBytes))
                using (var bitmap = new System.Drawing.Bitmap(stream))
                {
                    Assert.AreEqual(960, bitmap.Width);
                    Assert.AreEqual(720, bitmap.Height);
                    // (200, 300) 在 0.5 缩放后落在 (100, 150) 附近，(1000, 1400) 落在 (500, 700) 附近。
                    int topBright = CountBrightPixels(bitmap, 145, 95, 220, 130);
                    int bottomBright = CountBrightPixels(bitmap, 695, 495, 810, 535);
                    int doubleScaledBright = CountBrightPixels(bitmap, 340, 240, 440, 280);
                    Assert.IsTrue(topBright > 20, "Top scaled text not visible at expected location, bright=" + topBright);
                    Assert.IsTrue(bottomBright > 40, "Bottom scaled text not visible at expected location, bright=" + bottomBright);
                    Assert.AreEqual(0, doubleScaledBright, "Text was erroneously double-scaled.");
                }
            }
        }

        private static int CountBrightPixels(System.Drawing.Bitmap bitmap, int x1, int y1, int x2, int y2)
        {
            int count = 0;
            for (int y = y1; y <= y2; y++)
            {
                for (int x = x1; x <= x2; x++)
                {
                    var pixel = bitmap.GetPixel(x, y);
                    if (pixel.R > 160 && pixel.G > 160 && pixel.B > 160)
                        count++;
                }
            }

            return count;
        }
    }
}
