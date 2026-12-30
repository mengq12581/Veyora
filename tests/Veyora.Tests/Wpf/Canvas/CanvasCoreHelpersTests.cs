using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

using HalconDotNet;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Halcon;
using Veyora.Wpf.Common.Canvas;

namespace Veyora.Tests.Wpf.Canvas
{
    /// <summary>
    /// 视觉画布纯引擎辅助类单元测试：颜色规范化、高 DPI 视口变换、位图直读转换、70ms 节流与互斥交互状态机。
    /// </summary>
    [TestClass]
    public sealed class CanvasCoreHelpersTests
    {
        [TestMethod]
        public void HalconColorNormalizer_StripsAlphaFromArgb_AndPreservesRgb()
        {
            Assert.AreEqual("#00FF7F", HalconColorNormalizer.Normalize("#8000ff7f"));
            Assert.AreEqual("#FF4500", HalconColorNormalizer.Normalize("#FF4500"));
            Assert.AreEqual("#22C55E", HalconColorNormalizer.Normalize(" #ff22c55e "));

            string parsed;
            Assert.IsTrue(HalconColorNormalizer.TryNormalize("#3312AB34", out parsed));
            Assert.AreEqual("#12AB34", parsed);

            Color wpfColor = HalconColorNormalizer.ParseWpfColorOrDefault("#8012AB34");
            Assert.AreEqual(0x80, wpfColor.A);
            Assert.AreEqual(0x12, wpfColor.R);
            Assert.AreEqual(0xAB, wpfColor.G);
            Assert.AreEqual(0x34, wpfColor.B);
        }

        [TestMethod]
        public void HalconColorNormalizer_RejectsInvalidHexStrings()
        {
            string[] invalidInputs = { null, "", "   ", "00FF7F", "#FFF", "#12345", "#12345G", "#FF12345Z", "#123456789" };
            foreach (string input in invalidInputs)
            {
                string parsed;
                Assert.IsFalse(HalconColorNormalizer.TryNormalize(input, out parsed), "应拒绝非法颜色：" + input);
                Assert.ThrowsException<ArgumentException>(() => HalconColorNormalizer.Normalize(input));
                Assert.AreEqual(HalconColorNormalizer.DefaultFallbackHex, HalconColorNormalizer.NormalizeOrDefault(input));
            }
        }

        [TestMethod]
        public void HalconColorNormalizer_BuildHalconFont_ClampsRange()
        {
            Assert.AreEqual("-Arial-14-*-0-*-*-0-", HalconColorNormalizer.BuildHalconFont(14.2));
            Assert.AreEqual("-Arial-6-*-0-*-*-0-", HalconColorNormalizer.BuildHalconFont(1.0));
            Assert.AreEqual("-Arial-96-*-0-*-*-0-", HalconColorNormalizer.BuildHalconFont(300.0));
            Assert.AreEqual("-Arial-12-*-0-*-*-0-", HalconColorNormalizer.BuildHalconFont(double.NaN));
        }

        [TestMethod]
        public void CanvasViewportTransform_RoundTripsImageAndDip_WithinSubPixelTolerance()
        {
            Rect imagePart = new Rect(-80.0, 0.0, 800.0, 600.0);
            Size viewportDip = new Size(640.0, 480.0);
            CanvasViewportTransform transform = new CanvasViewportTransform(imagePart, viewportDip);

            Assert.IsTrue(transform.IsValid);

            double[] testRows = { 0.0, 123.45, 300.0, 599.0 };
            double[] testCols = { 0.0, 210.75, 320.0, 639.0 };
            for (int i = 0; i < testRows.Length; i++)
            {
                Point dip;
                Assert.IsTrue(transform.TryImageToDip(testRows[i], testCols[i], out dip));

                double backRow;
                double backCol;
                Assert.IsTrue(transform.TryDipToImage(dip, out backRow, out backCol));

                Assert.AreEqual(testRows[i], backRow, 1e-6);
                Assert.AreEqual(testCols[i], backCol, 1e-6);
            }
        }

