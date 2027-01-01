using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Platform.Projects;

namespace Veyora.Tests.Platform
{
    /// <summary>
    /// 单文件工程包（.vy）与工程师会话入口纯平台回归：不引用 6418 领域程序集，验证新版式样、
    /// 资源随包与不扫入无关文件、布局/标定/中文路径、旧 .rvproj.json 保护、失败会话保护与资源根释放。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class ProjectPackageTests
    {
        private static VyPackageOptions NewOptions(string workDirectory)
        {
            return new VyPackageOptions { WorkRootDirectory = Path.Combine(workDirectory, "vy-work") };
        }

        private static string CreateSourceProject(string workDirectory, string[] modelPaths, out string sourceDir, string calibrationResource = null, string imagePath = "images/synthetic.png")
        {
            sourceDir = Path.Combine(workDirectory, "源工程 中文");
            Directory.CreateDirectory(Path.Combine(sourceDir, "models"));
            Directory.CreateDirectory(Path.Combine(sourceDir, "calibrations"));
            ProjectDocument<JObject> document = PackageFlowFixtures.BuildGenericV3Document(imagePath, modelPaths, calibrationResource);
            string jsonPath = Path.Combine(sourceDir, "demo.rvproj.json");
            ProjectJson.WriteFile(jsonPath, document);
            return jsonPath;
        }

        [TestMethod]
        public void SessionSaveAsVy_RoundTripsV3WithLayoutIdsRecipesAndOnlyReferencedResources()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-roundtrip");
            try
            {
                string sourceDir;
                string jsonPath = CreateSourceProject(workDirectory, new[] { "models/模板一.shm", "models/模板二.shm" }, out sourceDir, "calibrations/九点标定.json");
                byte[] modelA = PackageTestKit.Bytes("model-A-content");
                byte[] modelB = new byte[] { 0x00, 0x01, 0x02, 0xFF, 0x10 };
                byte[] calibration = PackageTestKit.Bytes("{\"points\":[1,2,3]}");
                File.WriteAllBytes(Path.Combine(sourceDir, "models", "模板一.shm"), modelA);
                File.WriteAllBytes(Path.Combine(sourceDir, "models", "模板二.shm"), modelB);
                File.WriteAllBytes(Path.Combine(sourceDir, "calibrations", "九点标定.json"), calibration);

                // 干扰项：未被工程引用的模型、生产图片、历史归档与无关文件都不得进入单文件包。
                File.WriteAllBytes(Path.Combine(sourceDir, "models", "未引用.shm"), new byte[] { 9, 9, 9 });
                Directory.CreateDirectory(Path.Combine(sourceDir, "images"));
                File.WriteAllBytes(Path.Combine(sourceDir, "images", "prod.png"), new byte[] { 1, 2, 3 });
                Directory.CreateDirectory(Path.Combine(sourceDir, "history"));
                File.WriteAllBytes(Path.Combine(sourceDir, "history", "history.db"), new byte[] { 4, 5, 6 });
                File.WriteAllText(Path.Combine(sourceDir, "notes.txt"), "not packaged");
                File.WriteAllText(Path.Combine(sourceDir, "other.rvproj.json"), "{}");

                string packageDir = Path.Combine(workDirectory, "工程包 目录");
                string packagePath = Path.Combine(packageDir, "Demo 方案.VY");
                using (var session = new ProjectSession<JObject>(NewOptions(workDirectory)))
                {
                    OperationResult opened = session.Open(jsonPath);
                    Assert.IsTrue(opened.IsSuccess, opened.ErrorCode + " " + opened.Message);
                    Assert.IsFalse(session.HasUnsavedChanges);
                    Assert.IsFalse(session.RequiresSaveAs);
                    Assert.IsFalse(session.OwnsResourceRoot);
                    Assert.IsTrue(string.Equals(Path.GetFullPath(sourceDir), session.ResourceRoot, StringComparison.OrdinalIgnoreCase));
                    ProjectDocument<JObject> openedDocument = session.Document;

                    OperationResult saved = session.SaveAs(packagePath);
                    Assert.IsTrue(saved.IsSuccess, saved.ErrorCode + " " + saved.Message);
                    Assert.IsTrue(string.Equals(Path.GetFullPath(packagePath), session.FilePath, StringComparison.OrdinalIgnoreCase));
                    Assert.IsFalse(session.HasUnsavedChanges);
                    Assert.IsFalse(session.RequiresSaveAs);

                    byte[] builtOnce = VyPackageWriter.Build(openedDocument, sourceDir, NewOptions(workDirectory));
                    byte[] builtTwice = VyPackageWriter.Build(openedDocument, sourceDir, NewOptions(workDirectory));
                    CollectionAssert.AreEqual(builtOnce, builtTwice, "同一文档与资源必须生成逐字节一致的工程包");
                    CollectionAssert.AreEqual(builtOnce, File.ReadAllBytes(packagePath), "会话落盘内容必须与内存构建逐字节一致");
                }

                byte[] packageBytes = File.ReadAllBytes(packagePath);
                string[] entryNames;
                using (var stream = new MemoryStream(packageBytes))
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    entryNames = archive.Entries.Select(entry => entry.FullName).ToArray();
                    CollectionAssert.AreEquivalent(
                        new[]
                        {
                            "vy-manifest.json", "project.rvproj.json",
                            "calibrations/九点标定.json", "models/模板一.shm", "models/模板二.shm"
                        },
                        entryNames, "单文件包只能包含清单、工程正文与被引用资源");
                    ZipArchiveEntry manifestEntry = archive.GetEntry("vy-manifest.json");
                    JObject manifest;
                    using (var reader = new StreamReader(manifestEntry.Open(), Encoding.UTF8))
                    {
                        manifest = JObject.Parse(reader.ReadToEnd());
                    }

                    Assert.AreEqual(1, (int)manifest["formatVersion"]);
                    Assert.AreEqual("veyora-vy", (string)manifest["kind"]);
                    Assert.AreEqual("project.rvproj.json", (string)manifest["project"]["entry"]);
                    Assert.AreEqual(3, (int)manifest["project"]["schemaVersion"]);
                    JArray resources = (JArray)manifest["resources"];
                    Assert.AreEqual(3, resources.Count);
                    CollectionAssert.AreEqual(
                        new[] { "calibrations/九点标定.json", "models/模板一.shm", "models/模板二.shm" },
                        resources.Select(item => (string)item["path"]).ToArray(), "清单资源必须按路径 Ordinal 升序稳定输出");
                    Assert.AreEqual("calibration", (string)resources[0]["role"]);
                    Assert.AreEqual(modelA.Length, (int)resources[1]["size"]);
                    Assert.AreEqual(PackageTestKit.Sha256Hex(modelA), (string)resources[1]["sha256"]);
                    Assert.AreEqual("model", (string)resources[1]["role"]);

                    byte[] archivedProject;
                    using (var input = archive.GetEntry("project.rvproj.json").Open())
                    using (var copy = new MemoryStream())
                    {
                        input.CopyTo(copy);
                        archivedProject = copy.ToArray();
                    }

                    string archivedText = PackageTestKit.Utf8NoBom.GetString(archivedProject);
                    StringAssert.Contains(archivedText, "\"schemaVersion\": 3");
                    StringAssert.Contains(archivedText, "\"studio.layout\"");
                }

                // 只复制单一 .VY 到独立目录，并彻底删除源工程目录；之后只能依赖包内解出的资源根。
                string isolatedDir = Path.Combine(workDirectory, "独立目录");
                Directory.CreateDirectory(isolatedDir);
                string isolatedPath = Path.Combine(isolatedDir, "独立副本.VY");
                File.Copy(packagePath, isolatedPath);
                Directory.Delete(sourceDir, true);
                Assert.IsFalse(Directory.Exists(sourceDir));

                string extractedRoot;
                using (var session = new ProjectSession<JObject>(NewOptions(workDirectory)))
                {
                    OperationResult opened = session.Open(isolatedPath);
                    Assert.IsTrue(opened.IsSuccess, opened.ErrorCode + " " + opened.Message);
                    Assert.IsTrue(session.OwnsResourceRoot, "打开 .VY 解出的资源根必须由会话持有并负责释放");
                    extractedRoot = session.ResourceRoot;
                    Assert.IsTrue(Directory.Exists(extractedRoot));
                    Assert.IsFalse(string.Equals(Path.GetDirectoryName(Path.GetFullPath(isolatedPath)), Path.GetFullPath(extractedRoot), StringComparison.OrdinalIgnoreCase),
                        "资源根必须与含包的目录分离");

                    ProjectDocument<JObject> reopened = session.Document;
                    Assert.AreEqual(3, reopened.SchemaVersion);
                    Assert.AreEqual(3, reopened.SourceSchemaVersion);
                    Assert.AreEqual("通用包测试", reopened.Metadata.Name);
                    Assert.IsTrue(JToken.DeepEquals(new JObject { ["keep"] = "保留" }, reopened.Extensions["custom.note"]),
                        "未知扩展键必须原样透传保留");

                    ProjectFlow<JObject> flow = reopened.Flows.Single();
                    Assert.AreEqual("主流程 中文", flow.Name);
                    List<ProjectNode> nodes = PlatformTestKit.Walk(flow.Nodes).ToList();
                    CollectionAssert.AreEqual(
                        new[] { "n_0001", "n_0002", "n_0003", "n_0004", "n_0005", "n_0010", "n_0011" },
                        nodes.Select(node => node.Id).ToArray(), "节点永久 ID 必须原样保留");
                    Assert.AreEqual("models/模板一.shm", nodes.Single(node => node.Id == "n_0010").ModelPath);
                    Assert.AreEqual("models/模板二.shm", nodes.Single(node => node.Id == "n_0011").ModelPath);
                    Assert.AreEqual("@n_0001:Image", (string)nodes.Single(node => node.Id == "n_0002").Parameters["mImages"]);

                    NodeLayoutEntry firstLayout;
                    Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(reopened, flow.Name, "n_0001", out firstLayout));
                    Assert.AreEqual(12.5, firstLayout.X, 1e-9);
                    Assert.AreEqual(34.25, firstLayout.Y, 1e-9);
                    Assert.IsFalse(firstLayout.Collapsed);
                    NodeLayoutEntry secondLayout;
                    Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(reopened, flow.Name, "n_0002", out secondLayout));
                    Assert.IsTrue(secondLayout.Collapsed);
                    ViewportLayoutEntry viewport;
                    Assert.IsTrue(StudioLayoutService.TryGetViewport(reopened, flow.Name, out viewport));
                    Assert.AreEqual(3.5, viewport.OffsetX, 1e-9);
                    Assert.AreEqual(-7.25, viewport.OffsetY, 1e-9);
                    Assert.AreEqual(1.25, viewport.Zoom, 1e-9);

