using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

using HalconDotNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Core.Geometry;
using Veyora.Core.Roi;
using Veyora.Halcon;

namespace Veyora.Tests.Halcon
{
    public sealed partial class KernelTests
    {
        private bool _compareAngles;

        private int _angleComparisons;

        private int _differentPoses;

        private double _maxGoldenError;

        [DataTestMethod]
        [DataRow("demo", 24)]
        [DataRow("multi-good", 6)]
        [DataRow("multi-mixed", 6)]
        [DataRow("product-a", 6)]
        [DataRow("product-b", 2)]
        [DataRow("carrier-good", 27)]
        [DataRow("carrier-mixed", 27)]
        [DataRow("left", 27)]
        [DataRow("right", 27)]
        public void NumericChainMatchesGolden(string name, int count)
        {
            _compareAngles = true;
            _angleComparisons = 0;
            _differentPoses = 0;
            _maxGoldenError = 0;
            var truth = ReadTruth(name);
            Assert.AreEqual(count, truth["rows"].Count());
            var flow = ReadFlow(truth);
            using (var cache = new HalconModelCache())
            {
                foreach (var row in truth["rows"])
                {
                    try
                    {
                        RunHole(flow, row, cache);
                    }
                    catch (Exception ex)
                    {
                        Assert.Fail(name + "/" + row["Key"] + " " + ex);
                    }
                }
            }

            Assert.IsTrue(_angleComparisons > 0);
            Console.WriteLine($"{name} ({count}孔) 比较 {_angleComparisons} 次，位姿或状态不同 {_differentPoses} 次，最大绝对误差 {_maxGoldenError:E6}。");
        }

        private static JObject ReadTruth(string name) => JObject.Parse(File.ReadAllText(Path.Combine(Golden, "golden-results", name + ".json")));

        private static JToken ReadFlow(JObject truth) => JObject.Parse(File.ReadAllText(Path.Combine(Golden, "migrated-rvproj", Path.GetFileNameWithoutExtension((string)truth["project"]) + ".rvproj.json")))["Flows"][0];

        private static ImagePosePx Pose(JToken p) => new ImagePosePx((double)p["Y"], (double)p["X"], (double)p["Phi"]);

        private void CompareGolden(double expected, double actual)
        {
            double error = Math.Abs(expected - actual);
            if (error > _maxGoldenError)
                _maxGoldenError = error;
            Near(expected, actual);
        }

        private void CompareCircle(JToken expected, ImageCirclePx circle)
        {
            CompareGolden((double)expected["Row"], circle.CenterRowPx);
            CompareGolden((double)expected["Col"], circle.CenterColumnPx);
            CompareGolden((double)expected["Radius"], circle.RadiusPx);
        }

        [DllImport("user32.dll")]
        private static extern int GetGuiResources(IntPtr process, int flags);

        private sealed class Cycle : IDisposable
        {
            private readonly HalconResourceBag _resources = new HalconResourceBag();
            private readonly List<HalconObjectGuard<HImage>> _images = new List<HalconObjectGuard<HImage>>();
            public int ActiveGuards => _images.Count(g => g.HasValue);

            public HalconObjectGuard<HImage> Own(HalconObjectGuard<HImage> guard)
            {
                _images.Add(guard);
                return _resources.Own(guard);
            }

            public void Dispose() => _resources.Dispose();
        }

        private void RunHole(JToken flow, JToken row, HalconModelCache cache, bool render = false)
        {
            var bag = new Cycle();
            using (bag)
            {
                var bore = Stage(flow, row, 0, cache, bag, default);
                if (bore.IsValid)
                    Stage(flow, row, 7, cache, bag, bore, render);
            }

            Assert.AreEqual(0, bag.ActiveGuards);
        }

