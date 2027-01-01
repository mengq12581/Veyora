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
using Veyora.Station6418.Domain.FlowAdapters;
using Veyora.Station6418.Domain.Inspection;

namespace Veyora.Tests.PreB1
{
    /// <summary>
    /// Pre-B1 覆盖缺口补齐：对 6418-multi / 6418-products / 6418-双件模拟验收 / carrier-54 四份旧方案
    /// 执行 v3 升级（挂载 Station6418ProjectReferenceExtension）→ 全节点改名 → 另存保护 → 保存复开 → 黄金精度回放。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class PreB1LegacyV3ReplayTests
    {
        private const double Tolerance = 1e-6;

        private static string BaselineRoot
        {
            get
            {
                string configured = Environment.GetEnvironmentVariable("VEYORA_BASELINE");
                return string.IsNullOrWhiteSpace(configured)
                    ? @"E:\jst\6418-bot-work\golden-baseline"
                    : configured.Trim();
            }
        }

        [TestMethod, Timeout(600000)]
        public async Task FourLegacyProjects_UpgradeV3WithStationExtension_RenameSaveAsReopen_ReplayGoldenPrecision()
        {
            string baseline = BaselineRoot;
            string migratedDir = Path.Combine(baseline, "migrated-rvproj");
            string workDirectory = Path.Combine(Path.GetTempPath(), "preb1-legacy-replay-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDirectory);
            try
            {
                var cases = new[]
                {
                    new ReplayCase("6418-multi", "multi-good", 0, @"sandbox\good.tsv", 6),
                    new ReplayCase("6418-multi", "multi-mixed", 0, @"sandbox\mixed.tsv", 6),
                    new ReplayCase("6418-products", "product-b", 0, @"sandbox\shift.tsv", 2),
                    new ReplayCase("6418-products", "product-a", 1, @"sandbox\good.tsv", 6),
                    new ReplayCase("6418-双件模拟验收", "left", 0, @"sandbox\pair\good.tsv", 27),
                    new ReplayCase("6418-双件模拟验收", "right", 1, @"sandbox\pair\mixed.tsv", 27),
                    new ReplayCase("carrier-54", "carrier-good", 0, @"sandbox\pair\good.tsv", 27),
                    new ReplayCase("carrier-54", "carrier-mixed", 0, @"sandbox\pair\mixed.tsv", 27)
                };

                foreach (string projectName in cases.Select(item => item.ProjectName).Distinct())
                {
                    string sourcePath = Path.Combine(migratedDir, projectName + ".rvproj.json");
                    byte[] sourceBytes = File.ReadAllBytes(sourcePath);
                    ProjectDocument<StationData> document = ProjectJson.ReadFile<StationData>(sourcePath);
                    Assert.AreEqual(1, document.SourceSchemaVersion, projectName);

                    ProjectIdentityMigration.Upgrade(document, new[] { new Station6418ProjectReferenceExtension() });
                    Assert.AreEqual(3, document.SchemaVersion, projectName);
                    ProjectFlow<StationData> flow = document.Flows.Single();
                    var nodes = FlowNodeIdentity.WalkNodes(flow.Nodes).ToList();
                    Assert.AreEqual(19, nodes.Count, projectName);

                    int suffix = 0;
                    foreach (ProjectNode node in nodes)
                    {
                        string renamed = "改名" + (++suffix).ToString("D2", CultureInfo.InvariantCulture) + "_" + node.Name;
                        NodeReferenceService.RenameNode(flow, node.Id, renamed);
                    }

                    Assert.ThrowsException<ProjectSaveRequiresSaveAsException>(
                        () => ProjectJson.WriteFile(sourcePath, document), projectName + " 升级 v3 后不得覆盖 v1 原件");
                    CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(sourcePath), projectName + " 原件字节必须不变");

                    string upgradedPath = Path.Combine(workDirectory, projectName + ".v3.rvproj.json");
                    ProjectJson.WriteFile(upgradedPath, document);
                    CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(sourcePath), projectName + " 另存后原件字节必须不变");

                    ProjectDocument<StationData> reopened = ProjectJson.ReadFile<StationData>(upgradedPath);
                    Assert.AreEqual(3, reopened.SchemaVersion, projectName);
                    Assert.AreEqual(3, reopened.SourceSchemaVersion, projectName);
                    string savedText = File.ReadAllText(upgradedPath, System.Text.Encoding.UTF8);
                    Assert.AreEqual(savedText, ProjectJson.Write(reopened), projectName + " 保存复开必须逐字节稳定");

                    ProjectFlow<StationData> replayFlow = reopened.Flows.Single();
                    foreach (ReplayCase replayCase in cases.Where(item => item.ProjectName == projectName))
                    {
                        await ReplayCaseAsync(replayCase, baseline, migratedDir, replayFlow);
                    }

                    Assert.AreEqual(savedText, File.ReadAllText(upgradedPath, System.Text.Encoding.UTF8), projectName + " 回放不得改写工程文件");
                    CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(sourcePath), projectName);
                }
            }
            finally
            {
                if (Directory.Exists(workDirectory))
                {
                    Directory.Delete(workDirectory, true);
                }
            }
        }

        private static async Task ReplayCaseAsync(
            ReplayCase replayCase,
            string baseline,
            string migratedDir,
            ProjectFlow<StationData> flow)
        {
            JObject truth = JObject.Parse(File.ReadAllText(Path.Combine(baseline, "golden-results", replayCase.TruthName + ".json")));
            JArray rows = (JArray)truth["rows"];
            Assert.AreEqual(replayCase.ExpectedCount, rows.Count, replayCase.TruthName);

            PartRecipe recipe = SelectRecipe(flow.Station, replayCase.RecipeIndex);
            string manifestPath = Path.Combine(baseline, replayCase.ManifestRelativePath);
            var request = new PartInspectionRequest(flow, migratedDir, recipe, manifestPath, generatePreviewSnapshots: false);
            var orchestrator = new PartInspectionOrchestrator();
            OperationResult<PartInspectionResult> run = await orchestrator.InspectPartAsync(
                request,
                (ev, ct) => Task.CompletedTask,
                CancellationToken.None);

            Assert.IsTrue(run.IsSuccess, replayCase.TruthName + " 编排失败：" + run.Message);
            PartInspectionResult part = run.Value;
            Assert.IsNotNull(part);
            Assert.AreEqual(replayCase.ExpectedCount, part.Holes.Count, replayCase.TruthName);
            Assert.AreEqual((string)truth["product"], part.ProductLabel, replayCase.TruthName);
            Assert.AreEqual((string)truth["serial"], part.PartSerial, replayCase.TruthName);
            Assert.AreEqual((string)truth["carrier"], part.CarrierId, replayCase.TruthName);

            for (int i = 0; i < rows.Count; i++)
            {
                AssertHoleMatchesGolden(replayCase.TruthName, (JObject)rows[i], part.Holes[i]);
            }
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
                recipes.AddRange(station.OtherRecipes.Where(recipe => recipe != null));
            }

            return recipes[index];
        }

        private static ScrewColor ParseColor(string text)
        {
            return string.Equals(text, "黑色", StringComparison.Ordinal) ? ScrewColor.Black : ScrewColor.Silver;
        }

        private static void AssertHoleMatchesGolden(string suite, JObject expected, HoleInspectionResult actual)
        {
            string tag = suite + "/" + (string)expected["Key"];
            Assert.AreEqual((string)expected["Key"], actual.HoleKey, tag + " Key");
            Assert.AreEqual(ParseColor((string)expected["Color"]), actual.TargetColor, tag + " Color");
            Assert.AreEqual((string)expected["Before"], actual.BeforeStatus, tag + " Before (Detail=" + actual.Detail + ")");
            Assert.AreEqual((string)expected["After"], actual.AfterStatus, tag + " After (Detail=" + actual.Detail + ")");
            Assert.AreEqual((string)expected["Detail"], actual.Detail, tag + " Detail");
            Assert.AreEqual((bool)expected["Pass"], actual.IsPass, tag + " Pass");
            AssertCircleEqual(tag + ".preRim", expected["preRim"], actual.PreRimCirclePx);
            AssertCircleEqual(tag + ".bore", expected["bore"], actual.BoreCirclePx);
            AssertCircleEqual(tag + ".postRim", expected["postRim"], actual.PostRimCirclePx);
            AssertCircleEqual(tag + ".head", expected["head"], actual.HeadCirclePx);
            AssertDeltaEqual(tag + ".pre", expected["pre"], actual.HoleDistancePx, actual.HoleDeltaXPx, actual.HoleDeltaYPx);
            AssertDeltaEqual(tag + ".post", expected["post"], actual.HeadDistancePx, actual.HeadDeltaXPx, actual.HeadDeltaYPx);
            AssertNearOrNull(tag + ".Mean", expected["Mean"], actual.LumaMean);
            AssertNearOrNull(tag + ".Max", expected["Max"], actual.LumaMax);
            AssertNearOrNull(tag + ".Area", expected["Area"], actual.LumaValidAreaPx);
        }

        private static void AssertCircleEqual(string label, JToken expected, ImageCirclePx? actual)
        {
            if (expected == null || expected.Type == JTokenType.Null)
            {
                Assert.IsFalse(actual.HasValue, label + " 期望 null");
                return;
            }

            Assert.IsTrue(actual.HasValue, label + " 期望非空圆");
            AssertNear(label + ".Row", (double)expected["Row"], actual.Value.CenterRowPx);
            AssertNear(label + ".Col", (double)expected["Col"], actual.Value.CenterColumnPx);
            AssertNear(label + ".Radius", (double)expected["Radius"], actual.Value.RadiusPx);
        }

        private static void AssertDeltaEqual(string label, JToken expected, double? distance, double? deltaX, double? deltaY)
        {
            if (expected == null || expected.Type == JTokenType.Null)
            {
                Assert.IsFalse(distance.HasValue || deltaX.HasValue || deltaY.HasValue, label + " 期望 null");
                return;
            }

            Assert.IsTrue(distance.HasValue && deltaX.HasValue && deltaY.HasValue, label + " 期望非空");
            AssertNear(label + ".Distance", (double)expected["Distance"], distance.Value);
            AssertNear(label + ".DeltaX", (double)expected["DeltaX"], deltaX.Value);
            AssertNear(label + ".DeltaY", (double)expected["DeltaY"], deltaY.Value);
        }

        private static void AssertNearOrNull(string label, JToken expected, double? actual)
        {
            if (expected == null || expected.Type == JTokenType.Null)
            {
                Assert.IsFalse(actual.HasValue, label + " 期望 null");
                return;
            }

            Assert.IsTrue(actual.HasValue, label + " 期望非空");
            AssertNear(label, (double)expected, actual.Value);
        }

        private static void AssertNear(string label, double expected, double actual)
        {
            double error = Math.Abs(expected - actual);
            Assert.IsTrue(error < Tolerance,
                string.Format(CultureInfo.InvariantCulture, "{0}: expected={1:G17}, actual={2:G17}, err={3:E6}", label, expected, actual, error));
        }

        private sealed class ReplayCase
        {
            public ReplayCase(string projectName, string truthName, int recipeIndex, string manifestRelativePath, int expectedCount)
            {
                ProjectName = projectName;
                TruthName = truthName;
                RecipeIndex = recipeIndex;
                ManifestRelativePath = manifestRelativePath;
                ExpectedCount = expectedCount;
            }

            public string ProjectName { get; }

            public string TruthName { get; }

            public int RecipeIndex { get; }

            public string ManifestRelativePath { get; }

            public int ExpectedCount { get; }
        }
    }
}
