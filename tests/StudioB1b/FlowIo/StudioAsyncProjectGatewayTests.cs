using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Platform.Projects;
using Veyora.Studio.B1b.Tests;
using Veyora.Studio.Wpf.Services;

namespace Veyora.StudioB1b.FlowIo
{
    /// <summary>
    /// 工程资源根透传与异步可取消工程网关定向测试：
    /// ResourceRoot 透传、异步新建/打开/导入/保存、取消与失败零现场污染、原件 SHA-256 不变、
    /// 并发串行保护与释放清理。
    /// </summary>
    [TestClass]
    public sealed class StudioAsyncProjectGatewayTests
    {
        [TestMethod]
        public void SessionData_ResourceRoot_ConstructorAndWithSaved_PreservingAndCompatible()
        {
            ProjectDocument<JObject> document = ProjectJson.CreateNodeIdentityDocument<JObject>();

            var legacyCall = new StudioProjectSessionData(document, StudioProjectOrigin.New, null, null, 0);
            Assert.IsNull(legacyCall.ResourceRoot, "既有 5 参数构造保持兼容且默认无资源根");

            var withRoot = new StudioProjectSessionData(
                document,
                StudioProjectOrigin.NativePackage,
                @"E:\out\a.VY",
                @"E:\out\a.VY",
                3,
                false,
                null,
                @"E:\res\root");
            Assert.AreEqual(@"E:\res\root", withRoot.ResourceRoot);

            var blankRoot = new StudioProjectSessionData(document, StudioProjectOrigin.New, null, null, 0, false, null, "   ");
            Assert.IsNull(blankRoot.ResourceRoot);

            StudioProjectSessionData saved = withRoot.WithSaved(@"E:\out\b.VY");
            Assert.AreEqual(@"E:\out\b.VY", saved.NativePath);
            Assert.AreEqual(@"E:\res\root", saved.ResourceRoot, "WithSaved 单参重载必须保留原资源根");

            StudioProjectSessionData rerooted = withRoot.WithSaved(@"E:\out\c.VY", @"E:\res\new");
            Assert.AreEqual(@"E:\res\new", rerooted.ResourceRoot);

            StudioProjectSessionData cleared = withRoot.WithSaved(@"E:\out\d.VY", null);
            Assert.IsNull(cleared.ResourceRoot);
        }

