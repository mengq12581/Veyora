using System;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core.Geometry;

namespace Veyora.Tests.Core
{
    /// <summary>
    /// 验证 Slice 1A 几何基元、仿射矩阵与点点构建契约（含 HALCON AngleLx 符号约定）。
    /// </summary>
    [TestClass]
    public sealed class GeometryTests
    {
        [TestMethod]
        public void ImagePosePx_StoresValuesAndConvertsAngleToDegrees()
        {
            ImagePosePx pose = new ImagePosePx(120.5, 240.25, Math.PI / 2.0);

            Assert.AreEqual(120.5, pose.RowPx, 1e-12);
            Assert.AreEqual(240.25, pose.ColumnPx, 1e-12);
            Assert.AreEqual(Math.PI / 2.0, pose.AngleRad, 1e-12);
            Assert.AreEqual(90.0, pose.AngleDeg, 1e-12);
        }

        [TestMethod]
        public void ImagePosePx_EqualityMatchesAllFields()
        {
            ImagePosePx first = new ImagePosePx(1.0, 2.0, 0.5);
            ImagePosePx same = new ImagePosePx(1.0, 2.0, 0.5);
            ImagePosePx differentAngle = new ImagePosePx(1.0, 2.0, 0.6);

            Assert.IsTrue(first.Equals(same));
            Assert.AreEqual(first.GetHashCode(), same.GetHashCode());
            Assert.IsFalse(first.Equals(differentAngle));
            Assert.IsFalse(first.Equals("not a pose"));
        }

        [TestMethod]
        public void ImageCirclePx_IsValid_TrueForFinitePositiveRadius()
        {
            ImageCirclePx circle = new ImageCirclePx(239.5, 319.25, 36.9);

            Assert.IsTrue(circle.IsValid);
            Assert.AreEqual(239.5, circle.CenterRowPx, 1e-12);
            Assert.AreEqual(319.25, circle.CenterColumnPx, 1e-12);
            Assert.AreEqual(36.9, circle.RadiusPx, 1e-12);
        }

        [TestMethod]
        public void ImageCirclePx_IsValid_FalseForNonFiniteOrNonPositiveValues()
        {
            ImageCirclePx[] invalidCircles =
            {
                new ImageCirclePx(double.NaN, 1.0, 1.0),
                new ImageCirclePx(1.0, double.NaN, 1.0),
                new ImageCirclePx(1.0, 1.0, double.NaN),
                new ImageCirclePx(double.PositiveInfinity, 1.0, 1.0),
                new ImageCirclePx(1.0, double.NegativeInfinity, 1.0),
                new ImageCirclePx(1.0, 1.0, double.PositiveInfinity),
                new ImageCirclePx(1.0, 1.0, 0.0),
                new ImageCirclePx(1.0, 1.0, -0.001)
            };

            foreach (ImageCirclePx circle in invalidCircles)
            {
                Assert.IsFalse(circle.IsValid);
            }
        }

        [TestMethod]
        public void ImageLinePx_StoresEndpointsAndEquality()
        {
            ImageLinePx line = new ImageLinePx(10.0, 20.0, 30.0, 40.0);

            Assert.AreEqual(10.0, line.StartRowPx, 1e-12);
            Assert.AreEqual(20.0, line.StartColumnPx, 1e-12);
            Assert.AreEqual(30.0, line.EndRowPx, 1e-12);
            Assert.AreEqual(40.0, line.EndColumnPx, 1e-12);
            Assert.IsTrue(line.Equals(new ImageLinePx(10.0, 20.0, 30.0, 40.0)));
            Assert.IsFalse(line.Equals(new ImageLinePx(10.0, 20.0, 30.0, 41.0)));
        }

        [TestMethod]
        public void ImageRotatedRectPx_StoresHalconRectangle2Fields()
        {
            ImageRotatedRectPx rect = new ImageRotatedRectPx(100.0, 200.0, 0.25, 12.5, 6.5);

            Assert.AreEqual(100.0, rect.CenterRowPx, 1e-12);
            Assert.AreEqual(200.0, rect.CenterColumnPx, 1e-12);
            Assert.AreEqual(0.25, rect.PhiRad, 1e-12);
            Assert.AreEqual(12.5, rect.HalfLength1Px, 1e-12);
            Assert.AreEqual(6.5, rect.HalfLength2Px, 1e-12);
            Assert.IsTrue(rect.Equals(new ImageRotatedRectPx(100.0, 200.0, 0.25, 12.5, 6.5)));
        }

