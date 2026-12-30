using System;
using System.Collections.Generic;
using System.Windows;

using HalconDotNet;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core;
using Veyora.Core.Roi;
using Veyora.Halcon;
using Veyora.Wpf.Common.Canvas;

namespace Veyora.Tests.Wpf.Canvas
{
    /// <summary>
    /// 6 种 <see cref="RoiShape"/> 纯 WPF 交互编辑、角度对称、圆环联动与非阻塞掩膜笔刷引擎测试。
    /// </summary>
    [TestClass]
    public sealed class RoiAndBrushEngineTests
    {
        [TestMethod]
        public void RoiOverlayController_SupportsInteractiveEditsForAllSixShapes_AndRectangle2NegativePhiSymmetry()
        {
            // 验证 Rectangle2 与 HALCON RoiCreation.cs:54 的 -PhiRad 符号往返对称
            double shapePhi = 0.42;
            double halconPhi = RoiOverlayController.ToHalconRectangle2PhiRad(shapePhi);
            Assert.AreEqual(-0.42, halconPhi, 1e-9);
            Assert.AreEqual(shapePhi, RoiOverlayController.FromHalconRectangle2PhiRad(halconPhi), 1e-9);

            using (RoiOverlayController controller = new RoiOverlayController())
            {
                controller.MarkSurfaceReady();
                Assert.IsTrue(controller.SetRois(new RoiShape[]
                {
                    new CircleRoiShape("c1", 100.0, 120.0, 30.0),
                    new AnnulusRoiShape("a1", 150.0, 180.0, 15.0, 45.0),
                    new Rectangle1RoiShape("r1", 20.0, 30.0, 80.0, 120.0),
                    new Rectangle2RoiShape("r2", 200.0, 240.0, 0.35, 60.0, 25.0),
                    new LineRoiShape("l1", 10.0, 20.0, 90.0, 140.0),
                    new PointRoiShape("p1", 70.0, 85.0)
                }).IsSuccess);

                RoiShape updated;
                Assert.IsTrue(controller.TryApplyInteractiveEdit("c1", RoiHandleRole.CircleRadius, 100, 150, 100, 170, out updated));
                Assert.AreEqual(50.0, ((CircleRoiShape)updated).RadiusPx, 1e-6);

                Assert.IsTrue(controller.TryApplyInteractiveEdit("r2", RoiHandleRole.Rect2Rotate, 200, 300, 240, 240, out updated));
                Assert.AreEqual(Math.PI * 0.5, ((Rectangle2RoiShape)updated).PhiRad, 1e-6);

                Assert.IsTrue(controller.TryApplyInteractiveEdit("r2", RoiHandleRole.Rect2Length1, 200, 240, 280, 240, out updated));
                Assert.AreEqual(80.0, ((Rectangle2RoiShape)updated).HalfLength1Px, 1e-6);

                Assert.IsTrue(controller.TryApplyInteractiveEdit("l1", RoiHandleRole.LineEnd, 90, 140, 110, 160, out updated));
                Assert.AreEqual(110.0, ((LineRoiShape)updated).EndRowPx, 1e-6);
                Assert.AreEqual(160.0, ((LineRoiShape)updated).EndColumnPx, 1e-6);

                Assert.IsTrue(controller.TryApplyInteractiveEdit("p1", RoiHandleRole.PointAnchor, 70, 85, 76, 92, out updated));
                Assert.AreEqual(76.0, ((PointRoiShape)updated).RowPx, 1e-6);
                Assert.AreEqual(92.0, ((PointRoiShape)updated).ColumnPx, 1e-6);
            }
        }

