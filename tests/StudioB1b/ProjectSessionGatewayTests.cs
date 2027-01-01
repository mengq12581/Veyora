using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Platform.Projects;
using Veyora.Studio.Wpf.Services;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// 工程网关（适配内核 ProjectSession&lt;JObject&gt;）定向测试：
    /// 新建/导入旧工程只读升级/保存另存 .VY/复开还原布局/未安装扩展时的只读保护与原件不改。
    /// </summary>
    [TestClass]
    public sealed class ProjectSessionGatewayTests
    {
        [TestMethod]
        public void CreateNew_ProducesCleanV3Document_WithOneEmptyFlow()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("gw-new");
            try
            {
                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    StudioProjectSessionData session = gateway.CreateNew();

                    Assert.IsFalse(session.IsReadOnlyProtected);
                    Assert.AreEqual(StudioProjectOrigin.New, session.Origin);
                    Assert.IsNull(session.NativePath);
                    Assert.IsNull(session.SourcePath);
                    Assert.AreEqual(0, session.SourceSchemaVersion);
                    Assert.AreEqual(ProjectJson.NodeIdentitySchemaVersion, session.Document.SchemaVersion);
                    Assert.AreEqual(1, session.Document.Flows.Count);
                    Assert.AreEqual(StudioProjectSessionGateway.DefaultFlowName, session.Document.Flows[0].Name);
                    Assert.AreEqual(0, session.Document.Flows[0].Nodes.Count);
                    Assert.IsFalse(gateway.HasUnsavedChanges(session));
                    Assert.AreEqual(".VY", gateway.NativeExtension);
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public void ImportGenericLegacyV2_UpgradesInMemory_OriginalUntouched_ThenSaveVy_ReopenRestoresLayoutAndViewport()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("gw-import-v2");
            try
            {
                string legacyPath = FixtureDocuments.WriteV2File(workDirectory, "通用旧工程.rvproj.json", FixtureDocuments.BuildGenericV2());
                byte[] originalBytes = File.ReadAllBytes(legacyPath);
                string originalHash = StudioTestEnv.Sha256File(legacyPath);
                string vyPath = Path.Combine(workDirectory, "另存目录", "通用工程.VY");

                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    StudioProjectSessionData imported = gateway.ImportLegacyJson(legacyPath);

                    Assert.AreEqual(StudioProjectOrigin.LegacyJsonImport, imported.Origin);
                    Assert.IsFalse(imported.IsReadOnlyProtected);
                    Assert.IsNull(imported.NativePath);
                    Assert.AreEqual(legacyPath, imported.SourcePath);
                    Assert.AreEqual(2, imported.SourceSchemaVersion);
                    Assert.AreEqual(ProjectJson.NodeIdentitySchemaVersion, imported.Document.SchemaVersion);
                    Assert.AreEqual(4, imported.Document.Flows[0].Nodes.Count);
                    CollectionAssert.AreEqual(
                        new[] { "n_0001", "n_0002", "n_0003", "n_0004" },
                        imported.Document.Flows[0].Nodes.Select(node => node.Id).ToArray());
                    Assert.IsTrue(gateway.HasUnsavedChanges(imported), "旧工程升级到 v3 后尚未落盘，应提示未保存改动");
                    CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(legacyPath), "导入/升级全过程不得改动旧工程原件");

                    ProjectFlow<JObject> flow = imported.Document.Flows[0];
                    StudioLayoutService.SetNodeLayout(imported.Document, flow, "n_0001", 123.5, 45.25, true);
                    StudioLayoutService.SetNodeLayout(imported.Document, flow, "n_0004", 210.0, 311.75, false);
                    StudioLayoutService.SetViewport(imported.Document, flow, 18.0, -6.5, 1.25);

                    StudioProjectSessionData saved = gateway.Save(imported, vyPath);
                    Assert.IsTrue(File.Exists(vyPath), "另存应生成 .VY 单文件");
                    Assert.AreEqual(vyPath, saved.NativePath);
                    Assert.AreEqual(StudioProjectOrigin.LegacyJsonImport, saved.Origin);
                    Assert.AreEqual(legacyPath, saved.SourcePath);
                    Assert.IsFalse(gateway.HasUnsavedChanges(saved), "保存后脏状态应清除");
                    StringAssert.EndsWith(saved.NativePath, ".VY");
                    CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(legacyPath), "另存不得改写旧工程原件");
                    Assert.AreEqual(originalHash, StudioTestEnv.Sha256File(legacyPath));
                }

                using (var reopenedGateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    StudioProjectSessionData reopened = reopenedGateway.Open(vyPath);
                    Assert.AreEqual(StudioProjectOrigin.NativePackage, reopened.Origin);
                    Assert.IsFalse(reopened.IsReadOnlyProtected);
                    Assert.AreEqual(vyPath, reopened.NativePath);
                    Assert.AreEqual(3, reopened.SourceSchemaVersion);
                    Assert.IsFalse(reopenedGateway.HasUnsavedChanges(reopened));

                    ProjectFlow<JObject> flow = reopened.Document.Flows[0];
                    Assert.AreEqual("定位流程", flow.Name);
                    NodeLayoutEntry first;
                    Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(reopened.Document, flow.Name, "n_0001", out first));
                    Assert.AreEqual(123.5, first.X, 1e-9);
                    Assert.AreEqual(45.25, first.Y, 1e-9);
                    Assert.IsTrue(first.Collapsed);

                    NodeLayoutEntry fourth;
                    Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(reopened.Document, flow.Name, "n_0004", out fourth));
                    Assert.AreEqual(210.0, fourth.X, 1e-9);
                    Assert.AreEqual(311.75, fourth.Y, 1e-9);
                    Assert.IsFalse(fourth.Collapsed);

                    ViewportLayoutEntry viewport;
                    Assert.IsTrue(StudioLayoutService.TryGetViewport(reopened.Document, flow.Name, out viewport));
                    Assert.AreEqual(18.0, viewport.OffsetX, 1e-9);
                    Assert.AreEqual(-6.5, viewport.OffsetY, 1e-9);
                    Assert.AreEqual(1.25, viewport.Zoom, 1e-9);
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public void ImportGenericLegacyV1_UpgradesToV3_AndMigratesKnownReferencesToIdSyntax()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("gw-import-v1");
            try
            {
                string legacyPath = FixtureDocuments.WriteV1GenericFile(workDirectory, "旧流程.rvproj.json");
                byte[] originalBytes = File.ReadAllBytes(legacyPath);
                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    StudioProjectSessionData imported = gateway.ImportLegacyJson(legacyPath);
                    Assert.AreEqual(1, imported.SourceSchemaVersion);
                    Assert.AreEqual(3, imported.Document.SchemaVersion);
                    Assert.IsFalse(imported.IsReadOnlyProtected);
                    ProjectNode matching = imported.Document.Flows[0].Nodes.Last();
                    Assert.AreEqual("n_0002", matching.Id);
                    Assert.AreEqual("@n_0001:Image", (string)matching.Parameters["mImages"], "已知引用字段应结构化迁移为 @id:端口");
                    CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(legacyPath));
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public void Save_RejectsNonVyTarget_AndLeavesLegacySourceUntouched()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("gw-save-ext");
            try
            {
                string legacyPath = FixtureDocuments.WriteV2File(workDirectory, "旧工程.rvproj.json", FixtureDocuments.BuildGenericV2());
                byte[] originalBytes = File.ReadAllBytes(legacyPath);
                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    StudioProjectSessionData imported = gateway.ImportLegacyJson(legacyPath);

                    StudioProjectException wrongExtension = Assert.ThrowsException<StudioProjectException>(
                        () => gateway.Save(imported, Path.Combine(workDirectory, "错误扩展名.json")));
                    Assert.AreEqual("PROJECT_SAVE_EXTENSION", wrongExtension.ErrorCode);
                    Assert.IsFalse(File.Exists(Path.Combine(workDirectory, "错误扩展名.json")));

                    StudioProjectException wrongLegacyTarget = Assert.ThrowsException<StudioProjectException>(
                        () => gateway.Save(imported, Path.Combine(workDirectory, "覆盖旧件.rvproj.json")));
                    Assert.AreEqual("PROJECT_SAVE_EXTENSION", wrongLegacyTarget.ErrorCode);
                    CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(legacyPath), "任何被拒绝的保存都不得触碰旧工程原件");
                    Assert.AreEqual(legacyPath, imported.SourcePath);
                    Assert.IsNull(imported.NativePath);
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public void ImportDomainLegacyWithScrewResultAndStation_IsReadOnlyProtected_NoLoss_BlocksSave()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("gw-protected-legacy");
            try
            {
                string legacyPath = FixtureDocuments.WriteDomainLegacyV2File(workDirectory, "含6418字段.rvproj.json");
                byte[] originalBytes = File.ReadAllBytes(legacyPath);
                string originalHash = StudioTestEnv.Sha256File(legacyPath);

                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    StudioProjectSessionData session = gateway.ImportLegacyJson(legacyPath);

                    Assert.IsTrue(session.IsReadOnlyProtected, "含未识别工具/工站数据的工程必须进入只读保护");
                    StringAssert.Contains(session.ProtectionReason, "ScrewResult");
                    StringAssert.Contains(session.ProtectionReason, "工站数据");
                    Assert.AreEqual(2, session.Document.SchemaVersion, "未装扩展时不得升级会破坏引用的旧工程");
                    Assert.IsFalse(gateway.HasUnsavedChanges(session));

                    ProjectFlow<JObject> flow = session.Document.Flows[0];
                    ProjectNode screw = flow.Nodes.Single(node => node.ToolTypeId == "ScrewResult");
                    Assert.IsNull(screw.Id);
                    Assert.AreEqual("图像采集0:Image", (string)screw.Parameters["datum"], "未识别工具内部引用必须原样保留");
                    Assert.AreEqual("保留原始引用文本", (string)screw.Parameters["note"]);
                    Assert.AreEqual(2, ((JObject)flow.Station).Count, "工站数据必须原样保留");
                    Assert.AreEqual("图像采集0", (string)flow.Station["head"]);

                    StudioProjectException blocked = Assert.ThrowsException<StudioProjectException>(
                        () => gateway.Save(session, Path.Combine(workDirectory, "不应保存.VY")));
                    Assert.AreEqual(StudioProjectSessionGateway.ReadOnlyProtectedErrorCode, blocked.ErrorCode);
                    Assert.IsFalse(File.Exists(Path.Combine(workDirectory, "不应保存.VY")));
                    CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(legacyPath));
                    Assert.AreEqual(originalHash, StudioTestEnv.Sha256File(legacyPath));
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public void OpenVyContainingUnrecognizedTool_IsReadOnlyProtected_AndBytesUnchanged()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("gw-protected-vy");
            try
            {
                ProjectDocument<JObject> document = ProjectJson.CreateNodeIdentityDocument<JObject>();
                var flow = new ProjectFlow<JObject>
                {
                    Name = "含扩展流程",
                    Station = new JObject { ["product"] = "外部产品" }
                };
                flow.Nodes.Add(new ProjectNode
                {
                    Id = "n_0001",
                    ToolTypeId = "Camera",
                    Name = "图像采集0",
                    Parameters = new JObject { ["mImageSource"] = "指定图像" }
                });
                flow.Nodes.Add(new ProjectNode
                {
                    Id = "n_0002",
                    ToolTypeId = "ScrewResult",
                    Name = "锁付判定0",
                    Parameters = new JObject { ["datum"] = "@n_0001:Image" }
                });
                document.Flows.Add(flow);

                string packagePath = Path.Combine(workDirectory, "含扩展.VY");
                VyPackageWriter.WriteFile(packagePath, document, workDirectory, StudioTestEnv.NewOptions(workDirectory));
                byte[] bytesBefore = File.ReadAllBytes(packagePath);

                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    StudioProjectSessionData opened = gateway.Open(packagePath);
                    Assert.IsTrue(opened.IsReadOnlyProtected);
                    StringAssert.Contains(opened.ProtectionReason, "ScrewResult");
                    Assert.AreEqual(StudioProjectOrigin.NativePackage, opened.Origin);
                    Assert.AreEqual(3, opened.Document.SchemaVersion);
                    Assert.AreEqual(2, opened.Document.Flows[0].Nodes.Count);
                    Assert.AreEqual("@n_0001:Image", (string)opened.Document.Flows[0].Nodes[1].Parameters["datum"]);

                    StudioProjectException blocked = Assert.ThrowsException<StudioProjectException>(
                        () => gateway.Save(opened, packagePath));
                    Assert.AreEqual(StudioProjectSessionGateway.ReadOnlyProtectedErrorCode, blocked.ErrorCode);
                    CollectionAssert.AreEqual(bytesBefore, File.ReadAllBytes(packagePath), "只读查看/拒绝保存不得改动 .VY 原件");
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public void ImportReal6418DemoBaseline_WithoutExtension_IsProtected_OriginalBytesAndReferencesUnchanged()
        {
            if (!File.Exists(StudioTestEnv.GoldenDemoLegacy))
            {
                Assert.Inconclusive("缺少黄金基线旧工程：" + StudioTestEnv.GoldenDemoLegacy);
            }

            string workDirectory = StudioTestEnv.CreateTempDirectory("gw-real-6418");
            try
            {
                string sourceCopy = Path.Combine(workDirectory, "6418-demo.rvproj.json");
                File.Copy(StudioTestEnv.GoldenDemoLegacy, sourceCopy);
                byte[] originalBytes = File.ReadAllBytes(sourceCopy);
                ProjectDocument<JObject> raw = ProjectJson.ReadFile<JObject>(sourceCopy);
                ProjectNode rawScrew = FlowNodeIdentity.WalkNodes(raw.Flows[0].Nodes).Single(node => node.ToolTypeId == "ScrewResult");

                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    StudioProjectSessionData session = gateway.ImportLegacyJson(sourceCopy);
                    Assert.IsTrue(session.IsReadOnlyProtected, "未装 6418 扩展时 6418 旧工程须只读保护，不得升级改写引用");
                    Assert.AreEqual(2, session.Document.SchemaVersion);
                    ProjectNode screw = FlowNodeIdentity.WalkNodes(session.Document.Flows[0].Nodes).Single(node => node.ToolTypeId == "ScrewResult");
                    Assert.AreEqual(JToken.DeepEquals(rawScrew.Parameters, screw.Parameters), true, "ScrewResult 参数与引用必须原样保留");
                    Assert.IsTrue(session.Document.Flows[0].Station != null && session.Document.Flows[0].Station.HasValues, "6418 工站配置槽位不得丢失");
                    Assert.IsTrue(JToken.DeepEquals(raw.Flows[0].Station, session.Document.Flows[0].Station), "工站数据必须逐字段保留");
                    Assert.IsFalse(gateway.HasUnsavedChanges(session));
                    CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(sourceCopy), "原件字节必须保持不变");
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public void ImportLegacyV2_WithUnknownTopLevelExtensionKey_IsReadOnlyProtected_UnknownDataIntact()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("gw-unknown-ext-legacy");
            try
            {
                ProjectDocument<JObject> document = FixtureDocuments.BuildGenericV2();
                document.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
                {
                    ["vendor.extension"] = new JObject
                    {
                        ["version"] = 2,
                        ["note"] = "保留原始扩展数据",
                        ["nodeRef"] = "图像采集0:Image"
                    }
                };
                string legacyPath = FixtureDocuments.WriteV2File(workDirectory, "含未知扩展.rvproj.json", document);
                byte[] originalBytes = File.ReadAllBytes(legacyPath);

                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    StudioProjectSessionData session = gateway.ImportLegacyJson(legacyPath);

                    Assert.IsTrue(session.IsReadOnlyProtected, "含未知顶层扩展键的旧工程无法确保无损迁移，必须进入只读保护");
                    StringAssert.Contains(session.ProtectionReason, "vendor.extension");
                    Assert.AreEqual(2, session.Document.SchemaVersion, "只读保护不得升级改写旧工程");
                    Assert.IsFalse(gateway.HasUnsavedChanges(session));
                    Assert.IsTrue(session.Document.Extensions.ContainsKey("vendor.extension"), "未知扩展键必须原样保留");
                    Assert.AreEqual("保留原始扩展数据", (string)session.Document.Extensions["vendor.extension"]["note"]);
                    Assert.AreEqual("图像采集0:Image", (string)session.Document.Extensions["vendor.extension"]["nodeRef"]);

                    StudioProjectException blocked = Assert.ThrowsException<StudioProjectException>(
                        () => gateway.Save(session, Path.Combine(workDirectory, "不应保存.VY")));
                    Assert.AreEqual(StudioProjectSessionGateway.ReadOnlyProtectedErrorCode, blocked.ErrorCode);
                    Assert.IsFalse(File.Exists(Path.Combine(workDirectory, "不应保存.VY")));
                    CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(legacyPath), "只读保护下不得改动旧工程原件");
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public void ImportLegacyV2_WithOnlyStudioLayout_RemainsEditable_AndLayoutMigratesToNodeIds()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("gw-layout-only-legacy");
            try
            {
                ProjectDocument<JObject> document = FixtureDocuments.BuildGenericV2();
                document.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
                {
                    [StudioLayoutService.ExtensionKey] = new JObject
                    {
                        ["version"] = 1,
                        ["flows"] = new JObject
                        {
                            ["定位流程"] = new JObject
                            {
                                ["nodes"] = new JObject
                                {
                                    ["图像采集0"] = new JObject { ["x"] = 88.0, ["y"] = 44.5, ["collapsed"] = false }
                                }
                            }
                        }
                    }
                };
                string legacyPath = FixtureDocuments.WriteV2File(workDirectory, "仅布局扩展.rvproj.json", document);

                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    StudioProjectSessionData session = gateway.ImportLegacyJson(legacyPath);

                    Assert.IsFalse(session.IsReadOnlyProtected, "仅含 studio.layout 的工程必须保持可编辑");
                    Assert.AreEqual(ProjectJson.NodeIdentitySchemaVersion, session.Document.SchemaVersion);
                    ProjectFlow<JObject> flow = session.Document.Flows[0];
                    NodeLayoutEntry migrated;
                    Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(session.Document, flow.Name, "n_0001", out migrated));
                    Assert.AreEqual(88.0, migrated.X, 1e-9);
                    Assert.AreEqual(44.5, migrated.Y, 1e-9);
                    Assert.IsTrue(gateway.HasUnsavedChanges(session));

                    string vyPath = Path.Combine(workDirectory, "布局工程.VY");
                    StudioProjectSessionData saved = gateway.Save(session, vyPath);
                    Assert.IsTrue(File.Exists(vyPath));
                    Assert.IsFalse(saved.IsReadOnlyProtected);
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public void OpenVy_WithUnknownTopLevelExtensionKey_AndAssociatedResource_IsReadOnlyProtected_NoLoss()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("gw-unknown-ext-vy");
            try
            {
                const string resourcePath = "models/vendor-extra.hmodel";
                Directory.CreateDirectory(Path.Combine(workDirectory, "models"));
                File.WriteAllBytes(Path.Combine(workDirectory, "models", "vendor-extra.hmodel"), new byte[] { 1, 2, 3, 4, 5 });

                ProjectDocument<JObject> document = BuildV3WithSingleCameraNode();
                document.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
                {
                    ["vendor.extension"] = new JObject
                    {
                        ["model"] = resourcePath,
                        ["legacyNode"] = "图像采集0"
                    }
                };
                string packagePath = Path.Combine(workDirectory, "含未知扩展.VY");
                VyPackageWriter.WriteFile(
                    packagePath,
                    document,
                    workDirectory,
                    StudioTestEnv.NewOptions(workDirectory),
                    new IProjectPackageExtension[] { new ResourceCollectingExtension(resourcePath) });
                byte[] bytesBefore = File.ReadAllBytes(packagePath);

                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    StudioProjectSessionData opened = gateway.Open(packagePath);

                    Assert.IsTrue(opened.IsReadOnlyProtected, "含未知顶层扩展键的 .VY 无法确保关联资源无损往返，必须只读保护");
                    StringAssert.Contains(opened.ProtectionReason, "vendor.extension");
                    Assert.IsFalse(gateway.HasUnsavedChanges(opened));
                    Assert.AreEqual(3, opened.Document.SchemaVersion);
                    Assert.IsTrue(opened.Document.Extensions.ContainsKey("vendor.extension"));
                    Assert.AreEqual(resourcePath, (string)opened.Document.Extensions["vendor.extension"]["model"]);
                    Assert.AreEqual("图像采集0", (string)opened.Document.Extensions["vendor.extension"]["legacyNode"]);

                    StudioProjectException blocked = Assert.ThrowsException<StudioProjectException>(() => gateway.Save(opened, packagePath));
                    Assert.AreEqual(StudioProjectSessionGateway.ReadOnlyProtectedErrorCode, blocked.ErrorCode);
                    CollectionAssert.AreEqual(bytesBefore, File.ReadAllBytes(packagePath), "只读保护与拒绝保存不得改动 .VY 原件");
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public void OpenVy_WithPackageResourceNotOwnedByKnownFields_IsReadOnlyProtected_NoResourceLoss()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("gw-extra-resource");
            try
            {
                const string resourcePath = "models/vendor-extra.hmodel";
                Directory.CreateDirectory(Path.Combine(workDirectory, "models"));
                File.WriteAllBytes(Path.Combine(workDirectory, "models", "vendor-extra.hmodel"), new byte[] { 9, 8, 7 });

                ProjectDocument<JObject> document = BuildV3WithSingleCameraNode();
                string packagePath = Path.Combine(workDirectory, "含额外资源.VY");
                VyPackageWriter.WriteFile(
                    packagePath,
                    document,
                    workDirectory,
                    StudioTestEnv.NewOptions(workDirectory),
                    new IProjectPackageExtension[] { new ResourceCollectingExtension(resourcePath) });
                byte[] bytesBefore = File.ReadAllBytes(packagePath);

                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    StudioProjectSessionData opened = gateway.Open(packagePath);

                    Assert.IsTrue(opened.IsReadOnlyProtected, "Studio 无法重新收集的随包资源一旦另存会丢失，必须进入只读保护");
                    StringAssert.Contains(opened.ProtectionReason, resourcePath);
                    StudioProjectException blocked = Assert.ThrowsException<StudioProjectException>(
                        () => gateway.Save(opened, Path.Combine(workDirectory, "另存会丢资源.VY")));
                    Assert.AreEqual(StudioProjectSessionGateway.ReadOnlyProtectedErrorCode, blocked.ErrorCode);
                    CollectionAssert.AreEqual(bytesBefore, File.ReadAllBytes(packagePath), "只读保护下不得改动 .VY 原件");
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public void OpenVy_WithOnlyStudioLayoutAndReferencedResources_RemainsEditable_AndRoundTripsLosslessly()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("gw-layout-vy-editable");
            try
            {
                Directory.CreateDirectory(Path.Combine(workDirectory, "models"));
                Directory.CreateDirectory(Path.Combine(workDirectory, "calibrations"));
                File.WriteAllBytes(Path.Combine(workDirectory, "models", "template.hmodel"), new byte[] { 11, 22, 33 });
                File.WriteAllBytes(Path.Combine(workDirectory, "calibrations", "nine.json"), new byte[] { 44, 55 });

                ProjectDocument<JObject> document = BuildV3WithSingleCameraNode();
                document.Flows[0].Nodes[0].ModelPath = "models/template.hmodel";
                document.Calibrations = new List<ProjectCalibrationConfig>
                {
                    new ProjectCalibrationConfig
                    {
                        Id = "calib-1",
                        Kind = "nine-point",
                        Data = new JObject { ["resource"] = "calibrations/nine.json" }
                    }
                };
                ProjectFlow<JObject> flow = document.Flows[0];
                StudioLayoutService.SetNodeLayout(document, flow, "n_0001", 120.0, 60.0, true);
                StudioLayoutService.SetViewport(document, flow, 12.5, -8.0, 1.25);
                JObject layoutRoot = (JObject)document.Extensions[StudioLayoutService.ExtensionKey];
                layoutRoot["futureField"] = "preserve";
                layoutRoot["flows"]["定位流程"]["nodes"]["n_0001"]["pinned"] = true;

                string packagePath = Path.Combine(workDirectory, "布局与资源.VY");
                VyPackageWriter.WriteFile(packagePath, document, workDirectory, StudioTestEnv.NewOptions(workDirectory));

                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    StudioProjectSessionData opened = gateway.Open(packagePath);

                    Assert.IsFalse(opened.IsReadOnlyProtected, "仅含 studio.layout 的 v3 工程必须保持正常可编辑");
                    Assert.IsTrue(gateway.HasUnsavedChanges(opened) == false);
                    ProjectFlow<JObject> openedFlow = opened.Document.Flows[0];
                    NodeLayoutEntry layout;
                    Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(opened.Document, openedFlow.Name, "n_0001", out layout));
                    Assert.AreEqual(120.0, layout.X, 1e-9);
                    Assert.AreEqual(60.0, layout.Y, 1e-9);
                    Assert.IsTrue(layout.Collapsed);
                    ViewportLayoutEntry viewport;
                    Assert.IsTrue(StudioLayoutService.TryGetViewport(opened.Document, openedFlow.Name, out viewport));
                    Assert.AreEqual(1.25, viewport.Zoom, 1e-9);

                    StudioLayoutService.SetNodeLayout(opened.Document, openedFlow, "n_0001", 333.5, 222.25, false);
                    Assert.IsTrue(gateway.HasUnsavedChanges(opened));
                    StudioProjectSessionData saved = gateway.Save(opened, packagePath);
                    Assert.IsFalse(saved.IsReadOnlyProtected);
                    Assert.IsFalse(gateway.HasUnsavedChanges(saved));
                }

                using (var reopenedGateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    StudioProjectSessionData reopened = reopenedGateway.Open(packagePath);
                    Assert.IsFalse(reopened.IsReadOnlyProtected, "复开后仍应可编辑且资源未丢失");
                    ProjectFlow<JObject> reopenedFlow = reopened.Document.Flows[0];
                    NodeLayoutEntry layout;
                    Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(reopened.Document, reopenedFlow.Name, "n_0001", out layout));
                    Assert.AreEqual(333.5, layout.X, 1e-9);
                    Assert.AreEqual(222.25, layout.Y, 1e-9);
                    JObject reopenedLayoutRoot = (JObject)reopened.Document.Extensions[StudioLayoutService.ExtensionKey];
                    Assert.AreEqual("preserve", (string)reopenedLayoutRoot["futureField"], "studio.layout 内未知字段必须保留");
                    Assert.AreEqual(true, (bool)reopenedLayoutRoot["flows"]["定位流程"]["nodes"]["n_0001"]["pinned"]);
                    Assert.AreEqual("models/template.hmodel", reopened.Document.Flows[0].Nodes[0].ModelPath);
                    Assert.AreEqual("calibrations/nine.json", (string)reopened.Document.Calibrations[0].Data["resource"]);
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public void FailedImportOrOpen_KeepsActiveSessionUsable_AndThrowsExplicitError()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("gw-keep-scene");
            try
            {
                string vyPath = Path.Combine(workDirectory, "有效工程.VY");
                using (var seeding = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    StudioProjectSessionData created = seeding.CreateNew();
                    seeding.Save(created, vyPath);
                }

                string brokenPath = Path.Combine(workDirectory, "损坏旧工程.rvproj.json");
                File.WriteAllText(brokenPath, "{ this is not valid json", new UTF8Encoding(false));

                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    StudioProjectSessionData active = gateway.Open(vyPath);
                    Assert.IsFalse(active.IsReadOnlyProtected);

                    StudioProjectException broken = Assert.ThrowsException<StudioProjectException>(
                        () => gateway.ImportLegacyJson(brokenPath));
                    Assert.IsFalse(string.IsNullOrWhiteSpace(broken.ErrorCode));
                    Assert.IsTrue(gateway.HasUnsavedChanges(active) == false, "失败的导入不得驱逐当前会话");

                    StudioProjectException missing = Assert.ThrowsException<StudioProjectException>(
                        () => gateway.Open(Path.Combine(workDirectory, "不存在.VY")));
                    Assert.IsFalse(string.IsNullOrWhiteSpace(missing.ErrorCode));

                    StudioProjectException wrongType = Assert.ThrowsException<StudioProjectException>(
                        () => gateway.ImportLegacyJson(vyPath));
                    Assert.AreEqual("PROJECT_FORMAT_UNSUPPORTED", wrongType.ErrorCode);

                    ProjectFlow<JObject> flow = active.Document.Flows[0];
                    StudioLayoutService.SetViewport(active.Document, flow, 1.0, 2.0, 1.1);
                    Assert.IsTrue(gateway.HasUnsavedChanges(active));
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        private static ProjectDocument<JObject> BuildV3WithSingleCameraNode()
        {
            ProjectDocument<JObject> document = ProjectJson.CreateNodeIdentityDocument<JObject>();
            document.Metadata = new ProjectMetadata { Name = "资源往返测试工程" };
            var flow = new ProjectFlow<JObject> { Name = "定位流程" };
            flow.Nodes.Add(new ProjectNode
            {
                Id = "n_0001",
                ToolTypeId = ToolTypes.Camera,
                Name = "图像采集0",
                Parameters = new JObject { ["mImageSource"] = "指定图像" }
            });
            document.Flows.Add(flow);
            return document;
        }

        /// <summary>测试夹具：模拟已安装扩展在打包时登记额外资源，用于构造含“Studio 无法重新收集资源”的工程包。</summary>
        private sealed class ResourceCollectingExtension : IProjectPackageExtension
        {
            private readonly string _resourcePath;

            public ResourceCollectingExtension(string resourcePath)
            {
                _resourcePath = resourcePath;
            }

            public string ExtensionId => "vendor.package";

            public void ValidateDocument<TStation>(ProjectDocument<TStation> document)
            {
            }

            public void CollectResources<TStation>(ProjectDocument<TStation> document, ProjectPackageResourceCollector collector)
            {
                collector.AddModel(_resourcePath);
            }
        }
    }
}
