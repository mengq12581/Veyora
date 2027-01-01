using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Platform;
using Veyora.Platform.FlowAdapters;
using Veyora.Platform.Projects;
using Veyora.Station6418.Domain;
using Veyora.Station6418.Domain.FlowAdapters;
using Veyora.Station6418.Wpf.Runtime;
using Veyora.Station6418.Wpf.Services;
using Veyora.Tests.Platform;

namespace Veyora.Tests.PreB1
{
    /// <summary>
    /// 单文件工程包（.vy）真实回放：纯平台与 6418 均执行“只复制单一 .VY 到独立目录 → 删除源资产目录 → 重开并回放”，
    /// 同时覆盖中文路径、布局与配方保留、缺件拒绝且不回退原目录、锁定目标与隔离检测子进程加载。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class ProjectPackageReplayTests
    {
        private static string GoldenRoot
        {
            get { return PlatformTestKit.ResolveBaselineRoot(); }
        }

        private static string MigratedDir
        {
            get { return Path.Combine(GoldenRoot, "migrated-rvproj"); }
        }

        private static VyPackageOptions Options(string workDirectory)
        {
            return new VyPackageOptions { WorkRootDirectory = Path.Combine(workDirectory, "vy-work") };
        }

        [TestMethod, Timeout(300000)]
        public async Task PurePlatform_ReplaysFromSingleVy_AfterSourceDirectoryDeleted()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-replay-platform");
            try
            {
                string externalDir = Path.Combine(workDirectory, "外部输入图片");
                string imagePath = PlatformTestKit.CreateSyntheticCircleImage(externalDir, "synthetic-circle.png", 256, 40.0);

                string sourceDir = Path.Combine(workDirectory, "纯平台源工程");
                Directory.CreateDirectory(Path.Combine(sourceDir, "models"));
                Directory.CreateDirectory(Path.Combine(sourceDir, "calibrations"));
                byte[] modelBytes = File.ReadAllBytes(Path.Combine(MigratedDir, "models", "6418-multi-0-1.shm"));
                File.WriteAllBytes(Path.Combine(sourceDir, "models", "模板 中文.shm"), modelBytes);
                byte[] calibrationBytes = PackageTestKit.Bytes("{\"points\":[[0,0],[10,10]]}");
                File.WriteAllBytes(Path.Combine(sourceDir, "calibrations", "九点 标定.json"), calibrationBytes);
                // 干扰文件：不得随包。
                File.WriteAllBytes(Path.Combine(sourceDir, "models", "未引用.shm"), new byte[] { 1, 1, 1 });
                Directory.CreateDirectory(Path.Combine(sourceDir, "images"));
                File.WriteAllBytes(Path.Combine(sourceDir, "images", "prod.png"), new byte[] { 2, 2 });
                Directory.CreateDirectory(Path.Combine(sourceDir, "history"));
                File.WriteAllBytes(Path.Combine(sourceDir, "history", "history.db"), new byte[] { 3, 3 });

                ProjectDocument<JObject> document = PackageFlowFixtures.BuildGenericV3Document(
                    imagePath, new[] { "models/模板 中文.shm" }, "calibrations/九点 标定.json");
                string jsonPath = Path.Combine(sourceDir, "generic.rvproj.json");
                ProjectJson.WriteFile(jsonPath, document);

                string packagePath = Path.Combine(workDirectory, "交付 目录", "纯平台 方案.vy");
                using (var session = new ProjectSession<JObject>(Options(workDirectory)))
                {
                    OperationResult opened = session.Open(jsonPath);
                    Assert.IsTrue(opened.IsSuccess, opened.ErrorCode + " " + opened.Message);
                    OperationResult saved = session.SaveAs(packagePath);
                    Assert.IsTrue(saved.IsSuccess, saved.ErrorCode + " " + saved.Message);
                }

                string isolatedDir = Path.Combine(workDirectory, "隔离 回放目录");
                Directory.CreateDirectory(isolatedDir);
                string isolatedPath = Path.Combine(isolatedDir, "唯一副本.VY");
                File.Copy(packagePath, isolatedPath);
                Directory.Delete(sourceDir, true);
                Assert.IsFalse(Directory.Exists(sourceDir), "源工程目录（含模型与标定）必须不可用");

                using (var session = new ProjectSession<JObject>(Options(workDirectory)))
                {
                    OperationResult opened = session.Open(isolatedPath);
                    Assert.IsTrue(opened.IsSuccess, opened.ErrorCode + " " + opened.Message);
                    CollectionAssert.AreEqual(modelBytes, File.ReadAllBytes(Path.Combine(session.ResourceRoot, "models", "模板 中文.shm")));
                    CollectionAssert.AreEqual(calibrationBytes, File.ReadAllBytes(Path.Combine(session.ResourceRoot, "calibrations", "九点 标定.json")));
                    Assert.IsFalse(File.Exists(Path.Combine(session.ResourceRoot, "images", "prod.png")), "生产图片不得随包");
                    Assert.IsFalse(File.Exists(Path.Combine(session.ResourceRoot, "history", "history.db")), "历史归档不得随包");

                    ProjectDocument<JObject> reopened = session.Document;
                    ProjectFlow<JObject> flow = reopened.Flows.Single();
                    Assert.AreEqual("主流程 中文", flow.Name);
                    NodeLayoutEntry layout;
                    Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(reopened, flow.Name, "n_0001", out layout));
                    Assert.AreEqual(12.5, layout.X, 1e-9);
                    Assert.AreEqual(34.25, layout.Y, 1e-9);
                    ViewportLayoutEntry viewport;
                    Assert.IsTrue(StudioLayoutService.TryGetViewport(reopened, flow.Name, out viewport));
                    Assert.AreEqual(1.25, viewport.Zoom, 1e-9);

                    using (var modelCache = new HalconModelCache())
                    using (var executor = new FlowExecutor(
                        PlatformToolRegistry.Create(null, modelCache, session.ResourceRoot).Handlers, null))
                    {
                        var overrides = new FlowRunOverrides(
                            null,
                            new Dictionary<string, object>(StringComparer.Ordinal)
                            {
                                [PlatformAmbientKeys.ProjectBaseDirectory] = session.ResourceRoot
                            });
                        OperationResult<FlowRunReport> run = await executor.ExecuteFlowAsync(
                            flow,
                            new FlowExecutionOptions(NodeFailurePolicy.StopOnFailure, overrides, "vy-platform-replay"),
                            CancellationToken.None);
                        Assert.IsTrue(run.IsSuccess, run.ErrorCode + " " + run.Message);
                        FlowRunReport report = run.Value;
                        Assert.IsTrue(report.TryGetNodeReport("n_0002", out NodeExecutionReport measureReport));
                        Assert.IsTrue(measureReport.WasExecuted && measureReport.Result.IsSuccess, measureReport.Result.Message);

                        double centerX;
                        double centerY;
                        double radius;
                        double mean;
                        double computed;
                        Assert.IsTrue(executor.DataBus.TryGet<double>("n_0002", PlatformFlowPorts.CenterX, out centerX));
                        Assert.IsTrue(executor.DataBus.TryGet<double>("n_0002", PlatformFlowPorts.CenterY, out centerY));
                        Assert.IsTrue(executor.DataBus.TryGet<double>("n_0002", PlatformFlowPorts.Radius, out radius));
                        Assert.AreEqual(127.5, centerX, 1.0);
                        Assert.AreEqual(127.5, centerY, 1.0);
                        Assert.AreEqual(40.0, radius, 1.0);
                        Assert.IsTrue(executor.DataBus.TryGet<double>("n_0003", PlatformFlowPorts.Mean, out mean));
                        Assert.IsTrue(mean > 30.0 && mean < 200.0);
                        Assert.IsTrue(executor.DataBus.TryGet<double>("n_0004", "Result", out computed));
                        Assert.AreEqual(mean + 1.5, computed, 1e-9);
                        Assert.IsTrue(report.TryGetNodeReport("n_0005", out NodeExecutionReport conditionReport));
                        Assert.AreEqual(true, conditionReport.ConditionOutcome);

                        // 禁止回退原目录假通过：资源根下没有原目录资产；删除源目录后仍能运行即证明模型与标定只来自包内。
                        Assert.IsTrue(Directory.Exists(session.ResourceRoot));
                        Assert.IsFalse(string.Equals(Path.GetFullPath(sourceDir), Path.GetFullPath(session.ResourceRoot), StringComparison.OrdinalIgnoreCase));
                    }
                }
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod, Timeout(600000)]
        public async Task Station6418_IsolatedWorkerLoadsAndReplaysFromSingleVy_WithSourceUnavailableAndMissingPackageRejected()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-replay-6418");
            string traceRoot = PlatformTestKit.CreateTempDirectory("vy-replay-trace");
            try
            {
                string sourceDir = Path.Combine(workDirectory, "6418 源工程 中文");
                Directory.CreateDirectory(Path.Combine(sourceDir, "models"));
                string sourceJson = Path.Combine(sourceDir, "6418-multi.rvproj.json");
                File.Copy(Path.Combine(MigratedDir, "6418-multi.rvproj.json"), sourceJson);
                ProjectDocument<StationData> original = ProjectJson.ReadFile<StationData>(sourceJson);
                foreach (string modelPath in FlowNodeIdentity.WalkNodes(original.Flows.Single().Nodes)
                    .Where(node => !string.IsNullOrWhiteSpace(node.ModelPath))
                    .Select(node => node.ModelPath)
                    .Distinct(StringComparer.Ordinal))
                {
                    string fileName = Path.GetFileName(modelPath);
                    File.Copy(Path.Combine(MigratedDir, "models", fileName), Path.Combine(sourceDir, "models", fileName));
                }

                File.WriteAllBytes(Path.Combine(sourceDir, "models", "未引用.shm"), new byte[] { 9, 9, 9 });
                Directory.CreateDirectory(Path.Combine(sourceDir, "history"));
                File.WriteAllBytes(Path.Combine(sourceDir, "history", "history.db"), new byte[] { 5, 5, 5 });

                ProjectDocument<StationData> upgraded = ProjectJson.ReadFile<StationData>(sourceJson);
                ProjectIdentityMigration.Upgrade(upgraded, new[] { new Station6418ProjectReferenceExtension() });
                Assert.AreEqual(3, upgraded.SchemaVersion);
                ProjectFlow<StationData> upgradedFlow = upgraded.Flows.Single();
                List<ProjectNode> upgradedNodes = FlowNodeIdentity.WalkNodes(upgradedFlow.Nodes).ToList();
                string layoutNodeId = upgradedNodes[0].Id;
                string collapsedNodeId = upgradedNodes[1].Id;
                StudioLayoutService.SetNodeLayout(upgraded, upgradedFlow, layoutNodeId, 22.5, -8.75, false);
                StudioLayoutService.SetNodeLayout(upgraded, upgradedFlow, collapsedNodeId, 90.0, 15.0, true);
                StudioLayoutService.SetViewport(upgraded, upgradedFlow, 5.0, -3.0, 1.4);

                string v3JsonPath = Path.Combine(sourceDir, "upgraded.rvproj.json");
                ProjectJson.WriteFile(v3JsonPath, upgraded);

                var packageExtensions = new IProjectPackageExtension[] { new Station6418ProjectPackageExtension() };
                string packageDir = Path.Combine(workDirectory, "6418 交付 目录");
                string packagePath = Path.Combine(packageDir, "6418 多孔 方案.vy");
                using (var session = new ProjectSession<StationData>(Options(workDirectory), packageExtensions))
                {
                    OperationResult opened = session.Open(v3JsonPath);
                    Assert.IsTrue(opened.IsSuccess, opened.ErrorCode + " " + opened.Message);
                    OperationResult saved = session.SaveAs(packagePath);
                    Assert.IsTrue(saved.IsSuccess, saved.ErrorCode + " " + saved.Message);
                }

                // 包内只含被引用模板，不含未引用模型、历史归档与生产清单图片。
                using (var archiveStream = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var archive = new ZipArchive(archiveStream, ZipArchiveMode.Read))
                {
                    string[] names = archive.Entries.Select(entry => entry.FullName).ToArray();
                    CollectionAssert.Contains(names.ToList(), "models/6418-multi-0-1.shm");
                    CollectionAssert.Contains(names.ToList(), "models/6418-multi-0-8.shm");
                    Assert.IsFalse(names.Any(name => name.Contains("未引用") || name.Contains("history") || name.EndsWith(".tsv") || name.EndsWith(".png")));
                }

                // 隔离副本 + 源工程目录彻底不可用。
                string isolatedDir = Path.Combine(workDirectory, "隔离 中文目录");
                Directory.CreateDirectory(isolatedDir);
                string isolatedPath = Path.Combine(isolatedDir, "独立 6418.VY");
                File.Copy(packagePath, isolatedPath);
                Directory.Delete(sourceDir, true);
                Assert.IsFalse(Directory.Exists(sourceDir));

                // 工程师会话重开：保留 ID、布局、标定/配方与中文路径，资源根由会话释放。
                string sessionRoot;
                using (var session = new ProjectSession<StationData>(Options(workDirectory), packageExtensions))
                {
                    OperationResult opened = session.Open(isolatedPath);
                    Assert.IsTrue(opened.IsSuccess, opened.ErrorCode + " " + opened.Message);
                    sessionRoot = session.ResourceRoot;
                    Assert.IsTrue(session.OwnsResourceRoot);
                    ProjectDocument<StationData> reopened = session.Document;
                    Assert.AreEqual(3, reopened.SchemaVersion);
                    Assert.AreEqual(3, reopened.SourceSchemaVersion);
                    ProjectFlow<StationData> flow = reopened.Flows.Single();
                    Assert.AreEqual(upgradedFlow.Name, flow.Name);
                    Assert.IsNotNull(flow.Station);
                    Assert.IsNotNull(flow.Station.Settings);
                    Assert.IsTrue(FlowNodeIdentity.WalkNodes(flow.Nodes).All(node => NodeIds.IsValid(node.Id)));
                    Assert.AreEqual(FlowNodeIdentity.WalkNodes(upgradedFlow.Nodes).Count(), FlowNodeIdentity.WalkNodes(flow.Nodes).Count());
                    Assert.AreEqual(upgradedFlow.Station.Recipe.Points.Count, flow.Station.Recipe.Points.Count, "主配方孔位点表必须随工程保留");
                    Assert.IsNotNull(flow.Station.Settings.Datum);
                    Assert.IsTrue(FlowNodeIdentity.WalkNodes(flow.Nodes).Any(node => node.Id == flow.Station.Settings.Datum),
                        "6418 工站设置引用必须保留为节点 ID");
                    NodeLayoutEntry layout;
                    Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(reopened, flow.Name, layoutNodeId, out layout));
                    Assert.AreEqual(22.5, layout.X, 1e-9);
                    Assert.AreEqual(-8.75, layout.Y, 1e-9);
                    NodeLayoutEntry collapsed;
                    Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(reopened, flow.Name, collapsedNodeId, out collapsed));
                    Assert.IsTrue(collapsed.Collapsed);
                    ViewportLayoutEntry viewport;
                    Assert.IsTrue(StudioLayoutService.TryGetViewport(reopened, flow.Name, out viewport));
                    Assert.AreEqual(1.4, viewport.Zoom, 1e-9);
                    CollectionAssert.AreEqual(
                        File.ReadAllBytes(Path.Combine(MigratedDir, "models", "6418-multi-0-1.shm")),
                        File.ReadAllBytes(Path.Combine(sessionRoot, "models", "6418-multi-0-1.shm")));
                    Assert.IsFalse(File.Exists(Path.Combine(sessionRoot, "models", "未引用.shm")));
                    session.Close();
                    Assert.IsFalse(Directory.Exists(sessionRoot));
                }

                // 真实隔离子进程加载并回放（离线清单外置，模型只来自包内解出的资源根）。
                string manifest = Path.Combine(GoldenRoot, "sandbox", "mixed.tsv");
                JArray truthRows = (JArray)JObject.Parse(File.ReadAllText(Path.Combine(GoldenRoot, "golden-results", "multi-mixed.json")))["rows"];
                var truthByKey = truthRows.Cast<JObject>().ToDictionary(row => (string)row["Key"], row => row, StringComparer.OrdinalIgnoreCase);

                var source = new OfflineManifestSource();
                OperationResult<StationCatalogSnapshot> catalogResult = await source.LoadCatalogAsync(isolatedPath, CancellationToken.None);
                Assert.IsTrue(catalogResult.IsSuccess, catalogResult.ErrorCode + " " + catalogResult.Message);
                StationCatalogSnapshot catalog = catalogResult.Value;
                Assert.IsTrue(string.Equals(Path.GetFullPath(isolatedPath), catalog.ProjectPath, StringComparison.OrdinalIgnoreCase));
                Assert.AreEqual(File.GetLastWriteTimeUtc(isolatedPath).Ticks, catalog.ProjectStampTicks);
                Assert.IsTrue(catalog.Recipes.Count >= 1);
                StationRecipeCatalogItem recipe = catalog.Recipes[0];
                Assert.AreEqual(6, recipe.Holes.Count);

                // 工程包时间戳变化必须被拒绝。
                OperationResult<StationCycleSummary> modifiedStamp = await source.RunCycleAsync(
                    new StationCycleRequest(catalog.ProjectPath, catalog.ProjectStampTicks - 1, recipe.ProductLabel,
                        manifest, traceRoot, "", "vy-stamp"),
                    null, CancellationToken.None);
                Assert.IsFalse(modifiedStamp.IsSuccess);
                Assert.AreEqual("PROJECT_FILE_MODIFIED", modifiedStamp.ErrorCode);

                // 相对默认清单只从解出的资源根解析，不回退原工程目录；包内没有清单时显式报缺件。
                OperationResult<StationCycleSummary> missingDefaultManifest = await source.RunCycleAsync(
                    new StationCycleRequest(catalog.ProjectPath, catalog.ProjectStampTicks, recipe.ProductLabel,
                        null, traceRoot, "", "vy-manifest-missing"),
                    null, CancellationToken.None);
                Assert.IsFalse(missingDefaultManifest.IsSuccess);
                Assert.AreEqual("MANIFEST_NOT_FOUND", missingDefaultManifest.ErrorCode, missingDefaultManifest.Message);
                StringAssert.Contains(missingDefaultManifest.Message, "选择清单", "默认清单缺失必须给出可操作的中文提示");
                Assert.IsFalse(missingDefaultManifest.Message.Contains(Path.GetTempPath().TrimEnd('\\')),
                    "提示不得暴露临时解包根作为解决方法：" + missingDefaultManifest.Message);
                Assert.IsFalse(missingDefaultManifest.Message.Contains(Path.GetDirectoryName(isolatedPath)),
                    "提示不得依赖原工程目录或包所在目录：" + missingDefaultManifest.Message);
                Assert.IsFalse(missingDefaultManifest.Message.Contains("artifacts"), "提示不得把包内不存在的默认清单路径抛给用户：" + missingDefaultManifest.Message);

                var completed = new List<StationCycleProgressEvent>();
                OperationResult<StationCycleSummary> run = await source.RunCycleAsync(
                    new StationCycleRequest(catalog.ProjectPath, catalog.ProjectStampTicks, recipe.ProductLabel,
                        manifest, traceRoot, "", "vy-replay-6418"),
                    new CollectProgress(completed), CancellationToken.None);
                Assert.IsTrue(run.IsSuccess, run.ErrorCode + " " + run.Message);
                StationCycleSummary summary = run.Value;
                Assert.AreEqual(6, summary.CompletedHoleCount);
                int expectedPassed = truthRows.Cast<JObject>().Count(row => (bool)row["Pass"]);
                Assert.AreEqual(expectedPassed, summary.PassedHoleCount, "包内模板加载后的逐孔通过数必须与黄金真值一致");
                Assert.AreEqual(expectedPassed == 6, summary.IsPass);
                Assert.AreEqual(12, completed.Count);

                var completedByKey = completed.Where(point => point.IsCompleted).ToDictionary(point => point.HoleKey, StringComparer.OrdinalIgnoreCase);
                Assert.AreEqual(6, completedByKey.Count);
                foreach (KeyValuePair<string, JObject> pair in truthByKey)
                {
                    Assert.IsTrue(completedByKey.ContainsKey(pair.Key), "缺少孔位进度：" + pair.Key);
                    StationCycleProgressEvent actual = completedByKey[pair.Key];
                    Assert.AreEqual((bool)pair.Value["Pass"], actual.IsPass, pair.Key + " Pass");
                    Assert.AreEqual((string)pair.Value["Before"], actual.BeforeStatus, pair.Key + " Before");
                    Assert.AreEqual((string)pair.Value["After"], actual.AfterStatus, pair.Key + " After");
                    Assert.AreEqual((string)pair.Value["Detail"], actual.Detail, pair.Key + " Detail");
                }

                Assert.IsTrue(File.Exists(Path.Combine(traceRoot, summary.RunFolder, "result.json")));

                // 产线会话入口等价验证：选择 .VY 后在界面指定独立外部清单即可检测；未选清单时提示从界面选择且不暴露解包目录。
                string controllerTraceRoot = Path.Combine(traceRoot, "controller");
                using (var controller = new StationSessionController(new OfflineManifestSource(), controllerTraceRoot))
                {
                    OperationResult loaded = await controller.LoadProjectAsync(isolatedPath, CancellationToken.None);
                    Assert.IsTrue(loaded.IsSuccess, loaded.ErrorCode + " " + loaded.Message);
                    Assert.AreEqual(6, controller.Catalog.Recipes[0].Holes.Count);
                    OperationResult noManifest = await controller.StartAsync(StationExecutionMode.SinglePart, CancellationToken.None);
                    Assert.IsFalse(noManifest.IsSuccess);
                    Assert.AreEqual("MANIFEST_NOT_FOUND", noManifest.ErrorCode, noManifest.Message);
                    StringAssert.Contains(noManifest.Message, "选择清单");
                    Assert.IsFalse(noManifest.Message.Contains(Path.GetTempPath().TrimEnd('\\')));

                    controller.ManifestOverridePath = manifest;
                    OperationResult ran = await controller.StartAsync(StationExecutionMode.SinglePart, CancellationToken.None);
                    Assert.IsTrue(ran.IsSuccess, ran.ErrorCode + " " + ran.Message);
                    Assert.IsNotNull(controller.Left);
                    Assert.AreEqual(6, controller.Left.CompletedHoleCount);
                    Assert.AreEqual(expectedPassed, controller.Left.PassedHoleCount);
                    Assert.IsTrue(Directory.GetFiles(controllerTraceRoot, "result.json", SearchOption.AllDirectories).Length >= 1);
                }

                // 缺件包：即使原工程目录里的模型仍可用（重建一份新的原目录副本），缺件包必须被拒绝且不得回退原目录。
                string liveSourceDir = Path.Combine(workDirectory, "仍可用的源工程目录");
                Directory.CreateDirectory(Path.Combine(liveSourceDir, "models"));
                File.Copy(Path.Combine(MigratedDir, "models", "6418-multi-0-1.shm"), Path.Combine(liveSourceDir, "models", "6418-multi-0-1.shm"));
                File.Copy(Path.Combine(MigratedDir, "models", "6418-multi-0-8.shm"), Path.Combine(liveSourceDir, "models", "6418-multi-0-8.shm"));
                string missingModelPackage = Path.Combine(isolatedDir, "缺件包.vy");
                CopyZipWithoutEntry(isolatedPath, missingModelPackage, "models/6418-multi-0-1.shm");
                OperationResult<StationCatalogSnapshot> missingPackageResult = await source.LoadCatalogAsync(missingModelPackage, CancellationToken.None);
                Assert.IsFalse(missingPackageResult.IsSuccess);
                Assert.AreEqual(ProjectPackageErrorCodes.MissingResource, missingPackageResult.ErrorCode, missingPackageResult.Message);

                // 锁定包：加载显式失败；解锁后可正常加载。
                string lockedPackage = Path.Combine(isolatedDir, "锁定包.VY");
                File.Copy(isolatedPath, lockedPackage);
                using (var lockStream = new FileStream(lockedPackage, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    OperationResult<StationCatalogSnapshot> locked = await source.LoadCatalogAsync(lockedPackage, CancellationToken.None);
                    Assert.IsFalse(locked.IsSuccess);
                    Assert.AreEqual("PROJECT_FILE_LOCKED", locked.ErrorCode, locked.ErrorCode + " " + locked.Message);
                }

                OperationResult<StationCatalogSnapshot> unlocked = await source.LoadCatalogAsync(lockedPackage, CancellationToken.None);
                Assert.IsTrue(unlocked.IsSuccess, unlocked.ErrorCode + " " + unlocked.Message);
            }
            finally
            {
                IsolatedWorkerClient.TerminateActiveWorkers();
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
                PlatformTestKit.DeleteDirectoryIfExists(traceRoot);
            }
        }

        [TestMethod]
        public void Station6418PackageExtension_RejectsUnresolvedStationReferencesAndUnsafeManifestPaths()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-replay-ext");
            try
            {
                string sourceDir = Path.Combine(workDirectory, "源");
                Directory.CreateDirectory(Path.Combine(sourceDir, "models"));
                string sourceJson = Path.Combine(sourceDir, "6418-multi.rvproj.json");
                File.Copy(Path.Combine(MigratedDir, "6418-multi.rvproj.json"), sourceJson);
                ProjectDocument<StationData> legacy = ProjectJson.ReadFile<StationData>(sourceJson);
                foreach (string modelPath in FlowNodeIdentity.WalkNodes(legacy.Flows.Single().Nodes)
                    .Where(node => !string.IsNullOrWhiteSpace(node.ModelPath))
                    .Select(node => node.ModelPath)
                    .Distinct(StringComparer.Ordinal))
                {
                    string fileName = Path.GetFileName(modelPath);
                    File.Copy(Path.Combine(MigratedDir, "models", fileName), Path.Combine(sourceDir, "models", fileName));
                }

                var extension = new Station6418ProjectPackageExtension();
                var extensions = new IProjectPackageExtension[] { extension };
                string v3Json = Path.Combine(sourceDir, "upgraded.rvproj.json");
                ProjectDocument<StationData> upgraded = ProjectJson.ReadFile<StationData>(sourceJson);
                ProjectIdentityMigration.Upgrade(upgraded, new[] { new Station6418ProjectReferenceExtension() });
                ProjectJson.WriteFile(v3Json, upgraded);

                // 正常 6418 工程可校验通过。
                extension.ValidateDocument(upgraded);

                // 工站设置引用不存在的节点 ID 必须被拒绝。
                string originalDatum = upgraded.Flows.Single().Station.Settings.Datum;
                upgraded.Flows.Single().Station.Settings.Datum = "不存在的节点";
                ProjectPackageException unresolved = Assert.ThrowsException<ProjectPackageException>(() => extension.ValidateDocument(upgraded));
                Assert.AreEqual(ProjectPackageErrorCodes.ExtensionInvalid, unresolved.ErrorCode);

                string packagePath = Path.Combine(workDirectory, "should-not-exist.vy");
                Assert.ThrowsException<ProjectPackageException>(
                    () => VyPackageWriter.WriteFile(packagePath, upgraded, sourceDir, Options(workDirectory), extensions));
                Assert.IsFalse(File.Exists(packagePath), "扩展校验失败不得生成工程包");
                upgraded.Flows.Single().Station.Settings.Datum = originalDatum;

                // 配方清单引用绝对路径或越界路径时必须被拒绝（运行输入不得逃逸资源根）。
                PartRecipe recipe = upgraded.Flows.Single().Station.Recipe;
                string originalManifest = recipe.Manifest;
                foreach (string unsafeManifest in new[] { "../outside.tsv", "C:/outside.tsv", "/outside.tsv", "artifacts/../../outside.tsv" })
                {
                    recipe.Manifest = unsafeManifest;
                    ProjectPackageException invalid = Assert.ThrowsException<ProjectPackageException>(() => extension.ValidateDocument(upgraded), unsafeManifest);
                    Assert.AreEqual(ProjectPackageErrorCodes.PathInvalid, invalid.ErrorCode, unsafeManifest);
                }

                recipe.Manifest = originalManifest;
                extension.ValidateDocument(upgraded);

                // 会话带 6418 扩展正常打开与保存合规工程。
                string package = Path.Combine(workDirectory, "valid-ext.vy");
                using (var session = new ProjectSession<StationData>(Options(workDirectory), extensions))
                {
                    OperationResult opened = session.Open(v3Json);
                    Assert.IsTrue(opened.IsSuccess, opened.ErrorCode + " " + opened.Message);
                    Assert.IsTrue(session.SaveAs(package).IsSuccess, package);
                }

                Assert.IsTrue(File.Exists(package));
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void Without6418Extension_StationFieldsRoundTripOpaquely_AndRuntimeResourcesNeverEnterPackage()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-replay-noext");
            try
            {
                string sourceDir = Path.Combine(workDirectory, "无扩展源工程");
                Directory.CreateDirectory(Path.Combine(sourceDir, "models"));
                string sourceJson = Path.Combine(sourceDir, "6418-multi.rvproj.json");
                File.Copy(Path.Combine(MigratedDir, "6418-multi.rvproj.json"), sourceJson);
                ProjectDocument<StationData> typed = ProjectJson.ReadFile<StationData>(sourceJson);
                foreach (string modelPath in FlowNodeIdentity.WalkNodes(typed.Flows.Single().Nodes)
                    .Where(node => !string.IsNullOrWhiteSpace(node.ModelPath))
                    .Select(node => node.ModelPath)
                    .Distinct(StringComparer.Ordinal))
                {
                    string fileName = Path.GetFileName(modelPath);
                    File.Copy(Path.Combine(MigratedDir, "models", fileName), Path.Combine(sourceDir, "models", fileName));
                }

                // 创建一个位于工程目录下、但属于运行输入的外部清单与生产图片，验证不会随包。
                Directory.CreateDirectory(Path.Combine(sourceDir, "artifacts", "screw-samples"));
                File.WriteAllText(Path.Combine(sourceDir, "artifacts", "screw-samples", "mixed.tsv"), "not packaged");
                ProjectIdentityMigration.Upgrade(typed, new[] { new Station6418ProjectReferenceExtension() });
                string v3Json = Path.Combine(sourceDir, "upgraded.rvproj.json");
                ProjectJson.WriteFile(v3Json, typed);

                // 不挂载 6418 扩展、以不透明工站数据打开并另存为 .vy。
                ProjectDocument<JObject> opaqueBefore = ProjectJson.ReadFile<JObject>(v3Json);
                string stationTextBefore = opaqueBefore.Flows.Single().Station.ToString(Newtonsoft.Json.Formatting.None);
                string packagePath = Path.Combine(workDirectory, "无扩展 方案.vy");
                using (var session = new ProjectSession<JObject>(Options(workDirectory)))
                {
                    OperationResult opened = session.Open(v3Json);
                    Assert.IsTrue(opened.IsSuccess, opened.ErrorCode + " " + opened.Message);
                    Assert.IsTrue(JToken.DeepEquals(opaqueBefore.Flows.Single().Station, session.Document.Flows.Single().Station));
                    OperationResult saved = session.SaveAs(packagePath);
                    Assert.IsTrue(saved.IsSuccess, saved.ErrorCode + " " + saved.Message);
                }

                using (var archiveStream = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var archive = new ZipArchive(archiveStream, ZipArchiveMode.Read))
                {
                    List<string> names = archive.Entries.Select(entry => entry.FullName).ToList();
                    CollectionAssert.Contains(names, "models/6418-multi-0-1.shm");
                    CollectionAssert.Contains(names, "models/6418-multi-0-8.shm");
                    Assert.IsFalse(names.Any(name => name.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase)
                        || name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("artifacts")), "6418 运行清单与生产图片不得随包");
                }

                using (var session = new ProjectSession<JObject>(Options(workDirectory)))
                {
                    OperationResult opened = session.Open(packagePath);
                    Assert.IsTrue(opened.IsSuccess, opened.ErrorCode + " " + opened.Message);
                    JToken stationAfter = session.Document.Flows.Single().Station;
                    Assert.IsTrue(JToken.DeepEquals(opaqueBefore.Flows.Single().Station, stationAfter), "未装 6418 扩展时工站字段必须不透明无损往返");
                    Assert.AreEqual(stationTextBefore, stationAfter.ToString(Newtonsoft.Json.Formatting.None));

                    // 未装扩展时不做工站引用校验：即使工站引用悬空也能按数据原样保存，由装配扩展的宿主在打开/打包时再拦截。
                    JObject stationObject = (JObject)stationAfter;
                    JObject settings = (JObject)stationObject["Settings"];
                    string originalDatum = (string)settings["Datum"];
                    settings["Datum"] = "不存在的节点";
                    string alteredPath = Path.Combine(workDirectory, "无扩展 悬空引用.vy");
                    OperationResult saved = session.SaveAs(alteredPath);
                    Assert.IsTrue(saved.IsSuccess, "未装扩展时包层不解释工站字段：" + saved.ErrorCode + " " + saved.Message);
                    settings["Datum"] = originalDatum;
                }
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        private static void CopyZipWithoutEntry(string sourcePath, string targetPath, string omittedEntryName)
        {
            using (var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var source = new ZipArchive(input, ZipArchiveMode.Read))
            using (var output = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write))
            using (var target = new ZipArchive(output, ZipArchiveMode.Create))
            {
                foreach (ZipArchiveEntry entry in source.Entries)
                {
                    if (string.Equals(entry.FullName, omittedEntryName, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    ZipArchiveEntry created = target.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                    created.LastWriteTime = entry.LastWriteTime;
                    using (Stream from = entry.Open())
                    using (Stream to = created.Open())
                    {
                        from.CopyTo(to);
                    }
                }
            }
        }

        private sealed class CollectProgress : IProgress<StationCycleProgressEvent>
        {
            private readonly List<StationCycleProgressEvent> _target;

            internal CollectProgress(List<StationCycleProgressEvent> target)
            {
                _target = target;
            }

            public void Report(StationCycleProgressEvent value)
            {
                _target.Add(value);
            }
        }
    }

}
