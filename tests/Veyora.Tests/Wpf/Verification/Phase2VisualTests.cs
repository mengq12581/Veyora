using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Veyora.Core.Geometry;
using Veyora.Halcon;
using Veyora.Tests.Wpf.Canvas;
using Veyora.Wpf.Common.Canvas;
using Veyora.Wpf.Common.Themes;

namespace Veyora.Tests.Wpf.Verification
{
    [TestClass, DoNotParallelize]
    public partial class Phase2VerificationTests
    {
        private const string Evidence = @"E:\jst\6418-bot-work\phase2-evidence";

        private static void RunWindow(Action<Phase2ShowcaseWindow> verify)
        {
            Directory.CreateDirectory(Evidence);
            WpfStaTestHelper.RunOnSta(() =>
            {
                var window = new Phase2ShowcaseWindow
                {
                    ShowInTaskbar = false, ShowActivated = false, Left = -4000, Top = -3000,
                    WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize
                };
                try
                {
                    window.Viewer.CanvasError += (s, e) => Assert.Fail(e.Context + " " + e.Message);
                    window.Show();
                    Pump(window);
                Assert.IsTrue(window.Viewer.IsHalconInitialized);
                var generic = new ResourceDictionary
                {
                    Source = new Uri("/Veyora.Wpf.Common;component/Themes/Generic.xaml", UriKind.Relative)
                };
                Assert.IsInstanceOfType(generic[typeof(VisionCanvasControl)], typeof(Style));
                    verify(window);
                }
                finally
                {
                    window.Close();
                }
            }, 180000);
        }

        private static void Pump(Window window)
        {
            window.UpdateLayout();
            WpfStaTestHelper.PumpEventsOnce(window.Dispatcher);
        }

        // 设置 VEYORA_SHOWCASE=1 并仅运行此测试，可人工操作至关闭窗口。
        [TestMethod]
        public void ShowcaseAndDataLinkDialog()
        {
            if (Environment.GetEnvironmentVariable("VEYORA_SHOWCASE") == "1")
            {
                WpfStaTestHelper.RunOnSta(() =>
                {
                    var demo = new Phase2ShowcaseWindow();
                    demo.LoadSample();
                    demo.ShowDialog();
                }, System.Threading.Timeout.Infinite);
                return;
            }

            RunWindow(window =>
            {
                window.LoadSample();
                Assert.AreEqual(27, window.Map.ItemsSource.Count());
                window.SetParts(true);
                Pump(window);
                Assert.AreEqual(54, window.Map.LastLayout.Nodes.Count);
                var dialog = window.CreatePicker();
                dialog.ContentRendered += (s, e) => dialog.Cancel();
                Assert.AreEqual(false, dialog.ShowDialog());
                Assert.IsNull(dialog.ResultExpression);
            });
        }

        [TestMethod]
        public void ScaledShowcaseAndRoiHits()
        {
            RunWindow(window =>
            {
                window.LoadSample();
                var viewer = window.Viewer;
                var table = new StringBuilder("# 画布命中误差\n\nWPF LayoutTransform，640 × 480 样图。按视口独立计算适配坐标，取整到物理像素后反算并命中 ROI。\n\n");
                table.AppendLine("|缩放|ROI|行|列|X DIP|Y DIP|正向误差 px|反向误差 px|命中|");
                table.AppendLine("|---|---|---:|---:|---:|---:|---:|---:|---|");
                double max = 0;
                foreach (int percent in new[] { 100, 125, 150 })
                {
                    double scale = percent / 100.0;
                    window.Width = 1240 * scale;
                    window.Height = 800 * scale;
                    window.Scene.LayoutTransform = new ScaleTransform(scale, scale);
                    Pump(window);
                    viewer.FitToWindow();
                    var size = viewer.DrawingSurface.RenderSize;
                    double fit = Math.Min(size.Width / 640, size.Height / 480);
                    var transform = new CanvasViewportTransform(
                        CanvasViewportTransform.ComputeFitImagePart(640, 480, size), size);
                    var physical = viewer.DrawingSurface.TransformToAncestor(window);
                    foreach (var shape in viewer.GetRois())
                    {
                        var target = RoiOverlayController.GetHandles(shape)[0];
                        double r = target.RowPx;
                        double c = target.ColumnPx;
                        Assert.IsTrue(viewer.TryImageToDip(r, c, out Point dip));
                        var expected = new Point(size.Width / 2 + (c - 320) * fit, size.Height / 2 + (r - 240) * fit);
                        var pixel = physical.Transform(expected);
                        double forward = (physical.Transform(dip) - pixel).Length;
                        var hit = physical.Inverse.Transform(new Point(Math.Round(pixel.X), Math.Round(pixel.Y)));
                        Assert.IsTrue(viewer.TryDipToImage(hit, out double row, out double col));
                        double reverse = new Vector(row - r, col - c).Length;
                        Assert.IsTrue(viewer.RoiController.TryBeginInteractiveDrag(hit, transform));
                        string selected = viewer.RoiController.SelectedRoiId;
                        viewer.RoiController.EndInteractiveDrag();
                        Assert.AreEqual(shape.Id, selected);
                        max = Math.Max(max, Math.Max(forward, reverse));
                        table.AppendLine(FormattableString.Invariant($"|{percent}%|{shape.Id}|{r}|{c}|{dip.X:F3}|{dip.Y:F3}|{forward:F6}|{reverse:F6}|{selected}|"));
                    }

                    foreach (var mode in new[] { VeyoraThemeMode.Light, VeyoraThemeMode.Dark })
                    {
                        bool dark = mode == VeyoraThemeMode.Dark;
                        window.SetParts(dark);
                        window.Themes.ApplyTheme(mode);
                        viewer.InteractionMode = dark ? CanvasInteractionMode.BrushMask : CanvasInteractionMode.EditRoi;
                        if (dark)
                        {
                            Assert.IsTrue(viewer.BrushController.BeginStroke(235, 255, 12, BrushMaskAction.Add));
                            Assert.IsTrue(viewer.BrushController.ContinueStroke(240, 365));
                            Assert.IsTrue(viewer.BrushController.EndStroke());
                            Assert.IsTrue(viewer.HasBrushMask);
                        }
                        Pump(window);
                        string suffix = percent == 100 ? "" : "-" + percent;
                        Capture(window, "showcase-" + mode.ToString().ToLowerInvariant() + suffix + ".png");
                        viewer.ClearBrushMask();
                    }
                }
                table.AppendLine($"\n最大误差 {max:F6} px");
                File.WriteAllText(Path.Combine(Evidence, "dpi-accuracy.md"), table.ToString());
                Assert.IsTrue(max <= 1, max.ToString());
            });
        }

