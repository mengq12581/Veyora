using System;
using System.Collections.Generic;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core.Geometry;
using Veyora.Core.Overlay;
using Veyora.Core.Roi;

namespace Veyora.Tests.Core
{
    /// <summary>
    /// 验证无界面叠加描述符契约与参数边界校验。
    /// </summary>
    [TestClass]
    public sealed class OverlayDescriptorTests
    {
        [TestMethod]
        public void OverlayLayer_HasStableEnumValues()
        {
            Assert.AreEqual(0, (int)OverlayLayer.SearchRoi);
            Assert.AreEqual(1, (int)OverlayLayer.Caliper);
            Assert.AreEqual(2, (int)OverlayLayer.FeaturePoint);
            Assert.AreEqual(3, (int)OverlayLayer.ResultContour);
            Assert.AreEqual(4, (int)OverlayLayer.ReferenceDatum);
            Assert.AreEqual(5, (int)OverlayLayer.Annotation);
            Assert.AreEqual(6, Enum.GetValues(typeof(OverlayLayer)).Length);
        }

        [TestMethod]
        public void ShapeDescriptor_ExposesAllPropertiesAndDefensivelyCopiesPolyline()
        {
            CircleRoiShape geometry = new CircleRoiShape("roi-circle", 240.0, 320.0, 83.0);
            ImageCoordinate[] points =
            {
                new ImageCoordinate(1.0, 2.0),
                new ImageCoordinate(3.0, 4.0)
            };

            OverlayShapeDescriptor descriptor = new OverlayShapeDescriptor(
                OverlayLayer.ResultContour, "#00FF7F", 2.5, geometry, points);

            points[0] = new ImageCoordinate(99.0, 99.0);
            Assert.AreEqual(OverlayLayer.ResultContour, descriptor.Layer);
            Assert.AreEqual("#00FF7F", descriptor.ColorHex);
            Assert.AreEqual(2.5, descriptor.LineWidthPx, 1e-12);
            Assert.AreSame(geometry, descriptor.Geometry);
            Assert.AreEqual(2, descriptor.PolylinePointsPx.Count);
            Assert.AreEqual(1.0, descriptor.PolylinePointsPx[0].RowPx, 1e-12);
            Assert.AreEqual(2.0, descriptor.PolylinePointsPx[0].ColumnPx, 1e-12);
            Assert.AreEqual(3.0, descriptor.PolylinePointsPx[1].RowPx, 1e-12);
            Assert.AreEqual(4.0, descriptor.PolylinePointsPx[1].ColumnPx, 1e-12);
        }

        [TestMethod]
        public void ShapeDescriptor_AllowsPolylineOnlyWithoutGeometry()
        {
            OverlayShapeDescriptor descriptor = new OverlayShapeDescriptor(
                OverlayLayer.FeaturePoint,
                "#00FFFF",
                1.0,
                null,
                new List<ImageCoordinate> { new ImageCoordinate(10.0, 20.0) });

            Assert.IsNull(descriptor.Geometry);
            Assert.AreEqual(1, descriptor.PolylinePointsPx.Count);
            Assert.AreEqual(10.0, descriptor.PolylinePointsPx[0].RowPx, 1e-12);
        }