        [TestMethod]
        public void Gateway_SyncOpen_ExposesResourceRoot_ForPackageAndLegacyJson()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("async-resroot");
            try
            {
                string vyPath = FixtureDocuments.CreateCleanVyFile(workDirectory, "资源根.VY", "定位流程");
                string legacyPath = FixtureDocuments.WriteV2File(workDirectory, "旧工程.rvproj.json", FixtureDocuments.BuildGenericV2("定位流程"));
                string savedRoot;
                string openedRoot;

                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    StudioProjectSessionData created = gateway.CreateNew();
                    Assert.IsNull(created.ResourceRoot, "新建未落盘工程无资源根");
                    Assert.IsFalse(gateway.HasUnsavedChanges(created));

                    StudioProjectSessionData saved = gateway.Save(created, Path.Combine(workDirectory, "新建保存.VY"));
                    savedRoot = saved.ResourceRoot;
                    Assert.IsNotNull(savedRoot);
                    Assert.IsTrue(Directory.Exists(savedRoot), "另存 .VY 后资源根应转为会话自持解压根");

                    StudioProjectSessionData opened = gateway.Open(vyPath);
                    openedRoot = opened.ResourceRoot;
                    Assert.IsNotNull(openedRoot);
                    Assert.IsTrue(Directory.Exists(openedRoot), "打开 .VY 后资源根必须可用");
                    string workRoot = Path.GetFullPath(Path.Combine(workDirectory, "vy-work"));
                    Assert.IsTrue(
                        Path.GetFullPath(openedRoot).StartsWith(workRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
                        "打开的 .VY 资源根应位于会话工作根下：" + openedRoot);
                    Assert.IsFalse(Directory.Exists(savedRoot), "切换会话后旧会话自持资源根应被释放");

                    StudioProjectSessionData imported = gateway.ImportLegacyJson(legacyPath);
                    Assert.AreEqual(
                        Path.GetFullPath(workDirectory),
                        Path.GetFullPath(imported.ResourceRoot),
                        "导入旧 JSON 时资源根应为旧文件所在目录");
                    Assert.IsFalse(Directory.Exists(openedRoot), "切换到新会话后旧会话自持解压资源根应被释放");

                    StudioProjectSessionData reopenedLegacy = gateway.Open(legacyPath);
                    Assert.AreEqual(
                        Path.GetFullPath(workDirectory),
                        Path.GetFullPath(reopenedLegacy.ResourceRoot),
                        "直接打开旧 JSON 时资源根应为文件所在目录");
                }

                Assert.IsFalse(Directory.Exists(savedRoot), "释放网关后自持资源根应被清理");
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public async Task AsyncGateway_CreateNew_Open_Import_Save_RoundTrip_Works()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("async-roundtrip");
            try
            {
                string vyPath = Path.Combine(workDirectory, "异步工程.VY");
                string vyPath2 = Path.Combine(workDirectory, "异步导入另存.VY");
                string legacyPath = FixtureDocuments.WriteV2File(workDirectory, "旧工程.rvproj.json", FixtureDocuments.BuildGenericV2("定位流程"));
                byte[] legacyBytes = File.ReadAllBytes(legacyPath);
                string legacyHash = StudioTestEnv.Sha256File(legacyPath);

                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    StudioProjectSessionData created = await gateway.CreateNewAsync(CancellationToken.None);
                    Assert.AreEqual(StudioProjectOrigin.New, created.Origin);
                    Assert.AreEqual(ProjectJson.NodeIdentitySchemaVersion, created.Document.SchemaVersion);
                    Assert.AreEqual(StudioProjectSessionGateway.DefaultFlowName, created.Document.Flows[0].Name);
                    Assert.IsNull(created.NativePath);
                    Assert.IsNull(created.SourcePath);
                    Assert.IsNull(created.ResourceRoot);
                    Assert.AreEqual(0, created.SourceSchemaVersion);
                    Assert.IsFalse(gateway.HasUnsavedChanges(created));

                    ProjectFlow<JObject> flow = created.Document.Flows[0];
                    flow.Name = "异步流程";
                    StudioLayoutService.SetViewport(created.Document, flow, 10.0, 20.0, 1.25);
                    Assert.IsTrue(gateway.HasUnsavedChanges(created));

                    StudioProjectSessionData saved = await gateway.SaveAsync(created, vyPath, CancellationToken.None);
                    Assert.IsTrue(File.Exists(vyPath), "异步保存应生成 .VY 单文件");
                    Assert.AreEqual(vyPath, saved.NativePath);
                    Assert.AreEqual(StudioProjectOrigin.New, saved.Origin);
                    Assert.IsNull(saved.SourcePath);
                    Assert.IsNotNull(saved.ResourceRoot);
                    Assert.IsTrue(Directory.Exists(saved.ResourceRoot));
                    Assert.IsFalse(gateway.HasUnsavedChanges(saved));

                    StudioProjectSessionData reopened = await gateway.OpenAsync(vyPath, CancellationToken.None);
                    Assert.AreEqual(StudioProjectOrigin.NativePackage, reopened.Origin);
                    Assert.AreEqual(vyPath, reopened.NativePath);
                    Assert.AreEqual(vyPath, reopened.SourcePath);
                    Assert.AreEqual(ProjectJson.NodeIdentitySchemaVersion, reopened.SourceSchemaVersion);
                    Assert.IsFalse(reopened.IsReadOnlyProtected);
                    Assert.IsFalse(gateway.HasUnsavedChanges(reopened));
                    Assert.IsNotNull(reopened.ResourceRoot);
                    Assert.IsTrue(Directory.Exists(reopened.ResourceRoot));
                    ProjectFlow<JObject> reopenedFlow = reopened.Document.Flows[0];
                    Assert.AreEqual("异步流程", reopenedFlow.Name);
                    ViewportLayoutEntry reopenedViewport;
                    Assert.IsTrue(StudioLayoutService.TryGetViewport(reopened.Document, reopenedFlow.Name, out reopenedViewport));
                    Assert.AreEqual(10.0, reopenedViewport.OffsetX, 1e-9);
                    Assert.AreEqual(20.0, reopenedViewport.OffsetY, 1e-9);
                    Assert.AreEqual(1.25, reopenedViewport.Zoom, 1e-9);

                    StudioProjectSessionData imported = await gateway.ImportLegacyJsonAsync(legacyPath, CancellationToken.None);
                    Assert.AreEqual(StudioProjectOrigin.LegacyJsonImport, imported.Origin);
                    Assert.AreEqual(2, imported.SourceSchemaVersion);
                    Assert.AreEqual(ProjectJson.NodeIdentitySchemaVersion, imported.Document.SchemaVersion);
                    Assert.IsFalse(imported.IsReadOnlyProtected);
                    Assert.IsNull(imported.NativePath);
                    Assert.AreEqual(legacyPath, imported.SourcePath);
                    Assert.IsTrue(gateway.HasUnsavedChanges(imported));
                    Assert.AreEqual(Path.GetFullPath(workDirectory), Path.GetFullPath(imported.ResourceRoot));
                    CollectionAssert.AreEqual(
                        new[] { "n_0001", "n_0002", "n_0003", "n_0004" },
                        imported.Document.Flows[0].Nodes.Select(node => node.Id).ToArray());
                    CollectionAssert.AreEqual(legacyBytes, File.ReadAllBytes(legacyPath), "异步导入不得改动旧工程原件");
                    Assert.AreEqual(legacyHash, StudioTestEnv.Sha256File(legacyPath));

                    StudioProjectSessionData savedImported = await gateway.SaveAsync(imported, vyPath2, CancellationToken.None);
                    Assert.IsTrue(File.Exists(vyPath2));
                    Assert.AreEqual(vyPath2, savedImported.NativePath);
                    Assert.AreEqual(StudioProjectOrigin.LegacyJsonImport, savedImported.Origin);
                    Assert.AreEqual(legacyPath, savedImported.SourcePath);
                    Assert.IsFalse(gateway.HasUnsavedChanges(savedImported));
                    CollectionAssert.AreEqual(legacyBytes, File.ReadAllBytes(legacyPath), "异步另存不得改动旧工程原件");
                    Assert.AreEqual(legacyHash, StudioTestEnv.Sha256File(legacyPath));

                    StudioProjectSessionData openedLegacy = await gateway.OpenAsync(legacyPath, CancellationToken.None);
                    Assert.AreEqual(StudioProjectOrigin.LegacyJsonImport, openedLegacy.Origin);
                    Assert.AreEqual(2, openedLegacy.SourceSchemaVersion);
                    Assert.AreEqual(ProjectJson.NodeIdentitySchemaVersion, openedLegacy.Document.SchemaVersion);
                    Assert.AreEqual(Path.GetFullPath(workDirectory), Path.GetFullPath(openedLegacy.ResourceRoot));
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public async Task AsyncGateway_PreCanceledToken_ThrowsOperationCanceled_WithZeroPollution()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("async-precancel");
            try
            {
                string vyA = FixtureDocuments.CreateCleanVyFile(workDirectory, "工程A.VY", "定位流程");
                string vyB = FixtureDocuments.CreateCleanVyFile(workDirectory, "工程B.VY", "定位流程");
                string legacyPath = FixtureDocuments.WriteV2File(workDirectory, "旧工程.rvproj.json", FixtureDocuments.BuildGenericV2());
                byte[] vyABytes = File.ReadAllBytes(vyA);
                byte[] vyBBytes = File.ReadAllBytes(vyB);
                byte[] legacyBytes = File.ReadAllBytes(legacyPath);
                string vyAHash = StudioTestEnv.Sha256File(vyA);
                string legacyHash = StudioTestEnv.Sha256File(legacyPath);
                string newSavePath = Path.Combine(workDirectory, "不应创建.VY");

                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    StudioProjectSessionData active = gateway.Open(vyA);
                    string activeRoot = active.ResourceRoot;
                    int rootsBefore = CountExtractedRoots(workDirectory);
                    Assert.AreEqual(1, rootsBefore);

                    using (var cts = new CancellationTokenSource())
                    {
                        cts.Cancel();
                        CancellationToken token = cts.Token;
                        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => gateway.CreateNewAsync(token));
                        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => gateway.OpenAsync(vyB, token));
                        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => gateway.ImportLegacyJsonAsync(legacyPath, token));
                        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => gateway.SaveAsync(active, newSavePath, token));
                    }