        [TestMethod]
        public void AffineMatrix2D_Identity_HasExpectedCoefficientsAndArrayOrder()
        {
            AffineMatrix2D identity = AffineMatrix2D.Identity;

            Assert.AreEqual(1.0, identity.M00, 0.0);
            Assert.AreEqual(0.0, identity.M01, 0.0);
            Assert.AreEqual(0.0, identity.M02, 0.0);
            Assert.AreEqual(0.0, identity.M10, 0.0);
            Assert.AreEqual(1.0, identity.M11, 0.0);
            Assert.AreEqual(0.0, identity.M12, 0.0);

            double[] array = identity.ToArray6();
            Assert.AreEqual(6, array.Length);
            CollectionAssert.AreEqual(new double[] { 1.0, 0.0, 0.0, 0.0, 1.0, 0.0 }, array);

            double outX;
            double outY;
            identity.Transform(123.45, -67.89, out outX, out outY);
            Assert.AreEqual(123.45, outX, 1e-12);
            Assert.AreEqual(-67.89, outY, 1e-12);
        }

        [TestMethod]
        public void AffineMatrix2D_Transform_AppliesRowMajorAffineMapping()
        {
            AffineMatrix2D matrix = new AffineMatrix2D(0.0, -1.0, 10.0, 1.0, 0.0, 20.0);

            double outX;
            double outY;
            matrix.Transform(3.0, 4.0, out outX, out outY);

            Assert.AreEqual(6.0, outX, 1e-12);
            Assert.AreEqual(23.0, outY, 1e-12);
            CollectionAssert.AreEqual(new double[] { 0.0, -1.0, 10.0, 1.0, 0.0, 20.0 }, matrix.ToArray6());
        }

        [TestMethod]
        public void AffineMatrix2D_TryInvert_RestoresOriginalPoints()
        {
            AffineMatrix2D matrix = new AffineMatrix2D(0.0, -1.0, 10.0, 1.0, 0.0, 20.0);
            AffineMatrix2D inverse;

            bool inverted = matrix.TryInvert(out inverse);

            Assert.IsTrue(inverted);
            double forwardX;
            double forwardY;
            matrix.Transform(3.0, 4.0, out forwardX, out forwardY);
            double backX;
            double backY;
            inverse.Transform(forwardX, forwardY, out backX, out backY);
            Assert.AreEqual(3.0, backX, 1e-12);
            Assert.AreEqual(4.0, backY, 1e-12);

            AffineMatrix2D composed = Multiply(matrix, inverse);
            Assert.AreEqual(1.0, composed.M00, 1e-12);
            Assert.AreEqual(0.0, composed.M01, 1e-12);
            Assert.AreEqual(0.0, composed.M02, 1e-12);
            Assert.AreEqual(0.0, composed.M10, 1e-12);
            Assert.AreEqual(1.0, composed.M11, 1e-12);
            Assert.AreEqual(0.0, composed.M12, 1e-12);
        }

        [TestMethod]
        public void AffineMatrix2D_TryInvert_ReturnsFalseForSingularMatrix()
        {
            AffineMatrix2D singular = new AffineMatrix2D(1.0, 2.0, 3.0, 2.0, 4.0, 6.0);
            AffineMatrix2D inverse;

            bool inverted = singular.TryInvert(out inverse);

            Assert.IsFalse(inverted);
            Assert.AreEqual(default(AffineMatrix2D), inverse);

            AffineMatrix2D collapsed = new AffineMatrix2D(0.0, 0.0, 0.0, 0.0, 0.0, 0.0);
            Assert.IsFalse(collapsed.TryInvert(out inverse));
        }

        [TestMethod]
        public void AffineMatrix2D_TryInvert_ReturnsFalseForNonFiniteOrNearSingularMatrix()
        {
            AffineMatrix2D[] invalidMatrices =
            {
                new AffineMatrix2D(double.NaN, 0.0, 0.0, 0.0, 1.0, 0.0),
                new AffineMatrix2D(1.0, 0.0, 0.0, 0.0, double.PositiveInfinity, 0.0),
                new AffineMatrix2D(1e-9, 0.0, 0.0, 0.0, 1e-9, 0.0)
            };

            foreach (AffineMatrix2D matrix in invalidMatrices)
            {
                AffineMatrix2D inverse;
                Assert.IsFalse(matrix.TryInvert(out inverse));
                Assert.AreEqual(default(AffineMatrix2D), inverse);
            }
        }

