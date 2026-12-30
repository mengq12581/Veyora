using System;
using System.Linq;

using HalconDotNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core;
using Veyora.Core.Geometry;
using Veyora.Core.Roi;
using Veyora.Halcon;

namespace Veyora.Tests.Halcon
{
    public sealed partial class KernelTests
    {
        [TestMethod]
        public void MatrixOnlyNeedsNoImage()
        {
            var output = Success(_position.Correct(null, PositionCorrectionRequest.FromCoordinates(default, 12, 15, 90, correctImage: false)));
            Assert.IsNull(output.CorrectedImage);
            Near(90, output.OffsetPhiDeg);
        }

        private readonly AffineTransformService _affine = new AffineTransformService();

        private readonly PositionCorrectionService _position = new PositionCorrectionService();

        private readonly RoiCreationService _roi = new RoiCreationService();

        private readonly LumaCheckService _luma = new LumaCheckService();

        [TestMethod]
        public void RigidTranslation()
        {
            var matrix = Success(_affine.BuildRigidMatrix(2, 3, 0, 10, 20, 0));
            var p = Success(_affine.TransformPoint(matrix, 5, 7));
            Near(13, p.OutX);
            Near(24, p.OutY);
        }

        [TestMethod]
        public void RigidRotation()
        {
            var matrix = Success(_affine.BuildRigidMatrix(0, 0, 0, 0, 0, Math.PI / 2));
            var p = Success(_affine.TransformPoint(matrix, 1, 0));
            Near(0, p.OutX);
            Near(1, p.OutY);
        }

        [TestMethod]
        public void InvalidRigidInput()
        {
            Assert.IsFalse(_affine.BuildRigidMatrix(double.NaN, 0, 0, 0, 0, 0).IsSuccess);
        }

        [TestMethod]
        public void RejectNonFinitePoint()
        {
            Assert.IsFalse(_affine.TransformPoint(AffineMatrix2D.Identity, 1, double.PositiveInfinity).IsSuccess);
        }

        [TestMethod]
        public void CorrectRowColumn()
        {
            using (var img = new HImage("byte", 64, 64))
            {
                var result = Success(_position.Correct(img, new PositionCorrectionRequest(new ImagePosePx(10, 20, 0), new ImagePosePx(13, 24, 0))));
                using (result.CorrectedImage)
                {
                    Near(4, result.OffsetXPx);
                    Near(3, result.OffsetYPx);
                    result.CorrectionMat.Transform(13, 24, out var row, out var col);
                    Near(10, row);
                    Near(20, col);
                    Near(3, result.ForwardMat.M02);
                }
            }
        }

        [TestMethod]
        public void LimitStopsCorrection()
        {
            using (var img = new HImage("byte", 64, 64))
                Assert.IsFalse(_position.Correct(img, new PositionCorrectionRequest(default, new ImagePosePx(5, 3, 0), 2)).IsSuccess);
        }

        [TestMethod]
        public void RotatedReducedFrameHasVisiblePixels()
        {
            using (var guard = Success(_images.CreateFromMono8Buffer(Enumerable.Repeat((byte)167, 6400).ToArray(), 80, 80)))
            using (var region = new HRegion())
            {
                region.GenRectangle1(12d, 12d, 65d, 65d);
                using (var reduced = guard.Value.ReduceDomain(region))
                using (var corrected = Success(_position.Correct(reduced, new PositionCorrectionRequest(new ImagePosePx(40, 40, 0), new ImagePosePx(40, 40, 0.3)))).CorrectedImage)
                using (var masked = corrected.Value.ReduceDomain(region))
                using (var raw = Success(VisionFrameSnapshot.CreateOwnedCopy(masked, "raw")))
                using (var frame = Success(VisionFrameSnapshot.CreateOwnedCopy(masked, "display", normalizeDisplayDomain: true)))
                using (var domain = frame.Image.GetDomain())
                {
                    Assert.IsTrue(raw.HasReducedDomain);
                    Assert.IsFalse(frame.HasReducedDomain);
                    Near(6400, domain.Area);
                    Near(167, Pixel(frame.Image, 40, 40));
                }
            }
        }

