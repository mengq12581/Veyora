using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;
using Veyora.Core.Geometry;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Station6418.Domain;
using Veyora.Station6418.Domain.FlowAdapters;
using Veyora.Station6418.Domain.Inspection;
using Veyora.Tests.Platform;

namespace Veyora.Tests.PreB1
{
    /// <summary>
    /// Pre-B1 2B：6418 工站引用迁移必须留在 Station6418.Domain 扩展层，核心 Flow 不感知工站字段；
    /// 升级后工站设置按节点 ID 引用，改名安全，未知扩展与布局边界保留。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class Station6418IdentityExtensionTests
    {
        [TestMethod]
        public void Station6418Extension_MigratesStationRefsToIds_KeepsFlowCoreGeneric_AndSurvivesRenameReopen()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("preb1-station6418");
            try
            {
                ProjectDocument<StationData> legacy = BuildLegacyStationDocument();
                string legacyJson = ProjectJson.Write(legacy);
                string legacyPath = Path.Combine(workDirectory, "station6418-legacy-v2.rvproj.json");
                File.WriteAllText(legacyPath, legacyJson, new System.Text.UTF8Encoding(false));
                byte[] legacyBytes = File.ReadAllBytes(legacyPath);
                ProjectDocument<StationData> document = ProjectJson.ReadFile<StationData>(legacyPath);
                Assert.AreEqual(2, document.SourceSchemaVersion);

                var extension = new Station6418ProjectReferenceExtension();
                Assert.AreEqual("Veyora.Station6418.Domain", extension.GetType().Assembly.GetName().Name);
                Assert.AreEqual("Veyora.Flow", typeof(ProjectIdentityMigration).Assembly.GetName().Name);
                Assert.IsFalse(typeof(ProjectIdentityMigration).Assembly.GetReferencedAssemblies()
                    .Any(name => name.Name.IndexOf("6418", StringComparison.OrdinalIgnoreCase) >= 0
                        || name.Name.IndexOf("Station", StringComparison.OrdinalIgnoreCase) >= 0),
                    "Flow 内核不得引用 6418/Station 域程序集");

                ProjectIdentityMigrationReport report = ProjectIdentityMigration.Upgrade(document, new[] { extension });
                Assert.AreEqual(3, document.SchemaVersion);
                Assert.AreEqual(2, document.SourceSchemaVersion);
                ProjectFlow<StationData> flow = document.Flows.Single();
                Dictionary<string, ProjectNode> byName = FlowNodeIdentity.WalkNodes(flow.Nodes).ToDictionary(node => node.Name);

                ScrewSettings settings = flow.Station.Settings;
                Assert.AreEqual(byName["模板匹配0"].Id, settings.Datum);
                Assert.AreEqual(byName["圆心测量0"].Id, settings.Bore);
                Assert.AreEqual(byName["圆心测量1"].Id, settings.Head);
                Assert.AreEqual(byName["条件0"].Id, settings.Geometry);
                Assert.AreEqual(byName["条件0"].Id, settings.Silver);
                Assert.AreEqual(ScrewColor.Silver, settings.Color);
                CollectionAssert.Contains(report.Rewrites.Select(item => item.Path).ToList(), "Station.Settings.Datum");

                Assert.AreEqual("@" + byName["图像采集0"].Id + ":Image", (string)byName["模板匹配0"].Parameters["mImages"]);
                Assert.AreEqual("@" + byName["亮度检查0"].Id + ":Mean", (string)byName["条件0"].Parameters["mFuncStr1"]);

                // 旧布局按名称建键时迁移到 ID；其他未知扩展保留。
                Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(document, flow.Name, byName["模板匹配0"].Id, out NodeLayoutEntry migratedLayout));
                Assert.AreEqual(15.5, migratedLayout.X);
                Assert.IsTrue(JToken.DeepEquals(new JObject { ["keep"] = 42 }, document.Extensions["acme.keep"]));

                // 改名后工站设置与布局仍按 ID 稳定指向原节点，未知文本不回写。
                NodeReferenceService.RenameNode(flow, byName["模板匹配0"].Id, "匹配改名");
                NodeReferenceService.RenameNode(flow, byName["圆心测量0"].Id, "锁前孔改名");
                NodeReferenceService.RenameNode(flow, byName["条件0"].Id, "几何条件改名");
                Assert.AreEqual(byName["模板匹配0"].Id, flow.Station.Settings.Datum);
                Assert.AreEqual(byName["圆心测量0"].Id, flow.Station.Settings.Bore);
                Assert.AreEqual(byName["条件0"].Id, flow.Station.Settings.Geometry);

                string v3Path = Path.Combine(workDirectory, "station6418-v3.rvproj.json");
                Assert.ThrowsException<ProjectSaveRequiresSaveAsException>(
                    () => ProjectJson.WriteFile(legacyPath, document));
                CollectionAssert.AreEqual(legacyBytes, File.ReadAllBytes(legacyPath), "v2 升级另存不得覆盖原件");
                ProjectJson.WriteFile(v3Path, document);
                CollectionAssert.AreEqual(legacyBytes, File.ReadAllBytes(legacyPath));
                ProjectDocument<StationData> reopened = ProjectJson.ReadFile<StationData>(v3Path);
                Assert.AreEqual(3, reopened.SchemaVersion);
                string reopenedBy = FlowNodeIdentity.WalkNodes(reopened.Flows.Single().Nodes).ToDictionary(node => node.Name)["匹配改名"].Id;
                Assert.AreEqual(reopenedBy, reopened.Flows.Single().Station.Settings.Datum);
                Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(reopened, reopened.Flows.Single().Name, reopenedBy, out NodeLayoutEntry reopenedLayout));
                Assert.AreEqual(15.5, reopenedLayout.X);
                string reopenedJson = ProjectJson.Write(reopened);
                Assert.AreEqual(reopenedJson, ProjectJson.Write(ProjectJson.Read<StationData>(reopenedJson)));
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void Station6418Extension_UnresolvedStationNodeFailsExplicitlyWithoutPartialUpgrade()
        {
            ProjectDocument<StationData> document = BuildLegacyStationDocument();
            document.Flows.Single().Station.Settings.Datum = "不存在的节点";
            string before = ProjectJson.Write(document);

            InvalidDataException error = Assert.ThrowsException<InvalidDataException>(
                () => ProjectIdentityMigration.Upgrade(document, new[] { new Station6418ProjectReferenceExtension() }));
            StringAssert.Contains(error.Message, "不存在的节点");
            Assert.AreEqual(2, document.SchemaVersion);
            Assert.IsTrue(FlowNodeIdentity.WalkNodes(document.Flows.Single().Nodes).All(node => node.Id == null));
            Assert.AreEqual("不存在的节点", document.Flows.Single().Station.Settings.Datum);
            Assert.AreEqual(before, ProjectJson.Write(document), "扩展迁移失败不得留下部分修改");
        }

