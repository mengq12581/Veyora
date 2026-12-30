using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Core.Geometry;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Station6418.Domain;
using Veyora.Station6418.Domain.Inspection;

namespace Veyora.Tests.Integration
{
    /// <summary>
    /// 152 孔黄金真值全量回归：5 份迁移 .rvproj.json 全量无界面跑通，
    /// 校验圆心/半径/Distance/DeltaX/DeltaY/Mean/Max/Area 绝对误差 &lt; 1e-6，
    /// 且 Before/After/Detail/Pass/null 逐项全等，同时验证工程文档全程零篡改。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class GoldenRegressionTests
    {
        private const string GoldenRoot = @"E:\jst\6418-bot-work\golden-baseline";
        private const double Tolerance = 1e-6;

        [TestMethod]
        public async Task DemoProject_24Holes_MatchesGoldenTruth()
        {
            JObject truth = ReadTruth("demo");
            JArray rows = (JArray)truth["rows"];
            Assert.AreEqual(24, rows.Count);

            string projPath = Path.Combine(GoldenRoot, "migrated-rvproj", "6418-demo.rvproj.json");
            string originalJson = File.ReadAllText(projPath);
            ProjectDocument<StationData> document = ProjectJson.Read<StationData>(originalJson);
            string beforeSnapshot = ProjectJson.Write(document);
            ProjectFlow<StationData> flow = document.Flows.Single();

            var orchestrator = new PartInspectionOrchestrator();
            double maxError = 0.0;

            using (var modelCache = new HalconModelCache())
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    JObject expected = (JObject)rows[i];
                    string key = (string)expected["Key"];
                    ScrewColor color = ParseColor((string)expected["Color"]);
                    string prePath = Path.Combine(GoldenRoot, "sandbox", "before", (string)expected["preImage"]);
                    string postPath = Path.Combine(GoldenRoot, "sandbox", "after", (string)expected["postImage"]);

                    var req = new SingleHoleInspectionRequest(
                        flow,
                        Path.Combine(GoldenRoot, "migrated-rvproj"),
                        key,
                        prePath,
                        postPath,
                        color);

                    OperationResult<HoleInspectionResult> run = await orchestrator.InspectSingleHoleAsync(
                        req,
                        modelCache,
                        CancellationToken.None);

                    Assert.IsNotNull(run.Value, "demo/" + key + " 未返回判定结果：" + run.Message);
                    AssertHoleMatchesGolden("demo", expected, run.Value, ref maxError);
                }
            }