        [TestMethod]
        public void RoiOverlayController_Rectangle1SwappedCorners_NormalizesToValidBounds()
        {
            // 1. 反向拖过对角线（row1 > row2 且 column1 > column2）自动规范化
            Rectangle1RoiShape normalized = RoiOverlayController.NormalizeRectangle1("rect1-swap", 110.0, 150.0, 40.0, 50.0);
            Assert.AreEqual(40.0, normalized.Row1Px, 1e-6);
            Assert.AreEqual(50.0, normalized.Column1Px, 1e-6);
            Assert.AreEqual(110.0, normalized.Row2Px, 1e-6);
            Assert.AreEqual(150.0, normalized.Column2Px, 1e-6);

            // 2. 零面积退化矩形自动扩展最小有效尺寸
            Rectangle1RoiShape collapsed = RoiOverlayController.NormalizeRectangle1("rect1-zero", 60.0, 70.0, 60.0, 70.0);
            Assert.IsTrue(collapsed.Row2Px > collapsed.Row1Px);
            Assert.IsTrue(collapsed.Column2Px > collapsed.Column1Px);

            // 3. 通过控制点把左上角拖过右下角仍生成合法 Rectangle1RoiShape
            using (RoiOverlayController controller = new RoiOverlayController())
            {
                controller.MarkSurfaceReady();
                controller.AddRoi(new Rectangle1RoiShape("rect1-drag", 20, 30, 80, 120));
                RoiShape swapped;
                Assert.IsTrue(controller.TryApplyInteractiveEdit("rect1-drag", RoiHandleRole.Rect1TopLeft, 20, 30, 140, 190, out swapped));
                Rectangle1RoiShape rect = (Rectangle1RoiShape)swapped;
                Assert.AreEqual(80.0, rect.Row1Px, 1e-6);
                Assert.AreEqual(120.0, rect.Column1Px, 1e-6);
                Assert.AreEqual(140.0, rect.Row2Px, 1e-6);
                Assert.AreEqual(190.0, rect.Column2Px, 1e-6);
            }
        }

        [TestMethod]
        public void RoiOverlayController_LineCoincidentEndpoints_NudgesToPreventDegenerateLine()
        {
            LineRoiShape safeLine = RoiOverlayController.NormalizeLine("line-deg", 10.0, 20.0, 10.0, 20.0);
            Assert.AreEqual(10.0, safeLine.StartRowPx, 1e-6);
            Assert.AreEqual(20.0, safeLine.StartColumnPx, 1e-6);
            Assert.IsTrue(safeLine.EndColumnPx > safeLine.StartColumnPx);

            using (RoiOverlayController controller = new RoiOverlayController())
            {
                controller.MarkSurfaceReady();
                controller.AddRoi(new LineRoiShape("line-drag", 10, 20, 60, 80));
                RoiShape updated;
                Assert.IsTrue(controller.TryApplyInteractiveEdit("line-drag", RoiHandleRole.LineEnd, 60, 80, 10, 20, out updated));
                LineRoiShape line = (LineRoiShape)updated;
                Assert.IsTrue(line.EndColumnPx > line.StartColumnPx);
            }
        }

        [TestMethod]
        public void RoiOverlayController_AnnulusConcentricLinkage_SyncsCenterAndClampsRadii()
        {
            using (RoiOverlayController controller = new RoiOverlayController())
            {
                controller.MarkSurfaceReady();
                controller.AddRoi(new AnnulusRoiShape("ann-1", 100.0, 120.0, 20.0, 50.0));

                // 场景 1：整体平移圆心，内外圆共享同一新圆心且半径不变
                RoiShape moved;
                Assert.IsTrue(controller.TryApplyInteractiveEdit("ann-1", RoiHandleRole.MoveBody, 100.0, 120.0, 130.0, 145.0, out moved));
                AnnulusRoiShape a1 = (AnnulusRoiShape)moved;
                Assert.AreEqual(130.0, a1.CenterRowPx, 1e-6);
                Assert.AreEqual(145.0, a1.CenterColumnPx, 1e-6);
                Assert.AreEqual(20.0, a1.InnerRadiusPx, 1e-6);
                Assert.AreEqual(50.0, a1.OuterRadiusPx, 1e-6);

                // 场景 2：拖大内圆超过外圆，自动外推外圆半径维持 outer > inner
                RoiShape expandedInner;
                Assert.IsTrue(controller.TryApplyInteractiveEdit("ann-1", RoiHandleRole.AnnulusInnerRadius, 130.0, 125.0, 130.0, 205.0, out expandedInner));
                AnnulusRoiShape a2 = (AnnulusRoiShape)expandedInner;
                Assert.AreEqual(60.0, a2.InnerRadiusPx, 1e-6);
                Assert.IsTrue(a2.OuterRadiusPx >= a2.InnerRadiusPx + RoiOverlayController.MinAnnulusGapPx);

                // 场景 3：缩小外圆小于内圆，自动收缩内圆维持 outer > inner >= 0
                RoiShape shrunkOuter;
                Assert.IsTrue(controller.TryApplyInteractiveEdit("ann-1", RoiHandleRole.AnnulusOuterRadius, 130.0, 206.0, 130.0, 157.0, out shrunkOuter));
                AnnulusRoiShape a3 = (AnnulusRoiShape)shrunkOuter;
                Assert.AreEqual(12.0, a3.OuterRadiusPx, 1e-6);
                Assert.IsTrue(a3.InnerRadiusPx < a3.OuterRadiusPx);
                Assert.IsTrue(a3.InnerRadiusPx >= 0.0);
            }
        }