        [TestMethod]
        public void AffineMatrix2D_TryInvert_ReturnsFalseWhenTranslationIsNonFinite()
        {
            AffineMatrix2D[] invalidMatrices =
            {
                new AffineMatrix2D(1.0, 0.0, double.NaN, 0.0, 1.0, 0.0),
                new AffineMatrix2D(1.0, 0.0, 0.0, 0.0, 1.0, double.PositiveInfinity),
                new AffineMatrix2D(1.0, 0.0, double.NegativeInfinity, 0.0, 1.0, double.NaN)
            };

            foreach (AffineMatrix2D matrix in invalidMatrices)
            {
                AffineMatrix2D inverse;
                Assert.IsFalse(matrix.TryInvert(out inverse));
                Assert.AreEqual(default(AffineMatrix2D), inverse);
            }
        }

        [TestMethod]
        public void AffineMatrix2D_TryInvert_ReturnsFalseWhenLinearCoefficientIsNonFinite()
        {
            AffineMatrix2D[] invalidMatrices =
            {
                new AffineMatrix2D(double.NaN, 0.0, 0.0, 0.0, 1.0, 0.0),
                new AffineMatrix2D(1.0, double.NegativeInfinity, 0.0, 0.0, 1.0, 0.0),
                new AffineMatrix2D(1.0, 0.0, 0.0, double.PositiveInfinity, 1.0, 0.0),
                new AffineMatrix2D(1.0, 0.0, 0.0, 0.0, double.NaN, 0.0)
            };

            foreach (AffineMatrix2D matrix in invalidMatrices)
            {
                AffineMatrix2D inverse;
                Assert.IsFalse(matrix.TryInvert(out inverse));
                Assert.AreEqual(default(AffineMatrix2D), inverse);
            }
        }

        [TestMethod]
        public void AffineMatrix2D_TryInvert_ReturnsFalseWhenInverseOverflows()
        {
            // 行列式 1e-10 超过奇异阈值，但逆平移 -M02 / det 超出 double 上限溢出为 Infinity。
            AffineMatrix2D matrix = new AffineMatrix2D(1e-10, 0.0, 1e300, 0.0, 1.0, 0.0);
            AffineMatrix2D inverse;

            Assert.IsFalse(matrix.TryInvert(out inverse));
            Assert.AreEqual(default(AffineMatrix2D), inverse);
        }

        [TestMethod]
        public void AffineMatrix2D_EqualityComparesAllSixCoefficients()
        {
            AffineMatrix2D first = new AffineMatrix2D(1.0, 2.0, 3.0, 4.0, 5.0, 6.0);
            AffineMatrix2D same = new AffineMatrix2D(1.0, 2.0, 3.0, 4.0, 5.0, 6.0);
            AffineMatrix2D different = new AffineMatrix2D(1.0, 2.0, 3.0, 4.0, 5.0, 6.5);

            Assert.IsTrue(first.Equals(same));
            Assert.AreEqual(first.GetHashCode(), same.GetHashCode());
            Assert.IsFalse(first.Equals(different));
            Assert.IsFalse(first.Equals(null));
        }

        [TestMethod]
        public void GeometryMath_DegreeRadianConversion_RoundTrips()
        {
            Assert.AreEqual(Math.PI, GeometryMath.DegToRad(180.0), 1e-12);
            Assert.AreEqual(Math.PI / 2.0, GeometryMath.DegToRad(90.0), 1e-12);
            Assert.AreEqual(-Math.PI / 4.0, GeometryMath.DegToRad(-45.0), 1e-12);
            Assert.AreEqual(180.0, GeometryMath.RadToDeg(Math.PI), 1e-12);
            Assert.AreEqual(45.0, GeometryMath.RadToDeg(GeometryMath.DegToRad(45.0)), 1e-12);
            Assert.AreEqual(-123.456, GeometryMath.RadToDeg(GeometryMath.DegToRad(-123.456)), 1e-12);
        }

