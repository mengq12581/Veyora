using System;
using System.IO;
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
        private const string Golden = @"E:\jst\6418-bot-work\golden-baseline";

        private const string Samples = @"E:\jst\6418\artifacts\screw-samples";

        private readonly MatchingService _match = new MatchingService();

        private readonly CircleMeasurementService _circle = new CircleMeasurementService();

        private static string ModelPath => Path.Combine(Golden, "migrated-rvproj/models/6418-demo-0-1.shm");

        private static Rectangle1RoiShape Search => new Rectangle1RoiShape("s", 65, 72, 247, 248);

        private static Rectangle1RoiShape Template => new Rectangle1RoiShape("t", 113, 121, 199, 207);

        private static HImage Sample() => new HImage(Path.Combine(Samples, "before/01.png"));

        [TestMethod]
        public void CacheSharesOneHandle()
        {
            using (var cache = new HalconModelCache())
                Assert.AreSame(Success(cache.Borrow(ModelPath, MatchingModelKind.Shape)), Success(cache.Borrow(ModelPath, MatchingModelKind.Shape)));
        }

        [TestMethod]
        public void ClosedCacheFails()
        {
            var cache = new HalconModelCache();
            cache.Dispose();
            Assert.IsFalse(cache.Borrow(ModelPath, MatchingModelKind.Shape).IsSuccess);
        }

        [TestMethod]
        public void InvalidModelFails()
        {
            Assert.IsFalse(_match.LoadModel("missing.shm", MatchingModelKind.Shape).IsSuccess);
            using (var cache = new HalconModelCache())
            {
                Assert.AreEqual(OperationFailureKind.ValidationError, cache.Borrow("   ", MatchingModelKind.Shape).FailureKind);
                Assert.AreEqual(OperationFailureKind.ValidationError, cache.Borrow("missing.shm", MatchingModelKind.Shape).FailureKind);
            }
        }

        [TestMethod]
        public void ShapeTrainRoundTrip()
        {
            RoundTrip(MatchingModelKind.Shape, ".shm");
        }

        [TestMethod]
        public void NccTrainRoundTrip()
        {
            RoundTrip(MatchingModelKind.Ncc, ".ncm");
        }

        private void RoundTrip(MatchingModelKind kind, string suffix)
        {
            var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Guid.NewGuid() + suffix);
            try
            {
                using (var image = Sample())
                using (var trained = Success(_match.TrainModel(image, new MatchingTrainRequest(Template, kind))))
                {
                    var saved = _match.SaveModel(trained.Value, path);
                    Assert.IsTrue(saved.IsSuccess, saved.Message);
                    using (var loaded = Success(_match.LoadModel(path, kind)))
                        Assert.IsTrue(Success(_match.FindModel(image, loaded.Value, new MatchingFindRequest(Search))).Score > 0.6);
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        public void SubtractOriginAfterRounding()
        {
            using (var image = Sample())
            using (var model = Success(_match.LoadModel(ModelPath, MatchingModelKind.Shape)))
            {
                var full = Success(_match.FindModel(image, model.Value, new MatchingFindRequest(Search, legacyFourDecimalRounding: false)));
                var standard = Success(_match.FindModel(image, model.Value, new MatchingFindRequest(Search, -0.0003)));
                Near(Math.Round(full.MatchedPosePx.AngleRad, 4) + 0.0003, standard.MatchedPosePx.AngleRad);
                var narrow = Success(_match.FindModel(image, model.Value, new MatchingFindRequest(Search, -0.0003, useLegacyLoadedDefaults: false)));
                Console.WriteLine($"全角 {standard.MatchedPosePx.AngleRad:R} 窄角 {narrow.MatchedPosePx.AngleRad:R}");
            }
        }

        [TestMethod]
        public void NoMatchFails()
        {
            using (var image = new HImage("byte", 640, 480))
            using (var model = Success(_match.LoadModel(ModelPath, MatchingModelKind.Shape)))
                Assert.IsFalse(_match.FindModel(image, model.Value, new MatchingFindRequest(Search)).IsSuccess);
        }

        [TestMethod]
        public void NoEdgesMeansNoFit()
        {
            using (var image = new HImage("byte", 640, 480))
            {
                var result = _circle.MeasureCircle(image, new CircleMeasurementRequest(new ImageCirclePx(240, 320, 84)));
                Assert.IsFalse(result.IsSuccess);
                Assert.IsTrue(result.Value.IsNoFit);
                Assert.AreEqual(0, result.Value.EdgePointCount);
            }
        }

        [TestMethod]
        public void InvalidCircleIsNotEmptyHole()
        {
            using (var image = Sample())
                Assert.AreEqual(OperationFailureKind.ValidationError, _circle.MeasureCircle(image, new CircleMeasurementRequest(default)).FailureKind);
        }

        [TestMethod]
        public void DisabledEdgesUseAlgebraicFit()
        {
            using (var image = Sample())
            {
                var r = Success(_circle.MeasureCircle(image, new CircleMeasurementRequest(new ImageCirclePx(240, 320, 84), disableRegion: new Rectangle1RoiShape("d", 0, 0, 240, 639))));
                Assert.IsTrue(r.EdgePointsPx.All(p => p.RowPx > 240));
                Assert.IsTrue(Math.Abs(r.CirclePx.RadiusPx - 84) < 2);
            }
        }

        [TestMethod]
        public void CircleRoundingCanBeDisabled()
        {
            using (var image = Sample())
            {
                var initial = new ImageCirclePx(240, 320, 84);
                var raw = Success(_circle.MeasureCircle(image, new CircleMeasurementRequest(initial, legacyFourDecimalRounding: false)));
                var rounded = Success(_circle.MeasureCircle(image, new CircleMeasurementRequest(initial)));
                Near(Math.Round(raw.CirclePx.RadiusPx, 4), rounded.CirclePx.RadiusPx);
                Assert.AreNotEqual(raw.CirclePx.RadiusPx, rounded.CirclePx.RadiusPx);
            }
        }
    }
}