        [TestMethod]
        public void RoiOverlayController_HitTestAndInteractiveDrag_SelectsAndUpdatesRoi()
        {
            using (RoiOverlayController controller = new RoiOverlayController())
            {
                controller.MarkSurfaceReady();
                controller.AddRoi(new CircleRoiShape("hit-c1", 100.0, 100.0, 30.0));

                string selectedId = null;
                RoiShape lastChanged = null;
                controller.RoiSelected += (s, e) => selectedId = e.RoiId;
                controller.RoiChanged += (s, e) => lastChanged = e.Shape;

                CanvasViewportTransform transform = new CanvasViewportTransform(new Rect(0, 0, 200, 200), new Size(200, 200));
                Point radiusHandleDip;
                Assert.IsTrue(transform.TryImageToDip(100.0, 130.0, out radiusHandleDip));

                Assert.IsTrue(controller.TryBeginInteractiveDrag(radiusHandleDip, transform));
                Assert.AreEqual("hit-c1", selectedId);
                Assert.IsTrue(controller.IsDragging);

                Assert.IsTrue(controller.UpdateInteractiveDrag(100.0, 148.0));
                controller.EndInteractiveDrag();

                Assert.IsFalse(controller.IsDragging);
                Assert.IsNotNull(lastChanged);
                Assert.AreEqual(48.0, ((CircleRoiShape)lastChanged).RadiusPx, 1e-6);
            }
        }