        private ImageCirclePx Stage(JToken flow, JToken row, int offset, HalconModelCache cache, Cycle bag, ImageCirclePx bore, bool render = false)
        {
            bool pre = offset == 0;
            string prefix = pre ? "pre" : "post";
            string file = (string)row[prefix + "Image"];
            string path = file.Contains("-") ? Path.Combine(Golden, "sandbox/pair", file) : Path.Combine(Samples, pre ? "before" : "after", file);
            var source = bag.Own(Success(_images.ReadImageFromFile(path))).Value;
            var nodes = flow["Nodes"];
            var node = nodes[offset + 1];
            var model = Success(cache.Borrow(Path.Combine(Golden, "migrated-rvproj", (string)node["ModelPath"]), MatchingModelKind.Shape));
            var p = node["Parameters"];
            var roi = p["mRoiList"][(string)node["Name"] + "Search"];
            var search = new Rectangle1RoiShape("s", (double)roi["row1"], (double)roi["col1"], (double)roi["row2"], (double)roi["col2"]);
            var match = _match.FindModel(source, model, new MatchingFindRequest(search, (double)p["mModeCoord"]["Phi"], (double)p["mMinScore"], (int)p["mMathNumb"], (double)p["mMaxOverl"], (double)p["mGreedDeg"]));
            if (!render && _compareAngles)
            {
                var narrow = _match.FindModel(source, model, new MatchingFindRequest(search, (double)p["mModeCoord"]["Phi"], (double)p["mMinScore"], (int)p["mMathNumb"], (double)p["mMaxOverl"], (double)p["mGreedDeg"], useLegacyLoadedDefaults: false, startDeg: (double)p["mStarPhi"], endDeg: (double)p["mOverPhi"]));
                _angleComparisons++;
                if (match.IsSuccess != narrow.IsSuccess || match.IsSuccess && !match.Value.MatchedPosePx.Equals(narrow.Value.MatchedPosePx))
                    _differentPoses++;
            }

            var rim = row[prefix + "Rim"];
            if (!match.IsSuccess)
            {
                Assert.AreEqual(JTokenType.Null, rim.Type);
                Assert.AreEqual(OperationFailureKind.AlgorithmFailed, match.FailureKind);
                return default;
            }

            var current = match.Value.MatchedPosePx;
            for (int i = 2; i <= 4; i += 2)
            {
                var reference = Pose(nodes[offset + i]["Parameters"]["mReference"]);
                source = bag.Own(Success(_position.Correct(source, new PositionCorrectionRequest(reference, current))).CorrectedImage).Value;
                var settings = nodes[offset + i + 1]["Parameters"];
                var initial = settings["mIntCircle"];
                var info = settings["mMeasInfo"];
                var circle = new ImageCirclePx((double)initial["CenterY"], (double)initial["CenterX"], (double)initial["Radius"]);
                if (i == 2 && file == "shift.png")
                {
                    var taught = flow.SelectTokens("$..Rim").First(r => r.Type == JTokenType.Object);
                    circle = new ImageCirclePx((double)taught["Y"], (double)taught["X"], (double)taught["Radius"]);
                }

                var measured = _circle.MeasureCircle(source, new CircleMeasurementRequest(circle, (double)info["Length1"], (double)info["Length2"], (double)info["Threshold"], (int)info["PointsOrder"]));
                var expected = i == 2 ? rim : row[pre ? "bore" : "head"];
                if (expected.Type == JTokenType.Null)
                {
                    Assert.IsFalse(measured.IsSuccess);
                    Assert.IsTrue(measured.Value.IsNoFit);
                    return default;
                }

                var actual = Success(measured).CirclePx;
                CompareCircle(expected, actual);
                current = new ImagePosePx(actual.CenterRowPx, actual.CenterColumnPx, 0);
                if (i == 2)
                    continue;
                var delta = GeometryMath.MeasurePointToPoint(pre ? 320 : bore.CenterColumnPx, pre ? 240 : bore.CenterRowPx, actual.CenterColumnPx, actual.CenterRowPx);
                CompareGolden((double)row[prefix]["Distance"], delta.DistancePx);
                CompareGolden((double)row[prefix]["DeltaX"], delta.DeltaXPx);
                CompareGolden((double)row[prefix]["DeltaY"], delta.DeltaYPx);
                if (!pre)
                {
                    var shape = new CircleRoiShape("luma", actual.CenterRowPx, actual.CenterColumnPx, (double)nodes[14]["Parameters"]["mIntCircle"]["Radius"]);
                    var cropped = bag.Own(Success(_roi.CreateRoi(source, new CreateRoiRequest(shape))).CroppedImage);
                    var thresholds = nodes[15]["Parameters"];
                    var luma = Success(_luma.CheckLuma(cropped.Value, new LumaCheckRequest((double)thresholds["mMinThreshod"], (double)thresholds["mMaxThreshod"])));
                    if (render)
                    {
                        using (var frame = Success(VisionFrameSnapshot.CreateOwnedCopy(source, "head", measured.Value.Overlays, normalizeDisplayDomain: true)))
                        {
                            var preview = Success(_renderer.RenderAnnotatedJpeg(frame, new HeadlessRenderOptions(true)));
                            Assert.IsTrue(preview.JpegBytes.Length > 1000);
                        }
                    }

                    CompareGolden((double)row["Mean"], luma.MeanGray);
                    CompareGolden((double)row["Max"], luma.MaxGray);
                    CompareGolden((double)row["Area"], luma.ValidAreaPx);
                }

                return actual;
            }

            throw new InvalidOperationException();
        }

        [TestMethod]
        public void SixtyRoundsRemainStable()
        {
            var truth = ReadTruth("demo");
            var flow = ReadFlow(truth);
            using (var process = Process.GetCurrentProcess())
            using (var cache = new HalconModelCache())
            {
                for (int i = 0; i < 10; i++)
                    RunHole(flow, truth["rows"][0], cache, true);
                process.Refresh();
                long memory = process.PrivateMemorySize64;
                int gdi = GetGuiResources(process.Handle, 0);
                int handles = process.HandleCount;
                var samples = new List<long>();
                for (int i = 0; i < 60; i++)
                {
                    RunHole(flow, truth["rows"][0], cache, true);
                    if (i % 10 == 9)
                    {
                        process.Refresh();
                        samples.Add(process.PrivateMemorySize64);
                    }
                }

                double slope = samples.Select((bytes, index) => (index - 2.5) * bytes).Sum() / 17.5 / 10;
                Assert.IsTrue(slope < 512 * 1024, "私有内存每轮增长 " + slope);
                process.Refresh();
                int gdiDelta = GetGuiResources(process.Handle, 0) - gdi;
                int handleDelta = process.HandleCount - handles;
                Console.WriteLine("私有字节 " + string.Join(",", samples));
                Console.WriteLine($"内存差 {process.PrivateMemorySize64 - memory}，句柄差 {handleDelta}，GDI 差 {gdiDelta}");
                Assert.IsTrue(process.PrivateMemorySize64 - memory < 64L * 1024 * 1024);
                Assert.IsTrue(gdiDelta <= 0);
                Assert.IsTrue(handleDelta <= 5);
            }
        }
    }
}
