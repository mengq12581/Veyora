using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media.Imaging;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core.Overlay;
using Veyora.Core.Roi;
using Veyora.Halcon;
using Veyora.Tests.Wpf.Canvas;
using Veyora.Wpf.Common.Canvas;

namespace Veyora.Tests
{
    /// <summary>
    /// B-2a 01-canvas-caliper 定向测试：不可变叠加图层显隐/样式覆写与 OK/NG 语义色、
    /// 圆卡尺两端点优先命中（含缩小场景 >= 9 DIP 屏幕命中半径）、内部整体平移与 3 DIP 阈值、
    /// 任意半径/角度非硬编码几何、拖动期文本标注避让与松手恢复，以及真实 WPF STA 渲染验证。
    /// </summary>
    [TestClass]
    public sealed class B2aCanvasCaliperTests
    {
        private const double TwoPi = Math.PI * 2.0;

        // ============================ 叠加图层显隐 / 样式覆写 / OK-NG 语义色 ============================

        [TestMethod]
        public void OverlayRenderOptions_Default_AllLayersVisible_WithNoOverridesAndDefaultSemanticColors()
        {
            CanvasOverlayRenderOptions options = CanvasOverlayRenderOptions.Default;

            foreach (OverlayLayer layer in Enum.GetValues(typeof(OverlayLayer)))
            {
                Assert.IsTrue(options.IsLayerVisible(layer), "默认应显示图层：" + layer);
                Assert.IsNull(options.GetStyleOverride(layer), "默认不应存在样式覆写：" + layer);
            }

            Assert.AreEqual("#00FF7F", options.OkColorHex);
            Assert.AreEqual("#FF4500", options.NgColorHex);
            Assert.AreEqual("#00FF7F", options.ResolveSemanticColorHex(true));
            Assert.AreEqual("#FF4500", options.ResolveSemanticColorHex(false));
            Assert.AreEqual(6, options.LayerVisibility.Count);
            Assert.AreEqual(0, options.StyleOverrides.Count);
        }

        [TestMethod]
        public void OverlayRenderOptions_WithLayerVisibilityAndStyleOverride_AreImmutableCopyOnWrite()
        {
            CanvasOverlayRenderOptions baseOptions = CanvasOverlayRenderOptions.Default;

            CanvasOverlayRenderOptions hiddenCaliper = baseOptions.WithLayerVisibility(OverlayLayer.Caliper, false);
            OverlayLayerStyleOverride contourStyle = new OverlayLayerStyleOverride(
                colorHexOverride: "#FFAA00",
                lineWidthPxOverride: 3.5,
                fontSizePtOverride: 18.0);
            CanvasOverlayRenderOptions styled = hiddenCaliper.WithLayerStyleOverride(OverlayLayer.ResultContour, contourStyle);
            CanvasOverlayRenderOptions recolored = styled.WithSemanticColors("#00AA00", "#CC0000");

            // 原对象与中间对象均不被修改
            Assert.IsTrue(baseOptions.IsLayerVisible(OverlayLayer.Caliper));
            Assert.IsNull(baseOptions.GetStyleOverride(OverlayLayer.ResultContour));
            Assert.AreEqual("#00FF7F", baseOptions.OkColorHex);

            Assert.IsFalse(hiddenCaliper.IsLayerVisible(OverlayLayer.Caliper));
            Assert.IsTrue(hiddenCaliper.IsLayerVisible(OverlayLayer.SearchRoi));
            Assert.IsNull(hiddenCaliper.GetStyleOverride(OverlayLayer.ResultContour));
            Assert.AreSame(contourStyle, styled.GetStyleOverride(OverlayLayer.ResultContour));
            Assert.AreEqual("#FFAA00", styled.GetStyleOverride(OverlayLayer.ResultContour).ColorHexOverride);
            Assert.AreEqual(3.5, styled.GetStyleOverride(OverlayLayer.ResultContour).LineWidthPxOverride.Value, 1e-9);
            Assert.AreEqual(18.0, styled.GetStyleOverride(OverlayLayer.ResultContour).FontSizePtOverride.Value, 1e-9);
            Assert.AreEqual("#00FF7F", styled.OkColorHex);
            Assert.AreEqual("#00AA00", recolored.OkColorHex);
            Assert.AreEqual("#CC0000", recolored.NgColorHex);
            Assert.AreEqual("#00FF7F", styled.OkColorHex, "WithSemanticColors 不得改写原实例。");
        }

        [TestMethod]
        public void OverlayRenderOptions_WithLayerStyleOverride_NullOrEmptyRemovesExistingOverride()
        {
            OverlayLayerStyleOverride style = new OverlayLayerStyleOverride(colorHexOverride: "#00FFFF", lineWidthPxOverride: 2.5);
            CanvasOverlayRenderOptions withStyle = CanvasOverlayRenderOptions.Default
                .WithLayerStyleOverride(OverlayLayer.SearchRoi, style);
            Assert.IsNotNull(withStyle.GetStyleOverride(OverlayLayer.SearchRoi));

            CanvasOverlayRenderOptions clearedByNull = withStyle.WithLayerStyleOverride(OverlayLayer.SearchRoi, null);
            Assert.IsNull(clearedByNull.GetStyleOverride(OverlayLayer.SearchRoi));

            CanvasOverlayRenderOptions clearedByEmpty = withStyle.WithLayerStyleOverride(OverlayLayer.SearchRoi, OverlayLayerStyleOverride.Empty);
            Assert.IsNull(clearedByEmpty.GetStyleOverride(OverlayLayer.SearchRoi));
            Assert.AreEqual(0, clearedByEmpty.StyleOverrides.Count);
        }

        [TestMethod]
        public void OverlayRenderOptions_ResolveColorLineWidthAndFontSize_AppliesOverrideThenSemanticColor()
        {
            CanvasOverlayRenderOptions defaultOptions = CanvasOverlayRenderOptions.Default;

            Assert.AreEqual("#00FF7F", defaultOptions.ResolveColorHex(OverlayLayer.ResultContour, "#00FF7F"));
            Assert.AreEqual("#FF4500", defaultOptions.ResolveColorHex(OverlayLayer.ResultContour, "#FFFF4500"));
            Assert.AreEqual("#00FFFF", defaultOptions.ResolveColorHex(OverlayLayer.SearchRoi, "#00FFFF"));

            CanvasOverlayRenderOptions semantic = defaultOptions.WithSemanticColors("#16A34A", "#DC2626");
            Assert.AreEqual("#16A34A", semantic.ResolveColorHex(OverlayLayer.ResultContour, "#00FF7F"));
            Assert.AreEqual("#DC2626", semantic.ResolveColorHex(OverlayLayer.ResultContour, "#FF4500"));
            Assert.AreEqual("#16A34A", semantic.ResolveColorHex(OverlayLayer.Annotation, "#FF00FF7F"));
            Assert.AreEqual("#DC2626", semantic.ResolveColorHex(OverlayLayer.Annotation, "#FF4500"));
            Assert.AreEqual("#00FF7F", semantic.ResolveColorHex(OverlayLayer.FeaturePoint, "#00FF7F"), "特征点层不做 OK/NG 语义替换。");
            Assert.AreEqual("#00FFFF", semantic.ResolveColorHex(OverlayLayer.SearchRoi, "#00FFFF"));

            OverlayLayerStyleOverride overrideStyle = new OverlayLayerStyleOverride(
                colorHexOverride: "#FF00FF",
                lineWidthPxOverride: 4.25,
                fontSizePtOverride: 22.0);
            CanvasOverlayRenderOptions styled = semantic.WithLayerStyleOverride(OverlayLayer.ResultContour, overrideStyle);
            Assert.AreEqual("#FF00FF", styled.ResolveColorHex(OverlayLayer.ResultContour, "#00FF7F"), "显式颜色覆写优先于语义色。");
            Assert.AreEqual(4.25, styled.ResolveLineWidthPx(OverlayLayer.ResultContour, 2.0), 1e-9);
            Assert.AreEqual(2.0, styled.ResolveLineWidthPx(OverlayLayer.SearchRoi, 2.0), 1e-9);
            Assert.AreEqual(1.0, styled.ResolveLineWidthPx(OverlayLayer.SearchRoi, 0.2), 1e-9);

            Assert.AreEqual(72.0, defaultOptions.ResolveFontSizePt(OverlayLayer.Annotation, 120.0), 1e-9);
            Assert.AreEqual(8.0, defaultOptions.ResolveFontSizePt(OverlayLayer.Annotation, 3.0), 1e-9);
            CanvasOverlayRenderOptions annotationStyled = defaultOptions
                .WithLayerStyleOverride(OverlayLayer.Annotation, new OverlayLayerStyleOverride(fontSizePtOverride: 30.0));
            Assert.AreEqual(30.0, annotationStyled.ResolveFontSizePt(OverlayLayer.Annotation, 14.0), 1e-9);
        }