        [TestMethod]
        public void RoiOverlayController_PendingRois_MaterializeUponCanvasLoaded()
        {
            WpfStaTestHelper.RunOnSta(() =>
            {
                VisionCanvasControl canvas = new VisionCanvasControl();
                Window host = WpfStaTestHelper.CreateTestHostWindow(canvas);
                try
                {
                    // 在窗口未显示/初始化前先加入 2 个 ROI（含 Annulus）
                    Assert.IsTrue(canvas.AddRoi(new CircleRoiShape("c1", 80, 90, 25)).IsSuccess);
                    Assert.IsTrue(canvas.AddRoi(new AnnulusRoiShape("a1", 120, 140, 15, 35)).IsSuccess);
                    Assert.AreEqual(2, canvas.RoiController.PendingRoiCount);
                    Assert.AreEqual(0, canvas.RoiController.ActiveRoiCount);

                    host.Show();
                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.IsHalconInitialized, 5000));

                    Assert.AreEqual(0, canvas.RoiController.PendingRoiCount);
                    Assert.AreEqual(2, canvas.RoiController.ActiveRoiCount);

                    IReadOnlyList<RoiShape> rois = canvas.GetRois();
                    Assert.AreEqual(2, rois.Count);
                }
                finally
                {
                    host.Close();
                }
            });
        }

        [TestMethod]
        public void RoiOverlayController_RepeatedAddEditRemove50Cycles_ZeroCrashAndCleanState()
        {
            WpfStaTestHelper.RunOnSta(() =>
            {
                VisionCanvasControl canvas = new VisionCanvasControl();
                Window host = WpfStaTestHelper.CreateTestHostWindow(canvas);
                try
                {
                    host.Show();
                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.IsHalconInitialized, 5000));

                    int changeEvents = 0;
                    canvas.RoiChanged += (s, e) => changeEvents++;

                    for (int cycle = 0; cycle < 50; cycle++)
                    {
                        string id = "cycle-rect2-" + cycle;
                        Assert.IsTrue(canvas.AddRoi(new Rectangle2RoiShape(id, 100 + cycle, 120, 0.25, 40, 20)).IsSuccess);

                        RoiShape updated;
                        Assert.IsTrue(canvas.RoiController.TryApplyInteractiveEdit(
                            id,
                            RoiHandleRole.MoveBody,
                            100 + cycle,
                            120,
                            105 + cycle,
                            126,
                            out updated));
                        Assert.AreEqual(105 + cycle, ((Rectangle2RoiShape)updated).CenterRowPx, 1e-6);

                        Assert.IsTrue(canvas.RemoveRoi(id));
                    }

                    Assert.AreEqual(50, changeEvents);
                    Assert.AreEqual(0, canvas.RoiController.ActiveRoiCount);
                    Assert.AreEqual(0, canvas.GetRois().Count);
                }
                finally
                {
                    host.Close();
                }
            });
        }

        [TestMethod]
        public void BrushMaskController_NonBlockingAddEraseClear_AndCapsuleInterpolation()
        {
            using (BrushMaskController controller = new BrushMaskController())
            {
                List<BrushMaskChangedEventArgs> events = new List<BrushMaskChangedEventArgs>();
                controller.MaskChanged += (s, e) => events.Add(e);

                // 涂抹一段 80px 线段（横跨 100..180 列，验证突破 HALCON 默认 128x128 裁剪且胶囊插值不断续）
                Assert.IsTrue(controller.BeginStroke(100.0, 100.0, 12.0, BrushMaskAction.Add));
                Assert.IsTrue(controller.ContinueStroke(100.0, 180.0));
                Assert.IsTrue(controller.EndStroke());

                Assert.IsTrue(controller.HasMask);
                long areaAfterAdd = controller.MaskAreaPx;
                Assert.IsTrue(areaAfterAdd > 1800L, "胶囊插值涂抹面积应覆盖完整 80px 线段区域，实际：" + areaAfterAdd);

                // 验证线段中点 (100, 140) 确实位于掩膜内部
                OperationResult<HalconObjectGuard<HRegion>> midCheck = controller.ExportMaskRegion();
                Assert.IsTrue(midCheck.IsSuccess);
                using (HalconObjectGuard<HRegion> guard = midCheck.Value)
                {
                    Assert.AreEqual(1, guard.Value.TestRegionPoint(100, 140));
                }

                // 擦除中段区域
                Assert.IsTrue(controller.BeginStroke(100.0, 140.0, 14.0, BrushMaskAction.Erase));
                Assert.IsTrue(controller.EndStroke());
                Assert.IsTrue(controller.MaskAreaPx < areaAfterAdd);

                // 清空掩膜
                controller.Clear();
                Assert.IsFalse(controller.HasMask);
                Assert.AreEqual(0L, controller.MaskAreaPx);
                Assert.AreEqual(3, events.Count);
            }
        }

        [TestMethod]
        public void BrushMaskController_ExportMaskRegion_ReturnsIndependentDeepCopyGuard()
        {
            using (BrushMaskController controller = new BrushMaskController())
            {
                controller.BeginStroke(50.0, 60.0, 15.0, BrushMaskAction.Add);
                controller.EndStroke();
                long expectedArea = controller.MaskAreaPx;

                OperationResult<HalconObjectGuard<HRegion>> export1 = controller.ExportMaskRegion();
                Assert.IsTrue(export1.IsSuccess);
                using (HalconObjectGuard<HRegion> guard1 = export1.Value)
                {
                    Assert.AreEqual(expectedArea, (long)Math.Round(guard1.Value.Area.D));
                }

                // 释放第一次导出的 Guard 后，控制器内部区域仍完好可再次导出
                Assert.IsTrue(controller.HasMask);
                OperationResult<HalconObjectGuard<HRegion>> export2 = controller.ExportMaskRegion();
                Assert.IsTrue(export2.IsSuccess);
                using (HalconObjectGuard<HRegion> guard2 = export2.Value)
                {
                    Assert.AreEqual(expectedArea, (long)Math.Round(guard2.Value.Area.D));
                }
            }
        }

        [TestMethod]
        public void BrushMaskController_ExportWhenEmpty_ReturnsExplicitValidationFailure()
        {
            using (BrushMaskController controller = new BrushMaskController())
            {
                OperationResult<HalconObjectGuard<HRegion>> emptyRes = controller.ExportMaskRegion();
                Assert.IsFalse(emptyRes.IsSuccess);
                Assert.AreEqual(OperationFailureKind.ValidationError, emptyRes.FailureKind);
                Assert.AreEqual("BRUSH_MASK_EMPTY", emptyRes.ErrorCode);
            }
        }
    }
}