                    Assert.AreEqual(1, reopened.Calibrations.Count);
                    Assert.AreEqual("calibrations/九点标定.json", (string)reopened.Calibrations[0].Data["resource"]);
                    CollectionAssert.AreEqual(modelA, File.ReadAllBytes(Path.Combine(extractedRoot, "models", "模板一.shm")));
                    CollectionAssert.AreEqual(modelB, File.ReadAllBytes(Path.Combine(extractedRoot, "models", "模板二.shm")));
                    CollectionAssert.AreEqual(calibration, File.ReadAllBytes(Path.Combine(extractedRoot, "calibrations", "九点标定.json")));
                    Assert.IsFalse(File.Exists(Path.Combine(extractedRoot, "models", "未引用.shm")));
                    Assert.IsFalse(File.Exists(Path.Combine(extractedRoot, "images", "prod.png")));
                    Assert.IsFalse(File.Exists(Path.Combine(extractedRoot, "history", "history.db")));
                    Assert.IsFalse(File.Exists(Path.Combine(extractedRoot, "notes.txt")));

                    session.Close();
                    Assert.IsFalse(session.IsOpen);
                    Assert.IsFalse(Directory.Exists(extractedRoot), "Close 必须释放会话持有的资源根");
                }

                Assert.IsFalse(Directory.Exists(extractedRoot));
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void SessionNew_ThenSaveAsVy_SaveReopenAndDirtyTracking()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-new");
            try
            {
                string baseDir = Path.Combine(workDirectory, "资源源目录");
                Directory.CreateDirectory(Path.Combine(baseDir, "models"));
                byte[] model = PackageTestKit.Bytes("model-content");
                File.WriteAllBytes(Path.Combine(baseDir, "models", "m.shm"), model);

                string packagePath = Path.Combine(workDirectory, "新建方案.vy");
                using (var session = new ProjectSession<JObject>(NewOptions(workDirectory)))
                {
                    OperationResult created = session.New("主流程");
                    Assert.IsTrue(created.IsSuccess, created.ErrorCode + " " + created.Message);
                    Assert.IsTrue(session.IsOpen);
                    Assert.IsNull(session.FilePath);
                    Assert.AreEqual(3, session.Document.SchemaVersion);
                    Assert.AreEqual(0, session.Document.SourceSchemaVersion);
                    Assert.AreEqual("主流程", session.Document.Flows.Single().Name);
                    Assert.IsFalse(session.HasUnsavedChanges);
                    Assert.IsFalse(session.RequiresSaveAs);
                    Assert.IsFalse(session.Save().IsSuccess, "新建未落盘工程没有当前路径，保存必须显式失败");

                    var node = new ProjectNode
                    {
                        Id = NodeIds.AllocateNextId(session.Document),
                        ToolTypeId = ToolTypeIds.Matching,
                        Name = "模板匹配0",
                        IsEnabled = false,
                        ModelPath = "models/m.shm",
                        Parameters = new JObject { ["mModelType"] = "形状模板" }
                    };
                    session.Document.Flows.Single().Nodes.Add(node);
                    Assert.IsTrue(session.HasUnsavedChanges);

                    OperationResult saved = session.SaveAs(packagePath, baseDir);
                    Assert.IsTrue(saved.IsSuccess, saved.ErrorCode + " " + saved.Message);
                    Assert.IsFalse(session.HasUnsavedChanges);
                    Assert.IsTrue(string.Equals(Path.GetFullPath(packagePath), session.FilePath, StringComparison.OrdinalIgnoreCase));
                    Assert.IsTrue(session.OwnsResourceRoot, "另存 .VY 后资源根必须转为会话自持的独立解包根");
                    Assert.IsFalse(string.Equals(Path.GetFullPath(baseDir), session.ResourceRoot, StringComparison.OrdinalIgnoreCase),
                        "另存后会话资源根不得继续依赖显式源资源目录");
                    CollectionAssert.AreEqual(model, File.ReadAllBytes(Path.Combine(session.ResourceRoot, "models", "m.shm")));
                    Assert.IsTrue(File.Exists(packagePath));
                }

                using (var session = new ProjectSession<JObject>(NewOptions(workDirectory)))
                {
                    OperationResult opened = session.Open(packagePath);
                    Assert.IsTrue(opened.IsSuccess, opened.ErrorCode + " " + opened.Message);
                    Assert.AreEqual(3, session.Document.SchemaVersion);
                    ProjectNode node = session.Document.Flows.Single().Nodes.Single();
                    Assert.AreEqual("n_0001", node.Id);
                    Assert.AreEqual("models/m.shm", node.ModelPath);
                    CollectionAssert.AreEqual(model, File.ReadAllBytes(Path.Combine(session.ResourceRoot, "models", "m.shm")));
                    Assert.IsFalse(session.HasUnsavedChanges);

                    // 内存修改后原地保存：原子替换 .VY 并清脏。
                    node.Name = "模板匹配改名";
                    Assert.IsTrue(session.HasUnsavedChanges);
                    byte[] before = File.ReadAllBytes(packagePath);
                    OperationResult saved = session.Save();
                    Assert.IsTrue(saved.IsSuccess, saved.ErrorCode + " " + saved.Message);
                    Assert.IsFalse(session.HasUnsavedChanges);
                    CollectionAssert.AreNotEqual(before, File.ReadAllBytes(packagePath));
                }

                using (var session = new ProjectSession<JObject>(NewOptions(workDirectory)))
                {
                    Assert.IsTrue(session.Open(packagePath).IsSuccess);
                    Assert.AreEqual("模板匹配改名", session.Document.Flows.Single().Nodes.Single().Name);
                }
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void LegacyJsonProject_StaysReadable_SaveRequiresSaveAs_UpgradeAndSaveAsProtectOriginal()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-legacy");
            try
            {
                string sourceDir = Path.Combine(workDirectory, "旧工程目录");
                Directory.CreateDirectory(Path.Combine(sourceDir, "models"));
                File.WriteAllBytes(Path.Combine(sourceDir, "models", "legacy.shm"), PackageTestKit.Bytes("legacy-model"));
                const string legacyV1 = @"{
  ""schemaVersion"": 1,
  ""Flows"": [
    {
      ""Name"": ""旧流程"",
      ""Variables"": { ""Numbers"": { ""offset"": 1.25 }, ""Integers"": {}, ""Flags"": {}, ""Text"": {} },
      ""Nodes"": [
        {
          ""Kind"": ""Camera"",
          ""Name"": ""图像采集0"",
          ""IsEnabled"": true,
          ""Parameters"": { ""mImageSource"": ""指定图像"", ""mImagePath"": ""images/a.png"" },
          ""ModelPath"": null,
          ""CalibrationRef"": null
        },
        {
          ""Kind"": ""Matching"",
          ""Name"": ""模板匹配0"",
          ""IsEnabled"": true,
          ""Parameters"": { ""mImages"": ""图像采集0:Image"", ""mModelType"": ""形状模板"" },
          ""ModelPath"": ""models/legacy.shm"",
          ""CalibrationRef"": null
        }
      ]
    }
  ]
}";
                string legacyPath = Path.Combine(sourceDir, "legacy.rvproj.json");
                File.WriteAllText(legacyPath, legacyV1, PackageTestKit.Utf8NoBom);
                byte[] originalBytes = File.ReadAllBytes(legacyPath);

                string saveAsJsonPath = Path.Combine(workDirectory, "另存目录", "升级版.v3.rvproj.json");
                string saveAsPackagePath = Path.Combine(workDirectory, "另存目录", "升级版.vy");
                using (var session = new ProjectSession<JObject>(NewOptions(workDirectory)))
                {
                    OperationResult opened = session.Open(legacyPath);
                    Assert.IsTrue(opened.IsSuccess, opened.ErrorCode + " " + opened.Message);
                    Assert.AreEqual(1, session.Document.SourceSchemaVersion);
                    Assert.AreEqual(2, session.Document.SchemaVersion);
                    Assert.IsTrue(session.RequiresSaveAs, "v1 来源工程不得原地保存");

                    OperationResult saveInPlace = session.Save();
                    Assert.IsFalse(saveInPlace.IsSuccess);
                    Assert.AreEqual(ProjectSessionErrorCodes.SaveRequiresSaveAs, saveInPlace.ErrorCode);
                    CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(legacyPath), "v1 原件字节必须保持不变");

                    OperationResult upgraded = session.UpgradeToNodeIdentity();
                    Assert.IsTrue(upgraded.IsSuccess, upgraded.ErrorCode + " " + upgraded.Message);
                    Assert.AreEqual(3, session.Document.SchemaVersion);
                    Assert.AreEqual(1, session.Document.SourceSchemaVersion);
                    List<ProjectNode> nodes = PlatformTestKit.Walk(session.Document.Flows.Single().Nodes).ToList();
                    Assert.IsTrue(nodes.All(node => NodeIds.IsValid(node.Id)));
                    Assert.AreEqual(2, nodes.Select(node => node.Id).Distinct().Count());
                    Assert.AreEqual("models/legacy.shm", nodes.Single(node => node.ToolTypeId == ToolTypeIds.Matching).ModelPath);
                    Assert.IsTrue(session.RequiresSaveAs, "升级后仍不得覆盖 v1 原件");
                    Assert.IsTrue(session.HasUnsavedChanges);

                    OperationResult saveUpgradedInPlace = session.Save();
                    Assert.IsFalse(saveUpgradedInPlace.IsSuccess);
                    Assert.AreEqual(ProjectSessionErrorCodes.SaveRequiresSaveAs, saveUpgradedInPlace.ErrorCode);
                    CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(legacyPath), "升级尝试保存不得改动 v1 原件");

                    OperationResult saveAsJson = session.SaveAs(saveAsJsonPath);
                    Assert.IsTrue(saveAsJson.IsSuccess, saveAsJson.ErrorCode + " " + saveAsJson.Message);
                    CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(legacyPath));
                    Assert.IsFalse(session.RequiresSaveAs);
                    Assert.IsFalse(session.HasUnsavedChanges);

                    ProjectDocument<JObject> reopenedJson = ProjectJson.ReadFile<JObject>(saveAsJsonPath);
                    Assert.AreEqual(3, reopenedJson.SchemaVersion);
                    Assert.AreEqual(3, reopenedJson.SourceSchemaVersion);

                    // 另存为 v3 后再次原地保存新文件应正常，且仍不得回写 v1 原件。
                    OperationResult saveNewInPlace = session.Save();
                    Assert.IsTrue(saveNewInPlace.IsSuccess, saveNewInPlace.ErrorCode + " " + saveNewInPlace.Message);
                    CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(legacyPath));

                    // 另存目录不含原模型时，可显式指定源资源目录打包；原件与另存 json 均不受影响。
                    OperationResult saveAsPackage = session.SaveAs(saveAsPackagePath, sourceDir);
                    Assert.IsTrue(saveAsPackage.IsSuccess, saveAsPackage.ErrorCode + " " + saveAsPackage.Message);
                    CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(legacyPath));
                }

                using (var session = new ProjectSession<JObject>(NewOptions(workDirectory)))
                {
                    OperationResult opened = session.Open(saveAsPackagePath);
                    Assert.IsTrue(opened.IsSuccess, opened.ErrorCode + " " + opened.Message);
                    Assert.AreEqual(3, session.Document.SchemaVersion);
                    CollectionAssert.AreEqual(PackageTestKit.Bytes("legacy-model"),
                        File.ReadAllBytes(Path.Combine(session.ResourceRoot, "models", "legacy.shm")));
                }

                // 旧 v2 工程升级为 v3 后同样必须另存，不得覆盖 v2 原件。
                string v2Path = Path.Combine(workDirectory, "legacy-v2.rvproj.json");
                var v2 = new ProjectDocument<JObject>();
                var v2Flow = new ProjectFlow<JObject> { Name = "v2流程" };
                v2Flow.Nodes.Add(new ProjectNode { ToolTypeId = ToolTypeIds.Delay, Name = "延时0", Parameters = new JObject { ["durationMs"] = 1 } });
                v2.Flows.Add(v2Flow);
                ProjectJson.WriteFile(v2Path, v2);
                byte[] v2Bytes = File.ReadAllBytes(v2Path);
                using (var session = new ProjectSession<JObject>(NewOptions(workDirectory)))
                {
                    Assert.IsTrue(session.Open(v2Path).IsSuccess);
                    Assert.AreEqual(2, session.Document.SourceSchemaVersion);
                    Assert.IsTrue(session.UpgradeToNodeIdentity().IsSuccess);
                    Assert.AreEqual(3, session.Document.SchemaVersion);
                    OperationResult overwrite = session.Save();
                    Assert.IsFalse(overwrite.IsSuccess);
                    Assert.AreEqual(ProjectSessionErrorCodes.SaveRequiresSaveAs, overwrite.ErrorCode);
                    CollectionAssert.AreEqual(v2Bytes, File.ReadAllBytes(v2Path));
                }

                // 旧 .RV 仍只允许离线迁移工具处理，会话入口显式拒绝。
                string rvPath = Path.Combine(workDirectory, "old.RV");
                File.WriteAllBytes(rvPath, new byte[] { 0, 1, 2, 3 });
                using (var session = new ProjectSession<JObject>(NewOptions(workDirectory)))
                {
                    OperationResult rejected = session.Open(rvPath);
                    Assert.IsFalse(rejected.IsSuccess);
                    Assert.AreEqual(ProjectSessionErrorCodes.LegacyFormatUnsupported, rejected.ErrorCode);
                    StringAssert.Contains(rejected.Message, "离线迁移");
                }

                using (var session = new ProjectSession<JObject>(NewOptions(workDirectory)))
                {
                    OperationResult rejected = session.Open(Path.Combine(workDirectory, "unknown.zip"));
                    Assert.IsFalse(rejected.IsSuccess);
                    Assert.AreEqual(ProjectSessionErrorCodes.FormatUnsupported, rejected.ErrorCode);
                }
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void OpenAndSaveFailures_LeaveCurrentSessionAndOriginalFilesIntact_AndCleanTempRoots()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-protect");
            try
            {
                string sourceDir;
                string jsonPath = CreateSourceProject(workDirectory, new[] { "models/a.shm" }, out sourceDir, null);
                File.WriteAllBytes(Path.Combine(sourceDir, "models", "a.shm"), PackageTestKit.Bytes("model-a"));
                string optionsWorkRoot = Path.Combine(workDirectory, "vy-work");
                VyPackageOptions options = NewOptions(workDirectory);

                string validPackage = Path.Combine(workDirectory, "valid.vy");
                using (var session = new ProjectSession<JObject>(options))
                {
                    Assert.IsTrue(session.Open(jsonPath).IsSuccess);
                    OperationResult saved = session.SaveAs(validPackage);
                    Assert.IsTrue(saved.IsSuccess, saved.ErrorCode + " " + saved.Message);
                }

                byte[] validBytes = File.ReadAllBytes(validPackage);
                using (var session = new ProjectSession<JObject>(options))
                {
                    OperationResult opened = session.Open(validPackage);
                    Assert.IsTrue(opened.IsSuccess, opened.ErrorCode + " " + opened.Message);
                    ProjectDocument<JObject> currentDocument = session.Document;
                    string currentPath = session.FilePath;
                    string currentRoot = session.ResourceRoot;
                    Assert.AreEqual(1, Directory.GetDirectories(optionsWorkRoot).Length);

                    // 1) 打开缺件包失败：当前会话、文档对象与资源根必须原样保留，不遗留新解压目录。
                    string missingPackage = Path.Combine(workDirectory, "missing.vy");
                    byte[] projectWithMissingModel = PackageTestKit.Bytes(ProjectJson.Write(PackageFlowFixtures.BuildGenericV3Document("images/x.png", new[] { "models/missing.shm" }, null)));
                    PackageTestKit.WriteZip(missingPackage, new[]
                    {
                        new TestZipItem(ProjectPackageFormat.ManifestEntryName, PackageTestKit.Bytes(PackageTestKit.BuildManifestJson(
                            1, "veyora-vy", "project.rvproj.json", 3, PackageTestKit.Sha256Hex(projectWithMissingModel), projectWithMissingModel.Length,
                            new TestManifestResource[0]))),
                        new TestZipItem(ProjectPackageFormat.ProjectEntryName, projectWithMissingModel)
                    });
                    OperationResult missingOpen = session.Open(missingPackage);
                    Assert.IsFalse(missingOpen.IsSuccess);
                    Assert.AreEqual(ProjectPackageErrorCodes.MissingResource, missingOpen.ErrorCode);
                    Assert.AreSame(currentDocument, session.Document);
                    Assert.AreEqual(currentPath, session.FilePath);
                    Assert.AreEqual(currentRoot, session.ResourceRoot);
                    Assert.IsTrue(Directory.Exists(currentRoot));
                    Assert.AreEqual(1, Directory.GetDirectories(optionsWorkRoot).Length, "失败的打开不得遗留解压资源根");

                    // 2) 打开损坏包失败：会话仍保持原状态。
                    string corruptPackage = Path.Combine(workDirectory, "corrupt.vy");
                    File.WriteAllBytes(corruptPackage, new byte[] { 1, 2, 3, 4, 5 });
                    OperationResult corruptOpen = session.Open(corruptPackage);
                    Assert.IsFalse(corruptOpen.IsSuccess);
                    Assert.AreEqual(ProjectPackageErrorCodes.Corrupt, corruptOpen.ErrorCode);
                    Assert.AreSame(currentDocument, session.Document);
                    Assert.AreEqual(currentRoot, session.ResourceRoot);

                    // 3) 保存失败（文档引用了资源根中不存在的模型）：原件字节不变、会话仍保留修改。
                    ProjectNode modelNode = PlatformTestKit.Walk(currentDocument.Flows.Single().Nodes)
                        .First(node => node.ToolTypeId == ToolTypeIds.Matching);
                    string originalModelPath = modelNode.ModelPath;
                    modelNode.ModelPath = "models/缺失.shm";
                    Assert.IsTrue(session.HasUnsavedChanges);
                    OperationResult failedSave = session.Save();
                    Assert.IsFalse(failedSave.IsSuccess);
                    Assert.AreEqual(ProjectPackageErrorCodes.MissingResource, failedSave.ErrorCode);
                    CollectionAssert.AreEqual(validBytes, File.ReadAllBytes(validPackage), "保存失败必须保持原包逐字节不变");
                    Assert.AreSame(currentDocument, session.Document);
                    Assert.AreEqual(currentPath, session.FilePath);
                    Assert.AreEqual(currentRoot, session.ResourceRoot);
                    Assert.IsTrue(session.HasUnsavedChanges);
                    Assert.AreEqual("models/缺失.shm", modelNode.ModelPath);
                    Assert.AreEqual(0, Directory.GetFiles(workDirectory, "*.tmp-*").Length, "保存失败不得遗留临时文件");

                    // 纠正后可正常重试保存。
                    modelNode.ModelPath = originalModelPath;
                    OperationResult retried = session.Save();
                    Assert.IsTrue(retried.IsSuccess, retried.ErrorCode + " " + retried.Message);
                    Assert.IsFalse(session.HasUnsavedChanges);
                    CollectionAssert.AreEqual(validBytes, File.ReadAllBytes(validPackage), "内容未变的确定性重试应恢复与原包逐字节一致");
                }

                Assert.AreEqual(0, Directory.GetDirectories(optionsWorkRoot).Length, "会话释放后不得遗留解压资源根");
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void ExtensionValidationFailure_AbortsPackagingAndOpenWithoutTouchingFiles()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-ext");
            try
            {
                string sourceDir = Path.Combine(workDirectory, "源");
                Directory.CreateDirectory(sourceDir);
                ProjectDocument<JObject> document = PackageFlowFixtures.BuildGenericV3Document("images/x.png", null, null);
                string jsonPath = Path.Combine(sourceDir, "doc.rvproj.json");
                ProjectJson.WriteFile(jsonPath, document);
                string packagePath = Path.Combine(workDirectory, "ext.vy");
                var extension = new FakePackageExtension();
                using (var session = new ProjectSession<JObject>(NewOptions(workDirectory), new IProjectPackageExtension[] { extension }))
                {
                    Assert.IsTrue(session.Open(jsonPath).IsSuccess);
                    extension.FailValidation = true;
                    OperationResult saved = session.SaveAs(packagePath);
                    Assert.IsFalse(saved.IsSuccess);
                    Assert.AreEqual(ProjectPackageErrorCodes.ExtensionInvalid, saved.ErrorCode);
                    Assert.IsFalse(File.Exists(packagePath), "扩展校验失败不得生成目标包");
                    Assert.IsTrue(session.IsOpen);
                    Assert.IsFalse(session.HasUnsavedChanges);

                    extension.FailValidation = false;
                    Assert.IsTrue(session.SaveAs(packagePath).IsSuccess, "扩展校验恢复后同一会话可重试保存");
                }

                // 打开时扩展校验失败同样拒绝，不留下会话状态与解压目录。
                var openExtension = new FakePackageExtension { FailValidation = true };
                using (var session = new ProjectSession<JObject>(NewOptions(workDirectory), new IProjectPackageExtension[] { openExtension }))
                {
                    OperationResult opened = session.Open(packagePath);
                    Assert.IsFalse(opened.IsSuccess);
                    Assert.AreEqual(ProjectPackageErrorCodes.ExtensionInvalid, opened.ErrorCode);
                    Assert.IsFalse(session.IsOpen);
                    Assert.IsNull(session.Document);
                    Assert.AreEqual(0, Directory.GetDirectories(Path.Combine(workDirectory, "vy-work")).Length);
                }

                // 扩展可追加额外资源，随包携带并解出。
                string extraSource = Path.Combine(sourceDir, "calibrations");
                Directory.CreateDirectory(extraSource);
                File.WriteAllBytes(Path.Combine(extraSource, "grid.json"), PackageTestKit.Bytes("grid"));
                var collecting = new FakePackageExtension { CollectCalibration = "calibrations/grid.json" };
                using (var session = new ProjectSession<JObject>(NewOptions(workDirectory), new IProjectPackageExtension[] { collecting }))
                {
                    Assert.IsTrue(session.Open(jsonPath).IsSuccess);
                    Assert.IsTrue(session.SaveAs(packagePath).IsSuccess);
                }

                using (var session = new ProjectSession<JObject>(NewOptions(workDirectory), new IProjectPackageExtension[] { collecting }))
                {
                    Assert.IsTrue(session.Open(packagePath).IsSuccess);
                    CollectionAssert.AreEqual(PackageTestKit.Bytes("grid"), File.ReadAllBytes(Path.Combine(session.ResourceRoot, "calibrations", "grid.json")));
                }
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void SessionOperationsOnClosedSession_FailExplicitly()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-closed");
            try
            {
                using (var session = new ProjectSession<JObject>(NewOptions(workDirectory)))
                {
                    Assert.IsFalse(session.IsOpen);
                    Assert.IsNull(session.Document);
                    Assert.IsFalse(session.HasUnsavedChanges);
                    Assert.AreEqual(ProjectSessionErrorCodes.NotOpen, session.Save().ErrorCode);
                    Assert.AreEqual(ProjectSessionErrorCodes.NotOpen, session.SaveAs(Path.Combine(workDirectory, "a.vy")).ErrorCode);
                }

                using (var session = new ProjectSession<JObject>(NewOptions(workDirectory)))
                {
                    Assert.IsFalse(session.New("   ").IsSuccess);
                    Assert.IsFalse(session.IsOpen);
                }
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        private sealed class FakePackageExtension : IProjectPackageExtension
        {
            public FakePackageExtension()
            {
                FailValidation = false;
            }

            /// <summary>供测试读取最近一次校验的文档（不参与生产逻辑）。</summary>
            public bool FailValidation { get; set; }

            public string CollectCalibration { get; set; }

            public string ExtensionId
            {
                get { return "test.package-extension"; }
            }

            public void ValidateDocument<TStation>(ProjectDocument<TStation> document)
            {
                if (FailValidation)
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.ExtensionInvalid, "测试扩展拒绝该工程");
                }
            }

            public void CollectResources<TStation>(ProjectDocument<TStation> document, ProjectPackageResourceCollector collector)
            {
                if (!string.IsNullOrEmpty(CollectCalibration))
                {
                    collector.AddCalibration(CollectCalibration);
                }
            }
        }
    }

    /// <summary>纯平台流程夹具：v3 节点 ID、中文流程名、布局与标定引用，供包往返与回放测试复用。</summary>
    internal static class PackageFlowFixtures
    {
        internal static ProjectDocument<JObject> BuildGenericV3Document(string imagePath, string[] modelPaths, string calibrationResource, string flowName = "主流程 中文")
        {
            var flow = new ProjectFlow<JObject> { Name = flowName };
            flow.Nodes.Add(new ProjectNode
            {
                Id = "n_0001",
                ToolTypeId = ToolTypeIds.Camera,
                Name = "图像采集0",
                Parameters = new JObject
                {
                    ["mImageSource"] = "指定图像",
                    ["mImagePath"] = imagePath ?? "images/synthetic.png",
                    ["mFilePath"] = "img",
                    ["mForRead"] = true,
                    ["mShowHText"] = false,
                    ["mScreen"] = 0,
                    ["index"] = 0,
                    ["mCameraNo"] = "None",
                    ["mLikeDistCal"] = "数据链接",
                    ["mLikeMeasCal"] = "数据链接"
                }
            });
            flow.Nodes.Add(new ProjectNode
            {
                Id = "n_0002",
                ToolTypeId = ToolTypeIds.MeasureCircle,
                Name = "圆心测量0",
                Parameters = new JObject
                {
                    ["mImages"] = "@n_0001:Image",
                    ["mCoordName"] = "数据链接",
                    ["mIntCircle"] = new JObject
                    {
                        ["CenterX"] = 127.5,
                        ["CenterY"] = 127.5,
                        ["Radius"] = 40.0,
                        ["StartPhi"] = 0.0,
                        ["EndPhi"] = 360.0,
                        ["PointOrder"] = "positive",
                        ["Color"] = "cyan",
                        ["Status"] = true,
                        ["Type"] = 0
                    },
                    ["mMeasInfo"] = new JObject
                    {
                        ["Length1"] = 10.0,
                        ["Length2"] = 3.0,
                        ["MeasDis"] = 5.0,
                        ["PointsOrder"] = 0,
                        ["Threshold"] = 18.0
                    },
                    ["m_IsCorrect"] = false
                }
            });
            flow.Nodes.Add(new ProjectNode
            {
                Id = "n_0003",
                ToolTypeId = ToolTypeIds.LumaCheck,
                Name = "亮度检查0",
                Parameters = new JObject
                {
                    ["mImages"] = "@n_0001:Image",
                    ["mRoi"] = "@n_0001:Image",
                    ["mMinThreshod"] = 0.0,
                    ["mMaxThreshod"] = 255.0
                }
            });
            flow.Nodes.Add(new ProjectNode
            {
                Id = "n_0004",
                ToolTypeId = ToolTypeIds.DataCompute,
                Name = "数据计算0",
                Parameters = new JObject
                {
                    ["expression"] = "@n_0003:Mean + 1.5"
                }
            });
            flow.Nodes.Add(new ConditionBlockNode
            {
                Id = "n_0005",
                Name = "条件0",
                Parameters = new JObject
                {
                    ["mFuncStr1"] = "@n_0004:Result",
                    ["mFuncType1"] = "大于",
                    ["mFuncData1"] = "10"
                },
                Then = new List<ProjectNode>(),
                Else = new List<ProjectNode>()
            });

            if (modelPaths != null)
            {
                for (int i = 0; i < modelPaths.Length; i++)
                {
                    flow.Nodes.Add(new ProjectNode
                    {
                        Id = "n_00" + (10 + i).ToString(System.Globalization.CultureInfo.InvariantCulture),
                        ToolTypeId = ToolTypeIds.Matching,
                        Name = "模板匹配" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                        IsEnabled = false,
                        ModelPath = modelPaths[i],
                        Parameters = new JObject
                        {
                            ["mImages"] = "@n_0001:Image",
                            ["mModelType"] = "形状模板"
                        }
                    });
                }
            }

            var document = new ProjectDocument<JObject>
            {
                SchemaVersion = ProjectJson.NodeIdentitySchemaVersion,
                Metadata = new ProjectMetadata { Name = "通用包测试", Description = "含布局与标定" },
                Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
                {
                    ["custom.note"] = new JObject { ["keep"] = "保留" }
                }
            };
            if (!string.IsNullOrEmpty(calibrationResource))
            {
                document.Calibrations = new List<ProjectCalibrationConfig>
                {
                    new ProjectCalibrationConfig
                    {
                        Id = "calib0",
                        Kind = "NinePoint",
                        Data = new JObject { ["resource"] = calibrationResource, ["points"] = new JArray() }
                    }
                };
            }

            document.Flows.Add(flow);
            StudioLayoutService.SetNodeLayout(document, flow, "n_0001", 12.5, 34.25, false);
            StudioLayoutService.SetNodeLayout(document, flow, "n_0002", -40.0, 80.0, true);
            StudioLayoutService.SetViewport(document, flow, 3.5, -7.25, 1.25);
            return document;
        }
    }
}
