using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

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
        private readonly MeasureCalibrationService _grid = new MeasureCalibrationService();

        private readonly NinePointCalibrationService _nine = new NinePointCalibrationService();

        private static HImage Grid(double angle = 0, bool rgb = false, bool inverse = false, int nx = 5, int ny = 4)
        {
            var rows = new List<double>();
            var cols = new List<double>();
            double a = angle * Math.PI / 180;
            for (int y = 0; y < ny; y++)
                for (int x = 0; x < nx; x++)
                {
                    double dx = (x - (nx - 1) / 2.0) * 50, dy = (y - (ny - 1) / 2.0) * 50;
                    rows.Add(320 + dx * Math.Sin(a) + dy * Math.Cos(a));
                    cols.Add(320 + dx * Math.Cos(a) - dy * Math.Sin(a));
                }

            using (var blank = new HImage("byte", 640, 640))
            using (var region = new HRegion())
            using (var r = new HTuple(rows.ToArray()))
            using (var c = new HTuple(cols.ToArray()))
            using (var radii = new HTuple(Enumerable.Repeat(10.0, rows.Count).ToArray()))
            {
                region.GenCircle(r, c, radii);
                using (var domain = blank.GetDomain())
                using (var background = blank.PaintRegion(domain, inverse ? 0d : 255d, "fill"))
                using (var dots = background.PaintRegion(region, inverse ? 255d : 0d, "fill"))
                    return rgb ? dots.Compose3(dots, dots) : dots.CopyImage();
            }
        }

        [DataTestMethod]
        [DataRow(0d, true, false)]
        [DataRow(0d, false, false)]
        [DataRow(20d, true, false)]
        [DataRow(20d, false, false)]
        [DataRow(45d, true, false)]
        [DataRow(45d, false, false)]
        [DataRow(75d, true, false)]
        [DataRow(75d, false, false)]
        [DataRow(0d, false, true)]
        public async Task RotatedDotBoardAsync(double angle, bool rgb, bool inverse)
        {
            using (var image = Grid(angle, rgb, inverse))
            {
                var pending = _grid.CalibrateGridAsync(image, new MeasureCalibRequest(2), CancellationToken.None);
                image.Dispose();
                var result = Success(await pending);
                Assert.AreEqual(20, result.ValidDotCount);
                Assert.AreEqual(0.04, result.ScaleXMmPerPx, 0.0003);
                Near(result.ScaleXMmPerPx, result.ScaleYMmPerPx);
                Assert.IsTrue(result.RmsPx < 0.5);
                Assert.IsTrue(result.BoardPoints.All(p => Math.Abs(p.Physical.XMm - p.Pixel.ColumnPx * result.ScaleXMmPerPx) < 0.05));
                using (var next = Grid())
                using (var frame = Success(VisionFrameSnapshot.CreateOwnedCopy(next, "next", scaleXPxToMm: result.ScaleXMmPerPx, scaleYPxToMm: result.ScaleYMmPerPx)))
                    Near(result.ScaleXMmPerPx, frame.ScaleXPxToMm);
            }
        }

        private async Task RejectAsync(MeasureCalibRequest request)
        {
            using (var image = Grid())
            {
                var result = await _grid.CalibrateGridAsync(image, request, CancellationToken.None);
                Assert.IsFalse(result.IsSuccess);
                Assert.IsNull(result.Value);
                Assert.IsTrue(image.IsInitialized());
            }
        }

        [TestMethod]
        public Task ZeroPitchAsync() => RejectAsync(new MeasureCalibRequest(0));

        [TestMethod]
        public Task InvalidPitchAsync() => RejectAsync(new MeasureCalibRequest(double.NaN));

        [TestMethod]
        public Task UnsupportedBoardAsync() => RejectAsync(new MeasureCalibRequest(2, boardType: 1));

        [TestMethod]
        public Task InvalidThresholdAsync() => RejectAsync(new MeasureCalibRequest(2, 255));

        [TestMethod]
        public Task OutsideBoardAsync() => RejectAsync(new MeasureCalibRequest(2, detectRegion: new Rectangle1RoiShape("s", 900, 900, 1000, 1000)));

        [TestMethod]
        public Task MaskedBoardAsync() => RejectAsync(new MeasureCalibRequest(2, disableRegion: new Rectangle1RoiShape("s", 0, 0, 639, 639)));

        [TestMethod]
        public async Task MissingBoardAsync()
        {
            Assert.IsFalse((await _grid.CalibrateGridAsync(null, new MeasureCalibRequest(1), default)).IsSuccess);
        }

        [TestMethod]
        public async Task CancelBoardAsync()
        {
            using (var image = Grid())
                Assert.AreEqual(OperationFailureKind.UserCanceled, (await _grid.CalibrateGridAsync(image, new MeasureCalibRequest(1), new CancellationToken(true))).FailureKind);
        }

        [TestMethod]
        public async Task BlankBoardAsync()
        {
            using (var image = new HImage("byte", 320, 240))
                Assert.IsFalse((await _grid.CalibrateGridAsync(image, new MeasureCalibRequest(2), default)).IsSuccess);
        }

        [DataTestMethod]
        [DataRow(1)]
        [DataRow(4)]
        public async Task InsufficientBoardAsync(int count)
        {
            using (var image = Grid(nx: count, ny: 1))
                Assert.IsFalse((await _grid.CalibrateGridAsync(image, new MeasureCalibRequest(2), default)).IsSuccess);
        }

        private static ImageCoordinate[] Pixels => Enumerable.Range(0, 9).Select(i => new ImageCoordinate(10 * (i / 3), 10 * (i % 3))).ToArray();

        private static Point2D[] Robot => Pixels.Select(p => new Point2D(2 * p.ColumnPx + 7, 3 * p.RowPx - 4)).ToArray();

        [TestMethod]
        public void RobotMappingUsesColumnFirst()
        {
            var r = Success(_nine.Calibrate(new NinePointCalibRequest(Pixels, Robot)));
            Near(0, r.Rms);
            Near(2, r.ScaleX);
            Near(3, r.ScaleY);
            r.PixelToRobotMat.Transform(2, 4, out var x, out var y);
            Near(11, x);
            Near(8, y);
            Assert.IsNull(r.RotationMat);
        }

        [TestMethod]
        public void RobotRmsUsesInverse()
        {
            var robot = Robot;
            robot[4] = new Point2D(29, 26);
            var r = Success(_nine.Calibrate(new NinePointCalibRequest(Pixels, robot)));
            Near(Math.Sqrt(8) / 9, r.Rms);
        }

        [TestMethod]
        public void RotationFit()
        {
            var samples = new[]
            {
                new ImageCoordinate(10, 25),
                new ImageCoordinate(15, 20),
                new ImageCoordinate(10, 15),
                new ImageCoordinate(5, 20)
            };
            var r = Success(_nine.Calibrate(new NinePointCalibRequest(Pixels, Robot, samples, Math.PI / 2, new ImageCoordinate(10, 25))));
            Assert.IsTrue(r.RotationMat.HasValue);
            Near(20, r.RotationCenterX);
            Near(10, r.RotationCenterY);
            Near(5, r.RotationMat.Value.M02);
            Near(-5, r.RotationMat.Value.M12);
        }

        [TestMethod]
        public void NotEnoughCorrespondences()
        {
            Assert.IsFalse(_nine.Calibrate(new NinePointCalibRequest(Pixels, Robot.Take(2).ToArray())).IsSuccess);
        }

        [TestMethod]
        public void CollinearPixelsFail()
        {
            Assert.IsFalse(_nine.Calibrate(new NinePointCalibRequest(Pixels.Take(3).ToArray(), Robot.Take(3).ToArray())).IsSuccess);
        }

        [TestMethod]
        public async Task PartialMaskStillCalibratesDotBoardAsync()
        {
            using (var image = Grid(0, false, false, 5, 4))
            {
                var req = new MeasureCalibRequest(
                    2,
                    detectRegion: new Rectangle1RoiShape("det", 100, 100, 540, 540),
                    disableRegion: new Rectangle1RoiShape("mask", 100, 100, 540, 240));
                var result = Success(await _grid.CalibrateGridAsync(image, req, CancellationToken.None));
                Assert.AreEqual(16, result.ValidDotCount);
                Assert.AreEqual(0.04, result.ScaleXMmPerPx, 0.0003);
                Assert.IsTrue(result.RmsPx < 0.5);
            }
        }

        [TestMethod]
        public void NinePointRotationAngleAndInsufficientRotationPoints()
        {
            double rad = 30.0 * Math.PI / 180.0;
            double cos = Math.Cos(rad);
            double sin = Math.Sin(rad);
            var rotatedRobot = Pixels.Select(p => new Point2D(
                (2.0 * p.ColumnPx * cos - 2.0 * p.RowPx * sin) + 5.0,
                (2.0 * p.ColumnPx * sin + 2.0 * p.RowPx * cos) - 3.0)).ToArray();
            var ok = Success(_nine.Calibrate(new NinePointCalibRequest(Pixels, rotatedRobot)));
            Near(0, ok.Rms);
            Near(2, ok.ScaleX);
            Near(2, ok.ScaleY);
            Assert.AreEqual(30.0, ok.RotationDeg, 1e-4);
            Assert.AreEqual(0.0, ok.TiltDeg, 1e-4);

            var bad = _nine.Calibrate(new NinePointCalibRequest(Pixels, Robot, new[] { new ImageCoordinate(10, 25), new ImageCoordinate(15, 20) }));
            Assert.IsFalse(bad.IsSuccess);
            Assert.AreEqual(OperationFailureKind.ValidationError, bad.FailureKind);
        }
    }
}
