using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Platform;
using Veyora.Platform.Projects;
using Veyora.Station6418.Domain;
using Veyora.Station6418.Domain.FlowAdapters;
using Veyora.Station6418.Wpf.Runtime;
using Veyora.Tests.Platform;

namespace Veyora.Tests.PreB1
{
    /// <summary>
    /// 工程包初审整改回归（6418 工站侧）：旧 .rvproj.json 中配方清单为绝对路径时保留既有可用行为
    /// （会话打开与隔离检测子进程回放），.VY 工程包仍严格要求配方清单为包内安全相对路径、不放宽包校验。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class ProjectPackageReviewFixReplayTests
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

        private static ProjectDocument<StationData> LoadUpgradedStationProject(string jsonPath)
        {
            ProjectDocument<StationData> document = ProjectJson.ReadFile<StationData>(jsonPath);
            ProjectIdentityMigration.Upgrade(document, new[] { new Station6418ProjectReferenceExtension() });
            return document;
        }

        private static string CopyMigratedProjectWithModels(string sourceDirectory, string fileName, bool upgrade)
        {
            Directory.CreateDirectory(Path.Combine(sourceDirectory, "models"));
            string sourceJson = Path.Combine(sourceDirectory, fileName);
            File.Copy(Path.Combine(MigratedDir, "6418-multi.rvproj.json"), sourceJson);
            foreach (string modelPath in FlowNodeIdentity.WalkNodes(ProjectJson.ReadFile<StationData>(sourceJson).Flows.Single().Nodes)
                .Where(node => !string.IsNullOrWhiteSpace(node.ModelPath))
                .Select(node => node.ModelPath)
                .Distinct(StringComparer.Ordinal))
            {
                string modelFileName = Path.GetFileName(modelPath);
                File.Copy(Path.Combine(MigratedDir, "models", modelFileName), Path.Combine(sourceDirectory, "models", modelFileName));
            }

            if (upgrade)
            {
                ProjectDocument<StationData> upgraded = LoadUpgradedStationProject(sourceJson);
                string upgradedJson = Path.Combine(sourceDirectory, "upgraded-" + fileName);
                ProjectJson.WriteFile(upgradedJson, upgraded);
                return upgradedJson;
            }

            return sourceJson;
        }

        private static string BuildPackageWithManifest(
            string packagePath,
            ProjectDocument<StationData> document,
            string manifestValue,
            string workDirectory)
        {
            PartRecipe recipe = document.Flows.Single().Station.Recipe;
            string originalManifest = recipe.Manifest;
            recipe.Manifest = manifestValue;
            try
            {
                byte[] projectBytes = PackageTestKit.Bytes(ProjectJson.Write(document));
                var resources = new List<TestManifestResource>();
                foreach (string modelPath in FlowNodeIdentity.WalkNodes(document.Flows.Single().Nodes)
                    .Where(node => !string.IsNullOrWhiteSpace(node.ModelPath))
                    .Select(node => node.ModelPath)
                    .Distinct(StringComparer.Ordinal))
                {
                    resources.Add(new TestManifestResource(modelPath, ProjectPackageFormat.RoleModel,
                        File.ReadAllBytes(Path.Combine(MigratedDir, "models", Path.GetFileName(modelPath)))));
                }

                PackageTestKit.WriteConformingPackage(packagePath, projectBytes, document.SchemaVersion, resources);
                return packagePath;
            }
            finally
            {
                recipe.Manifest = originalManifest;
            }
        }