        [TestMethod]
        public void CanvasViewportTransform_ZoomAtAnchorAndPan_KeepAnchorPixelStationary()
        {
            Size viewport = new Size(400.0, 300.0);
            CanvasViewportTransform fit = new CanvasViewportTransform(
                CanvasViewportTransform.ComputeFitImagePart(800, 600, viewport),
                viewport);

            Point anchorDip = new Point(150.0, 110.0);
            double beforeRow;
            double beforeCol;
            Assert.IsTrue(fit.TryDipToImage(anchorDip, out beforeRow, out beforeCol));

            CanvasViewportTransform zoomed = fit.ZoomAtDipPoint(anchorDip, 2.0);
            Assert.AreEqual(100.0, zoomed.ComputeZoomPercent(), 1e-4);

            double afterRow;
            double afterCol;
            Assert.IsTrue(zoomed.TryDipToImage(anchorDip, out afterRow, out afterCol));
            Assert.AreEqual(beforeRow, afterRow, 1e-6);
            Assert.AreEqual(beforeCol, afterCol, 1e-6);

            // 平移 20 DIP 向右、10 DIP 向下：同一屏幕位置对应的图像坐标应左移 20px、上移 10px（1:1 比例下）
            CanvasViewportTransform panned = zoomed.PanByDipDelta(20.0, 10.0);
            double pannedRow;
            double pannedCol;
            Assert.IsTrue(panned.TryDipToImage(anchorDip, out pannedRow, out pannedCol));
            Assert.AreEqual(afterRow - 10.0, pannedRow, 1e-6);
            Assert.AreEqual(afterCol - 20.0, pannedCol, 1e-6);
        }

        [TestMethod]
        public void CanvasViewportTransform_Compute1To1AndFit_ProduceExpectedZoomPercent()
        {
            Size viewport = new Size(400.0, 300.0);

            Rect part1To1 = CanvasViewportTransform.Compute1To1ImagePart(800, 600, viewport);
            CanvasViewportTransform t1To1 = new CanvasViewportTransform(part1To1, viewport);
            Assert.AreEqual(100.0, t1To1.ComputeZoomPercent(), 1e-6);

            Rect partFit = CanvasViewportTransform.ComputeFitImagePart(800, 600, viewport);
            CanvasViewportTransform tFit = new CanvasViewportTransform(partFit, viewport);
            Assert.AreEqual(50.0, tFit.ComputeZoomPercent(), 1e-6);
        }

        [TestMethod]
        public void CanvasViewportTransform_InvalidOrEmpty_ReturnsFalseWithoutThrowing()
        {
            CanvasViewportTransform empty = CanvasViewportTransform.Empty;
            Assert.IsFalse(empty.IsValid);

            Point dip;
            Assert.IsFalse(empty.TryImageToDip(10.0, 20.0, out dip));

            double row;
            double col;
            Assert.IsFalse(empty.TryDipToImage(new Point(10.0, 20.0), out row, out col));

            CanvasViewportTransform valid = new CanvasViewportTransform(new Rect(0, 0, 100, 100), new Size(200, 200));
            Assert.IsFalse(valid.TryImageToDip(double.NaN, 10.0, out dip));
            Assert.IsFalse(valid.TryDipToImage(new Point(double.PositiveInfinity, 10.0), out row, out col));
        }

