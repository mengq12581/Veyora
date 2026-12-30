using System;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core.Roi;

namespace Veyora.Tests.Core
{
    /// <summary>
    /// 验证与 HALCON/画布解耦的强类型 ROI 几何契约及参数边界校验。
    /// </summary>
    [TestClass]
    public sealed class RoiShapeTests
    {
        [TestMethod]
        public void RoiShapeKind_HasStableEnumValues()
        {
            Assert.AreEqual(0, (int)RoiShapeKind.Circle);
            Assert.AreEqual(1, (int)RoiShapeKind.Annulus);
            Assert.AreEqual(2, (int)RoiShapeKind.Rectangle1);
            Assert.AreEqual(3, (int)RoiShapeKind.Rectangle2);
            Assert.AreEqual(4, (int)RoiShapeKind.Line);
            Assert.AreEqual(5, (int)RoiShapeKind.Point);
            Assert.AreEqual(6, Enum.GetValues(typeof(RoiShapeKind)).Length);
        }

        [TestMethod]
        public void RoiShape_RejectsBlankId()
        {
            Assert.ThrowsException<ArgumentException>(
                () => new PointRoiShape(null, 1.0, 2.0));
            Assert.ThrowsException<ArgumentException>(
                () => new PointRoiShape(string.Empty, 1.0, 2.0));
            Assert.ThrowsException<ArgumentException>(
                () => new PointRoiShape("   ", 1.0, 2.0));
        }

        [TestMethod]
        public void CircleRoiShape_ExposesGeometryAndKind()
        {
            CircleRoiShape shape = new CircleRoiShape("roi-circle", 240.5, 320.25, 83.8);

            Assert.AreEqual("roi-circle", shape.Id);
            Assert.AreEqual(RoiShapeKind.Circle, shape.Kind);
            Assert.AreEqual(240.5, shape.CenterRowPx, 1e-12);
            Assert.AreEqual(320.25, shape.CenterColumnPx, 1e-12);
            Assert.AreEqual(83.8, shape.RadiusPx, 1e-12);
        }

        [TestMethod]
        public void CircleRoiShape_RejectsInvalidRadius()
        {
            double[] invalidRadii = { 0.0, -1.0, double.NaN, double.PositiveInfinity, double.NegativeInfinity };
            foreach (double radius in invalidRadii)
            {
                Assert.ThrowsException<ArgumentOutOfRangeException>(
                    () => new CircleRoiShape("roi-circle", 1.0, 2.0, radius));
            }
        }

        [TestMethod]
        public void CircleRoiShape_RejectsNonFiniteCenter()
        {
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new CircleRoiShape("roi-circle", double.NaN, 2.0, 10.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new CircleRoiShape("roi-circle", 1.0, double.PositiveInfinity, 10.0));
        }

        [TestMethod]
        public void AnnulusRoiShape_ExposesGeometryAndKind()
        {
            AnnulusRoiShape shape = new AnnulusRoiShape("roi-annulus", 120.0, 160.0, 30.0, 55.5);

            Assert.AreEqual("roi-annulus", shape.Id);
            Assert.AreEqual(RoiShapeKind.Annulus, shape.Kind);
            Assert.AreEqual(120.0, shape.CenterRowPx, 1e-12);
            Assert.AreEqual(160.0, shape.CenterColumnPx, 1e-12);
            Assert.AreEqual(30.0, shape.InnerRadiusPx, 1e-12);
            Assert.AreEqual(55.5, shape.OuterRadiusPx, 1e-12);
        }