        [TestMethod]
        public void ShapeDescriptor_RejectsNonFinitePolylinePoints()
        {
            RoiShape geometry = new PointRoiShape("roi-point", 5.0, 6.0);

            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new OverlayShapeDescriptor(
                OverlayLayer.FeaturePoint,
                "#00FFFF",
                1.0,
                null,
                new[] { new ImageCoordinate(10.0, 20.0), new ImageCoordinate(double.NaN, 30.0) }));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new OverlayShapeDescriptor(
                OverlayLayer.FeaturePoint,
                "#00FFFF",
                1.0,
                geometry,
                new[] { new ImageCoordinate(10.0, double.PositiveInfinity) }));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new OverlayShapeDescriptor(
                OverlayLayer.FeaturePoint,
                "#00FFFF",
                1.0,
                null,
                new List<ImageCoordinate> { new ImageCoordinate(double.NegativeInfinity, 20.0) }));
        }

        [TestMethod]
        public void ShapeDescriptor_AllowsGeometryWithoutPolyline()
        {
            RoiShape geometry = new PointRoiShape("roi-point", 5.0, 6.0);

            OverlayShapeDescriptor descriptor = new OverlayShapeDescriptor(
                OverlayLayer.ReferenceDatum, "#FF4500", 1.5, geometry);

            Assert.AreSame(geometry, descriptor.Geometry);
            Assert.AreEqual(0, descriptor.PolylinePointsPx.Count);
        }

        [TestMethod]
        public void ShapeDescriptor_RejectsMissingGeometryAndPolyline()
        {
            Assert.ThrowsException<ArgumentException>(() => new OverlayShapeDescriptor(
                OverlayLayer.SearchRoi, "#00FF7F", 1.0, null, null));
            Assert.ThrowsException<ArgumentException>(() => new OverlayShapeDescriptor(
                OverlayLayer.SearchRoi, "#00FF7F", 1.0, null, new ImageCoordinate[0]));
        }

        [TestMethod]
        public void ShapeDescriptor_RejectsInvalidColorHex()
        {
            RoiShape geometry = new PointRoiShape("roi-point", 5.0, 6.0);
            string[] invalidColors = { null, string.Empty, "   ", "00FF7F", "#FFF", "#GGGGGG", "#1234567", "#123456789" };
            foreach (string color in invalidColors)
            {
                Assert.ThrowsException<ArgumentException>(
                    () => new OverlayShapeDescriptor(OverlayLayer.SearchRoi, color, 1.0, geometry));
            }
        }

        [TestMethod]
        public void ShapeDescriptor_AcceptsArgbColorHex()
        {
            RoiShape geometry = new PointRoiShape("roi-point", 5.0, 6.0);

            OverlayShapeDescriptor descriptor = new OverlayShapeDescriptor(
                OverlayLayer.Caliper, "#CC00FF7F", 1.0, geometry);

            Assert.AreEqual("#CC00FF7F", descriptor.ColorHex);
        }

        [TestMethod]
        public void ShapeDescriptor_RejectsNonPositiveOrNonFiniteLineWidth()
        {
            RoiShape geometry = new PointRoiShape("roi-point", 5.0, 6.0);
            double[] invalidWidths = { 0.0, -0.5, double.NaN, double.PositiveInfinity };

            foreach (double width in invalidWidths)
            {
                Assert.ThrowsException<ArgumentOutOfRangeException>(
                    () => new OverlayShapeDescriptor(OverlayLayer.Caliper, "#00FF7F", width, geometry));
            }
        }

        [TestMethod]
        public void ShapeDescriptor_RejectsUndefinedLayer()
        {
            RoiShape geometry = new PointRoiShape("roi-point", 5.0, 6.0);

            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new OverlayShapeDescriptor((OverlayLayer)99, "#00FF7F", 1.0, geometry));
        }

        [TestMethod]
        public void TextDescriptor_ExposesAllProperties()
        {
            OverlayTextDescriptor descriptor = new OverlayTextDescriptor(
                120.5, 240.25, "OK", "#00FF7F", 10.5);

            Assert.AreEqual(120.5, descriptor.RowPx, 1e-12);
            Assert.AreEqual(240.25, descriptor.ColumnPx, 1e-12);
            Assert.AreEqual("OK", descriptor.Text);
            Assert.AreEqual("#00FF7F", descriptor.ColorHex);
            Assert.AreEqual(10.5, descriptor.FontSizePt, 1e-12);
        }

        [TestMethod]
        public void TextDescriptor_RejectsInvalidInputs()
        {
            Assert.ThrowsException<ArgumentException>(
                () => new OverlayTextDescriptor(1.0, 2.0, null, "#00FF7F", 10.0));
            Assert.ThrowsException<ArgumentException>(
                () => new OverlayTextDescriptor(1.0, 2.0, "  ", "#00FF7F", 10.0));
            Assert.ThrowsException<ArgumentException>(
                () => new OverlayTextDescriptor(1.0, 2.0, "OK", "bad-color", 10.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new OverlayTextDescriptor(1.0, 2.0, "OK", "#00FF7F", 0.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new OverlayTextDescriptor(1.0, 2.0, "OK", "#00FF7F", -3.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new OverlayTextDescriptor(double.NaN, 2.0, "OK", "#00FF7F", 10.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new OverlayTextDescriptor(1.0, double.PositiveInfinity, "OK", "#00FF7F", 10.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new OverlayTextDescriptor(1.0, 2.0, "OK", "#00FF7F", double.NaN));
        }
    }
}
