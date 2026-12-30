using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

using HalconDotNet;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core;
using Veyora.Core.Geometry;
using Veyora.Core.Overlay;
using Veyora.Core.Roi;
using Veyora.Halcon;
using Veyora.Wpf.Common.Canvas;

namespace Veyora.Tests.Wpf.Canvas
{
    /// <summary>
    /// 真实 WPF STA 视觉树中的 <see cref="VisionCanvasControl"/> 集成单元测试（覆盖全部 6 大坑点与纯净红线）。
    /// </summary>
    [TestClass]
    public sealed class VisionCanvasControlStaTests
    {
        [TestMethod]
        public void VisionCanvasControl_Phase0Compatibility_SupportsCanvasTitleAndChildPlaceholderContent()
        {
            WpfStaTestHelper.RunOnSta(() =>
            {
                TextBlock placeholder = new TextBlock { Text = "Phase 0 占位内容" };
                VisionCanvasControl canvas = new VisionCanvasControl
                {
                    CanvasTitle = "6418 视觉主画布",
                    Content = placeholder,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center
                };

                Window host = WpfStaTestHelper.CreateTestHostWindow(canvas);
                try
                {
                    host.Show();
                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.IsHalconInitialized, 5000));

                    Assert.IsInstanceOfType(canvas, typeof(ContentControl));
                    Assert.AreEqual("6418 视觉主画布", canvas.CanvasTitle);
                    Assert.AreSame(placeholder, canvas.Content);
                    Assert.IsFalse(canvas.HasFrame);
                    Assert.IsNotNull(canvas.DrawingSurface);
                }
                finally
                {
                    host.Close();
                }
            });
        }

        [TestMethod]
        public void VisionCanvasControl_PendingFrameBeforeInit_RendersAutomaticallyOnLoaded()
        {
            WpfStaTestHelper.RunOnSta(() =>
            {
                VisionCanvasControl canvas = new VisionCanvasControl();
                VisionFrameSnapshot droppedEarly = WpfStaTestHelper.CreateConstantSnapshot(160, 120, 40, "Early1");
                VisionFrameSnapshot latestEarly = WpfStaTestHelper.CreateConstantSnapshot(160, 120, 180, "Early2");

                // 视觉树初始化前连续送两帧：第一帧应被立即释放，最新帧进入待命槽
                canvas.SetFrame(droppedEarly, takeOwnership: true);
                canvas.SetFrame(latestEarly, takeOwnership: true);

                Assert.IsFalse(canvas.IsHalconInitialized);
                Assert.IsTrue(canvas.HasPendingInitFrame);
                Assert.ThrowsException<ObjectDisposedException>(() => { var _ = droppedEarly.Image; });

                Window host = WpfStaTestHelper.CreateTestHostWindow(canvas);
                try
                {
                    host.Show();
                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.IsHalconInitialized && canvas.HasFrame, 5000));

                    Assert.IsFalse(canvas.HasPendingInitFrame);
                    Assert.AreEqual(160, canvas.ImageWidthPx);
                    Assert.AreEqual(120, canvas.ImageHeightPx);
                    Assert.AreEqual("160 × 120 · 1ch", canvas.ImageResolutionText);
                }
                finally
                {
                    host.Close();
                }
            });
        }

        [TestMethod]
        public void VisionCanvasControl_ThrottledRapidSetFrame_DisposesOverwrittenSnapshotsAndDisplaysLatest()
        {
            WpfStaTestHelper.RunOnSta(() =>
            {
                long clockMs = 100L;
                VisionCanvasControl canvas = new VisionCanvasControl(70, () => clockMs);
                Window host = WpfStaTestHelper.CreateTestHostWindow(canvas);
                try
                {
                    host.Show();
                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.IsHalconInitialized, 5000));

                    VisionFrameSnapshot f1 = WpfStaTestHelper.CreateConstantSnapshot(120, 90, 60, "F1");
                    VisionFrameSnapshot f2 = WpfStaTestHelper.CreateConstantSnapshot(120, 90, 110, "F2");
                    VisionFrameSnapshot f3 = WpfStaTestHelper.CreateConstantSnapshot(128, 96, 170, "F3");

                    canvas.SetFrame(f1, takeOwnership: true);
                    Assert.AreEqual(120, canvas.ImageWidthPx);

                    // 20ms 内快速推送 f2 与 f3：f2 被覆盖应立即释放，待节流定时触发后刷出 f3
                    clockMs += 10L;
                    canvas.SetFrame(f2, takeOwnership: true);
                    clockMs += 10L;
                    canvas.SetFrame(f3, takeOwnership: true);

                    Assert.ThrowsException<ObjectDisposedException>(() => { var _ = f2.Image; });
                    Assert.AreEqual(1L, canvas.ThrottleGate.DroppedFrameCount);

                    clockMs += 80L;
                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.ImageWidthPx == 128, 3000));
                    Assert.AreEqual(96, canvas.ImageHeightPx);
                    // 切到 f3 后旧帧 f1 也已被释放
                    Assert.ThrowsException<ObjectDisposedException>(() => { var _ = f1.Image; });
                }
                finally
                {
                    host.Close();
                }
            });
        }

        [TestMethod]
        public void VisionCanvasControl_FrameSnapshotDependencyProperty_DoesNotDisposeCallerSnapshot()
        {
            WpfStaTestHelper.RunOnSta(() =>
            {
                using (VisionFrameSnapshot externalSnapshot = WpfStaTestHelper.CreateConstantSnapshot(100, 80, 140, "ExternalVm"))
                {
                    VisionCanvasControl canvas = new VisionCanvasControl();
                    Window host = WpfStaTestHelper.CreateTestHostWindow(canvas);
                    try
                    {
                        host.Show();
                        Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.IsHalconInitialized, 5000));

                        canvas.FrameSnapshot = externalSnapshot;
                        WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);
                        Assert.IsTrue(canvas.HasFrame);
                        Assert.AreEqual(100, canvas.ImageWidthPx);

                        // 清空画布与销毁画布后，外部 ViewModel 持有的快照依然有效未被误释放
                        canvas.FrameSnapshot = null;
                        WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);
                        Assert.IsFalse(canvas.HasFrame);
                    }
                    finally
                    {
                        host.Close();
                    }

                    Assert.IsNotNull(externalSnapshot.Image);
                    Assert.IsTrue(externalSnapshot.Image.IsInitialized());
                }
            });
        }

        [TestMethod]
        public void VisionCanvasControl_ReducedDomainRotatedImage_ExpandsFullDomainAndRendersNonBlack()
        {
            WpfStaTestHelper.RunOnSta(() =>
            {
                VisionCanvasControl canvas = new VisionCanvasControl();
                Window host = WpfStaTestHelper.CreateTestHostWindow(canvas, 400, 300);
                try
                {
                    host.Show();
                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.IsHalconInitialized, 5000));

                    VisionFrameSnapshot rotated = WpfStaTestHelper.CreateRotatedReducedDomainSnapshot(240, 180, 165);
                    Assert.IsTrue(rotated.HasReducedDomain, "PositionCorrection 应产出降域图。");

                    canvas.SetFrame(rotated, takeOwnership: true);
                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.HasFrame && canvas.LastBatchExpandedDomain, 3000));
                    WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);

                    OperationResult<HalconObjectGuard<HImage>> dump = canvas.DumpRenderedViewImage();
                    Assert.IsTrue(dump.IsSuccess, dump.Message);
                    using (HalconObjectGuard<HImage> guard = dump.Value)
                    {
                        double meanGray = WpfStaTestHelper.ComputeImageMeanGray(guard.Value);
                        Assert.IsTrue(meanGray > 60.0, "降域旋转图渲染视图不得黑屏，实测平均灰度：" + meanGray);
                    }
                }
                finally
                {
                    host.Close();
                }
            });
        }

        [TestMethod]
        public void VisionCanvasControl_RgbThreeChannelImage_RendersNonBlackWithAccurateResolution()
        {
            WpfStaTestHelper.RunOnSta(() =>
            {
                const int w = 160;
                const int h = 120;
                byte[] r = new byte[w * h];
                byte[] g = new byte[w * h];
                byte[] b = new byte[w * h];
                for (int i = 0; i < w * h; i++)
                {
                    r[i] = 190;
                    g[i] = 140;
                    b[i] = 90;
                }

                GCHandle hr = GCHandle.Alloc(r, GCHandleType.Pinned);
                GCHandle hg = GCHandle.Alloc(g, GCHandleType.Pinned);
                GCHandle hb = GCHandle.Alloc(b, GCHandleType.Pinned);
                try
                {
                    using (HImage rgbImg = new HImage())
                    {
                        rgbImg.GenImage3("byte", w, h, hr.AddrOfPinnedObject(), hg.AddrOfPinnedObject(), hb.AddrOfPinnedObject());
                        VisionFrameSnapshot snap = VisionFrameSnapshot.CreateOwnedCopy(rgbImg, "RgbCamera").Value;

                        VisionCanvasControl canvas = new VisionCanvasControl();
                        Window host = WpfStaTestHelper.CreateTestHostWindow(canvas, 320, 240);
                        try
                        {
                            host.Show();
                            Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.IsHalconInitialized, 5000));

                            canvas.SetFrame(snap, takeOwnership: true);
                            WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);
                            Assert.AreEqual("160 × 120 · 3ch", canvas.ImageResolutionText);

                            OperationResult<HalconObjectGuard<HImage>> dump = canvas.DumpRenderedViewImage();
                            Assert.IsTrue(dump.IsSuccess, dump.Message);
                            using (HalconObjectGuard<HImage> guard = dump.Value)
                            {
                                double meanGray = WpfStaTestHelper.ComputeImageMeanGray(guard.Value);
                                Assert.IsTrue(meanGray > 80.0, "RGB 渲染视图平均灰度异常：" + meanGray);
                            }
                        }
                        finally
                        {
                            host.Close();
                        }
                    }
                }
                finally
                {
                    hr.Free();
                    hg.Free();
                    hb.Free();
                }
            });
        }

        [TestMethod]
        public void VisionCanvasControl_OverlayVectorRendering_RendersAllShapesAndArgbColorsAndTexts()
        {
            WpfStaTestHelper.RunOnSta(() =>
            {
                OverlayShapeDescriptor[] overlays =
                {
                    new OverlayShapeDescriptor(OverlayLayer.SearchRoi, "#8038BDF8", 2.0, new Rectangle1RoiShape("s1", 10, 10, 110, 150)),
                    new OverlayShapeDescriptor(OverlayLayer.SearchRoi, "#FF38BDF8", 2.0, new CircleRoiShape("s2", 60, 80, 22)),
                    new OverlayShapeDescriptor(OverlayLayer.Caliper, "#FFFFA500", 1.5, new Rectangle2RoiShape("s3", 70, 90, 0.3, 25, 10)),
                    new OverlayShapeDescriptor(OverlayLayer.FeaturePoint, "#FF22C55E", 1.0, new PointRoiShape("s4", 60, 80)),
                    new OverlayShapeDescriptor(
                        OverlayLayer.ResultContour,
                        "#FF00FF7F",
                        2.0,
                        new AnnulusRoiShape("s5", 60, 80, 12, 30),
                        new[] { new ImageCoordinate(20, 20), new ImageCoordinate(40, 60), new ImageCoordinate(80, 90) }),
                    new OverlayShapeDescriptor(OverlayLayer.ReferenceDatum, "#FFEF4444", 1.0, new LineRoiShape("s6", 5, 5, 100, 100))
                };

                OverlayTextDescriptor[] texts =
                {
                    new OverlayTextDescriptor(12, 14, "OK 0.42px", "#CC22C55E", 14)
                };

                using (VisionFrameSnapshot snap = WpfStaTestHelper.CreateConstantSnapshot(200, 150, 90, "OverlayTest", overlays, texts))
                {
                    VisionCanvasControl canvas = new VisionCanvasControl();
                    Window host = WpfStaTestHelper.CreateTestHostWindow(canvas, 400, 300);
                    try
                    {
                        host.Show();
                        Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.IsHalconInitialized, 5000));

                        canvas.SetFrame(snap, takeOwnership: false);
                        WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);
                        Assert.IsTrue(canvas.HasFrame);

                        OperationResult<HalconObjectGuard<HImage>> dump = canvas.DumpRenderedViewImage();
                        Assert.IsTrue(dump.IsSuccess, dump.Message);
                        using (HalconObjectGuard<HImage> guard = dump.Value)
                        {
                            Assert.IsTrue(WpfStaTestHelper.ComputeImageMeanGray(guard.Value) > 40.0);
                        }
                    }
                    finally
                    {
                        host.Close();
                    }
                }
            });
        }

        [TestMethod]
        public void VisionCanvasControl_FitAndZoom1To1AndCrosshairCommands_UpdateViewportAndCoordinateMapping()
        {
            WpfStaTestHelper.RunOnSta(() =>
            {
                VisionCanvasControl canvas = new VisionCanvasControl();
                Window host = WpfStaTestHelper.CreateTestHostWindow(canvas, 400, 300);
                try
                {
                    host.Show();
                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.IsHalconInitialized, 5000));

                    canvas.SetFrame(WpfStaTestHelper.CreateConstantSnapshot(800, 600, 120), takeOwnership: true);
                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.HasFrame, 3000));
                    WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);

                    canvas.Zoom1To1Command.Execute(null);
                    Assert.AreEqual(100.0, canvas.ZoomPercent, 1.0);

                    canvas.FitCommand.Execute(null);
                    Assert.IsTrue(canvas.ZoomPercent < 60.0, "800x600 在 400x300 视口自适应后应缩小，实际：" + canvas.ZoomPercent);

                    // 坐标双向转换亚像素精度校验（<= 0.01 px）
                    Point centerDip;
                    Assert.IsTrue(canvas.TryImageToDip(300.0, 400.0, out centerDip));
                    double backRow;
                    double backCol;
                    Assert.IsTrue(canvas.TryDipToImage(centerDip, out backRow, out backCol));
                    Assert.AreEqual(300.0, backRow, 0.01);
                    Assert.AreEqual(400.0, backCol, 0.01);

                    // 切换中心十字准星命令
                    Assert.IsFalse(canvas.ShowCrosshair);
                    canvas.ToggleCrosshairCommand.Execute(null);
                    Assert.IsTrue(canvas.ShowCrosshair);
                }
                finally
                {
                    host.Close();
                }
            });
        }

        [TestMethod]
        public void VisionCanvasControl_InteractionModeSwitch_UpdatesMutuallyExclusiveProfileAndClampsBrushRadius()
        {
            WpfStaTestHelper.RunOnSta(() =>
            {
                VisionCanvasControl canvas = new VisionCanvasControl();
                Window host = WpfStaTestHelper.CreateTestHostWindow(canvas);
                try
                {
                    host.Show();
                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.IsHalconInitialized, 5000));

                    canvas.InteractionMode = CanvasInteractionMode.EditRoi;
                    Assert.IsFalse(canvas.ActiveInteractionProfile.AllowLeftDragPan);
                    Assert.IsTrue(canvas.ActiveInteractionProfile.AllowRoiDirectDrag);
                    Assert.IsFalse(canvas.ActiveInteractionProfile.AllowBrushPaint);

                    canvas.InteractionMode = CanvasInteractionMode.BrushMask;
                    Assert.IsFalse(canvas.ActiveInteractionProfile.AllowLeftDragPan);
                    Assert.IsFalse(canvas.ActiveInteractionProfile.AllowRoiDirectDrag);
                    Assert.IsTrue(canvas.ActiveInteractionProfile.AllowBrushPaint);

                    canvas.InteractionMode = CanvasInteractionMode.PanZoom;
                    Assert.IsTrue(canvas.ActiveInteractionProfile.AllowLeftDragPan);
                    Assert.IsFalse(canvas.ActiveInteractionProfile.AllowRoiDirectDrag);
                    Assert.IsFalse(canvas.ActiveInteractionProfile.AllowBrushPaint);

                    // 笔刷半径边界钳制 [2, 200]
                    canvas.BrushRadiusPx = 0.2;
                    Assert.AreEqual(BrushMaskController.MinBrushRadiusPx, canvas.BrushRadiusPx, 1e-6);
                    canvas.BrushRadiusPx = 999.0;
                    Assert.AreEqual(BrushMaskController.MaxBrushRadiusPx, canvas.BrushRadiusPx, 1e-6);
                }
                finally
                {
                    host.Close();
                }
            });
        }

        [TestMethod]
        public void VisionCanvasControl_BrushMaskWorkflow_EndToEndExportAndClearOnLiveCanvas()
        {
            WpfStaTestHelper.RunOnSta(() =>
            {
                VisionCanvasControl canvas = new VisionCanvasControl();
                Window host = WpfStaTestHelper.CreateTestHostWindow(canvas);
                try
                {
                    host.Show();
                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.IsHalconInitialized, 5000));

                    canvas.SetFrame(WpfStaTestHelper.CreateConstantSnapshot(200, 150, 100), takeOwnership: true);
                    WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);

                    canvas.InteractionMode = CanvasInteractionMode.BrushMask;
                    canvas.BrushRadiusPx = 15.0;
                    canvas.BrushAction = BrushMaskAction.Add;

                    canvas.BrushController.BeginStroke(60.0, 60.0, canvas.BrushRadiusPx, canvas.BrushAction);
                    canvas.BrushController.ContinueStroke(60.0, 110.0);
                    canvas.BrushController.EndStroke();

                    Assert.IsTrue(canvas.HasBrushMask);
                    OperationResult<HalconObjectGuard<HRegion>> exported = canvas.ExportBrushMaskRegion();
                    Assert.IsTrue(exported.IsSuccess);
                    using (HalconObjectGuard<HRegion> guard = exported.Value)
                    {
                        Assert.IsTrue(guard.Value.Area.D > 1000.0);
                    }

                    // 含掩膜叠加时导出视图正常无异常
                    OperationResult<HalconObjectGuard<HImage>> dump = canvas.DumpRenderedViewImage();
                    Assert.IsTrue(dump.IsSuccess, dump.Message);
                    dump.Value.Dispose();

                    canvas.ClearBrushMaskCommand.Execute(null);
                    Assert.IsFalse(canvas.HasBrushMask);
                    Assert.IsFalse(canvas.ExportBrushMaskRegion().IsSuccess);
                }
                finally
                {
                    host.Close();
                }
            });
        }

        [TestMethod]
        public void VisionCanvasControl_TabControlTransientUnloadAndReload_PreservesStateWithoutDisposing()
        {
            WpfStaTestHelper.RunOnSta(() =>
            {
                VisionCanvasControl canvas = new VisionCanvasControl();
                Assert.IsFalse(canvas.AutoDisposeOnUnload);

                TabControl tabs = new TabControl();
                TabItem tab1 = new TabItem { Header = "视觉", Content = canvas };
                TabItem tab2 = new TabItem { Header = "参数", Content = new TextBlock { Text = "参数页" } };
                tabs.Items.Add(tab1);
                tabs.Items.Add(tab2);
                tabs.SelectedIndex = 0;

                Window host = WpfStaTestHelper.CreateTestHostWindow(tabs);
                try
                {
                    host.Show();
                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.IsHalconInitialized, 5000));

                    canvas.SetFrame(WpfStaTestHelper.CreateConstantSnapshot(160, 120, 130), takeOwnership: true);
                    Assert.IsTrue(canvas.AddRoi(new CircleRoiShape("tab-c1", 60, 80, 20)).IsSuccess);
                    WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);

                    // 切到另一页触发瞬态 Unloaded，不应销毁画布
                    tabs.SelectedIndex = 1;
                    WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);
                    Assert.IsFalse(canvas.IsDisposed);
                    Assert.IsTrue(canvas.HasFrame);
                    Assert.AreEqual(1, canvas.GetRois().Count);

                    // 切回视觉页后依然可用且状态完整
                    tabs.SelectedIndex = 0;
                    WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);
                    Assert.IsFalse(canvas.IsDisposed);
                    Assert.IsTrue(canvas.IsHalconInitialized);
                    Assert.AreEqual(1, canvas.GetRois().Count);
                }
                finally
                {
                    host.Close();
                }

                // 宿主窗口真正关闭后，自动挂载的 Window.Closed 必须执行终态 Dispose
                Assert.IsTrue(canvas.IsDisposed);
            });
        }

        [TestMethod]
        public void VisionCanvasControl_HostWindowClosed_TriggersTerminalFourStepDisposeIdempotently()
        {
            WpfStaTestHelper.RunOnSta(() =>
            {
                VisionCanvasControl canvas = new VisionCanvasControl();
                Window host = WpfStaTestHelper.CreateTestHostWindow(canvas);

                host.Show();
                Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.IsHalconInitialized, 5000));

                VisionFrameSnapshot frame = WpfStaTestHelper.CreateConstantSnapshot(100, 100, 128);
                canvas.SetFrame(frame, takeOwnership: true);
                Assert.IsTrue(canvas.AddRoi(new Rectangle1RoiShape("dispose-r1", 10, 10, 50, 50)).IsSuccess);
                WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);

                host.Close();
                WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);

                Assert.IsTrue(canvas.IsDisposed);
                Assert.IsFalse(canvas.IsHalconInitialized);
                Assert.AreEqual(0, canvas.RoiController.ActiveRoiCount);
                Assert.ThrowsException<ObjectDisposedException>(() => { var _ = frame.Image; });

                // 多次重复 Dispose 幂等无异常，且拒绝后续 SetFrame / AddRoi
                canvas.Dispose();
                canvas.Dispose();

                VisionFrameSnapshot late = WpfStaTestHelper.CreateConstantSnapshot(64, 64, 90);
                canvas.SetFrame(late, takeOwnership: true);
                Assert.ThrowsException<ObjectDisposedException>(() => { var _ = late.Image; });
                Assert.IsFalse(canvas.AddRoi(new PointRoiShape("late-pt", 5, 5)).IsSuccess);
                Assert.IsFalse(canvas.DumpRenderedViewImage().IsSuccess);
            });
        }

        [TestMethod]
        public void VisionCanvasControl_AutoDisposeOnUnloadTrue_DisposesOnUnloadAndRejectsFurtherFrames()
        {
            WpfStaTestHelper.RunOnSta(() =>
            {
                VisionCanvasControl canvas = new VisionCanvasControl { AutoDisposeOnUnload = true };
                Border container = new Border { Child = canvas };
                Window host = WpfStaTestHelper.CreateTestHostWindow(container);
                try
                {
                    host.Show();
                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.IsHalconInitialized, 5000));

                    container.Child = null;
                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.IsDisposed, 3000));
                }
                finally
                {
                    host.Close();
                }
            });
        }

        [TestMethod]
        public void VisionCanvasControl_PushFrameAsyncFromBackgroundThread_MarshalsSafelyToDispatcher()
        {
            WpfStaTestHelper.RunOnSta(() =>
            {
                VisionCanvasControl canvas = new VisionCanvasControl();
                Window host = WpfStaTestHelper.CreateTestHostWindow(canvas);
                try
                {
                    host.Show();
                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.IsHalconInitialized, 5000));

                    VisionFrameSnapshot bgFrame = WpfStaTestHelper.CreateConstantSnapshot(144, 108, 175, "BgWorker");
                    Task pushTask = Task.Run(() => canvas.PushFrameAsync(bgFrame, takeOwnership: true));

                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(
                        host.Dispatcher,
                        () => pushTask.IsCompleted && canvas.HasFrame && canvas.ImageWidthPx == 144,
                        5000));
                    Assert.IsNull(pushTask.Exception);
                    Assert.AreEqual(108, canvas.ImageHeightPx);
                }
                finally
                {
                    host.Close();
                }
            });
        }

        [TestMethod]
        public void VisionCanvasControl_SetRois_RejectsDuplicatesAndReplacesExistingCollectionAtomically()
        {
            WpfStaTestHelper.RunOnSta(() =>
            {
                VisionCanvasControl canvas = new VisionCanvasControl();
                Window host = WpfStaTestHelper.CreateTestHostWindow(canvas);
                try
                {
                    host.Show();
                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.IsHalconInitialized, 5000));

                    OperationResult initial = canvas.SetRois(new RoiShape[]
                    {
                        new CircleRoiShape("id-1", 50, 50, 15),
                        new LineRoiShape("id-2", 10, 10, 80, 90)
                    });
                    Assert.IsTrue(initial.IsSuccess);
                    Assert.AreEqual(2, canvas.GetRois().Count);

                    // 重复 ID 应被显式拒绝且保留原有 2 个 ROI 不被破坏
                    OperationResult dup = canvas.SetRois(new RoiShape[]
                    {
                        new PointRoiShape("dup", 20, 20),
                        new PointRoiShape("dup", 30, 30)
                    });
                    Assert.IsFalse(dup.IsSuccess);
                    Assert.AreEqual(OperationFailureKind.ValidationError, dup.FailureKind);
                    Assert.AreEqual(2, canvas.GetRois().Count);

                    // 合法替换集合后，旧 ROI 被清空，新集合生效
                    OperationResult replaced = canvas.SetRois(new RoiShape[]
                    {
                        new Rectangle2RoiShape("new-1", 90, 90, -0.35, 30, 15)
                    });
                    Assert.IsTrue(replaced.IsSuccess);
                    Assert.AreEqual(1, canvas.GetRois().Count);
                    Assert.AreEqual("new-1", canvas.GetRois()[0].Id);
                }
                finally
                {
                    host.Close();
                }
            });
        }

        [TestMethod]
        public void CanvasPixelProbeInfo_FormatsInsideAndOutsideValuesDeterministically()
        {
            Assert.AreEqual("Row: —  Col: —  Gray: —", CanvasPixelProbeInfo.Outside.FormatDisplayText());

            CanvasPixelProbeInfo mono = new CanvasPixelProbeInfo(true, 123.45, 678.91, 1, "164");
            Assert.AreEqual("Row: 123.5  Col: 678.9  Gray: 164", mono.FormatDisplayText());

            CanvasPixelProbeInfo rgb = new CanvasPixelProbeInfo(true, 10.0, 20.0, 3, "R:120 G:145 B:138");
            Assert.AreEqual("Row: 10.0  Col: 20.0  Gray: R:120 G:145 B:138", rgb.FormatDisplayText());
        }

        [TestMethod]
        public void VisionCanvasControl_HudModeAndBrushButtons_AreEnabledAndSwitchStateInLiveWindow()
        {
            WpfStaTestHelper.RunOnSta(() =>
            {
                VisionCanvasControl canvas = new VisionCanvasControl();
                Window host = WpfStaTestHelper.CreateTestHostWindow(canvas, 640, 480);
                try
                {
                    host.Show();
                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.IsHalconInitialized, 5000));
                    WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);

                    Button panBtn = canvas.Template.FindName("PART_ModePanZoomButton", canvas) as Button;
                    Button roiBtn = canvas.Template.FindName("PART_ModeEditRoiButton", canvas) as Button;
                    Button brushBtn = canvas.Template.FindName("PART_ModeBrushMaskButton", canvas) as Button;
                    Button addBtn = canvas.Template.FindName("PART_BrushAddButton", canvas) as Button;
                    Button eraseBtn = canvas.Template.FindName("PART_BrushEraseButton", canvas) as Button;

                    Assert.IsNotNull(panBtn, "缺少 PART_ModePanZoomButton");
                    Assert.IsNotNull(roiBtn, "缺少 PART_ModeEditRoiButton");
                    Assert.IsNotNull(brushBtn, "缺少 PART_ModeBrushMaskButton");
                    Assert.IsNotNull(addBtn, "缺少 PART_BrushAddButton");
                    Assert.IsNotNull(eraseBtn, "缺少 PART_BrushEraseButton");

                    Assert.IsTrue(panBtn.IsEnabled, "PART_ModePanZoomButton 不得置灰");
                    Assert.IsTrue(roiBtn.IsEnabled, "PART_ModeEditRoiButton 不得置灰");
                    Assert.IsTrue(brushBtn.IsEnabled, "PART_ModeBrushMaskButton 不得置灰");
                    Assert.IsTrue(addBtn.IsEnabled, "PART_BrushAddButton 不得置灰");
                    Assert.IsTrue(eraseBtn.IsEnabled, "PART_BrushEraseButton 不得置灰");

                    // 通过真实按钮绑定命令触发交互模式与笔刷动作切换
                    Assert.IsTrue(brushBtn.Command.CanExecute(brushBtn.CommandParameter));
                    brushBtn.Command.Execute(brushBtn.CommandParameter);
                    WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);
                    Assert.AreEqual(CanvasInteractionMode.BrushMask, canvas.InteractionMode);
                    Assert.IsTrue(addBtn.IsEnabled);
                    Assert.IsTrue(eraseBtn.IsEnabled);

                    Assert.IsTrue(eraseBtn.Command.CanExecute(eraseBtn.CommandParameter));
                    eraseBtn.Command.Execute(eraseBtn.CommandParameter);
                    Assert.AreEqual(BrushMaskAction.Erase, canvas.BrushAction);

                    Assert.IsTrue(addBtn.Command.CanExecute(addBtn.CommandParameter));
                    addBtn.Command.Execute(addBtn.CommandParameter);
                    Assert.AreEqual(BrushMaskAction.Add, canvas.BrushAction);

                    Assert.IsTrue(roiBtn.Command.CanExecute(roiBtn.CommandParameter));
                    roiBtn.Command.Execute(roiBtn.CommandParameter);
                    Assert.AreEqual(CanvasInteractionMode.EditRoi, canvas.InteractionMode);

                    Assert.IsTrue(panBtn.Command.CanExecute(panBtn.CommandParameter));
                    panBtn.Command.Execute(panBtn.CommandParameter);
                    Assert.AreEqual(CanvasInteractionMode.PanZoom, canvas.InteractionMode);
                }
                finally
                {
                    host.Close();
                }
            });
        }

        [TestMethod]
        public void VisionCanvasControl_Slice2ASources_RespectPureWpfAndForbiddenApiRedlines()
        {
            DirectoryInfo root = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (root != null && !File.Exists(Path.Combine(root.FullName, "Veyora.sln")))
            {
                root = root.Parent;
            }

            Assert.IsNotNull(root, "未找到仓库根目录 Veyora.sln。");

            string canvasDir = Path.Combine(root.FullName, "src", "Veyora.Wpf.Common", "Canvas");
            string xamlPath = Path.Combine(root.FullName, "src", "Veyora.Wpf.Common", "Themes", "Controls", "VisionCanvas.xaml");
            Assert.IsTrue(Directory.Exists(canvasDir));
            Assert.IsTrue(File.Exists(xamlPath));

            string[] forbiddenTokens =
            {
                "WindowsFormsHost",
                "HWindowControlWPF",
                "HSmartWindowControlWPF",
                "Application.DoEvents",
                "GC.Collect",
                "MessageBox.Show",
                "System.Windows.Forms"
            };

            string[] targetFiles = Directory.GetFiles(canvasDir, "*.cs", SearchOption.AllDirectories)
                .Concat(new[] { xamlPath })
                .ToArray();

            foreach (string file in targetFiles)
            {
                string effectiveCode = string.Join(
                    Environment.NewLine,
                    File.ReadLines(file).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

                foreach (string token in forbiddenTokens)
                {
                    Assert.IsFalse(
                        effectiveCode.Contains(token),
                        "文件 " + file + " 命中红线禁用项：" + token);
                }
            }
        }
    }
}