        private static void Capture(Window window, string file)
        {
            var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(Path.Combine(Evidence, file))) encoder.Save(stream);
        }

        [TestMethod]
        public void RotatedReducedDomainSamples()
        {
            RunWindow(window =>
            {
                var viewer = window.Viewer;
                viewer.ShowCrosshair = false;
                var log = new StringBuilder("sample,angle_rad,mean,standard_deviation,source_mean\n");
                int passed = 0;
                foreach (string group in new[] { "before", "after" })
                {
                    for (int i = 1; i <= 17; i++)
                    {
                        string name = group + "/" + i.ToString("00") + ".png";
                        double angle = (group == "before" ? 1 : -1) * (0.08 + i * 0.005);
                        var input = new HalconImageService().ReadImageFromFile(Path.Combine(Phase2ShowcaseWindow.Samples, name));
                        Assert.IsTrue(input.IsSuccess, input.Message);
                        using (var source = input.Value)
                        {
                            var request = new PositionCorrectionRequest(new ImagePosePx(240, 320, 0),
                                new ImagePosePx(252, 312, angle), correctImage: true);
                            var corrected = new PositionCorrectionService().Correct(source.Value, request);
                            Assert.IsTrue(corrected.IsSuccess, corrected.Message);
                            using (var image = corrected.Value.CorrectedImage)
                            {
                                var copy = VisionFrameSnapshot.CreateOwnedCopy(image.Value, name, normalizeDisplayDomain: false);
                                Assert.IsTrue(copy.IsSuccess, copy.Message);
                                viewer.SetFrame(copy.Value);
                                Assert.IsTrue(copy.Value.HasReducedDomain);
                                Assert.IsTrue(WpfStaTestHelper.WaitUntil(window.Dispatcher, () => viewer.FrameSnapshot == copy.Value));
                                Assert.IsTrue(viewer.LastBatchExpandedDomain);
                            }
                        }

                        var result = viewer.DumpRenderedViewImage();
                        Assert.IsTrue(result.IsSuccess, result.Message);
                        using (var dump = result.Value)
                        using (var channel = dump.Value.AccessChannel(1))
                        using (var center = new HalconDotNet.HRegion())
                        {
                            channel.GetImageSize(out int width, out int height);
                            center.GenRectangle1(height / 4.0, width / 4.0, 3 * height / 4.0, 3 * width / 4.0);
                            double mean = channel.Intensity(center, out double deviation);
                            Assert.IsTrue(viewer.TryDipToImage(new Point(width / 4.0, height / 4.0), out double top, out double left));
                            Assert.IsTrue(viewer.TryDipToImage(new Point(3 * width / 4.0, 3 * height / 4.0), out double bottom, out double right));
                            using (var reference = new HalconDotNet.HRegion())
                            {
                                reference.GenRectangle1(top, left, bottom, right);
                                double expected = viewer.FrameSnapshot.Image.Intensity(reference, out double sourceDeviation);
                                log.AppendLine(FormattableString.Invariant($"{name},{angle:F3},{mean:F3},{deviation:F3},{expected:F3}"));
                                // 低对比度样图同样应忠实还原，独立比较校正图对应区域。
                                if (mean > 5 && Math.Abs(mean - expected) < 5 && Math.Abs(deviation - sourceDeviation) < 5) passed++;
                            }
                        }
                    }
                }
                File.WriteAllText(Path.Combine(Evidence, "rotated.csv"), log.ToString());
                Assert.AreEqual(34, passed);
            });
        }
    }
}