        [TestMethod]
        public void AnnulusRoiShape_RejectsInvalidRadiiOrderingAndRange()
        {
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new AnnulusRoiShape("roi-annulus", 0.0, 0.0, -1.0, 10.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new AnnulusRoiShape("roi-annulus", 0.0, 0.0, 10.0, 10.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new AnnulusRoiShape("roi-annulus", 0.0, 0.0, 12.0, 10.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new AnnulusRoiShape("roi-annulus", 0.0, 0.0, 0.0, 0.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new AnnulusRoiShape("roi-annulus", 0.0, 0.0, double.NaN, 10.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new AnnulusRoiShape("roi-annulus", 0.0, 0.0, 5.0, double.PositiveInfinity));
        }

        [TestMethod]
        public void AnnulusRoiShape_AllowsZeroInnerRadius()
        {
            AnnulusRoiShape shape = new AnnulusRoiShape("roi-annulus", 0.0, 0.0, 0.0, 10.0);

            Assert.AreEqual(0.0, shape.InnerRadiusPx, 0.0);
            Assert.AreEqual(10.0, shape.OuterRadiusPx, 0.0);
        }

        [TestMethod]
        public void Rectangle1RoiShape_ExposesGeometryAndKind()
        {
            Rectangle1RoiShape shape = new Rectangle1RoiShape("roi-rect1", 10.0, 20.0, 110.0, 220.0);

            Assert.AreEqual("roi-rect1", shape.Id);
            Assert.AreEqual(RoiShapeKind.Rectangle1, shape.Kind);
            Assert.AreEqual(10.0, shape.Row1Px, 1e-12);
            Assert.AreEqual(20.0, shape.Column1Px, 1e-12);
            Assert.AreEqual(110.0, shape.Row2Px, 1e-12);
            Assert.AreEqual(220.0, shape.Column2Px, 1e-12);
        }

        [TestMethod]
        public void Rectangle1RoiShape_RejectsInvalidBounds()
        {
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new Rectangle1RoiShape("roi-rect1", 10.0, 20.0, 10.0, 220.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new Rectangle1RoiShape("roi-rect1", 10.0, 20.0, 5.0, 220.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new Rectangle1RoiShape("roi-rect1", 10.0, 20.0, 110.0, 20.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new Rectangle1RoiShape("roi-rect1", 10.0, 20.0, 110.0, 19.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new Rectangle1RoiShape("roi-rect1", double.NaN, 20.0, 110.0, 220.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new Rectangle1RoiShape("roi-rect1", 10.0, 20.0, 110.0, double.PositiveInfinity));
        }

        [TestMethod]
        public void Rectangle2RoiShape_ExposesGeometryAndKind()
        {
            Rectangle2RoiShape shape = new Rectangle2RoiShape("roi-rect2", 100.0, 200.0, -0.5, 40.0, 12.5);

            Assert.AreEqual("roi-rect2", shape.Id);
            Assert.AreEqual(RoiShapeKind.Rectangle2, shape.Kind);
            Assert.AreEqual(100.0, shape.CenterRowPx, 1e-12);
            Assert.AreEqual(200.0, shape.CenterColumnPx, 1e-12);
            Assert.AreEqual(-0.5, shape.PhiRad, 1e-12);
            Assert.AreEqual(40.0, shape.HalfLength1Px, 1e-12);
            Assert.AreEqual(12.5, shape.HalfLength2Px, 1e-12);
        }

        [TestMethod]
        public void Rectangle2RoiShape_RejectsInvalidHalfLengthsAndNonFiniteValues()
        {
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new Rectangle2RoiShape("roi-rect2", 0.0, 0.0, 0.0, 0.0, 10.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new Rectangle2RoiShape("roi-rect2", 0.0, 0.0, 0.0, 10.0, -1.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new Rectangle2RoiShape("roi-rect2", 0.0, 0.0, double.NaN, 10.0, 5.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new Rectangle2RoiShape("roi-rect2", double.PositiveInfinity, 0.0, 0.0, 10.0, 5.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new Rectangle2RoiShape("roi-rect2", 0.0, 0.0, 0.0, double.NaN, 5.0));
        }

        [TestMethod]
        public void LineRoiShape_ExposesGeometryAndKind()
        {
            LineRoiShape shape = new LineRoiShape("roi-line", 10.0, 20.0, 30.0, 40.0);

            Assert.AreEqual("roi-line", shape.Id);
            Assert.AreEqual(RoiShapeKind.Line, shape.Kind);
            Assert.AreEqual(10.0, shape.StartRowPx, 1e-12);
            Assert.AreEqual(20.0, shape.StartColumnPx, 1e-12);
            Assert.AreEqual(30.0, shape.EndRowPx, 1e-12);
            Assert.AreEqual(40.0, shape.EndColumnPx, 1e-12);
        }

        [TestMethod]
        public void LineRoiShape_RejectsCoincidentEndpointsAndNonFiniteValues()
        {
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new LineRoiShape("roi-line", 10.0, 20.0, 10.0, 20.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new LineRoiShape("roi-line", double.NaN, 20.0, 30.0, 40.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new LineRoiShape("roi-line", 10.0, 20.0, 30.0, double.NegativeInfinity));
        }

        [TestMethod]
        public void PointRoiShape_ExposesGeometryAndKind()
        {
            PointRoiShape shape = new PointRoiShape("roi-point", 240.0, 320.0);

            Assert.AreEqual("roi-point", shape.Id);
            Assert.AreEqual(RoiShapeKind.Point, shape.Kind);
            Assert.AreEqual(240.0, shape.RowPx, 1e-12);
            Assert.AreEqual(320.0, shape.ColumnPx, 1e-12);
        }

        [TestMethod]
        public void PointRoiShape_RejectsNonFiniteCoordinates()
        {
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new PointRoiShape("roi-point", double.NaN, 320.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new PointRoiShape("roi-point", 240.0, double.PositiveInfinity));
        }
    }
}