            Assert.AreEqual(beforeSnapshot, ProjectJson.Write(document), "单孔回放不得篡改原始工程文档。");
            Console.WriteLine($"demo (24孔) 全部通过，最大绝对误差 {maxError:E6}。");
        }

        [DataTestMethod]
        [DataRow("multi-good", "6418-multi.rvproj.json", 0, @"sandbox\good.tsv", 6)]
        [DataRow("multi-mixed", "6418-multi.rvproj.json", 0, @"sandbox\mixed.tsv", 6)]
        [DataRow("product-b", "6418-products.rvproj.json", 0, @"sandbox\shift.tsv", 2)]
        [DataRow("product-a", "6418-products.rvproj.json", 1, @"sandbox\good.tsv", 6)]
        [DataRow("left", "6418-双件模拟验收.rvproj.json", 0, @"sandbox\pair\good.tsv", 27)]
        [DataRow("right", "6418-双件模拟验收.rvproj.json", 1, @"sandbox\pair\mixed.tsv", 27)]
        [DataRow("carrier-good", "carrier-54.rvproj.json", 0, @"sandbox\pair\good.tsv", 27)]
        [DataRow("carrier-mixed", "carrier-54.rvproj.json", 0, @"sandbox\pair\mixed.tsv", 27)]
        public async Task PartProjects_128Holes_MatchGoldenTruth(
            string truthName,
            string projectFileName,
            int recipeIndex,
            string relativeManifest,
            int expectedCount)
        {
            JObject truth = ReadTruth(truthName);
            JArray rows = (JArray)truth["rows"];
            Assert.AreEqual(expectedCount, rows.Count);

            string migratedDir = Path.Combine(GoldenRoot, "migrated-rvproj");
            string projPath = Path.Combine(migratedDir, projectFileName);
            ProjectDocument<StationData> document = ProjectJson.Read<StationData>(File.ReadAllText(projPath));
            string beforeSnapshot = ProjectJson.Write(document);
            ProjectFlow<StationData> flow = document.Flows.Single();

            PartRecipe recipe = SelectRecipe(flow.Station, recipeIndex);
            string manifestPath = Path.Combine(GoldenRoot, relativeManifest);

            var orchestrator = new PartInspectionOrchestrator();
            var request = new PartInspectionRequest(flow, migratedDir, recipe, manifestPath, generatePreviewSnapshots: false);

            int progressEvents = 0;
            OperationResult<PartInspectionResult> run = await orchestrator.InspectPartAsync(
                request,
                (ev, ct) =>
                {
                    if (ev.IsCompleted)
                    {
                        progressEvents++;
                    }

                    return Task.CompletedTask;
                },
                CancellationToken.None);

            Assert.IsTrue(run.IsSuccess, truthName + " 编排失败：" + run.Message);
            PartInspectionResult part = run.Value;
            Assert.AreEqual(expectedCount, progressEvents);
            Assert.AreEqual(expectedCount, part.Holes.Count);
            Assert.AreEqual((string)truth["product"], part.ProductLabel);
            Assert.AreEqual((string)truth["serial"], part.PartSerial);
            Assert.AreEqual((string)truth["carrier"], part.CarrierId);

            double maxError = 0.0;
            for (int i = 0; i < rows.Count; i++)
            {
                AssertHoleMatchesGolden(truthName, (JObject)rows[i], part.Holes[i], ref maxError);
            }

            Assert.AreEqual(beforeSnapshot, ProjectJson.Write(document), truthName + " 编排回放不得篡改原始工程文档。");
            Console.WriteLine($"{truthName} ({expectedCount}孔) 全部通过，最大绝对误差 {maxError:E6}。");
        }

        private static JObject ReadTruth(string name)
        {
            string path = Path.Combine(GoldenRoot, "golden-results", name + ".json");
            return JObject.Parse(File.ReadAllText(path));
        }

        private static PartRecipe SelectRecipe(StationData station, int index)
        {
            var recipes = new List<PartRecipe>();
            if (station.Recipe != null)
            {
                recipes.Add(station.Recipe);
            }

            if (station.OtherRecipes != null)
            {
                recipes.AddRange(station.OtherRecipes.Where(r => r != null));
            }

            return recipes[index];
        }

        private static ScrewColor ParseColor(string text)
        {
            return string.Equals(text, "黑色", StringComparison.Ordinal) ? ScrewColor.Black : ScrewColor.Silver;
        }

        private static void AssertHoleMatchesGolden(
            string suite,
            JObject expected,
            HoleInspectionResult actual,
            ref double maxError)
        {
            string tag = suite + "/" + (string)expected["Key"];

            Assert.AreEqual((string)expected["Key"], actual.HoleKey, tag + " Key");
            Assert.AreEqual(expected["Request"].Type == JTokenType.Null ? null : (string)expected["Request"], actual.RequestId, tag + " Request");
            Assert.AreEqual(ParseColor((string)expected["Color"]), actual.TargetColor, tag + " Color");

            Assert.AreEqual((string)expected["Before"], actual.BeforeStatus, tag + " Before (Detail=" + actual.Detail + ")");
            Assert.AreEqual((string)expected["After"], actual.AfterStatus, tag + " After (Detail=" + actual.Detail + ")");
            Assert.AreEqual((string)expected["Detail"], actual.Detail, tag + " Detail");
            Assert.AreEqual((bool)expected["Pass"], actual.IsPass, tag + " Pass");

            AssertCircleEqual(tag + ".preRim", expected["preRim"], actual.PreRimCirclePx, ref maxError);
            AssertCircleEqual(tag + ".bore", expected["bore"], actual.BoreCirclePx, ref maxError);
            AssertCircleEqual(tag + ".postRim", expected["postRim"], actual.PostRimCirclePx, ref maxError);
            AssertCircleEqual(tag + ".head", expected["head"], actual.HeadCirclePx, ref maxError);

            AssertDeltaEqual(tag + ".pre", expected["pre"], actual.HoleDistancePx, actual.HoleDeltaXPx, actual.HoleDeltaYPx, ref maxError);
            AssertDeltaEqual(tag + ".post", expected["post"], actual.HeadDistancePx, actual.HeadDeltaXPx, actual.HeadDeltaYPx, ref maxError);

            AssertNullableDoubleEqual(tag + ".Mean", expected["Mean"], actual.LumaMean, ref maxError);
            AssertNullableDoubleEqual(tag + ".Max", expected["Max"], actual.LumaMax, ref maxError);
            AssertNullableDoubleEqual(tag + ".Area", expected["Area"], actual.LumaValidAreaPx, ref maxError);
        }

        private static void AssertCircleEqual(string label, JToken expected, ImageCirclePx? actual, ref double maxError)
        {
            if (expected == null || expected.Type == JTokenType.Null)
            {
                Assert.IsFalse(actual.HasValue, label + " 期望 null，实际 " + actual);
                return;
            }

            Assert.IsTrue(actual.HasValue, label + " 期望非空圆，实际 null");
            AssertNear(label + ".Row", (double)expected["Row"], actual.Value.CenterRowPx, ref maxError);
            AssertNear(label + ".Col", (double)expected["Col"], actual.Value.CenterColumnPx, ref maxError);
            AssertNear(label + ".Radius", (double)expected["Radius"], actual.Value.RadiusPx, ref maxError);
        }

        private static void AssertDeltaEqual(
            string label,
            JToken expected,
            double? distance,
            double? deltaX,
            double? deltaY,
            ref double maxError)
        {
            if (expected == null || expected.Type == JTokenType.Null)
            {
                Assert.IsFalse(distance.HasValue, label + ".Distance 期望 null");
                Assert.IsFalse(deltaX.HasValue, label + ".DeltaX 期望 null");
                Assert.IsFalse(deltaY.HasValue, label + ".DeltaY 期望 null");
                return;
            }

            Assert.IsTrue(distance.HasValue, label + ".Distance 期望非空");
            Assert.IsTrue(deltaX.HasValue, label + ".DeltaX 期望非空");
            Assert.IsTrue(deltaY.HasValue, label + ".DeltaY 期望非空");
            AssertNear(label + ".Distance", (double)expected["Distance"], distance.Value, ref maxError);
            AssertNear(label + ".DeltaX", (double)expected["DeltaX"], deltaX.Value, ref maxError);
            AssertNear(label + ".DeltaY", (double)expected["DeltaY"], deltaY.Value, ref maxError);
        }

        private static void AssertNullableDoubleEqual(string label, JToken expected, double? actual, ref double maxError)
        {
            if (expected == null || expected.Type == JTokenType.Null)
            {
                Assert.IsFalse(actual.HasValue, label + " 期望 null，实际 " + actual);
                return;
            }

            Assert.IsTrue(actual.HasValue, label + " 期望非空，实际 null");
            AssertNear(label, (double)expected, actual.Value, ref maxError);
        }

        private static void AssertNear(string label, double expected, double actual, ref double maxError)
        {
            double error = Math.Abs(expected - actual);
            if (error > maxError)
            {
                maxError = error;
            }

            Assert.IsTrue(
                error < Tolerance,
                string.Format(CultureInfo.InvariantCulture, "{0}: expected={1:G17}, actual={2:G17}, err={3:E6}", label, expected, actual, error));
        }
    }
}