        [TestMethod]
        public void Station6418PackageExtension_LegacySourceAllowsAbsoluteManifest_PackageSourceStaysStrict()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-fix-ext");
            try
            {
                string upgradedJson = CopyMigratedProjectWithModels(Path.Combine(workDirectory, "源"), "6418-multi.rvproj.json", true);
                ProjectDocument<StationData> upgraded = ProjectJson.ReadFile<StationData>(upgradedJson);
                Assert.AreEqual(ProjectJson.NodeIdentitySchemaVersion, upgraded.SchemaVersion);
                var extension = new Station6418ProjectPackageExtension();
                string absoluteManifest = Path.Combine(GoldenRoot, "sandbox", "mixed.tsv");
                Assert.IsTrue(Path.IsPathRooted(absoluteManifest));
                Assert.IsTrue(File.Exists(absoluteManifest));

                PartRecipe recipe = upgraded.Flows.Single().Station.Recipe;
                string originalManifest = recipe.Manifest;
                foreach (string legacyAllowed in new[] { absoluteManifest, "../outside.tsv", "C:/outside.tsv" })
                {
                    recipe.Manifest = legacyAllowed;

                    // 旧 .rvproj.json 兼容来源：保留旧工程允许的绝对/相对清单路径。
                    extension.ValidateDocument(upgraded, ProjectPackageDocumentSource.LegacyJson);

                    // .VY 工程包来源与默认严格校验：绝不放宽，必须拒绝。
                    ProjectPackageException strictDefault = Assert.ThrowsException<ProjectPackageException>(
                        () => extension.ValidateDocument(upgraded), legacyAllowed);
                    Assert.AreEqual(ProjectPackageErrorCodes.PathInvalid, strictDefault.ErrorCode, legacyAllowed);
                    ProjectPackageException strictPackage = Assert.ThrowsException<ProjectPackageException>(
                        () => extension.ValidateDocument(upgraded, ProjectPackageDocumentSource.Package), legacyAllowed);
                    Assert.AreEqual(ProjectPackageErrorCodes.PathInvalid, strictPackage.ErrorCode, legacyAllowed);
                }

                recipe.Manifest = originalManifest;
                extension.ValidateDocument(upgraded, ProjectPackageDocumentSource.Package);

                // 旧来源只放宽清单路径兼容，工站节点引用校验仍然生效。
                ScrewSettings settings = upgraded.Flows.Single().Station.Settings;
                string originalDatum = settings.Datum;
                settings.Datum = "不存在的节点";
                ProjectPackageException unresolvedLegacy = Assert.ThrowsException<ProjectPackageException>(
                    () => extension.ValidateDocument(upgraded, ProjectPackageDocumentSource.LegacyJson));
                Assert.AreEqual(ProjectPackageErrorCodes.ExtensionInvalid, unresolvedLegacy.ErrorCode);
                settings.Datum = originalDatum;
                extension.ValidateDocument(upgraded, ProjectPackageDocumentSource.LegacyJson);
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void SessionWith6418Extension_OpensLegacyJsonWithAbsoluteManifest_ButSaveAsVyStaysStrict()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-fix-legacy-session");
            try
            {
                string sourceDir = Path.Combine(workDirectory, "旧工程 源目录");
                string migratedJson = CopyMigratedProjectWithModels(sourceDir, "6418-multi.rvproj.json", false);
                ProjectDocument<StationData> typed = ProjectJson.ReadFile<StationData>(migratedJson);
                string absoluteManifest = Path.Combine(GoldenRoot, "sandbox", "mixed.tsv");
                typed.Flows.Single().Station.Recipe.Manifest = absoluteManifest;
                string legacyPath = Path.Combine(sourceDir, "6418-multi-绝对清单.rvproj.json");
                ProjectJson.WriteFile(legacyPath, typed);
                byte[] originalBytes = File.ReadAllBytes(legacyPath);

                VyPackageOptions options = Options(workDirectory);
                var extensions = new IProjectPackageExtension[] { new Station6418ProjectPackageExtension() };
                string packagePath = Path.Combine(workDirectory, "不应生成.vy");
                using (var session = new ProjectSession<StationData>(options, extensions))
                {
                    OperationResult opened = session.Open(legacyPath);
                    Assert.IsTrue(opened.IsSuccess, "旧 .rvproj.json 绝对清单路径必须保持可用：" + opened.ErrorCode + " " + opened.Message);
                    Assert.AreEqual(absoluteManifest, session.Document.Flows.Single().Station.Recipe.Manifest);
                    Assert.IsTrue(string.Equals(Path.GetFullPath(sourceDir), session.ResourceRoot, StringComparison.OrdinalIgnoreCase));
                    Assert.IsFalse(session.OwnsResourceRoot);
                    Assert.IsFalse(session.HasUnsavedChanges);
                    CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(legacyPath), "打开旧工程不得改写原件");
                    ProjectDocument<StationData> documentBefore = session.Document;

                    // 另存为 .VY：包校验不放宽，绝对清单路径仍必须被拒绝且不产生目标、不改会话与原件。
                    OperationResult saveAsVy = session.SaveAs(packagePath);
                    Assert.IsFalse(saveAsVy.IsSuccess, ".VY 工程包不得接受绝对清单路径");
                    Assert.AreEqual(ProjectPackageErrorCodes.PathInvalid, saveAsVy.ErrorCode, saveAsVy.Message);
                    Assert.IsFalse(File.Exists(packagePath));
                    Assert.AreSame(documentBefore, session.Document);
                    Assert.IsTrue(string.Equals(Path.GetFullPath(legacyPath), session.FilePath, StringComparison.OrdinalIgnoreCase));
                    Assert.IsTrue(string.Equals(Path.GetFullPath(sourceDir), session.ResourceRoot, StringComparison.OrdinalIgnoreCase));
                    Assert.IsFalse(session.OwnsResourceRoot);
                    Assert.IsFalse(session.HasUnsavedChanges);
                    Assert.IsFalse(Directory.Exists(options.WorkRootDirectory) && Directory.GetDirectories(options.WorkRootDirectory).Length > 0,
                        "另存 .VY 被拒不得遗留资源根");
                    CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(legacyPath));

                    // 旧格式另存 .rvproj.json 仍保留原有行为与绝对清单路径。
                    string savedJson = Path.Combine(workDirectory, "另存目录", "旧格式另存.rvproj.json");
                    OperationResult saveAsJson = session.SaveAs(savedJson);
                    Assert.IsTrue(saveAsJson.IsSuccess, saveAsJson.ErrorCode + " " + saveAsJson.Message);
                    Assert.AreEqual(absoluteManifest,
                        ProjectJson.ReadFile<StationData>(savedJson).Flows.Single().Station.Recipe.Manifest);
                }
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod, Timeout(600000)]
        public async Task IsolatedWorker_LegacyJsonWithAbsoluteManifest_LoadsAndReplaysGoldenAsBefore()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-fix-worker-legacy");
            string traceRoot = PlatformTestKit.CreateTempDirectory("vy-fix-worker-legacy-trace");
            try
            {
                string sourceDir = Path.Combine(workDirectory, "旧工程 绝对清单");
                string migratedJson = CopyMigratedProjectWithModels(sourceDir, "6418-multi.rvproj.json", false);
                ProjectDocument<StationData> typed = ProjectJson.ReadFile<StationData>(migratedJson);
                string absoluteManifest = Path.Combine(GoldenRoot, "sandbox", "mixed.tsv");
                typed.Flows.Single().Station.Recipe.Manifest = absoluteManifest;
                string legacyJson = Path.Combine(sourceDir, "legacy-abs.rvproj.json");
                ProjectJson.WriteFile(legacyJson, typed);

                JArray truthRows = (JArray)JObject.Parse(File.ReadAllText(Path.Combine(GoldenRoot, "golden-results", "multi-mixed.json")))["rows"];
                var truthByKey = truthRows.Cast<JObject>().ToDictionary(row => (string)row["Key"], row => row, StringComparer.OrdinalIgnoreCase);
                int expectedPassed = truthRows.Cast<JObject>().Count(row => (bool)row["Pass"]);

                var source = new OfflineManifestSource();
                OperationResult<StationCatalogSnapshot> catalogResult = await source.LoadCatalogAsync(legacyJson, CancellationToken.None);
                Assert.IsTrue(catalogResult.IsSuccess, "隔离进程必须仍能加载带绝对清单路径的旧 .rvproj.json：" + catalogResult.ErrorCode + " " + catalogResult.Message);
                StationCatalogSnapshot catalog = catalogResult.Value;
                StationRecipeCatalogItem recipe = catalog.Recipes[0];
                Assert.AreEqual(absoluteManifest, recipe.DefaultManifestPath);
                Assert.AreEqual(6, recipe.Holes.Count);

                // 不选界面清单，直接使用旧工程配方里的绝对默认清单完成整轮检测。
                var completed = new List<StationCycleProgressEvent>();
                OperationResult<StationCycleSummary> run = await source.RunCycleAsync(
                    new StationCycleRequest(catalog.ProjectPath, catalog.ProjectStampTicks, recipe.ProductLabel,
                        null, traceRoot, "", "legacy-abs-replay"),
                    new CollectProgress(completed), CancellationToken.None);
                Assert.IsTrue(run.IsSuccess, run.ErrorCode + " " + run.Message);
                StationCycleSummary summary = run.Value;
                Assert.AreEqual(6, summary.CompletedHoleCount);
                Assert.AreEqual(expectedPassed, summary.PassedHoleCount, "旧工程绝对清单回放结果必须与黄金真值一致");
                Assert.AreEqual(expectedPassed == 6, summary.IsPass);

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
            }
            finally
            {
                IsolatedWorkerClient.TerminateActiveWorkers();
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
                PlatformTestKit.DeleteDirectoryIfExists(traceRoot);
            }
        }

        [TestMethod, Timeout(600000)]
        public async Task VyPackageWithAbsoluteManifest_IsStillRejected_BySessionAndWorker_WhileRelativeAccepted()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-fix-package-strict");
            try
            {
                string sourceDir = Path.Combine(workDirectory, "源");
                string upgradedJson = CopyMigratedProjectWithModels(sourceDir, "6418-multi.rvproj.json", true);
                ProjectDocument<StationData> upgraded = ProjectJson.ReadFile<StationData>(upgradedJson);
                string originalManifest = upgraded.Flows.Single().Station.Recipe.Manifest;
                Assert.IsFalse(Path.IsPathRooted(originalManifest), "测试前提：黄金工程默认清单为相对路径：" + originalManifest);

                string absoluteManifest = Path.Combine(GoldenRoot, "sandbox", "mixed.tsv");
                string absolutePackage = BuildPackageWithManifest(
                    Path.Combine(workDirectory, "绝对清单包.vy"), ProjectJson.ReadFile<StationData>(upgradedJson), absoluteManifest, workDirectory);
                string relativePackage = BuildPackageWithManifest(
                    Path.Combine(workDirectory, "相对清单包.vy"), ProjectJson.ReadFile<StationData>(upgradedJson), originalManifest, workDirectory);

                VyPackageOptions options = Options(workDirectory);
                var extensions = new IProjectPackageExtension[] { new Station6418ProjectPackageExtension() };
                using (var session = new ProjectSession<StationData>(options, extensions))
                {
                    OperationResult openedAbsolute = session.Open(absolutePackage);
                    Assert.IsFalse(openedAbsolute.IsSuccess, ".VY 包内绝对清单路径必须被拒绝，不得放宽包校验");
                    Assert.AreEqual(ProjectPackageErrorCodes.PathInvalid, openedAbsolute.ErrorCode, openedAbsolute.Message);
                    Assert.IsFalse(session.IsOpen);
                    Assert.AreEqual(0, Directory.GetDirectories(options.WorkRootDirectory).Length, "被拒包不得遗留解包资源根");

                    OperationResult openedRelative = session.Open(relativePackage);
                    Assert.IsTrue(openedRelative.IsSuccess, "合规相对清单路径的 .VY 仍必须可打开：" + openedRelative.ErrorCode + " " + openedRelative.Message);
                    Assert.AreEqual(originalManifest, session.Document.Flows.Single().Station.Recipe.Manifest);
                }

                var source = new OfflineManifestSource();
                OperationResult<StationCatalogSnapshot> workerAbsolute = await source.LoadCatalogAsync(absolutePackage, CancellationToken.None);
                Assert.IsFalse(workerAbsolute.IsSuccess, "隔离进程加载 .VY 必须执行严格包校验并拒绝绝对清单路径");
                Assert.AreEqual(ProjectPackageErrorCodes.PathInvalid, workerAbsolute.ErrorCode, workerAbsolute.Message);

                OperationResult<StationCatalogSnapshot> workerRelative = await source.LoadCatalogAsync(relativePackage, CancellationToken.None);
                Assert.IsTrue(workerRelative.IsSuccess, "隔离进程加载合规相对清单 .VY 必须成功：" + workerRelative.ErrorCode + " " + workerRelative.Message);
                Assert.AreEqual(originalManifest, workerRelative.Value.Recipes[0].DefaultManifestPath);
            }
            finally
            {
                IsolatedWorkerClient.TerminateActiveWorkers();
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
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