        [TestMethod]
        public void HalconImageBitmapConverter_ConvertsMono8AndRgbPlanarImages_PreservingExactPixels()
        {
            // 1. 单通道 Mono8 转换
            using (VisionFrameSnapshot mono = WpfStaTestHelper.CreateConstantSnapshot(64, 48, 173, "Mono8"))
            {
                bool expanded;
                WriteableBitmap bmp = HalconImageBitmapConverter.ConvertSnapshotToBitmap(mono, out expanded);
                Assert.IsFalse(expanded);
                Assert.IsTrue(bmp.IsFrozen);
                Assert.AreEqual(64, bmp.PixelWidth);
                Assert.AreEqual(48, bmp.PixelHeight);
                Assert.AreEqual(PixelFormats.Gray8, bmp.Format);

                byte[] sample = new byte[1];
                bmp.CopyPixels(new Int32Rect(10, 10, 1, 1), sample, 1, 0);
                Assert.AreEqual(173, sample[0]);
            }

            // 2. 三通道 RGB 转换（GetImagePointer3 -> Bgra32）
            const int w = 32;
            const int h = 24;
            byte[] r = new byte[w * h];
            byte[] g = new byte[w * h];
            byte[] b = new byte[w * h];
            for (int i = 0; i < w * h; i++)
            {
                r[i] = 210;
                g[i] = 120;
                b[i] = 45;
            }

            GCHandle hr = GCHandle.Alloc(r, GCHandleType.Pinned);
            GCHandle hg = GCHandle.Alloc(g, GCHandleType.Pinned);
            GCHandle hb = GCHandle.Alloc(b, GCHandleType.Pinned);
            try
            {
                using (HImage rgbImg = new HImage())
                {
                    rgbImg.GenImage3("byte", w, h, hr.AddrOfPinnedObject(), hg.AddrOfPinnedObject(), hb.AddrOfPinnedObject());
                    using (VisionFrameSnapshot rgbSnap = VisionFrameSnapshot.CreateOwnedCopy(rgbImg, "RgbCam").Value)
                    {
                        bool expanded;
                        WriteableBitmap bmp = HalconImageBitmapConverter.ConvertSnapshotToBitmap(rgbSnap, out expanded);
                        Assert.IsFalse(expanded);
                        Assert.AreEqual(PixelFormats.Bgra32, bmp.Format);

                        byte[] pixel = new byte[4];
                        bmp.CopyPixels(new Int32Rect(5, 5, 1, 1), pixel, 4, 0);
                        Assert.AreEqual(45, pixel[0]);  // B
                        Assert.AreEqual(120, pixel[1]); // G
                        Assert.AreEqual(210, pixel[2]); // R
                        Assert.AreEqual(255, pixel[3]); // A
                    }
                }
            }
            finally
            {
                hr.Free();
                hg.Free();
                hb.Free();
            }
        }

        [TestMethod]
        public void FrameThrottleGate_ImmediateFirstFrame_ThenCoalescesAndDisposesOverwrittenFrames()
        {
            long clockMs = 1000L;
            using (FrameThrottleGate gate = new FrameThrottleGate(70, () => clockMs))
            using (VisionFrameSnapshot frame1 = WpfStaTestHelper.CreateConstantSnapshot(64, 64, 50, "F1"))
            {
                VisionFrameSnapshot frame2 = WpfStaTestHelper.CreateConstantSnapshot(64, 64, 100, "F2");
                VisionFrameSnapshot frame3 = WpfStaTestHelper.CreateConstantSnapshot(64, 64, 150, "F3");

                long delayMs;
                Assert.AreEqual(FrameSubmitDecision.RenderImmediately, gate.Submit(frame1, false, out delayMs));
                Assert.AreEqual(1L, gate.ImmediateRenderCount);

                // 20ms 后推送第 2 帧：落入 70ms 节流窗口内，应延后
                clockMs += 20L;
                Assert.AreEqual(FrameSubmitDecision.Deferred, gate.Submit(frame2, true, out delayMs));
                Assert.AreEqual(50L, delayMs);
                Assert.IsTrue(gate.HasPendingFrame);

                // 再过 15ms 推送第 3 帧：覆盖第 2 帧，并立即释放 frame2（防泄漏）
                clockMs += 15L;
                Assert.AreEqual(FrameSubmitDecision.Deferred, gate.Submit(frame3, true, out delayMs));
                Assert.AreEqual(35L, delayMs);
                Assert.AreEqual(1L, gate.DroppedFrameCount);
                Assert.ThrowsException<ObjectDisposedException>(() => { var _ = frame2.Image; });

                // 到期后取出最新待命帧，应为 frame3 且仍存活
                clockMs += 40L;
                VisionFrameSnapshot pending;
                bool owns;
                Assert.IsTrue(gate.TryTakePending(out pending, out owns));
                Assert.AreSame(frame3, pending);
                Assert.IsTrue(owns);
                Assert.AreEqual(1L, gate.DeferredFlushCount);
                Assert.IsNotNull(pending.Image);
                pending.Dispose();
            }
        }