        [TestMethod]
        public void GeometryMath_NormalizeAngleDeg_MapsIntoInclusiveRange()
        {
            Assert.AreEqual(0.0, GeometryMath.NormalizeAngleDeg(0.0), 0.0);
            Assert.AreEqual(180.0, GeometryMath.NormalizeAngleDeg(180.0), 0.0);
            Assert.AreEqual(-180.0, GeometryMath.NormalizeAngleDeg(-180.0), 0.0);
            Assert.AreEqual(-179.0, GeometryMath.NormalizeAngleDeg(181.0), 1e-12);
            Assert.AreEqual(179.0, GeometryMath.NormalizeAngleDeg(-181.0), 1e-12);
            Assert.AreEqual(0.0, GeometryMath.NormalizeAngleDeg(360.0), 0.0);
            Assert.AreEqual(0.0, GeometryMath.NormalizeAngleDeg(-720.0), 0.0);
            Assert.AreEqual(180.0, GeometryMath.NormalizeAngleDeg(540.0), 1e-12);
            Assert.AreEqual(-180.0, GeometryMath.NormalizeAngleDeg(-540.0), 1e-12);
            Assert.AreEqual(30.0, GeometryMath.NormalizeAngleDeg(750.0), 1e-12);
            Assert.AreEqual(-30.0, GeometryMath.NormalizeAngleDeg(-390.0), 1e-12);
        }

        [TestMethod]
        public void GeometryMath_NormalizeAngleDeg_PropagatesNaNForNonFiniteInput()
        {
            Assert.IsTrue(double.IsNaN(GeometryMath.NormalizeAngleDeg(double.NaN)));
            Assert.IsTrue(double.IsNaN(GeometryMath.NormalizeAngleDeg(double.PositiveInfinity)));
            Assert.IsTrue(double.IsNaN(GeometryMath.NormalizeAngleDeg(double.NegativeInfinity)));
        }

        [TestMethod]
        public void MeasurePointToPoint_HorizontalRight_MatchesHalconAngleLx()
        {
            PointToPointMeasurement measurement = GeometryMath.MeasurePointToPoint(10.0, 20.0, 30.0, 20.0);

            Assert.AreEqual(20.0, measurement.MidXPx, 1e-12);
            Assert.AreEqual(20.0, measurement.MidYPx, 1e-12);
            Assert.AreEqual(20.0, measurement.DeltaXPx, 1e-12);
            Assert.AreEqual(0.0, measurement.DeltaYPx, 1e-12);
            Assert.AreEqual(20.0, measurement.DistancePx, 1e-12);
            Assert.AreEqual(0.0, measurement.AngleRad, 1e-12);
            Assert.AreEqual(0.0, measurement.AngleDeg, 1e-12);
        }

        [TestMethod]
        public void MeasurePointToPoint_VerticalDown_MatchesHalconAngleLxNegativeHalfPi()
        {
            // 老仓 Func.cs GenAngle 调用 HMisc.AngleLx(y1, x1, y2, x2) = atan2(y1 - y2, x2 - x1)；
            // 图像 Row 向下为正，因此向下线段（y2 > y1）必须得到 -π/2。
            PointToPointMeasurement measurement = GeometryMath.MeasurePointToPoint(50.0, 100.0, 50.0, 110.0);

            Assert.AreEqual(0.0, measurement.DeltaXPx, 1e-12);
            Assert.AreEqual(10.0, measurement.DeltaYPx, 1e-12);
            Assert.AreEqual(10.0, measurement.DistancePx, 1e-12);
            Assert.AreEqual(-Math.PI / 2.0, measurement.AngleRad, 1e-12);
            Assert.AreEqual(-90.0, measurement.AngleDeg, 1e-12);
            Assert.AreEqual(-Math.Atan2(10.0, 0.0), measurement.AngleRad, 1e-12);
        }

        [TestMethod]
        public void MeasurePointToPoint_PointingLeft_ReturnsPi()
        {
            PointToPointMeasurement measurement = GeometryMath.MeasurePointToPoint(30.0, 40.0, 10.0, 40.0);

            Assert.AreEqual(-20.0, measurement.DeltaXPx, 1e-12);
            Assert.AreEqual(0.0, measurement.DeltaYPx, 1e-12);
            Assert.AreEqual(20.0, measurement.DistancePx, 1e-12);
            Assert.AreEqual(Math.PI, measurement.AngleRad, 1e-12);
            Assert.AreEqual(180.0, measurement.AngleDeg, 1e-12);
        }

        [TestMethod]
        public void MeasurePointToPoint_Diagonal_ComputesMidDeltaDistanceAndAngle()
        {
            PointToPointMeasurement measurement = GeometryMath.MeasurePointToPoint(100.0, 200.0, 103.0, 196.0);

            Assert.AreEqual(101.5, measurement.MidXPx, 1e-12);
            Assert.AreEqual(198.0, measurement.MidYPx, 1e-12);
            Assert.AreEqual(3.0, measurement.DeltaXPx, 1e-12);
            Assert.AreEqual(-4.0, measurement.DeltaYPx, 1e-12);
            Assert.AreEqual(5.0, measurement.DistancePx, 1e-12);
            Assert.AreEqual(Math.Atan2(4.0, 3.0), measurement.AngleRad, 1e-12);
            Assert.AreEqual(53.13010235415598, measurement.AngleDeg, 1e-12);
        }