        [TestMethod]
        public void OverlayLayerStyleOverride_InvalidValues_Throw()
        {
            Assert.ThrowsException<ArgumentException>(() => new OverlayLayerStyleOverride(colorHexOverride: "red"));
            Assert.ThrowsException<ArgumentException>(() => new OverlayLayerStyleOverride(colorHexOverride: "#12345"));
            Assert.ThrowsException<ArgumentException>(() => new OverlayLayerStyleOverride(colorHexOverride: "#GGGGGG"));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new OverlayLayerStyleOverride(lineWidthPxOverride: 0.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new OverlayLayerStyleOverride(lineWidthPxOverride: -1.5));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new OverlayLayerStyleOverride(lineWidthPxOverride: double.NaN));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new OverlayLayerStyleOverride(fontSizePtOverride: 0.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new OverlayLayerStyleOverride(fontSizePtOverride: double.PositiveInfinity));
            Assert.IsTrue(OverlayLayerStyleOverride.Empty.IsEmpty);
        }

        [TestMethod]
        public void OverlayRenderOptions_InvalidColorOrUndefinedLayer_Throw()
        {
            Assert.ThrowsException<ArgumentException>(() => new CanvasOverlayRenderOptions(okColorHex: "not-a-color"));
            Assert.ThrowsException<ArgumentException>(() => new CanvasOverlayRenderOptions(ngColorHex: "#12"));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => CanvasOverlayRenderOptions.Default.IsLayerVisible((OverlayLayer)99));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => CanvasOverlayRenderOptions.Default.WithLayerVisibility((OverlayLayer)99, false));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => CanvasOverlayRenderOptions.Default.GetStyleOverride((OverlayLayer)(-1)));
        }

        // ============================ 圆卡尺模型（零硬编码任意几何） ============================

        [TestMethod]
        public void CircleCaliperModel_ArbitraryGeometry_DerivesInnerOuterSweepAndEndpoints()
        {
            CircleCaliperHandleModel first = new CircleCaliperHandleModel(
                "caliper-alpha",
                137.25,
                212.5,
                63.7,
                12.4,
                3.25,
                0.42,
                2.35,
                9);

            Assert.AreEqual(51.3, first.InnerRadiusPx, 1e-9);
            Assert.AreEqual(76.1, first.OuterRadiusPx, 1e-9);
            Assert.AreEqual(1.93, first.SweepRad, 1e-9);
            Assert.AreEqual(0.42 + 0.965, first.MidPhiRad, 1e-9);
            AssertEndpointsMatchPolar(first);

            // 第二组完全不同的任意几何：验证端点/内外径均由模型几何推导，绝无硬编码演示值。
            CircleCaliperHandleModel second = new CircleCaliperHandleModel(
                "caliper-beta",
                401.5,
                288.25,
                95.0,
                18.0,
                6.5,
                -1.2,
                1.75,
                17);

            Assert.AreEqual(77.0, second.InnerRadiusPx, 1e-9);
            Assert.AreEqual(113.0, second.OuterRadiusPx, 1e-9);
            Assert.AreEqual(2.95, second.SweepRad, 1e-9);
            AssertEndpointsMatchPolar(second);
            Assert.AreNotEqual(first.OuterEndpointRowPx, second.OuterEndpointRowPx);
            Assert.AreNotEqual(first.OuterEndpointColumnPx, second.OuterEndpointColumnPx);

            // 径向半长大于中心半径时内径钳制为 0。
            CircleCaliperHandleModel clamped = new CircleCaliperHandleModel("caliper-clamp", 50.0, 60.0, 5.0, 8.0, 2.0, 0.0, TwoPi, 6);
            Assert.AreEqual(0.0, clamped.InnerRadiusPx, 1e-9);
            Assert.AreEqual(13.0, clamped.OuterRadiusPx, 1e-9);
            Assert.AreEqual(50.0, clamped.InnerEndpointRowPx, 1e-9);
            Assert.AreEqual(60.0, clamped.InnerEndpointColumnPx, 1e-9);

            CircleCaliperHandleModel moved = first.WithCenter(140.0, 215.0);
            Assert.AreEqual(140.0, moved.CenterRowPx, 1e-9);
            Assert.AreEqual(215.0, moved.CenterColumnPx, 1e-9);
            Assert.AreEqual(first.RadiusPx, moved.RadiusPx, 1e-9);
            Assert.AreEqual(first.HalfLength1Px, moved.HalfLength1Px, 1e-9);
            Assert.AreEqual(first.HalfLength2Px, moved.HalfLength2Px, 1e-9);
            Assert.AreEqual(first.StartPhiRad, moved.StartPhiRad, 1e-9);
            Assert.AreEqual(first.EndPhiRad, moved.EndPhiRad, 1e-9);
            Assert.AreEqual(first.CaliperCount, moved.CaliperCount);
        }

        [TestMethod]
        public void CircleCaliperModel_AngleSweep_HandlesWrapAroundAndFullCircle()
        {
            CircleCaliperHandleModel fullCircle = new CircleCaliperHandleModel("full", 40.0, 50.0, 20.0, 4.0, 2.0, 0.0, TwoPi, 12);
            Assert.AreEqual(TwoPi, fullCircle.SweepRad, 1e-9);
            Assert.AreEqual(Math.PI, fullCircle.MidPhiRad, 1e-9);

            CircleCaliperHandleModel wrapped = new CircleCaliperHandleModel("wrapped", 40.0, 50.0, 20.0, 4.0, 2.0, 5.9, 0.4, 8);
            Assert.AreEqual(0.4 - 5.9 + TwoPi, wrapped.SweepRad, 1e-9);
            Assert.AreEqual(5.9, wrapped.StartPhiRad, 1e-9);
            Assert.AreEqual(0.4, wrapped.EndPhiRad, 1e-9);

            CircleCaliperHandleModel coincident = new CircleCaliperHandleModel("coincident", 40.0, 50.0, 20.0, 4.0, 2.0, 0.75, 0.75, 8);
            Assert.AreEqual(TwoPi, coincident.SweepRad, 1e-9);

            CircleCaliperHandleModel overFull = new CircleCaliperHandleModel("over-full", 40.0, 50.0, 20.0, 4.0, 2.0, 0.2, 0.2 + TwoPi * 1.5, 8);
            Assert.AreEqual(TwoPi, overFull.SweepRad, 1e-9);
        }

        [TestMethod]
        public void CircleCaliperModel_InvalidArguments_Throw()
        {
            Assert.ThrowsException<ArgumentException>(() => new CircleCaliperHandleModel(" ", 10.0, 10.0, 5.0, 1.0, 1.0, 0.0, 1.0, 4));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new CircleCaliperHandleModel("x", double.NaN, 10.0, 5.0, 1.0, 1.0, 0.0, 1.0, 4));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new CircleCaliperHandleModel("x", 10.0, double.PositiveInfinity, 5.0, 1.0, 1.0, 0.0, 1.0, 4));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new CircleCaliperHandleModel("x", 10.0, 10.0, 0.0, 1.0, 1.0, 0.0, 1.0, 4));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new CircleCaliperHandleModel("x", 10.0, 10.0, -2.0, 1.0, 1.0, 0.0, 1.0, 4));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new CircleCaliperHandleModel("x", 10.0, 10.0, 5.0, 0.0, 1.0, 0.0, 1.0, 4));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new CircleCaliperHandleModel("x", 10.0, 10.0, 5.0, 1.0, -1.0, 0.0, 1.0, 4));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new CircleCaliperHandleModel("x", 10.0, 10.0, 5.0, 1.0, 1.0, double.NaN, 1.0, 4));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new CircleCaliperHandleModel("x", 10.0, 10.0, 5.0, 1.0, 1.0, 0.0, 1.0, -1));
        }

        // ============================ 圆卡尺控制器：两端点优先 + 9 DIP 命中 + 内部平移 3 DIP 阈值 ============================

        [TestMethod]
        public void CircleCaliperController_EndpointsStrictlyWinOverBandInterior_Within9Dip()
        {
            CanvasViewportTransform transform = CreateTransform(200.0, 150.0, 2.0);
            CircleCaliperHandleModel model = new CircleCaliperHandleModel(
                "caliper-priority",
                73.5,
                91.25,
                41.75,
                9.5,
                3.25,
                0.35,
                2.1,
                13);

            using (CircleCaliperController controller = new CircleCaliperController())
            {
                controller.SetCaliper(model);

                // 距外径端点 8.2 DIP 且位于环带内部 -> 必须优先命中外径端点，而非整体平移。
                Point inwardNearOuter = ToDip(transform, model, model.OuterRadiusPx - 4.1, model.MidPhiRad);
                Assert.IsTrue(controller.TryBeginInteraction(inwardNearOuter, transform));
                Assert.AreEqual(CircleCaliperDragTarget.EndpointOuter, controller.ActiveDragTarget);
                controller.EndInteraction();

                // 距外径端点 9.6 DIP 且位于环带内部 -> 超出端点命中半径，回落为环带内部平移。
                Point inwardBeyondOuter = ToDip(transform, model, model.OuterRadiusPx - 4.8, model.MidPhiRad);
                Assert.IsTrue(controller.TryBeginInteraction(inwardBeyondOuter, transform));
                Assert.AreEqual(CircleCaliperDragTarget.Body, controller.ActiveDragTarget);
                controller.EndInteraction();

                // 距外径端点 8.5 DIP 但在环带外侧 -> 端点优先命中，即便不在环带内部。
                Point outwardNearOuter = ToDip(transform, model, model.OuterRadiusPx + 4.25, model.MidPhiRad);
                Assert.IsTrue(controller.TryBeginInteraction(outwardNearOuter, transform));
                Assert.AreEqual(CircleCaliperDragTarget.EndpointOuter, controller.ActiveDragTarget);
                controller.EndInteraction();

                // 距内径端点 8.3 DIP 且在环带外侧（靠近圆心） -> 命中内径端点。
                Point inwardNearInner = ToDip(transform, model, model.InnerRadiusPx - 4.15, model.MidPhiRad);
                Assert.IsTrue(controller.TryBeginInteraction(inwardNearInner, transform));
                Assert.AreEqual(CircleCaliperDragTarget.EndpointInner, controller.ActiveDragTarget);
                controller.EndInteraction();

                // 距内径端点 8.8 DIP 且位于环带内部 -> 端点优先于环带内部。
                Point outwardNearInner = ToDip(transform, model, model.InnerRadiusPx + 4.4, model.MidPhiRad);
                Assert.IsTrue(controller.TryBeginInteraction(outwardNearInner, transform));
                Assert.AreEqual(CircleCaliperDragTarget.EndpointInner, controller.ActiveDragTarget);
                controller.EndInteraction();

                // 距内径端点 9.4 DIP 且位于环带内部 -> 超出 9 DIP 命中半径，回落为环带内部。
                Point outwardBeyondInner = ToDip(transform, model, model.InnerRadiusPx + 4.7, model.MidPhiRad);
                Assert.IsTrue(controller.TryBeginInteraction(outwardBeyondInner, transform));
                Assert.AreEqual(CircleCaliperDragTarget.Body, controller.ActiveDragTarget);
                controller.EndInteraction();

                // 精确点击内径端点 -> 命中内径端点。
                Point exactInner = ToDip(transform, model, model.InnerRadiusPx, model.MidPhiRad);
                Assert.IsTrue(controller.TryBeginInteraction(exactInner, transform));
                Assert.AreEqual(CircleCaliperDragTarget.EndpointInner, controller.ActiveDragTarget);
            }
        }

        [TestMethod]
        public void CircleCaliperController_ZoomedOutEndpoints_RemainHittableAt9DipScreenRadius()
        {
            // 2000x1500 图像放进 400x300 视口：屏幕比例仅 0.2 DIP/px，搜索带总厚 16 px 仅 3.2 DIP。
            CanvasViewportTransform zoomedOut = new CanvasViewportTransform(new Rect(0.0, 0.0, 2000.0, 1500.0), new Size(400.0, 300.0));
            CircleCaliperHandleModel model = new CircleCaliperHandleModel(
                "caliper-zoomout",
                800.0,
                800.0,
                500.0,
                8.0,
                20.0,
                0.4,
                2.0,
                24);

            Assert.IsTrue((model.OuterRadiusPx - model.InnerRadiusPx) * 0.2 < CircleCaliperController.CaliperEndpointHitRadiusDip,
                "测试前提：缩小后搜索带厚度应小于 9 DIP。");

            using (CircleCaliperController controller = new CircleCaliperController())
            {
                controller.SetCaliper(model);

                // 外径端点外侧 42.5 px = 8.5 DIP：虽已脱离环带，仍按屏幕空间 9 DIP 命中外径端点。
                Point outerHit = ToDip(zoomedOut, model, model.OuterRadiusPx + 42.5, model.MidPhiRad);
                Assert.IsTrue(controller.TryBeginInteraction(outerHit, zoomedOut));
                Assert.AreEqual(CircleCaliperDragTarget.EndpointOuter, controller.ActiveDragTarget, "缩小态下外径端点须保持可点。");
                controller.EndInteraction();

                // 内径端点内侧 42.5 px = 8.5 DIP：命中内径端点。
                Point innerHit = ToDip(zoomedOut, model, model.InnerRadiusPx - 42.5, model.MidPhiRad);
                Assert.IsTrue(controller.TryBeginInteraction(innerHit, zoomedOut));
                Assert.AreEqual(CircleCaliperDragTarget.EndpointInner, controller.ActiveDragTarget, "缩小态下内径端点须保持可点。");
                controller.EndInteraction();

                // 外径端点外侧 47.5 px = 9.5 DIP 且脱离环带：超出屏幕命中半径，不应命中。
                Point outerMiss = ToDip(zoomedOut, model, model.OuterRadiusPx + 47.5, model.MidPhiRad);
                Assert.IsFalse(controller.TryBeginInteraction(outerMiss, zoomedOut));
                Assert.AreEqual(CircleCaliperDragTarget.None, controller.ActiveDragTarget);

                // 半径中点外侧 45 px = 9.0 DIP 且不靠近任何端点（距两端各 8 px = 1.6 DIP？中点距两端 4px=0.8 DIP，会命中端点）。
                // 改在扇环中值角偏离中径的环带内部取点，验证环带整体平移仍可命中。
                Point bodyHit = ToDip(zoomedOut, model, model.RadiusPx, model.MidPhiRad + 0.2);
                Assert.IsTrue(controller.TryBeginInteraction(bodyHit, zoomedOut));
                Assert.AreEqual(CircleCaliperDragTarget.Body, controller.ActiveDragTarget);
            }
        }

        [TestMethod]
        public void CircleCaliperController_EndpointDrag_AdjustsBandRadii_AndClampsMinimumThickness()
        {
            CanvasViewportTransform transform = CreateTransform(200.0, 150.0, 2.0);
            CircleCaliperHandleModel model = new CircleCaliperHandleModel(
                "caliper-endpoint-edit",
                73.5,
                91.25,
                41.75,
                9.5,
                3.25,
                0.35,
                2.1,
                13);

            using (CircleCaliperController controller = new CircleCaliperController())
            {
                List<CircleCaliperChangedEventArgs> events = new List<CircleCaliperChangedEventArgs>();
                controller.CaliperChanged += (sender, args) => events.Add(args);
                controller.SetCaliper(model);
                Assert.AreEqual(0, events.Count, "程序化 SetCaliper 不得触发变更事件。");

                // 1. 拖拽内径端点至距圆心 26.5 px：保持外径 51.25 不变。
                Point innerEndpointDip = ToDip(transform, model, model.InnerRadiusPx, model.MidPhiRad);
                Assert.IsTrue(controller.TryBeginInteraction(innerEndpointDip, transform));
                Assert.AreEqual(CircleCaliperDragTarget.EndpointInner, controller.ActiveDragTarget);
                Assert.IsTrue(controller.IsDragging, "端点按下即进入有效手柄拖拽。");

                Point innerTargetDip = ToDip(transform, model, 26.5, model.MidPhiRad);
                Assert.IsTrue(controller.UpdateInteraction(innerTargetDip, transform));
                CircleCaliperHandleModel afterInner = controller.Current;
                Assert.AreEqual(1, events.Count);
                Assert.AreEqual(CircleCaliperChangedEventArgs.ReasonEndpointInner, events[0].ChangeReason);
                Assert.AreEqual(afterInner, events[0].Caliper);
                Assert.AreEqual(73.5, afterInner.CenterRowPx, 1e-9);
                Assert.AreEqual(91.25, afterInner.CenterColumnPx, 1e-9);
                Assert.AreEqual(26.5, afterInner.InnerRadiusPx, 1e-6);
                Assert.AreEqual(51.25, afterInner.OuterRadiusPx, 1e-6);
                Assert.AreEqual((26.5 + 51.25) * 0.5, afterInner.RadiusPx, 1e-6);
                Assert.AreEqual((51.25 - 26.5) * 0.5, afterInner.HalfLength1Px, 1e-6);
                Assert.AreEqual(3.25, afterInner.HalfLength2Px, 1e-9);
                Assert.AreEqual(0.35, afterInner.StartPhiRad, 1e-9);
                Assert.AreEqual(2.1, afterInner.EndPhiRad, 1e-9);
                Assert.AreEqual(13, afterInner.CaliperCount);
                Assert.AreEqual("caliper-endpoint-edit", afterInner.Id);

                // 原地更新同一半径不产生变更事件。
                Assert.IsFalse(controller.UpdateInteraction(innerTargetDip, transform));
                Assert.AreEqual(1, events.Count);
                controller.EndInteraction();

                // 2. 拖拽外径端点至距圆心 67 px：保持内径 26.5 不变。
                Point outerEndpointDip = ToDip(transform, controller.Current, controller.Current.OuterRadiusPx, model.MidPhiRad);
                Assert.IsTrue(controller.TryBeginInteraction(outerEndpointDip, transform));
                Assert.AreEqual(CircleCaliperDragTarget.EndpointOuter, controller.ActiveDragTarget);
                Assert.IsTrue(controller.UpdateInteraction(ToDip(transform, model, 67.0, model.MidPhiRad), transform));
                CircleCaliperHandleModel afterOuter = controller.Current;
                Assert.AreEqual(2, events.Count);
                Assert.AreEqual(CircleCaliperChangedEventArgs.ReasonEndpointOuter, events[1].ChangeReason);
                Assert.AreEqual(26.5, afterOuter.InnerRadiusPx, 1e-6);
                Assert.AreEqual(67.0, afterOuter.OuterRadiusPx, 1e-6);
                Assert.AreEqual(46.75, afterOuter.RadiusPx, 1e-6);
                Assert.AreEqual(20.25, afterOuter.HalfLength1Px, 1e-6);
                Assert.AreEqual(73.5, afterOuter.CenterRowPx, 1e-9);
                Assert.AreEqual(91.25, afterOuter.CenterColumnPx, 1e-9);
                Assert.AreEqual(3.25, afterOuter.HalfLength2Px, 1e-9);
                Assert.AreEqual(0.35, afterOuter.StartPhiRad, 1e-9);
                Assert.AreEqual(2.1, afterOuter.EndPhiRad, 1e-9);
                Assert.AreEqual(13, afterOuter.CaliperCount);
                controller.EndInteraction();

                // 3. 内径端点拖过外径：钳制为外径 - 1 px，保证带厚 >= 1 px。
                Point innerReset = ToDip(transform, model, controller.Current.InnerRadiusPx, model.MidPhiRad);
                Assert.IsTrue(controller.TryBeginInteraction(innerReset, transform));
                Assert.IsTrue(controller.UpdateInteraction(ToDip(transform, model, 90.0, model.MidPhiRad), transform));
                CircleCaliperHandleModel clampedInner = controller.Current;
                Assert.AreEqual(66.0, clampedInner.InnerRadiusPx, 1e-6);
                Assert.AreEqual(67.0, clampedInner.OuterRadiusPx, 1e-6);
                Assert.AreEqual(0.5, clampedInner.HalfLength1Px, 1e-6);
                Assert.AreEqual(CircleCaliperController.MinRadialWidthPx, clampedInner.OuterRadiusPx - clampedInner.InnerRadiusPx, 1e-6);
                controller.EndInteraction();

                // 4. 内径端点拖到圆心：内径为 0。
                controller.SetCaliper(model);
                Point innerToCenter = ToDip(transform, model, model.InnerRadiusPx, model.MidPhiRad);
                Assert.IsTrue(controller.TryBeginInteraction(innerToCenter, transform));
                Assert.IsTrue(controller.UpdateInteraction(ToDip(transform, model, 0.0, model.MidPhiRad), transform));
                CircleCaliperHandleModel zeroInner = controller.Current;
                Assert.AreEqual(0.0, zeroInner.InnerRadiusPx, 1e-9);
                Assert.AreEqual(51.25, zeroInner.OuterRadiusPx, 1e-6);
                Assert.AreEqual(25.625, zeroInner.RadiusPx, 1e-6);
                Assert.AreEqual(25.625, zeroInner.HalfLength1Px, 1e-6);
                controller.EndInteraction();

                // 5. 外径端点拖过内径：钳制为内径 + 1 px。
                controller.SetCaliper(model);
                Point outerToCenter = ToDip(transform, model, model.OuterRadiusPx, model.MidPhiRad);
                Assert.IsTrue(controller.TryBeginInteraction(outerToCenter, transform));
                Assert.IsTrue(controller.UpdateInteraction(ToDip(transform, model, 0.0, model.MidPhiRad), transform));
                CircleCaliperHandleModel clampedOuter = controller.Current;
                Assert.AreEqual(model.InnerRadiusPx, clampedOuter.InnerRadiusPx, 1e-6);
                Assert.AreEqual(model.InnerRadiusPx + CircleCaliperController.MinRadialWidthPx, clampedOuter.OuterRadiusPx, 1e-6);
                Assert.AreEqual(0.5, clampedOuter.HalfLength1Px, 1e-6);
            }
        }

        [TestMethod]
        public void CircleCaliperController_BodyDrag_Requires3DipThreshold_ThenTranslatesRigidly()
        {
            CanvasViewportTransform transform = CreateTransform(200.0, 150.0, 2.0);
            CircleCaliperHandleModel model = new CircleCaliperHandleModel(
                "caliper-body",
                73.5,
                91.25,
                41.75,
                9.5,
                3.25,
                0.35,
                2.1,
                12);

            using (CircleCaliperController controller = new CircleCaliperController())
            {
                List<CircleCaliperChangedEventArgs> events = new List<CircleCaliperChangedEventArgs>();
                controller.CaliperChanged += (sender, args) => events.Add(args);
                controller.SetCaliper(model);

                Point grabDip = ToDip(transform, model, model.RadiusPx, model.MidPhiRad);
                Assert.IsTrue(controller.TryBeginInteraction(grabDip, transform));
                Assert.AreEqual(CircleCaliperDragTarget.Body, controller.ActiveDragTarget);
                Assert.IsTrue(controller.IsInteracting);
                Assert.IsFalse(controller.IsDragging, "尚未跨越 3 DIP 阈值前不得进入几何拖拽态。");

                // 2.5 DIP（< 3.0）：不得触发任何变更。
                Point belowThreshold = new Point(grabDip.X + 2.0, grabDip.Y + 1.5);
                Assert.IsFalse(controller.UpdateInteraction(belowThreshold, transform));
                Assert.AreEqual(0, events.Count);
                Assert.AreEqual(model, controller.Current);
                Assert.IsFalse(controller.IsDragging);

                // 2.99 DIP：仍不得触发。
                Assert.IsFalse(controller.UpdateInteraction(new Point(grabDip.X + 2.99, grabDip.Y), transform));
                Assert.AreEqual(0, events.Count);
                Assert.AreEqual(model, controller.Current);

                // 恰好 3.0 DIP：跨越阈值，开始整体平移（屏幕 +3 DIP X => 图像 +1.5 px 列）。
                Point atThreshold = new Point(grabDip.X + 3.0, grabDip.Y);
                Assert.IsTrue(controller.UpdateInteraction(atThreshold, transform));
                Assert.AreEqual(1, events.Count);
                Assert.AreEqual(CircleCaliperChangedEventArgs.ReasonTranslate, events[0].ChangeReason);
                Assert.IsTrue(controller.IsDragging);
                CircleCaliperHandleModel afterFirstMove = controller.Current;
                Assert.AreEqual(model.CenterRowPx, afterFirstMove.CenterRowPx, 1e-6);
                Assert.AreEqual(model.CenterColumnPx + 1.5, afterFirstMove.CenterColumnPx, 1e-6);

                // 继续移动至相对按下点 (+10 DIP, +4 DIP)：位移相对按下点累计，不复位、不跳变。
                Point further = new Point(grabDip.X + 10.0, grabDip.Y + 4.0);
                Assert.IsTrue(controller.UpdateInteraction(further, transform));
                Assert.AreEqual(2, events.Count);
                Assert.AreEqual(CircleCaliperChangedEventArgs.ReasonTranslate, events[1].ChangeReason);
                CircleCaliperHandleModel afterTranslate = controller.Current;
                Assert.AreEqual(model.CenterRowPx + 2.0, afterTranslate.CenterRowPx, 1e-6);
                Assert.AreEqual(model.CenterColumnPx + 5.0, afterTranslate.CenterColumnPx, 1e-6);

                // 整体平移必须严格保持半径/半长/半宽/起止角/采样框数量不变。
                Assert.AreEqual(model.RadiusPx, afterTranslate.RadiusPx, 1e-9);
                Assert.AreEqual(model.HalfLength1Px, afterTranslate.HalfLength1Px, 1e-9);
                Assert.AreEqual(model.HalfLength2Px, afterTranslate.HalfLength2Px, 1e-9);
                Assert.AreEqual(model.StartPhiRad, afterTranslate.StartPhiRad, 1e-9);
                Assert.AreEqual(model.EndPhiRad, afterTranslate.EndPhiRad, 1e-9);
                Assert.AreEqual(model.CaliperCount, afterTranslate.CaliperCount);
                Assert.AreEqual(model.Id, afterTranslate.Id);

                controller.EndInteraction();
                Assert.IsFalse(controller.IsInteracting);
                Assert.IsFalse(controller.IsDragging);
                Assert.IsFalse(controller.UpdateInteraction(further, transform));
                Assert.AreEqual(2, events.Count);
            }
        }

        [TestMethod]
        public void CircleCaliperController_BodyHitTest_RespectsBandRadiiAndAngleSweep()
        {
            CanvasViewportTransform transform = CreateTransform(200.0, 150.0, 2.0);
            CircleCaliperHandleModel partial = new CircleCaliperHandleModel(
                "caliper-sweep",
                73.5,
                91.25,
                41.75,
                9.5,
                3.25,
                0.35,
                2.1,
                9);
            double sweep = partial.SweepRad;
            double midPhi = partial.StartPhiRad + sweep * 0.5;

            using (CircleCaliperController controller = new CircleCaliperController())
            {
                controller.SetCaliper(partial);

                // 扇环内部中径、中值角：命中环带整体平移。
                Assert.IsTrue(controller.TryBeginInteraction(ToDip(transform, partial, partial.RadiusPx, midPhi), transform));
                Assert.AreEqual(CircleCaliperDragTarget.Body, controller.ActiveDragTarget);
                controller.EndInteraction();

                // 扇环角度范围之外（中值角 + π）：不命中。
                Assert.IsFalse(controller.TryBeginInteraction(ToDip(transform, partial, partial.RadiusPx, midPhi + Math.PI), transform));

                // 内径孔洞内（半径 20 px）：不命中。
                Assert.IsFalse(controller.TryBeginInteraction(ToDip(transform, partial, 20.0, midPhi), transform));

                // 超出外径（半径 60 px，距端点 > 9 DIP）：不命中。
                Assert.IsFalse(controller.TryBeginInteraction(ToDip(transform, partial, 60.0, midPhi), transform));

                // 整圆模型：任意角度环带内部均可命中。
                CircleCaliperHandleModel fullCircle = new CircleCaliperHandleModel("caliper-full", 73.5, 91.25, 41.75, 9.5, 3.25, 0.0, TwoPi, 16);
                controller.SetCaliper(fullCircle);
                Assert.IsTrue(controller.TryBeginInteraction(ToDip(transform, fullCircle, fullCircle.RadiusPx, 4.2), transform));
                Assert.AreEqual(CircleCaliperDragTarget.Body, controller.ActiveDragTarget);
            }
        }

        [TestMethod]
        public void CircleCaliperController_ActiveHandlePoint_TracksEndpointAndBodyHandle()
        {
            CanvasViewportTransform transform = CreateTransform(200.0, 150.0, 2.0);
            CircleCaliperHandleModel model = new CircleCaliperHandleModel(
                "caliper-handle",
                73.5,
                91.25,
                41.75,
                9.5,
                3.25,
                0.35,
                2.1,
                11);

            using (CircleCaliperController controller = new CircleCaliperController())
            {
                controller.SetCaliper(model);

                double rowPx;
                double columnPx;
                Assert.IsFalse(controller.TryGetActiveHandleImagePoint(out rowPx, out columnPx), "未交互时无活跃手柄。");

                // 拖拽外径端点时活跃手柄即外径端点。
                Assert.IsTrue(controller.TryBeginInteraction(ToDip(transform, model, model.OuterRadiusPx, model.MidPhiRad), transform));
                Assert.IsTrue(controller.TryGetActiveHandleImagePoint(out rowPx, out columnPx));
                Assert.AreEqual(model.OuterEndpointRowPx, rowPx, 1e-9);
                Assert.AreEqual(model.OuterEndpointColumnPx, columnPx, 1e-9);
                controller.EndInteraction();

                // 环带内部按下但未过阈值：无活跃手柄；跨越阈值后返回中径中值角手柄点。
                Point grabDip = ToDip(transform, model, model.RadiusPx, model.MidPhiRad);
                Assert.IsTrue(controller.TryBeginInteraction(grabDip, transform));
                Assert.IsFalse(controller.TryGetActiveHandleImagePoint(out rowPx, out columnPx));
                Assert.IsFalse(controller.UpdateInteraction(new Point(grabDip.X + 1.0, grabDip.Y), transform));
                Assert.IsFalse(controller.TryGetActiveHandleImagePoint(out rowPx, out columnPx));
                Assert.IsTrue(controller.UpdateInteraction(new Point(grabDip.X + 4.0, grabDip.Y), transform));
                Assert.IsTrue(controller.TryGetActiveHandleImagePoint(out rowPx, out columnPx));
                CircleCaliperHandleModel translated = controller.Current;
                double midPhi = translated.MidPhiRad;
                Assert.AreEqual(translated.CenterRowPx + translated.RadiusPx * Math.Sin(midPhi), rowPx, 1e-6);
                Assert.AreEqual(translated.CenterColumnPx + translated.RadiusPx * Math.Cos(midPhi), columnPx, 1e-6);
            }
        }

        [TestMethod]
        public void CircleCaliperController_ProgrammaticEdit_RaisesProgrammaticReason_AndSetCaliperStaysSilent()
        {
            CircleCaliperHandleModel model = new CircleCaliperHandleModel("caliper-prog", 73.5, 91.25, 41.75, 9.5, 3.25, 0.35, 2.1, 12);
            using (CircleCaliperController controller = new CircleCaliperController())
            {
                List<CircleCaliperChangedEventArgs> events = new List<CircleCaliperChangedEventArgs>();
                controller.CaliperChanged += (sender, args) => events.Add(args);

                controller.SetCaliper(model);
                Assert.AreEqual(0, events.Count);
                Assert.AreSame(model, controller.GetCaliper());

                Assert.IsFalse(controller.TryApplyProgrammaticEdit(model), "相同模型不触发事件。");
                Assert.AreEqual(0, events.Count);

                CircleCaliperHandleModel moved = model.WithCenter(76.0, 94.0);
                Assert.IsTrue(controller.TryApplyProgrammaticEdit(moved));
                Assert.AreEqual(1, events.Count);
                Assert.AreEqual(CircleCaliperChangedEventArgs.ReasonProgrammatic, events[0].ChangeReason);
                Assert.AreSame(moved, events[0].Caliper);
                Assert.AreSame(moved, controller.Current);

                controller.ClearCaliper();
                Assert.IsFalse(controller.HasCaliper);
                Assert.IsNull(controller.GetCaliper());
                Assert.AreEqual(1, events.Count);
                Assert.ThrowsException<ArgumentNullException>(() => controller.TryApplyProgrammaticEdit(null));
            }
        }

        // ============================ 文本标注避让与松手恢复 ============================

        [TestMethod]
        public void OverlayTextAvoidance_CollidingText_ShiftsOutWithAtLeast14DipClearance()
        {
            Size textSize = new Size(80.0, 24.0);

            // 手柄位于文本右侧 10 DIP：需沿 -X 把文本推离 4 DIP（+ 安全裕量）。
            Point anchor = new Point(100.0, 100.0);
            Point rightHandle = new Point(190.0, 112.0);
            bool shifted;
            Point avoided = OverlayTextAvoidance.ComputeAvoidedPosition(anchor, textSize, rightHandle, out shifted);
            Assert.IsTrue(shifted);
            Assert.AreEqual(100.0, avoided.Y, 1e-9);
            Assert.AreEqual(96.0, avoided.X, 1e-4);
            Assert.IsTrue(OverlayTextAvoidance.DistanceFromPointToRect(rightHandle, new Rect(avoided, textSize)) >= OverlayTextAvoidance.MinClearanceDip - 1e-9);
            Assert.IsTrue(OverlayTextAvoidance.DistanceFromPointToRect(rightHandle, new Rect(avoided, textSize)) < OverlayTextAvoidance.MinClearanceDip + 1e-3);

            // 手柄位于文本内部：沿最近边界方向整体推开，净距 >= 14 DIP。
            Point insideHandle = new Point(120.0, 108.0);
            Point avoidedInside = OverlayTextAvoidance.ComputeAvoidedPosition(anchor, textSize, insideHandle, out shifted);
            Assert.IsTrue(shifted);
            Assert.IsTrue(avoidedInside.X != anchor.X || avoidedInside.Y != anchor.Y);
            double insideClearance = OverlayTextAvoidance.DistanceFromPointToRect(insideHandle, new Rect(avoidedInside, textSize));
            Assert.IsTrue(insideClearance >= OverlayTextAvoidance.MinClearanceDip - 1e-9, "内部碰撞推开后净距不足：" + insideClearance);
            Assert.IsTrue(insideClearance < OverlayTextAvoidance.MinClearanceDip + 1e-3);

            // 手柄位于左上角斜外侧：沿对角方向推开（3-4-5 斜边）。
            Point cornerHandle = new Point(97.0, 96.0);
            Point avoidedCorner = OverlayTextAvoidance.ComputeAvoidedPosition(anchor, textSize, cornerHandle, out shifted);
            Assert.IsTrue(shifted);
            Assert.AreEqual(105.4, avoidedCorner.X, 1e-4);
            Assert.AreEqual(107.2, avoidedCorner.Y, 1e-4);
            double cornerClearance = OverlayTextAvoidance.DistanceFromPointToRect(cornerHandle, new Rect(avoidedCorner, textSize));
            Assert.IsTrue(cornerClearance >= OverlayTextAvoidance.MinClearanceDip - 1e-9);

            // 手柄距文本边界 14.5 DIP：无需避让，锚点原样保持。
            Point safeHandle = new Point(194.5, 112.0);
            Point unchanged = OverlayTextAvoidance.ComputeAvoidedPosition(anchor, textSize, safeHandle, out shifted);
            Assert.IsFalse(shifted);
            Assert.AreEqual(anchor, unchanged);

            // 恰好 14 DIP：满足最小净距，无需避让。
            Point exactHandle = new Point(194.0, 112.0);
            Point exact = OverlayTextAvoidance.ComputeAvoidedPosition(anchor, textSize, exactHandle, out shifted);
            Assert.IsFalse(shifted);
            Assert.AreEqual(anchor, exact);
        }

        [TestMethod]
        public void OverlayTextAvoidance_MultipleHandlesAndEmptyHandles_RestoresOriginalAnchorOnRelease()
        {
            Point anchor = new Point(100.0, 100.0);
            Size textSize = new Size(80.0, 24.0);

            // 松手场景：无活跃手柄时锚点必须原样恢复（不产生任何偏移）。
            bool shifted;
            Point restored = OverlayTextAvoidance.ComputeAvoidedPosition(anchor, textSize, new Point[0], out shifted);
            Assert.IsFalse(shifted);
            Assert.AreEqual(anchor, restored);
            Point nullHandles = OverlayTextAvoidance.ComputeAvoidedPosition(anchor, textSize, (IReadOnlyList<Point>)null, out shifted);
            Assert.IsFalse(shifted);
            Assert.AreEqual(anchor, nullHandles);

            // 两个同时碰撞的手柄：最终锚点必须同时避开两者（净距均 >= 14 DIP）。
            Point[] handles = { new Point(120.0, 108.0), new Point(185.0, 112.0) };
            Point avoided = OverlayTextAvoidance.ComputeAvoidedPosition(anchor, textSize, handles, out shifted);
            Assert.IsTrue(shifted);
            Rect finalRect = new Rect(avoided, textSize);
            for (int i = 0; i < handles.Length; i++)
            {
                double clearance = OverlayTextAvoidance.DistanceFromPointToRect(handles[i], finalRect);
                Assert.IsTrue(clearance >= OverlayTextAvoidance.MinClearanceDip - 1e-9, "手柄 " + i + " 净距不足：" + clearance);
            }
        }

        [TestMethod]
        public void OverlayTextAvoidance_EstimateTextSizeDip_AndValidation_BehavePredictably()
        {
            Size ascii = OverlayTextAvoidance.EstimateTextSizeDip("AB", 12.0);
            Size wide = OverlayTextAvoidance.EstimateTextSizeDip("测试", 12.0);
            Assert.IsTrue(ascii.Width > 0.0 && ascii.Height > 0.0);
            Assert.IsTrue(wide.Width > ascii.Width, "全角字符估算宽度应大于半角字符。");
            Assert.AreEqual(12.0 * 96.0 / 72.0 * 1.32, wide.Height, 1e-9);

            Size fallback = OverlayTextAvoidance.EstimateTextSizeDip(null, double.NaN);
            Assert.IsTrue(fallback.Width > 0.0 && fallback.Height > 0.0);

            Assert.AreEqual(0.0, OverlayTextAvoidance.DistanceFromPointToRect(new Point(50.0, 50.0), new Rect(10.0, 10.0, 80.0, 40.0)), 1e-9);
            Assert.AreEqual(5.0, OverlayTextAvoidance.DistanceFromPointToRect(new Point(95.0, 20.0), new Rect(10.0, 10.0, 80.0, 40.0)), 1e-9);

            bool shifted;
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => OverlayTextAvoidance.ComputeAvoidedPosition(new Point(1.0, 1.0), new Size(10.0, 10.0), new Point(2.0, 2.0), -1.0, out shifted));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => OverlayTextAvoidance.ComputeAvoidedPosition(new Point(1.0, 1.0), new Size(10.0, 10.0), new Point(2.0, 2.0), double.NaN, out shifted));
        }

        // ============================ ROI 活跃手柄角色解析（拖动期文本避让共用） ============================

        [TestMethod]
        public void VisionCanvasControl_FindActiveRoiHandleRole_MatchesControllerHandlePriority()
        {
            CanvasViewportTransform transform = CreateTransform(200.0, 150.0, 2.0);
            Rectangle1RoiShape rect = new Rectangle1RoiShape("rect1", 20.0, 30.0, 100.0, 150.0);

            Point topRightDip;
            Assert.IsTrue(transform.TryImageToDip(rect.Row1Px, rect.Column2Px, out topRightDip));
            Assert.AreEqual(RoiHandleRole.Rect1TopRight, VisionCanvasControl.FindActiveRoiHandleRole(rect, topRightDip, transform));

            Point centerDip;
            Assert.IsTrue(transform.TryImageToDip((rect.Row1Px + rect.Row2Px) * 0.5, (rect.Column1Px + rect.Column2Px) * 0.5, out centerDip));
            Assert.AreEqual(RoiHandleRole.MoveBody, VisionCanvasControl.FindActiveRoiHandleRole(rect, centerDip, transform));

            CircleRoiShape circle = new CircleRoiShape("circle", 60.0, 80.0, 25.0);
            Point radiusHandleDip;
            Assert.IsTrue(transform.TryImageToDip(circle.CenterRowPx, circle.CenterColumnPx + circle.RadiusPx, out radiusHandleDip));
            Assert.AreEqual(RoiHandleRole.CircleRadius, VisionCanvasControl.FindActiveRoiHandleRole(circle, radiusHandleDip, transform));

            PointRoiShape point = new PointRoiShape("point", 60.0, 80.0);
            Point pointDip;
            Assert.IsTrue(transform.TryImageToDip(point.RowPx, point.ColumnPx, out pointDip));
            Assert.AreEqual(RoiHandleRole.PointAnchor, VisionCanvasControl.FindActiveRoiHandleRole(point, new Point(pointDip.X + 2.0, pointDip.Y - 2.0), transform));

            Assert.AreEqual(RoiHandleRole.None, VisionCanvasControl.FindActiveRoiHandleRole(null, pointDip, transform));
            Assert.AreEqual(RoiHandleRole.None, VisionCanvasControl.FindActiveRoiHandleRole(point, pointDip, null));
        }

        // ============================ 真实 WPF STA 画布集成测试 ============================

        [TestMethod]
        public void VisionCanvasControl_OverlayRenderOptions_TogglesVisibilityAndStyle_OnlyRedrawsWithoutReplacingFrame()
        {
            WpfStaTestHelper.RunOnSta(() =>
            {
                OverlayShapeDescriptor[] overlays =
                {
                    new OverlayShapeDescriptor(
                        OverlayLayer.ResultContour,
                        "#00FF7F",
                        2.0,
                        new CircleRoiShape("contour-ok", 75.0, 100.0, 35.0))
                };

                using (VisionFrameSnapshot snapshot = WpfStaTestHelper.CreateConstantSnapshot(200, 150, 90, "OverlayOptions", overlays))
                {
                    VisionCanvasControl canvas = new VisionCanvasControl();
                    Window host = WpfStaTestHelper.CreateTestHostWindow(canvas, 400, 300);
                    try
                    {
                        host.Show();
                        Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.IsHalconInitialized, 5000));

                        canvas.SetFrame(snapshot, takeOwnership: false);
                        WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);
                        Assert.IsTrue(canvas.HasFrame);

                        int roiChangedCount = 0;
                        int caliperChangedCount = 0;
                        canvas.RoiChanged += (sender, args) => roiChangedCount++;
                        canvas.CircleCaliperChanged += (sender, args) => caliperChangedCount++;

                        PixelBuffer baseline = RenderPixels(canvas);
                        Assert.IsTrue(CountPixels(baseline, IsGreenStroke) > 20, "基线应渲染出 OK 绿色结果轮廓。");

                        // 隐藏结果轮廓图层：仅重绘，帧快照引用与有效性零变化，且不触发任何几何变更事件。
                        canvas.OverlayRenderOptions = CanvasOverlayRenderOptions.Default
                            .WithLayerVisibility(OverlayLayer.ResultContour, false);
                        WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);

                        Assert.AreSame(snapshot, canvas.FrameSnapshot);
                        Assert.IsTrue(canvas.HasFrame);
                        Assert.IsTrue(snapshot.Image.IsInitialized());
                        Assert.AreEqual(0, roiChangedCount);
                        Assert.AreEqual(0, caliperChangedCount);

                        PixelBuffer hidden = RenderPixels(canvas);
                        Assert.AreEqual(0, CountPixels(hidden, IsGreenStroke), "隐藏后不得再出现 OK 绿色结果轮廓。");

                        // 恢复显示并覆写为红色、加粗线宽。
                        canvas.SetLayerVisibility(OverlayLayer.ResultContour, true);
                        WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);
                        PixelBuffer visibleAgain = RenderPixels(canvas);
                        Assert.IsTrue(CountPixels(visibleAgain, IsGreenStroke) > 20, "恢复显示后应重新出现绿色结果轮廓。");

                        canvas.SetLayerStyleOverride(
                            OverlayLayer.ResultContour,
                            new OverlayLayerStyleOverride(colorHexOverride: "#FF0000", lineWidthPxOverride: 5.0));
                        WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);
                        PixelBuffer redStyled = RenderPixels(canvas);
                        int redCount = CountPixels(redStyled, IsRedStroke);
                        int greenCount = CountPixels(redStyled, IsGreenStroke);
                        Assert.IsTrue(redCount > 20, "颜色覆写为红色后应绘制红色轮廓，实测像素：" + redCount);
                        Assert.AreEqual(0, greenCount, "颜色覆写后不得残留原绿色轮廓。");
                        Assert.IsTrue(redCount > CountPixels(baseline, IsGreenStroke), "线宽覆写加粗后红色像素应多于默认线宽。");

                        // 清除样式覆写：回到默认 OK 语义色。
                        canvas.SetLayerStyleOverride(OverlayLayer.ResultContour, null);
                        WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);
                        PixelBuffer cleared = RenderPixels(canvas);
                        Assert.IsTrue(CountPixels(cleared, IsGreenStroke) > 20);
                        Assert.AreEqual(0, CountPixels(cleared, IsRedStroke));

                        // OK/NG 语义色覆写：ResultContour 的默认 OK 绿色描述符映射为用户指定色。
                        canvas.OverlayRenderOptions = CanvasOverlayRenderOptions.Default.WithSemanticColors("#FF00FF", "#FF4500");
                        WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);
                        PixelBuffer magenta = RenderPixels(canvas);
                        Assert.IsTrue(CountPixels(magenta, IsMagentaStroke) > 20, "OK 语义色应映射为品红。");
                        Assert.AreEqual(0, CountPixels(magenta, IsGreenStroke));

                        Assert.AreSame(snapshot, canvas.FrameSnapshot, "全部显示配置变更均不得替换画布帧快照。");
                        Assert.AreEqual(0, roiChangedCount);
                        Assert.AreEqual(0, caliperChangedCount);
                    }
                    finally
                    {
                        host.Close();
                    }
                }
            });
        }

        [TestMethod]
        public void VisionCanvasControl_CircleCaliper_SetGetClear_DrawsBandFramesEndpoints_AndForwardsChangedEvent()
        {
            WpfStaTestHelper.RunOnSta(() =>
            {
                using (VisionFrameSnapshot snapshot = WpfStaTestHelper.CreateConstantSnapshot(240, 180, 90, "CaliperRender"))
                {
                    VisionCanvasControl canvas = new VisionCanvasControl();
                    Window host = WpfStaTestHelper.CreateTestHostWindow(canvas, 480, 360);
                    try
                    {
                        host.Show();
                        Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.IsHalconInitialized, 5000));

                        canvas.SetFrame(snapshot, takeOwnership: false);
                        WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);
                        Assert.IsTrue(canvas.HasFrame);

                        CircleCaliperHandleModel model = new CircleCaliperHandleModel(
                            "caliper-render",
                            96.0,
                            120.0,
                            40.0,
                            12.0,
                            5.0,
                            0.5,
                            2.5,
                            9);

                        List<CircleCaliperChangedEventArgs> events = new List<CircleCaliperChangedEventArgs>();
                        canvas.CircleCaliperChanged += (sender, args) => events.Add(args);

                        canvas.SetCircleCaliper(model);
                        WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);
                        Assert.AreEqual(model, canvas.GetCircleCaliper());
                        Assert.AreEqual(0, events.Count, "程序化 SetCircleCaliper 为静默推送，不得回环触发事件。");

                        PixelBuffer rendered = RenderPixels(canvas);
                        Assert.IsTrue(CountPixels(rendered, IsCaliperYellow) > 10, "应绘制黄色扇环带与端点手柄。");
                        Assert.IsTrue(CountPixels(rendered, IsCaliperBlue) > 10, "应绘制蓝色卡尺采样框。");
                        Assert.IsTrue(CountPixels(rendered, IsNearWhite) > 10, "应绘制白色端点手柄。");

                        Point outerEndpointDip;
                        Assert.IsTrue(canvas.TryImageToDip(model.OuterEndpointRowPx, model.OuterEndpointColumnPx, out outerEndpointDip));
                        byte[] outerCenterPixel = rendered.ReadPixel((int)Math.Round(outerEndpointDip.X), (int)Math.Round(outerEndpointDip.Y));
                        Assert.IsTrue(outerCenterPixel[2] > 200 && outerCenterPixel[1] > 200 && outerCenterPixel[0] > 200,
                            "外径端点中心应为白色实心手柄。");

                        // 隐藏圆卡尺相关的两个图层：卡尺全部元素隐藏。
                        canvas.SetLayerVisibility(OverlayLayer.SearchRoi, false);
                        canvas.SetLayerVisibility(OverlayLayer.Caliper, false);
                        WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);
                        PixelBuffer hidden = RenderPixels(canvas);
                        Assert.AreEqual(0, CountPixels(hidden, IsCaliperYellow), "隐藏 SearchRoi + Caliper 图层后不得残留黄色卡尺线。");
                        Assert.AreEqual(0, CountPixels(hidden, IsCaliperBlue), "隐藏后不得残留蓝色采样框。");
                        Assert.AreEqual(0, CountPixels(hidden, IsNearWhite), "隐藏后不得残留白色端点手柄。");

                        // 恢复显示。
                        canvas.SetLayerVisibility(OverlayLayer.SearchRoi, true);
                        canvas.SetLayerVisibility(OverlayLayer.Caliper, true);
                        WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);
                        PixelBuffer shownAgain = RenderPixels(canvas);
                        Assert.IsTrue(CountPixels(shownAgain, IsCaliperBlue) > 10);
                        Assert.IsTrue(CountPixels(shownAgain, IsNearWhite) > 10);

                        // 程序化编辑事件转发（reason = programmatic）。
                        CircleCaliperHandleModel moved = model.WithCenter(model.CenterRowPx + 4.0, model.CenterColumnPx - 3.0);
                        Assert.IsTrue(canvas.CircleCaliperController.TryApplyProgrammaticEdit(moved));
                        Assert.AreEqual(1, events.Count);
                        Assert.AreEqual(CircleCaliperChangedEventArgs.ReasonProgrammatic, events[0].ChangeReason);
                        Assert.AreSame(moved, events[0].Caliper);
                        Assert.AreEqual(moved, canvas.GetCircleCaliper());
                        WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);

                        // 清空后模型为 null 且画布不再绘制卡尺。
                        canvas.ClearCircleCaliper();
                        WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);
                        Assert.IsNull(canvas.GetCircleCaliper());
                        Assert.AreEqual(1, events.Count, "ClearCircleCaliper 不得触发变更事件。");
                        PixelBuffer cleared = RenderPixels(canvas);
                        Assert.AreEqual(0, CountPixels(cleared, IsCaliperYellow));
                        Assert.AreEqual(0, CountPixels(cleared, IsCaliperBlue));
                        Assert.AreEqual(0, CountPixels(cleared, IsNearWhite));

                        // null 推送到 SetCircleCaliper 等价于清空，不抛异常。
                        canvas.SetCircleCaliper(model);
                        canvas.SetCircleCaliper(null);
                        Assert.IsNull(canvas.GetCircleCaliper());
                    }
                    finally
                    {
                        host.Close();
                    }
                }
            });
        }

        [TestMethod]
        public void VisionCanvasControl_TextAvoidanceDuringEndpointDrag_ShiftsCollidingTextAndRestoresOnRelease()
        {
            WpfStaTestHelper.RunOnSta(() =>
            {
                const int imageWidth = 240;
                const int imageHeight = 180;
                VisionCanvasControl canvas = new VisionCanvasControl();
                Window host = WpfStaTestHelper.CreateTestHostWindow(canvas, 480, 360);
                try
                {
                    host.Show();
                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(host.Dispatcher, () => canvas.IsHalconInitialized, 5000));

                    Size viewport = new Size(canvas.DrawingSurface.ActualWidth, canvas.DrawingSurface.ActualHeight);
                    CanvasViewportTransform transform = new CanvasViewportTransform(
                        CanvasViewportTransform.ComputeFitImagePart(imageWidth, imageHeight, viewport),
                        viewport);

                    CircleCaliperHandleModel model = new CircleCaliperHandleModel(
                        "caliper-text",
                        120.0,
                        120.0,
                        50.0,
                        10.0,
                        5.0,
                        0.0,
                        TwoPi,
                        12);

                    Point outerEndpointDip;
                    Point centerDip;
                    Assert.IsTrue(transform.TryImageToDip(model.OuterEndpointRowPx, model.OuterEndpointColumnPx, out outerEndpointDip));
                    Assert.IsTrue(transform.TryImageToDip(model.CenterRowPx, model.CenterColumnPx, out centerDip));

                    // 将文本锚点放在外径端点附近，使文本包围盒与端点手柄碰撞。
                    Size textSizeDip = OverlayTextAvoidance.EstimateTextSizeDip("88888888", 20.0);
                    Point anchorDip = new Point(
                        outerEndpointDip.X - textSizeDip.Width * 0.35,
                        outerEndpointDip.Y - textSizeDip.Height * 0.5);
                    double textRowPx;
                    double textColPx;
                    Assert.IsTrue(transform.TryDipToImage(anchorDip, out textRowPx, out textColPx));

                    OverlayTextDescriptor[] texts =
                    {
                        new OverlayTextDescriptor(textRowPx, textColPx, "88888888", "#FFFF0000", 20.0)
                    };

                    using (VisionFrameSnapshot snapshot = WpfStaTestHelper.CreateConstantSnapshot(imageWidth, imageHeight, 90, "TextAvoid", null, texts))
                    {
                        canvas.SetFrame(snapshot, takeOwnership: false);
                        WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);
                        Assert.IsTrue(canvas.HasFrame);

                        canvas.SetCircleCaliper(model);
                        WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);
                        Assert.AreEqual(0, canvas.LastActiveHandlePointsDip.Count, "未拖拽时不应启用文本避让。");

                        // 基线：原锚点附近的红色文本像素可见。
                        PixelBuffer baseline = RenderPixels(canvas);
                        int baselineRedNearEndpoint = CountPixelsInDisk(baseline, outerEndpointDip, 10.5, IsRedStroke);
                        Assert.IsTrue(baselineRedNearEndpoint > 5, "基线在端点邻域应可见红色文本，实测像素：" + baselineRedNearEndpoint);

                        // 直接驱动画布内置圆卡尺控制器：沿外径方向拖拽外径端点 1 DIP（几何发生真实变更，触发事件与重绘）。
                        Assert.IsTrue(canvas.CircleCaliperController.TryBeginInteraction(outerEndpointDip, transform));
                        Assert.AreEqual(CircleCaliperDragTarget.EndpointOuter, canvas.CircleCaliperController.ActiveDragTarget);

                        // 用图像像素坐标构造“沿外径方向外移 1 DIP”的指针位置，避免依赖 DIP 比例换算误差。
                        double scale = viewport.Width / transform.ImagePart.Width;
                        double movedRadiusPx = model.OuterRadiusPx + 1.0 / scale;
                        double movedRowPx = model.CenterRowPx + movedRadiusPx * Math.Sin(model.MidPhiRad);
                        double movedColumnPx = model.CenterColumnPx + movedRadiusPx * Math.Cos(model.MidPhiRad);
                        Point movedDip;
                        Assert.IsTrue(canvas.TryImageToDip(movedRowPx, movedColumnPx, out movedDip));
                        Assert.IsTrue(canvas.CircleCaliperController.UpdateInteraction(movedDip, transform));
                        WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);
                        Assert.IsTrue(centerDip.X != outerEndpointDip.X || centerDip.Y != outerEndpointDip.Y);

                        Assert.AreEqual(1, canvas.LastActiveHandlePointsDip.Count, "拖拽端点期间应存在 1 个活跃手柄用于文本避让。");
                        PixelBuffer duringDrag = RenderPixels(canvas);
                        int duringDragRedNearOriginalEndpoint = CountPixelsInDisk(duringDrag, outerEndpointDip, 10.5, IsRedStroke);
                        Assert.AreEqual(0, duringDragRedNearOriginalEndpoint, "拖拽期间文本应被移出端点禁区，原位置不得残留红色文本像素。");

                        // 松手：活跃手柄清空，画布重绘后文本恢复原始锚点。
                        canvas.CircleCaliperController.EndInteraction();
                        canvas.SetLayerStyleOverride(OverlayLayer.Annotation, new OverlayLayerStyleOverride(fontSizePtOverride: 20.0));
                        WpfStaTestHelper.PumpEventsOnce(host.Dispatcher);
                        Assert.AreEqual(0, canvas.LastActiveHandlePointsDip.Count, "松手后活跃手柄应清空。");

                        PixelBuffer afterRelease = RenderPixels(canvas);
                        int restoredRedNearEndpoint = CountPixelsInDisk(afterRelease, outerEndpointDip, 10.5, IsRedStroke);
                        Assert.IsTrue(restoredRedNearEndpoint > 5, "松手后文本应恢复原始锚点，实测像素：" + restoredRedNearEndpoint);
                    }
                }
                finally
                {
                    host.Close();
                }
            });
        }

        // ============================ 辅助方法 ============================

        private static CanvasViewportTransform CreateTransform(double imageWidthPx, double imageHeightPx, double scaleDipPerPx)
        {
            return new CanvasViewportTransform(
                new Rect(0.0, 0.0, imageWidthPx, imageHeightPx),
                new Size(imageWidthPx * scaleDipPerPx, imageHeightPx * scaleDipPerPx));
        }

        private static Point ToDip(CanvasViewportTransform transform, CircleCaliperHandleModel model, double radiusPx, double phiRad)
        {
            double rowPx = model.CenterRowPx + radiusPx * Math.Sin(phiRad);
            double columnPx = model.CenterColumnPx + radiusPx * Math.Cos(phiRad);
            Point dip;
            if (!transform.TryImageToDip(rowPx, columnPx, out dip))
            {
                throw new InvalidOperationException("测试坐标映射失败。");
            }

            return dip;
        }

        private static void AssertEndpointsMatchPolar(CircleCaliperHandleModel model)
        {
            double midPhi = (model.StartPhiRad + model.EndPhiRad) * 0.5;
            Assert.AreEqual(model.CenterRowPx + model.InnerRadiusPx * Math.Sin(midPhi), model.InnerEndpointRowPx, 1e-9);
            Assert.AreEqual(model.CenterColumnPx + model.InnerRadiusPx * Math.Cos(midPhi), model.InnerEndpointColumnPx, 1e-9);
            Assert.AreEqual(model.CenterRowPx + model.OuterRadiusPx * Math.Sin(midPhi), model.OuterEndpointRowPx, 1e-9);
            Assert.AreEqual(model.CenterColumnPx + model.OuterRadiusPx * Math.Cos(midPhi), model.OuterEndpointColumnPx, 1e-9);
        }

        private sealed class PixelBuffer
        {
            public PixelBuffer(int width, int height, byte[] pixels)
            {
                Width = width;
                Height = height;
                Pixels = pixels;
            }

            public int Width { get; }

            public int Height { get; }

            public byte[] Pixels { get; }

            public byte[] ReadPixel(int x, int y)
            {
                int offset = y * (Width * 4) + x * 4;
                return new[] { Pixels[offset], Pixels[offset + 1], Pixels[offset + 2], Pixels[offset + 3] };
            }
        }

        private static PixelBuffer RenderPixels(VisionCanvasControl canvas)
        {
            RenderTargetBitmap bitmap = canvas.DrawingSurface.RenderToBitmap();
            int width = bitmap.PixelWidth;
            int height = bitmap.PixelHeight;
            int stride = width * 4;
            byte[] pixels = new byte[stride * height];
            bitmap.CopyPixels(pixels, stride, 0);
            return new PixelBuffer(width, height, pixels);
        }

        private static int CountPixels(PixelBuffer buffer, Func<int, int, int, bool> predicate)
        {
            int stride = buffer.Width * 4;
            int count = 0;
            for (int y = 0; y < buffer.Height; y++)
            {
                int rowOffset = y * stride;
                for (int x = 0; x < buffer.Width; x++)
                {
                    int offset = rowOffset + x * 4;
                    byte b = buffer.Pixels[offset];
                    byte g = buffer.Pixels[offset + 1];
                    byte r = buffer.Pixels[offset + 2];
                    byte a = buffer.Pixels[offset + 3];
                    if (a > 0 && predicate(r, g, b))
                    {
                        count++;
                    }
                }
            }

            return count;
        }

        private static int CountPixelsInDisk(PixelBuffer buffer, Point centerDip, double radiusDip, Func<int, int, int, bool> predicate)
        {
            int stride = buffer.Width * 4;
            int x0 = Math.Max(0, (int)Math.Floor(centerDip.X - radiusDip));
            int x1 = Math.Min(buffer.Width - 1, (int)Math.Ceiling(centerDip.X + radiusDip));
            int y0 = Math.Max(0, (int)Math.Floor(centerDip.Y - radiusDip));
            int y1 = Math.Min(buffer.Height - 1, (int)Math.Ceiling(centerDip.Y + radiusDip));
            double radiusSq = radiusDip * radiusDip;
            int count = 0;
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    double dx = x + 0.5 - centerDip.X;
                    double dy = y + 0.5 - centerDip.Y;
                    if (dx * dx + dy * dy > radiusSq)
                    {
                        continue;
                    }

                    int offset = y * stride + x * 4;
                    if (buffer.Pixels[offset + 3] > 0
                        && predicate(buffer.Pixels[offset + 2], buffer.Pixels[offset + 1], buffer.Pixels[offset]))
                    {
                        count++;
                    }
                }
            }

            return count;
        }

        private static bool IsGreenStroke(int r, int g, int b)
        {
            return g > 170 && r < 110 && b > 60 && b < 200;
        }

        private static bool IsRedStroke(int r, int g, int b)
        {
            return r > 190 && g < 90 && b < 90;
        }

        private static bool IsMagentaStroke(int r, int g, int b)
        {
            return r > 200 && b > 200 && g < 90;
        }

        private static bool IsCaliperYellow(int r, int g, int b)
        {
            return r > 180 && g > 140 && b < 120;
        }

        private static bool IsCaliperBlue(int r, int g, int b)
        {
            return b > 190 && g > 130 && r < 130;
        }

        private static bool IsNearWhite(int r, int g, int b)
        {
            return r > 225 && g > 225 && b > 225;
        }
    }
}