        [TestMethod]
        public void FrameThrottleGate_NullClear_FlushesImmediatelyAndDisposesPending()
        {
            long clockMs = 0L;
            using (FrameThrottleGate gate = new FrameThrottleGate(70, () => clockMs))
            using (VisionFrameSnapshot frame1 = WpfStaTestHelper.CreateConstantSnapshot(32, 32, 80, "F1"))
            {
                VisionFrameSnapshot pendingFrame = WpfStaTestHelper.CreateConstantSnapshot(32, 32, 120, "F2");
                long delayMs;
                Assert.AreEqual(FrameSubmitDecision.RenderImmediately, gate.Submit(frame1, false, out delayMs));
                clockMs += 10L;
                Assert.AreEqual(FrameSubmitDecision.Deferred, gate.Submit(pendingFrame, true, out delayMs));

                // 置空画面必须立即执行，并释放待命帧
                Assert.AreEqual(FrameSubmitDecision.RenderImmediately, gate.Submit(null, false, out delayMs));
                Assert.IsFalse(gate.HasPendingFrame);
                Assert.ThrowsException<ObjectDisposedException>(() => { var _ = pendingFrame.Image; });
            }
        }

        [TestMethod]
        public void FrameThrottleGate_Dispose_RejectsSubsequentFramesAndDisposesOwnedInput()
        {
            FrameThrottleGate gate = new FrameThrottleGate(70);
            gate.Dispose();
            gate.Dispose();

            VisionFrameSnapshot owned = WpfStaTestHelper.CreateConstantSnapshot(32, 32, 90, "AfterDispose");
            long delayMs;
            Assert.AreEqual(FrameSubmitDecision.RejectedDisposed, gate.Submit(owned, true, out delayMs));
            Assert.ThrowsException<ObjectDisposedException>(() => { var _ = owned.Image; });
        }

        [TestMethod]
        public void CanvasInteractionController_AppliesAllThreeModesMutuallyExclusively()
        {
            CanvasInteractionController controller = new CanvasInteractionController();

            CanvasInteractionProfile pan = controller.GetProfile(CanvasInteractionMode.PanZoom);
            Assert.IsTrue(pan.AllowLeftDragPan);
            Assert.IsTrue(pan.AllowWheelZoom);
            Assert.IsTrue(pan.AllowDoubleClickFit);
            Assert.IsFalse(pan.AllowRoiDirectDrag);
            Assert.IsFalse(pan.AllowBrushPaint);

            CanvasInteractionProfile edit = controller.GetProfile(CanvasInteractionMode.EditRoi);
            Assert.IsFalse(edit.AllowLeftDragPan);
            Assert.IsTrue(edit.AllowWheelZoom);
            Assert.IsFalse(edit.AllowDoubleClickFit);
            Assert.IsTrue(edit.AllowRoiDirectDrag);
            Assert.IsFalse(edit.AllowBrushPaint);

            CanvasInteractionProfile brush = controller.GetProfile(CanvasInteractionMode.BrushMask);
            Assert.IsFalse(brush.AllowLeftDragPan);
            Assert.IsTrue(brush.AllowWheelZoom);
            Assert.IsFalse(brush.AllowDoubleClickFit);
            Assert.IsFalse(brush.AllowRoiDirectDrag);
            Assert.IsTrue(brush.AllowBrushPaint);
        }

        [TestMethod]
        public void CanvasInteractionController_EditRoiTemporaryPanOverride_RestoresCorrectly()
        {
            CanvasInteractionController controller = new CanvasInteractionController();

            CanvasInteractionProfile tempPan = controller.GetProfile(CanvasInteractionMode.EditRoi, isTemporaryPanOverride: true);
            Assert.IsTrue(tempPan.AllowLeftDragPan);
            Assert.IsFalse(tempPan.AllowRoiDirectDrag);

            CanvasInteractionProfile normalEdit = controller.GetProfile(CanvasInteractionMode.EditRoi, isTemporaryPanOverride: false);
            Assert.IsFalse(normalEdit.AllowLeftDragPan);
            Assert.IsTrue(normalEdit.AllowRoiDirectDrag);
        }
    }
}