                    Assert.IsFalse(File.Exists(newSavePath), "取消的保存不得创建目标文件");
                    Assert.AreEqual(0, GetTempFiles(workDirectory).Length, "取消不得遗留临时文件");
                    CollectionAssert.AreEqual(vyABytes, File.ReadAllBytes(vyA));
                    CollectionAssert.AreEqual(vyBBytes, File.ReadAllBytes(vyB));
                    CollectionAssert.AreEqual(legacyBytes, File.ReadAllBytes(legacyPath));
                    Assert.AreEqual(vyAHash, StudioTestEnv.Sha256File(vyA));
                    Assert.AreEqual(legacyHash, StudioTestEnv.Sha256File(legacyPath));
                    Assert.AreEqual(rootsBefore, CountExtractedRoots(workDirectory), "取消不得残留临时解压根");
                    Assert.IsTrue(Directory.Exists(activeRoot), "当前会话资源根必须保持可用");
                    Assert.IsFalse(gateway.HasUnsavedChanges(active), "取消后当前会话仍须有效且干净");
                    Assert.AreEqual("定位流程", active.Document.Flows[0].Name);

                    ProjectFlow<JObject> flow = active.Document.Flows[0];
                    StudioLayoutService.SetViewport(active.Document, flow, 1.0, 2.0, 1.1);
                    Assert.IsTrue(gateway.HasUnsavedChanges(active), "取消后当前会话仍可正常编辑与判脏");
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public async Task OpenAsync_CanceledDuringOpen_DisposesTentativeRoot_AndKeepsActiveSession()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("async-cancel-open");
            try
            {
                string vyA = FixtureDocuments.CreateCleanVyFile(workDirectory, "工程A.VY", "定位流程");
                string vyB = FixtureDocuments.CreateCleanVyFile(workDirectory, "工程B.VY", "定位流程");
                string legacyPath = FixtureDocuments.WriteV2File(workDirectory, "旧工程.rvproj.json", FixtureDocuments.BuildGenericV2());
                byte[] vyBBytes = File.ReadAllBytes(vyB);
                byte[] legacyBytes = File.ReadAllBytes(legacyPath);
                string vyBHash = StudioTestEnv.Sha256File(vyB);
                string legacyHash = StudioTestEnv.Sha256File(legacyPath);

                var extension = new ScriptedPackageExtension();
                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory), new[] { extension }))
                {
                    StudioProjectSessionData active = gateway.Open(vyA);
                    string activeRoot = active.ResourceRoot;
                    int rootsBefore = CountExtractedRoots(workDirectory);
                    Assert.AreEqual(1, rootsBefore);

                    using (var cts = new CancellationTokenSource())
                    {
                        extension.OnValidate = () => cts.Cancel();
                        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => gateway.OpenAsync(vyB, cts.Token));
                        Assert.IsTrue(cts.IsCancellationRequested);
                    }

                    extension.OnValidate = null;
                    Assert.AreEqual(rootsBefore, CountExtractedRoots(workDirectory), "SwapTo 前取消必须释放试探会话解压根");
                    Assert.IsTrue(Directory.Exists(activeRoot), "当前会话资源根必须保持可用");
                    Assert.IsFalse(gateway.HasUnsavedChanges(active), "当前会话必须保持当前有效");
                    Assert.AreEqual(vyBHash, StudioTestEnv.Sha256File(vyB));
                    CollectionAssert.AreEqual(vyBBytes, File.ReadAllBytes(vyB));

                    ProjectFlow<JObject> activeFlow = active.Document.Flows[0];
                    StudioLayoutService.SetViewport(active.Document, activeFlow, 4.0, 5.0, 1.3);
                    Assert.IsTrue(gateway.HasUnsavedChanges(active), "取消打开后当前会话仍保留自身未保存改动");

                    using (var legacyCts = new CancellationTokenSource())
                    {
                        extension.OnValidate = () => legacyCts.Cancel();
                        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => gateway.ImportLegacyJsonAsync(legacyPath, legacyCts.Token));
                        Assert.IsTrue(legacyCts.IsCancellationRequested);
                    }

                    extension.OnValidate = null;
                    Assert.IsTrue(gateway.HasUnsavedChanges(active), "取消导入后原会话现场不变");
                    Assert.AreEqual("定位流程", activeFlow.Name);
                    Assert.AreEqual(legacyHash, StudioTestEnv.Sha256File(legacyPath));
                    CollectionAssert.AreEqual(legacyBytes, File.ReadAllBytes(legacyPath));
                    Assert.AreEqual(rootsBefore, CountExtractedRoots(workDirectory), "取消导入不得残留临时解压根");
                    Assert.IsTrue(Directory.Exists(activeRoot));
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public async Task SaveAsync_CanceledDuringAtomicWrite_ThrowsCanceled_NoTempLeftover_AndTargetIsAtomic()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("async-cancel-save");
            try
            {
                string targetPath = Path.Combine(workDirectory, "原子保存.VY");
                var extension = new ScriptedPackageExtension();
                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory), new[] { extension }))
                {
                    StudioProjectSessionData created = await gateway.CreateNewAsync(CancellationToken.None);
                    StudioProjectSessionData firstSaved = await gateway.SaveAsync(created, targetPath, CancellationToken.None);
                    Assert.IsTrue(File.Exists(targetPath));
                    byte[] firstBytes = File.ReadAllBytes(targetPath);
                    string firstHash = StudioTestEnv.Sha256File(targetPath);
                    Assert.IsFalse(gateway.HasUnsavedChanges(firstSaved));

                    ProjectFlow<JObject> flow = firstSaved.Document.Flows[0];
                    StudioLayoutService.SetViewport(firstSaved.Document, flow, 33.0, -12.0, 2.0);
                    Assert.IsTrue(gateway.HasUnsavedChanges(firstSaved));

                    using (var cts = new CancellationTokenSource())
                    {
                        extension.OnCollect = () => cts.Cancel();
                        await Assert.ThrowsExceptionAsync<OperationCanceledException>(
                            () => gateway.SaveAsync(firstSaved, targetPath, cts.Token));
                        Assert.IsTrue(cts.IsCancellationRequested);
                    }

                    extension.OnCollect = null;
                    Assert.AreEqual(0, GetTempFiles(workDirectory).Length, "取消的保存不得遗留临时半成品文件");
                    Assert.IsTrue(File.Exists(targetPath));
                    Assert.AreNotEqual(firstHash, StudioTestEnv.Sha256File(targetPath), "原子替换已完成应写入完整新内容");
                    CollectionAssert.AreNotEqual(firstBytes, File.ReadAllBytes(targetPath));
                    Assert.IsFalse(gateway.HasUnsavedChanges(firstSaved), "会话内部基线已随完整落盘更新");

                    StudioProjectSessionData reconciled = await gateway.SaveAsync(firstSaved, targetPath, CancellationToken.None);
                    Assert.AreEqual(targetPath, reconciled.NativePath);
                    Assert.IsFalse(gateway.HasUnsavedChanges(reconciled));
                }

                using (var verifier = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    StudioProjectSessionData reopened = verifier.Open(targetPath);
                    ProjectFlow<JObject> reopenedFlow = reopened.Document.Flows[0];
                    ViewportLayoutEntry viewport;
                    Assert.IsTrue(StudioLayoutService.TryGetViewport(reopened.Document, reopenedFlow.Name, out viewport));
                    Assert.AreEqual(33.0, viewport.OffsetX, 1e-9);
                    Assert.AreEqual(-12.0, viewport.OffsetY, 1e-9);
                    Assert.AreEqual(2.0, viewport.Zoom, 1e-9);
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public async Task SaveAsync_Failure_DoesNotCorruptTargetOrSession()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("async-save-fail");
            try
            {
                string targetPath = Path.Combine(workDirectory, "正常.VY");
                string blockedPath = Path.Combine(workDirectory, "被占用.VY");
                Directory.CreateDirectory(blockedPath);

                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    StudioProjectSessionData created = await gateway.CreateNewAsync(CancellationToken.None);
                    StudioProjectSessionData saved = await gateway.SaveAsync(created, targetPath, CancellationToken.None);
                    byte[] targetBytes = File.ReadAllBytes(targetPath);
                    string targetHash = StudioTestEnv.Sha256File(targetPath);
                    int rootsBefore = CountExtractedRoots(workDirectory);

                    ProjectFlow<JObject> flow = saved.Document.Flows[0];
                    StudioLayoutService.SetViewport(saved.Document, flow, 7.0, 8.0, 1.5);
                    Assert.IsTrue(gateway.HasUnsavedChanges(saved));

                    StudioProjectException error = await Assert.ThrowsExceptionAsync<StudioProjectException>(
                        () => gateway.SaveAsync(saved, blockedPath, CancellationToken.None));
                    Assert.IsFalse(string.IsNullOrWhiteSpace(error.ErrorCode));

                    Assert.IsTrue(Directory.Exists(blockedPath), "失败不得破坏目标路径原有目录");
                    Assert.AreEqual(0, GetTempFiles(workDirectory).Length, "失败不得遗留临时文件");
                    Assert.AreEqual(rootsBefore, CountExtractedRoots(workDirectory), "失败不得残留试探解压根");
                    Assert.AreEqual(targetHash, StudioTestEnv.Sha256File(targetPath), "失败保存不得触碰其他既有工程");
                    CollectionAssert.AreEqual(targetBytes, File.ReadAllBytes(targetPath));
                    Assert.IsTrue(gateway.HasUnsavedChanges(saved), "失败后会话仍保持当前且保留未保存改动");
                    Assert.AreEqual("流程1", saved.Document.Flows[0].Name);

                    StudioProjectException wrongExtension = await Assert.ThrowsExceptionAsync<StudioProjectException>(
                        () => gateway.SaveAsync(saved, Path.Combine(workDirectory, "错误扩展.json"), CancellationToken.None));
                    Assert.AreEqual("PROJECT_SAVE_EXTENSION", wrongExtension.ErrorCode);
                    Assert.IsFalse(File.Exists(Path.Combine(workDirectory, "错误扩展.json")));
                    Assert.IsTrue(gateway.HasUnsavedChanges(saved), "被拒绝的保存不得改动内存现场");
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public async Task AsyncGateway_RejectsReadOnlyAndLegacyOverwrite_WithoutTouchingOriginals()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("async-protect");
            try
            {
                string legacyPath = FixtureDocuments.WriteV2File(workDirectory, "旧工程.rvproj.json", FixtureDocuments.BuildGenericV2());
                string protectedLegacyPath = FixtureDocuments.WriteDomainLegacyV2File(workDirectory, "受保护旧工程.rvproj.json");
                byte[] legacyBytes = File.ReadAllBytes(legacyPath);
                byte[] protectedBytes = File.ReadAllBytes(protectedLegacyPath);
                string protectedHash = StudioTestEnv.Sha256File(protectedLegacyPath);
                string newPath = Path.Combine(workDirectory, "不应写入.VY");

                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    StudioProjectSessionData imported = await gateway.ImportLegacyJsonAsync(legacyPath, CancellationToken.None);
                    StudioProjectException wrongTarget = await Assert.ThrowsExceptionAsync<StudioProjectException>(
                        () => gateway.SaveAsync(imported, legacyPath, CancellationToken.None));
                    Assert.AreEqual("PROJECT_SAVE_EXTENSION", wrongTarget.ErrorCode);
                    CollectionAssert.AreEqual(legacyBytes, File.ReadAllBytes(legacyPath));

                    StudioProjectSessionData protectedSession = await gateway.ImportLegacyJsonAsync(protectedLegacyPath, CancellationToken.None);
                    Assert.IsTrue(protectedSession.IsReadOnlyProtected);
                    StudioProjectException blocked = await Assert.ThrowsExceptionAsync<StudioProjectException>(
                        () => gateway.SaveAsync(protectedSession, newPath, CancellationToken.None));
                    Assert.AreEqual(StudioProjectSessionGateway.ReadOnlyProtectedErrorCode, blocked.ErrorCode);
                    Assert.IsFalse(File.Exists(newPath));
                    CollectionAssert.AreEqual(protectedBytes, File.ReadAllBytes(protectedLegacyPath));
                    Assert.AreEqual(protectedHash, StudioTestEnv.Sha256File(protectedLegacyPath));
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public async Task AsyncGateway_Failures_KeepActiveSessionIntact_AndReportExplicitErrors()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("async-failures");
            try
            {
                string vyPath = FixtureDocuments.CreateCleanVyFile(workDirectory, "有效.VY", "定位流程");
                string brokenPath = Path.Combine(workDirectory, "损坏.rvproj.json");
                File.WriteAllText(brokenPath, "{ not valid json", new UTF8Encoding(false));
                string missingPath = Path.Combine(workDirectory, "不存在.VY");
                string wrongPath = Path.Combine(workDirectory, "错误扩展.txt");
                File.WriteAllText(wrongPath, "text", new UTF8Encoding(false));

                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    StudioProjectSessionData active = await gateway.OpenAsync(vyPath, CancellationToken.None);
                    Assert.IsFalse(gateway.HasUnsavedChanges(active));

                    StudioProjectException missing = await Assert.ThrowsExceptionAsync<StudioProjectException>(
                        () => gateway.OpenAsync(missingPath, CancellationToken.None));
                    StringAssert.StartsWith(missing.ErrorCode, "PROJECT_");

                    StudioProjectException wrongOpen = await Assert.ThrowsExceptionAsync<StudioProjectException>(
                        () => gateway.OpenAsync(wrongPath, CancellationToken.None));
                    Assert.AreEqual("PROJECT_FORMAT_UNSUPPORTED", wrongOpen.ErrorCode);

                    StudioProjectException broken = await Assert.ThrowsExceptionAsync<StudioProjectException>(
                        () => gateway.ImportLegacyJsonAsync(brokenPath, CancellationToken.None));
                    Assert.IsFalse(string.IsNullOrWhiteSpace(broken.ErrorCode));

                    StudioProjectException wrongImport = await Assert.ThrowsExceptionAsync<StudioProjectException>(
                        () => gateway.ImportLegacyJsonAsync(vyPath, CancellationToken.None));
                    Assert.AreEqual("PROJECT_FORMAT_UNSUPPORTED", wrongImport.ErrorCode);

                    Assert.IsFalse(gateway.HasUnsavedChanges(active), "失败的异步打开/导入不得驱逐当前会话");
                    ProjectFlow<JObject> flow = active.Document.Flows[0];
                    StudioLayoutService.SetViewport(active.Document, flow, 2.0, 3.0, 1.2);
                    Assert.IsTrue(gateway.HasUnsavedChanges(active));
                    Assert.AreEqual("定位流程", flow.Name);
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public async Task Gateway_SerializesSyncAndAsyncOpen_AndConcurrentOpenAsync()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("async-serial");
            try
            {
                string vyA = FixtureDocuments.CreateCleanVyFile(workDirectory, "并发A.VY", "流程A");
                string vyB = FixtureDocuments.CreateCleanVyFile(workDirectory, "并发B.VY", "流程B");

                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    // OpenAsync 同步阶段即取得门锁；紧随其后的同步 Open 必须等待其完成后才执行。
                    Task<StudioProjectSessionData> asyncA = gateway.OpenAsync(vyA, CancellationToken.None);
                    StudioProjectSessionData syncB = gateway.Open(vyB);
                    StudioProjectSessionData resultA = await asyncA;

                    Assert.AreEqual("流程B", syncB.Document.Flows[0].Name);
                    Assert.AreEqual("流程A", resultA.Document.Flows[0].Name);
                    Assert.IsFalse(gateway.HasUnsavedChanges(syncB), "同步打开应在异步打开完成后串行生效为当前会话");
                    StudioProjectException staleA = Assert.ThrowsException<StudioProjectException>(() => gateway.HasUnsavedChanges(resultA));
                    Assert.AreEqual("PROJECT_SESSION_STALE", staleA.ErrorCode);
                }

                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    Task<StudioProjectSessionData> t1 = gateway.OpenAsync(vyA, CancellationToken.None);
                    Task<StudioProjectSessionData> t2 = gateway.OpenAsync(vyB, CancellationToken.None);
                    StudioProjectSessionData[] results = await Task.WhenAll(t1, t2);

                    int currentCount = 0;
                    foreach (StudioProjectSessionData item in results)
                    {
                        try
                        {
                            gateway.HasUnsavedChanges(item);
                            currentCount++;
                        }
                        catch (StudioProjectException ex)
                        {
                            Assert.AreEqual("PROJECT_SESSION_STALE", ex.ErrorCode);
                        }
                    }

                    Assert.AreEqual(1, currentCount, "并发打开必须串行且仅最后一个会话为当前会话");
                    CollectionAssert.AreEquivalent(
                        new[] { "流程A", "流程B" },
                        results.Select(item => item.Document.Flows[0].Name).ToArray());
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public async Task Gateway_AfterDispose_AsyncCallsFailExplicitly_AndDisposeIsIdempotent()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("async-disposed");
            try
            {
                var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory));
                StudioProjectSessionData created = await gateway.CreateNewAsync(CancellationToken.None);
                gateway.Dispose();

                await Assert.ThrowsExceptionAsync<ObjectDisposedException>(() => gateway.CreateNewAsync(CancellationToken.None));
                await Assert.ThrowsExceptionAsync<ObjectDisposedException>(() => gateway.OpenAsync(Path.Combine(workDirectory, "a.VY"), CancellationToken.None));
                await Assert.ThrowsExceptionAsync<ObjectDisposedException>(() => gateway.ImportLegacyJsonAsync(Path.Combine(workDirectory, "a.rvproj.json"), CancellationToken.None));
                await Assert.ThrowsExceptionAsync<ObjectDisposedException>(() => gateway.SaveAsync(created, Path.Combine(workDirectory, "a.VY"), CancellationToken.None));
                gateway.Dispose();
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        private static string VyWorkRoot(string workDirectory)
        {
            return Path.Combine(workDirectory, "vy-work");
        }

        private static int CountExtractedRoots(string workDirectory)
        {
            string root = VyWorkRoot(workDirectory);
            if (!Directory.Exists(root))
            {
                return 0;
            }

            return Directory.GetDirectories(root, "vy-*").Length;
        }

        private static string[] GetTempFiles(string directory)
        {
            if (!Directory.Exists(directory))
            {
                return new string[0];
            }

            return Directory.GetFiles(directory, "*.tmp-*");
        }

        /// <summary>测试用工程包扩展：在打开校验或保存收集资源的关键节点触发回调（用于确定性触发取消）。</summary>
        private sealed class ScriptedPackageExtension : IProjectPackageExtension
        {
            public string ExtensionId => "test.scripted-extension";

            public Action OnValidate { get; set; }

            public Action OnCollect { get; set; }

            public void ValidateDocument<TStation>(ProjectDocument<TStation> document)
            {
                Action callback = OnValidate;
                if (callback != null)
                {
                    callback();
                }
            }

            public void CollectResources<TStation>(ProjectDocument<TStation> document, ProjectPackageResourceCollector collector)
            {
                Action callback = OnCollect;
                if (callback != null)
                {
                    callback();
                }
            }
        }
    }
}