        [TestMethod]
        public void MeasurePointToPoint_CoincidentPoints_ReturnsZeroDistanceAndAngle()
        {
            PointToPointMeasurement measurement = GeometryMath.MeasurePointToPoint(7.5, -3.25, 7.5, -3.25);

            Assert.AreEqual(7.5, measurement.MidXPx, 1e-12);
            Assert.AreEqual(-3.25, measurement.MidYPx, 1e-12);
            Assert.AreEqual(0.0, measurement.DeltaXPx, 1e-12);
            Assert.AreEqual(0.0, measurement.DeltaYPx, 1e-12);
            Assert.AreEqual(0.0, measurement.DistancePx, 1e-12);
            Assert.AreEqual(0.0, measurement.AngleRad, 1e-12);
            Assert.AreEqual(0.0, measurement.AngleDeg, 1e-12);
        }

        [TestMethod]
        public void MeasurePointToPoint_LargeCoordinates_AvoidsSquaredOverflow()
        {
            PointToPointMeasurement measurement = GeometryMath.MeasurePointToPoint(0.0, 0.0, 1e200, 0.0);

            Assert.IsFalse(double.IsInfinity(measurement.DistancePx));
            Assert.AreEqual(1e200, measurement.DistancePx, 1e185);
            Assert.AreEqual(0.0, measurement.AngleRad, 1e-12);
        }

        [TestMethod]
        public void MeasurePointToPoint_RejectsNonFiniteInputs()
        {
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => GeometryMath.MeasurePointToPoint(double.NaN, 0.0, 1.0, 1.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => GeometryMath.MeasurePointToPoint(0.0, double.PositiveInfinity, 1.0, 1.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => GeometryMath.MeasurePointToPoint(0.0, 0.0, double.NegativeInfinity, 1.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => GeometryMath.MeasurePointToPoint(0.0, 0.0, 1.0, double.NaN));
        }

        [TestMethod]
        public void MeasurePointToPoint_LargeMidpointCoordinates_AvoidsSumOverflow()
        {
            PointToPointMeasurement measurement = GeometryMath.MeasurePointToPoint(1e308, 1e308, 1.2e308, 1.2e308);

            Assert.IsFalse(double.IsInfinity(measurement.MidXPx));
            Assert.IsFalse(double.IsInfinity(measurement.MidYPx));
            Assert.AreEqual(1.1e308, measurement.MidXPx, 1e295);
            Assert.AreEqual(1.1e308, measurement.MidYPx, 1e295);
        }

        [TestMethod]
        public void MeasurePointToPoint_SignedZeros_NormalizesNegativeZeroAngle()
        {
            double negativeZero = BitConverter.Int64BitsToDouble(unchecked((long)0x8000000000000000));

            PointToPointMeasurement coincident = GeometryMath.MeasurePointToPoint(negativeZero, negativeZero, 0.0, 0.0);
            PointToPointMeasurement horizontal = GeometryMath.MeasurePointToPoint(0.0, negativeZero, 10.0, 0.0);

            Assert.AreEqual(0L, BitConverter.DoubleToInt64Bits(coincident.AngleRad));
            Assert.IsTrue(double.IsPositiveInfinity(1.0 / coincident.AngleRad));
            Assert.AreEqual(0L, BitConverter.DoubleToInt64Bits(horizontal.AngleRad));
            Assert.IsTrue(double.IsPositiveInfinity(1.0 / horizontal.AngleRad));
        }

        private static AffineMatrix2D Multiply(AffineMatrix2D left, AffineMatrix2D right)
        {
            double m00 = left.M00 * right.M00 + left.M01 * right.M10;
            double m01 = left.M00 * right.M01 + left.M01 * right.M11;
            double m02 = left.M00 * right.M02 + left.M01 * right.M12 + left.M02;
            double m10 = left.M10 * right.M00 + left.M11 * right.M10;
            double m11 = left.M10 * right.M01 + left.M11 * right.M11;
            double m12 = left.M10 * right.M02 + left.M11 * right.M12 + left.M12;
            return new AffineMatrix2D(m00, m01, m02, m10, m11, m12);
        }
    }
}