        [TestMethod, Timeout(180000)]
        public async Task Upgraded6418DemoProject_RenameSaveReopen_ReplaysAll24HolesWithinGoldenTolerance()
        {
            string baselineRoot = PlatformTestKit.ResolveBaselineRoot();
            string migratedDir = Path.Combine(baselineRoot, "migrated-rvproj");
            string sourcePath = Path.Combine(migratedDir, "6418-demo.rvproj.json");
            byte[] sourceBefore = File.ReadAllBytes(sourcePath);

            ProjectDocument<StationData> document = ProjectJson.ReadFile<StationData>(sourcePath);
            Assert.AreEqual(1, document.SourceSchemaVersion);
            ProjectIdentityMigration.Upgrade(document, new[] { new Station6418ProjectReferenceExtension() });
            Assert.AreEqual(3, document.SchemaVersion);

            ProjectFlow<StationData> flow = document.Flows.Single();
            Dictionary<string, ProjectNode> byName = FlowNodeIdentity.WalkNodes(flow.Nodes).ToDictionary(node => node.Name);
            NodeReferenceService.RenameNode(flow, byName["图像采集0"].Id, "升级后图像采集");
            NodeReferenceService.RenameNode(flow, byName["模板匹配0"].Id, "升级后模板匹配");
            NodeReferenceService.RenameNode(flow, byName["位置修正0"].Id, "升级后位置修正");
            NodeReferenceService.RenameNode(flow, byName["亮度检查0"].Id, "升级后亮度检查");
            NodeReferenceService.RenameNode(flow, byName["如果0"].Id, "升级后几何条件");
            NodeReferenceService.RenameNode(flow, byName["如果1"].Id, "升级后反光条件");
            Assert.AreEqual(byName["模板匹配0"].Id, flow.Station.Settings.Datum);
            Assert.AreEqual(byName["如果0"].Id, flow.Station.Settings.Geometry);

            string workDirectory = PlatformTestKit.CreateTempDirectory("preb1-6418-upgraded");
            try
            {
                string upgradedPath = Path.Combine(workDirectory, "6418-demo.v3.rvproj.json");
                ProjectJson.WriteFile(upgradedPath, document);
                CollectionAssert.AreEqual(sourceBefore, File.ReadAllBytes(sourcePath), "升级另存不得修改 v1 原件");
                ProjectDocument<StationData> reopened = ProjectJson.ReadFile<StationData>(upgradedPath);
                ProjectFlow<StationData> replayFlow = reopened.Flows.Single();

                JObject truth = JObject.Parse(File.ReadAllText(Path.Combine(baselineRoot, "golden-results", "demo.json")));
                JArray rows = (JArray)truth["rows"];
                Assert.AreEqual(24, rows.Count);

                var orchestrator = new PartInspectionOrchestrator();
                using (var modelCache = new HalconModelCache())
                {
                    for (int i = 0; i < rows.Count; i++)
                    {
                        JObject expected = (JObject)rows[i];
                        string prePath = Path.Combine(baselineRoot, "sandbox", "before", (string)expected["preImage"]);
                        string postPath = Path.Combine(baselineRoot, "sandbox", "after", (string)expected["postImage"]);
                        var request = new SingleHoleInspectionRequest(
                            replayFlow,
                            migratedDir,
                            (string)expected["Key"],
                            prePath,
                            postPath,
                            ParseColor((string)expected["Color"]));
                        OperationResult<HoleInspectionResult> run = await orchestrator.InspectSingleHoleAsync(
                            request, modelCache, CancellationToken.None);
                        Assert.IsNotNull(run.Value, "demo/" + (string)expected["Key"] + " 未返回判定结果：" + run.Message);
                        AssertHoleMatchesGolden("demo-v3", expected, run.Value);
                    }
                }

                CollectionAssert.AreEqual(sourceBefore, File.ReadAllBytes(sourcePath));
                string upgradedJson = File.ReadAllText(upgradedPath);
                Assert.AreEqual(upgradedJson, ProjectJson.Write(ProjectJson.Read<StationData>(upgradedJson)));
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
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
            Assert.IsTrue(error < 1e-6,
                string.Format(CultureInfo.InvariantCulture, "{0}: expected={1:G17}, actual={2:G17}, err={3:E6}", label, expected, actual, error));
        }

        private static ProjectDocument<StationData> BuildLegacyStationDocument()
        {
            var flow = new ProjectFlow<StationData> { Name = "6418流程" };
            flow.Nodes.Add(Node(ToolTypeIds.Camera, "图像采集0"));
            flow.Nodes.Add(Node(ToolTypeIds.Matching, "模板匹配0", new JObject
            {
                ["mImages"] = "图像采集0:Image",
                ["mRoiList"] = new JObject
                {
                    ["模板匹配0Search"] = new JObject { ["row1"] = 0.0, ["col1"] = 0.0, ["row2"] = 10.0, ["col2"] = 10.0 }
                }
            }));
            flow.Nodes.Add(Node(ToolTypeIds.MeasureCircle, "圆心测量0", new JObject
            {
                ["mImages"] = "模板匹配0:Image"
            }));
            flow.Nodes.Add(Node(ToolTypeIds.MeasureCircle, "圆心测量1", new JObject
            {
                ["mImages"] = "模板匹配0:Image"
            }));
            flow.Nodes.Add(Node(ToolTypeIds.LumaCheck, "亮度检查0", new JObject
            {
                ["mImages"] = "模板匹配0:Image",
                ["mRoi"] = "圆心测量0:Circle"
            }));
            flow.Nodes.Add(new ConditionBlockNode
            {
                Name = "条件0",
                Parameters = new JObject
                {
                    ["mFuncStr1"] = "亮度检查0:Mean",
                    ["mFuncType1"] = "大于",
                    ["mFuncData1"] = "10",
                    ["mFuncStr2"] = "亮度检查0:Max",
                    ["mFuncType2"] = "小于",
                    ["mFuncData2"] = "200"
                }
            });
            flow.Station = new StationData
            {
                Settings = new ScrewSettings
                {
                    Color = ScrewColor.Silver,
                    BlackLimit = 80.0,
                    RadiusTolerance = 2.0,
                    Datum = "模板匹配0",
                    Bore = "圆心测量0",
                    Head = "圆心测量1",
                    Geometry = "条件0",
                    Silver = "条件0"
                }
            };

            var document = new ProjectDocument<StationData>
            {
                Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
                {
                    ["acme.keep"] = new JObject { ["keep"] = 42 },
                    [StudioLayoutService.ExtensionKey] = new JObject
                    {
                        ["version"] = 1,
                        ["flows"] = new JObject
                        {
                            ["6418流程"] = new JObject
                            {
                                ["viewport"] = new JObject { ["offsetX"] = 0.0, ["offsetY"] = 0.0, ["zoom"] = 1.0 },
                                ["nodes"] = new JObject
                                {
                                    ["模板匹配0"] = new JObject { ["x"] = 15.5, ["y"] = 25.0, ["collapsed"] = false }
                                }
                            }
                        }
                    }
                }
            };
            document.Flows.Add(flow);
            return document;
        }

        private static ProjectNode Node(string toolTypeId, string name, JObject parameters = null)
        {
            return new ProjectNode
            {
                ToolTypeId = toolTypeId,
                Name = name,
                Parameters = parameters ?? new JObject()
            };
        }
    }
}