        [TestMethod]
        public void ThresholdDoesNotChangeStatistics()
        {
            using (var img = Success(_images.CreateFromMono8Buffer(new byte[] { 0, 10, 20, 30 }, 2, 2)))
            {
                var r = Success(_luma.CheckLuma(img.Value, new LumaCheckRequest(10, 20)));
                Near(2, r.ValidAreaPx);
                Near(15, r.MeanGray);
                Near(0, r.MinGray);
                Near(30, r.MaxGray);
                Near(30, r.GrayRange);
            }
        }

        [TestMethod]
        public void InvalidThreshold()
        {
            using (var img = new HImage("byte", 4, 4))
                Assert.IsFalse(_luma.CheckLuma(img, new LumaCheckRequest(20, 10)).IsSuccess);
        }

        [TestMethod]
        public void CircleArea()
        {
            using (var img = new HImage("byte", 200, 200))
            using (var crop = Success(_roi.CreateRoi(img, new CreateRoiRequest(new CircleRoiShape("r", 100, 100, 49)))).CroppedImage)
                Near(7556, Success(_luma.CheckLuma(crop.Value, new LumaCheckRequest())).ValidAreaPx);
        }

        [TestMethod]
        public void AxisCrop()
        {
            using (var img = new HImage("byte", 100, 100))
            {
                var r = Success(_roi.CreateRoi(img, new CreateRoiRequest(new Rectangle1RoiShape("a", 2, 3, 9, 20))));
                using (r.CroppedImage)
                {
                    Assert.AreEqual(18, r.CroppedWidthPx);
                    Assert.AreEqual(8, r.CroppedHeightPx);
                }
            }
        }

        [TestMethod]
        public void RectangleUsesNegativePhi()
        {
            using (var img = new HImage("byte", 100, 100))
            using (var crop = Success(_roi.CreateRoi(img, new CreateRoiRequest(new Rectangle2RoiShape("a", 50, 50, Math.PI / 4, 20, 3)))).CroppedImage)
            using (var d = crop.Value.GetDomain())
            {
                Assert.AreEqual(1, d.TestRegionPoint(8, 8));
                Assert.AreEqual(0, d.TestRegionPoint(8, 24));
            }
        }

        [TestMethod]
        public void AnnulusHasHole()
        {
            using (var img = new HImage("byte", 100, 100))
            using (var crop = Success(_roi.CreateRoi(img, new CreateRoiRequest(new AnnulusRoiShape("a", 50, 50, 10, 20)))).CroppedImage)
            using (var d = crop.Value.GetDomain())
                Assert.AreEqual(0, d.TestRegionPoint(20, 20));
        }

        [TestMethod]
        public void OutsideFails()
        {
            using (var img = new HImage("byte", 10, 10))
                Assert.IsFalse(_roi.CreateRoi(img, new CreateRoiRequest(new CircleRoiShape("a", 100, 100, 10))).IsSuccess);
        }

        [TestMethod]
        public void EmptyThresholdBandStillComputesDomainStats()
        {
            using (var img = Success(_images.CreateFromMono8Buffer(new byte[] { 10, 20, 30, 40 }, 2, 2)))
            {
                var r = Success(_luma.CheckLuma(img.Value, new LumaCheckRequest(200, 255)));
                Near(0, r.ValidAreaPx);
                Near(25, r.MeanGray);
                Near(10, r.MinGray);
                Near(40, r.MaxGray);
                Near(30, r.GrayRange);
            }
        }

        [TestMethod]
        public void PositionCorrectionLimitsAndRadianPort()
        {
            var radResult = Success(_position.Correct(null, PositionCorrectionRequest.FromCoordinates(default, 1, 2, Math.PI / 2, angleInDegrees: false, correctImage: false)));
            Near(90, radResult.OffsetPhiDeg);
            Assert.IsFalse(_position.Correct(null, new PositionCorrectionRequest(default, new ImagePosePx(10, 0, 0), maxOffsetYPx: 5, correctImage: false)).IsSuccess);
            Assert.IsFalse(_position.Correct(null, new PositionCorrectionRequest(default, new ImagePosePx(0, 0, Math.PI / 2), maxOffsetPhiDeg: 30, correctImage: false)).IsSuccess);
        }
    }
}
