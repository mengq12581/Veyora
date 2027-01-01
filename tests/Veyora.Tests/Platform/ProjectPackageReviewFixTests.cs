using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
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
    /// 工程包初审整改回归：另存 .VY 后会话资源根必须转为会话自持的独立解包根（删除源副本后不关会话
    /// 仍可保存并使用资源），失败时原件与会话不变且不遗留暂存资源根；同时验证默认临时根位置与清理异常诊断。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class ProjectPackageReviewFixTests
    {
        private static VyPackageOptions NewOptions(string workDirectory)
        {
            return new VyPackageOptions { WorkRootDirectory = Path.Combine(workDirectory, "vy-work") };
        }

        private static bool SamePath(string left, string right)
        {
            return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsUnder(string root, string path)
        {
            string prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        private static int CountDirectories(string path)
        {
            return string.IsNullOrWhiteSpace(path) || !Directory.Exists(path) ? 0 : Directory.GetDirectories(path).Length;
        }

        private static string CreateLegacyProject(string workDirectory, out string sourceDir)
        {
            sourceDir = Path.Combine(workDirectory, "旧工程 源目录 中文");
            Directory.CreateDirectory(Path.Combine(sourceDir, "models"));
            Directory.CreateDirectory(Path.Combine(sourceDir, "calibrations"));
            File.WriteAllBytes(Path.Combine(sourceDir, "models", "模板.shm"), PackageTestKit.Bytes("model-bytes"));
            File.WriteAllBytes(Path.Combine(sourceDir, "calibrations", "九点.json"), PackageTestKit.Bytes("{\"points\":[]}"));
            ProjectDocument<JObject> document = PackageFlowFixtures.BuildGenericV3Document(
                "images/x.png", new[] { "models/模板.shm" }, "calibrations/九点.json");
            string jsonPath = Path.Combine(sourceDir, "legacy.rvproj.json");
            ProjectJson.WriteFile(jsonPath, document);
            return jsonPath;
        }

        [TestMethod]
        public void SaveAsVy_FromLegacyJson_RerootsSessionToOwnedRoot_AfterSourceDeleted_SaveAndResourcesSucceed()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-fix-reroot-legacy");
            try
            {
                VyPackageOptions options = NewOptions(workDirectory);
                string sourceDir;
                string jsonPath = CreateLegacyProject(workDirectory, out sourceDir);
                byte[] originalJsonBytes = File.ReadAllBytes(jsonPath);
                string packagePath = Path.Combine(workDirectory, "交付 目录", "旧转新.VY");

                using (var session = new ProjectSession<JObject>(options))
                {
                    OperationResult opened = session.Open(jsonPath);
                    Assert.IsTrue(opened.IsSuccess, opened.ErrorCode + " " + opened.Message);
                    Assert.IsFalse(session.OwnsResourceRoot);
                    Assert.IsTrue(SamePath(sourceDir, session.ResourceRoot), "打开旧 .rvproj.json 时资源根仍为其所在目录");
                    ProjectDocument<JObject> document = session.Document;

                    OperationResult saved = session.SaveAs(packagePath);
                    Assert.IsTrue(saved.IsSuccess, saved.ErrorCode + " " + saved.Message);
                    Assert.IsTrue(SamePath(packagePath, session.FilePath));
                    Assert.IsFalse(session.HasUnsavedChanges);
                    Assert.IsFalse(session.RequiresSaveAs);
                    CollectionAssert.AreEqual(originalJsonBytes, File.ReadAllBytes(jsonPath), "另存不得改动旧工程原件");

                    string rerooted = session.ResourceRoot;
                    Assert.IsTrue(session.OwnsResourceRoot, "另存 .VY 后会话资源根必须转为会话自持的独立解包根");
                    Assert.IsFalse(SamePath(sourceDir, rerooted), "另存后资源根不得再依赖旧工程目录");
                    Assert.IsTrue(IsUnder(options.WorkRootDirectory, rerooted), "独立资源根必须位于会话工作根下：" + rerooted);
                    Assert.IsTrue(Directory.Exists(rerooted));
                    CollectionAssert.AreEqual(PackageTestKit.Bytes("model-bytes"), File.ReadAllBytes(Path.Combine(rerooted, "models", "模板.shm")));
                    CollectionAssert.AreEqual(PackageTestKit.Bytes("{\"points\":[]}"), File.ReadAllBytes(Path.Combine(rerooted, "calibrations", "九点.json")));

                    // 另存成功后彻底移除源副本与旧工程目录，不关闭会话。
                    Directory.Delete(sourceDir, true);
                    Assert.IsFalse(Directory.Exists(sourceDir));
                    Assert.IsTrue(Directory.Exists(rerooted), "删除源目录不得影响会话自持资源根");

                    // 不关会话继续保存：必须从会话自持资源根重新收集资源并成功落盘。
                    byte[] packageBefore = File.ReadAllBytes(packagePath);
                    ProjectNode matching = PlatformTestKit.Walk(document.Flows.Single().Nodes)
                        .Single(node => node.ToolTypeId == ToolTypeIds.Matching);
                    matching.Name = "模板匹配改名后";
                    Assert.IsTrue(session.HasUnsavedChanges);
                    OperationResult resaved = session.Save();
                    Assert.IsTrue(resaved.IsSuccess, "删除源目录后同一会话再次保存必须成功：" + resaved.ErrorCode + " " + resaved.Message);
                    Assert.IsFalse(session.HasUnsavedChanges);
                    CollectionAssert.AreNotEqual(packageBefore, File.ReadAllBytes(packagePath));
                    Assert.IsTrue(SamePath(rerooted, session.ResourceRoot), "再次保存复用会话自持资源根，不应更换目录");

                    // 不关会话继续使用资源：资源文件仍可从 ResourceRoot 读取，且内容与包内一致。
                    CollectionAssert.AreEqual(PackageTestKit.Bytes("model-bytes"), File.ReadAllBytes(Path.Combine(session.ResourceRoot, "models", "模板.shm")));
                    CollectionAssert.AreEqual(PackageTestKit.Bytes("{\"points\":[]}"), File.ReadAllBytes(Path.Combine(session.ResourceRoot, "calibrations", "九点.json")));

                    session.Close();
                    Assert.IsFalse(Directory.Exists(rerooted), "关闭会话必须释放自持资源根");
                    Assert.AreEqual(0, CountDirectories(options.WorkRootDirectory), "会话关闭后工作根下不得遗留解包目录");
                }

                using (var verify = new ProjectSession<JObject>(options))
                {
                    Assert.IsTrue(verify.Open(packagePath).IsSuccess);
                    ProjectNode matching = PlatformTestKit.Walk(verify.Document.Flows.Single().Nodes)
                        .Single(node => node.ToolTypeId == ToolTypeIds.Matching);
                    Assert.AreEqual("模板匹配改名后", matching.Name, "源目录删除后的再次保存必须写入新文档内容");
                }
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void SaveAsVy_FromNewProjectWithSourceBase_RerootsToOwnedRoot_IndependentOfSourceBase()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-fix-reroot-new");
            try
            {
                VyPackageOptions options = NewOptions(workDirectory);
                string baseDir = Path.Combine(workDirectory, "资源源目录");
                Directory.CreateDirectory(Path.Combine(baseDir, "models"));
                byte[] model = PackageTestKit.Bytes("new-model-bytes");
                File.WriteAllBytes(Path.Combine(baseDir, "models", "m.shm"), model);
                string packagePath = Path.Combine(workDirectory, "新建方案.vy");

                using (var session = new ProjectSession<JObject>(options))
                {
                    Assert.IsTrue(session.New("主流程").IsSuccess);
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

                    OperationResult saved = session.SaveAs(packagePath, baseDir);
                    Assert.IsTrue(saved.IsSuccess, saved.ErrorCode + " " + saved.Message);
                    Assert.IsTrue(session.OwnsResourceRoot, "另存 .VY 后资源根必须转为会话自持");
                    Assert.IsFalse(SamePath(baseDir, session.ResourceRoot), "另存后资源根不得继续指向显式源资源目录");
                    Assert.IsTrue(IsUnder(options.WorkRootDirectory, session.ResourceRoot));
                    string rerooted = session.ResourceRoot;
                    CollectionAssert.AreEqual(model, File.ReadAllBytes(Path.Combine(rerooted, "models", "m.shm")));

                    Directory.Delete(baseDir, true);
                    Assert.IsFalse(Directory.Exists(baseDir));
                    node.Name = "改名后";
                    Assert.IsTrue(session.HasUnsavedChanges);
                    OperationResult resaved = session.Save();
                    Assert.IsTrue(resaved.IsSuccess, "删除源资源目录后同一会话再保存必须成功：" + resaved.ErrorCode + " " + resaved.Message);
                    Assert.IsFalse(session.HasUnsavedChanges);
                    CollectionAssert.AreEqual(model, File.ReadAllBytes(Path.Combine(session.ResourceRoot, "models", "m.shm")));

                    session.Close();
                    Assert.IsFalse(Directory.Exists(rerooted));
                    Assert.AreEqual(0, CountDirectories(options.WorkRootDirectory));
                }
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void SaveAsVy_Failures_LeaveOriginalFilesAndSessionUnchanged_AndDoNotLeakStagedRoot()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-fix-saveas-fail");
            try
            {
                VyPackageOptions options = NewOptions(workDirectory);
                string sourceDir;
                string jsonPath = CreateLegacyProject(workDirectory, out sourceDir);

                // 1) 旧工程会话另存失败（缺资源）：不生成目标、不改动会话与资源根、不遗留暂存资源根。
                using (var session = new ProjectSession<JObject>(options))
                {
                    Assert.IsTrue(session.Open(jsonPath).IsSuccess);
                    ProjectDocument<JObject> document = session.Document;
                    ProjectNode matching = PlatformTestKit.Walk(document.Flows.Single().Nodes)
                        .Single(node => node.ToolTypeId == ToolTypeIds.Matching);
                    string originalModelPath = matching.ModelPath;
                    matching.ModelPath = "models/缺失.shm";
                    Assert.IsTrue(session.HasUnsavedChanges);
                    string target = Path.Combine(workDirectory, "缺资源.vy");

                    OperationResult failed = session.SaveAs(target);
                    Assert.IsFalse(failed.IsSuccess);
                    Assert.AreEqual(ProjectPackageErrorCodes.MissingResource, failed.ErrorCode, failed.Message);
                    Assert.IsFalse(File.Exists(target));
                    Assert.AreSame(document, session.Document);
                    Assert.IsTrue(SamePath(jsonPath, session.FilePath));
                    Assert.IsTrue(SamePath(sourceDir, session.ResourceRoot));
                    Assert.IsFalse(session.OwnsResourceRoot);
                    Assert.IsTrue(session.HasUnsavedChanges);
                    Assert.AreEqual(0, CountDirectories(options.WorkRootDirectory), "保存失败不得遗留暂存解包资源根");
                    Assert.AreEqual(0, Directory.GetFiles(workDirectory, "*.tmp-*", SearchOption.AllDirectories).Length, "保存失败不得遗留临时文件");

                    // 2) 旧工程会话另存到被独占锁定的目标：同样零改动、零残留。
                    matching.ModelPath = originalModelPath;
                    string lockedTarget = Path.Combine(workDirectory, "锁定目标.vy");
                    byte[] lockedOriginal = PackageTestKit.Bytes("original-locked-package");
                    File.WriteAllBytes(lockedTarget, lockedOriginal);
                    using (var lockStream = new FileStream(lockedTarget, FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        OperationResult locked = session.SaveAs(lockedTarget);
                        Assert.IsFalse(locked.IsSuccess);
                        Assert.AreEqual(ProjectSessionErrorCodes.FileLocked, locked.ErrorCode, locked.Message);
                        Assert.AreSame(document, session.Document);
                        Assert.IsTrue(SamePath(jsonPath, session.FilePath));
                        Assert.IsTrue(SamePath(sourceDir, session.ResourceRoot));
                        Assert.IsFalse(session.OwnsResourceRoot);
                    }

                    CollectionAssert.AreEqual(lockedOriginal, File.ReadAllBytes(lockedTarget), "锁定目标失败不得改动原目标字节");
                    Assert.AreEqual(0, CountDirectories(options.WorkRootDirectory), "锁定失败不得遗留暂存解包资源根");
                    Assert.AreEqual(0, Directory.GetFiles(workDirectory, "*.tmp-*", SearchOption.AllDirectories).Length);
                }

                // 3) 已打开 .VY（会话自持资源根 R1）再另存失败：R1 必须原样保留，暂存新根被清理。
                string goodSourceDir;
                string goodJson = CreateLegacyProject(Path.Combine(workDirectory, "第二阶段"), out goodSourceDir);
                string goodPackage = Path.Combine(workDirectory, "第二阶段", "已有包.VY");
                Directory.CreateDirectory(Path.GetDirectoryName(goodPackage));
                using (var setup = new ProjectSession<JObject>(options))
                {
                    Assert.IsTrue(setup.Open(goodJson).IsSuccess);
                    Assert.IsTrue(setup.SaveAs(goodPackage).IsSuccess);
                }

                using (var session = new ProjectSession<JObject>(options))
                {
                    Assert.IsTrue(session.Open(goodPackage).IsSuccess);
                    string currentRoot = session.ResourceRoot;
                    Assert.IsTrue(session.OwnsResourceRoot);
                    int rootsBefore = CountDirectories(options.WorkRootDirectory);
                    Assert.AreEqual(1, rootsBefore);
                    ProjectNode matching = PlatformTestKit.Walk(session.Document.Flows.Single().Nodes)
                        .Single(node => node.ToolTypeId == ToolTypeIds.Matching);
                    matching.Name = "待保存改名";
                    string lockedNewTarget = Path.Combine(workDirectory, "第二阶段", "锁定新目标.VY");
                    byte[] lockedNewBytes = PackageTestKit.Bytes("locked-new-target-bytes");
                    File.WriteAllBytes(lockedNewTarget, lockedNewBytes);
                    byte[] packageBefore = File.ReadAllBytes(goodPackage);
                    using (var lockStream = new FileStream(lockedNewTarget, FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        OperationResult failed = session.SaveAs(lockedNewTarget);
                        Assert.IsFalse(failed.IsSuccess);
                        Assert.IsTrue(SamePath(currentRoot, session.ResourceRoot), "另存失败必须保留原会话资源根");
                        Assert.IsTrue(session.OwnsResourceRoot);
                        Assert.IsTrue(Directory.Exists(currentRoot), "另存失败不得提前释放原会话资源根");
                        Assert.IsTrue(SamePath(goodPackage, session.FilePath));
                        Assert.IsTrue(session.HasUnsavedChanges);
                    }

                    Assert.AreEqual(rootsBefore, CountDirectories(options.WorkRootDirectory), "另存失败不得遗留新增暂存资源根");
                    CollectionAssert.AreEqual(packageBefore, File.ReadAllBytes(goodPackage));
                    CollectionAssert.AreEqual(lockedNewBytes, File.ReadAllBytes(lockedNewTarget));
                    CollectionAssert.AreEqual(PackageTestKit.Bytes("model-bytes"), File.ReadAllBytes(Path.Combine(currentRoot, "models", "模板.shm")));
                }
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void DefaultOptions_WorkRootFollowsSystemTemp_AndSessionOwnsExtractedRoot()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-fix-default-temp");
            try
            {
                string sourceDir;
                string jsonPath = CreateLegacyProject(workDirectory, out sourceDir);
                string packagePath = Path.Combine(workDirectory, "default-temp.vy");
                VyPackageOptions explicitOptions = NewOptions(workDirectory);
                using (var builder = new ProjectSession<JObject>(explicitOptions))
                {
                    Assert.IsTrue(builder.Open(jsonPath).IsSuccess);
                    OperationResult saved = builder.SaveAs(packagePath);
                    Assert.IsTrue(saved.IsSuccess, saved.ErrorCode + " " + saved.Message);
                }

                string expectedWorkRoot = Path.Combine(Path.GetTempPath(), "Veyora", "packages");
                using (var session = new ProjectSession<JObject>())
                {
                    OperationResult opened = session.Open(packagePath);
                    Assert.IsTrue(opened.IsSuccess, opened.ErrorCode + " " + opened.Message);
                    Assert.IsTrue(session.OwnsResourceRoot);
                    string root = session.ResourceRoot;
                    Assert.IsTrue(IsUnder(expectedWorkRoot, root),
                        "默认选项解包资源根必须位于系统临时目录的 Veyora/packages 下；实际=" + root + "；期望根=" + expectedWorkRoot);
                    Assert.IsFalse(IsUnder(workDirectory, root), "默认资源根不得落在包所在目录");
                    session.Close();
                    Assert.IsFalse(Directory.Exists(root), "关闭会话必须释放默认临时根下的解包目录");
                }
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void ResourceRootCleanupFailure_IsDiagnosedWithoutThrowing_AndNormalCloseStillCleans()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-fix-cleanup-diag");
            try
            {
                VyPackageOptions options = NewOptions(workDirectory);
                string sourceDir;
                string jsonPath = CreateLegacyProject(workDirectory, out sourceDir);
                string packagePath = Path.Combine(workDirectory, "cleanup.vy");
                using (var builder = new ProjectSession<JObject>(options))
                {
                    Assert.IsTrue(builder.Open(jsonPath).IsSuccess);
                    Assert.IsTrue(builder.SaveAs(packagePath).IsSuccess);
                }

                var listener = new CollectingTraceListener();
                Trace.Listeners.Add(listener);
                string lockedRoot = null;
                FileStream hold = null;
                try
                {
                    var session = new ProjectSession<JObject>(options);
                    Assert.IsTrue(session.Open(packagePath).IsSuccess);
                    lockedRoot = session.ResourceRoot;
                    string lockedFile = Path.Combine(lockedRoot, "models", "模板.shm");
                    Assert.IsTrue(File.Exists(lockedFile));
                    hold = new FileStream(lockedFile, FileMode.Open, FileAccess.Read, FileShare.None);

                    // 资源根被占用时关闭会话：清理失败只能记录诊断，不得抛出异常打断关闭流程。
                    session.Close();
                    Assert.IsNull(session.ResourceRoot);
                    Assert.IsFalse(session.OwnsResourceRoot);
                    Assert.IsTrue(Directory.Exists(lockedRoot), "清理失败时目录仍存在，需可观察诊断");
                    StringAssert.Contains(listener.Text, "资源根清理失败", "资源根清理失败必须留下诊断，不得静默吞掉");
                    StringAssert.Contains(listener.Text, lockedRoot);
                }
                finally
                {
                    if (hold != null)
                    {
                        hold.Dispose();
                    }

                    Trace.Listeners.Remove(listener);
                    if (lockedRoot != null && Directory.Exists(lockedRoot))
                    {
                        Directory.Delete(lockedRoot, true);
                    }
                }

                // 正常关闭（无占用）必须真正删除资源根且不产生清理告警。
                var cleanListener = new CollectingTraceListener();
                Trace.Listeners.Add(cleanListener);
                try
                {
                    using (var session = new ProjectSession<JObject>(options))
                    {
                        Assert.IsTrue(session.Open(packagePath).IsSuccess);
                        string root = session.ResourceRoot;
                        session.Close();
                        Assert.IsFalse(Directory.Exists(root), "无占用时关闭会话必须删除资源根");
                    }

                    Assert.IsFalse(cleanListener.Text.Contains("资源根清理失败"), "正常清理不应产生告警：" + cleanListener.Text);
                }
                finally
                {
                    Trace.Listeners.Remove(cleanListener);
                }
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void PackageWrite_CleanupFailure_KeepsPrimaryExceptionAndDiagnostics()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-fix-write-cleanup");
            try
            {
                string sourceDir = Path.Combine(workDirectory, "src");
                Directory.CreateDirectory(Path.Combine(sourceDir, "models"));
                File.WriteAllBytes(Path.Combine(sourceDir, "models", "a.shm"), PackageTestKit.Bytes("A"));
                ProjectDocument<JObject> document = PackageFlowFixtures.BuildGenericV3Document("images/x.png", new[] { "models/a.shm" }, null);
                byte[] packageBytes = VyPackageWriter.Build(document, sourceDir, NewOptions(workDirectory));
                string target = Path.Combine(workDirectory, "existing.vy");
                File.WriteAllBytes(target, PackageTestKit.Bytes("original-target-bytes"));
                byte[] before = File.ReadAllBytes(target);

                var listener = new CollectingTraceListener();
                Trace.Listeners.Add(listener);
                try
                {
                    var operations = new ReplaceAndCleanupFailureOperations();
                    IOException error = Assert.ThrowsException<IOException>(
                        () => VyPackageWriter.WriteBytes(target, packageBytes, operations));
                    Assert.AreEqual("原始替换失败", error.Message, "清理异常不得遮蔽原始替换失败");
                    Assert.AreEqual(1, operations.DeleteAttempts);
                    Assert.IsInstanceOfType(error.Data["TempFileCleanupException"], typeof(IOException));
                    Assert.AreEqual("模拟清理失败", ((IOException)error.Data["TempFileCleanupException"]).Message);
                    CollectionAssert.AreEqual(before, File.ReadAllBytes(target), "替换与清理失败时原目标字节必须保持不变");
                    Assert.AreEqual(1, Directory.GetFiles(workDirectory, "*.tmp-*").Length, "清理失败时临时文件残留应可观察");
                    StringAssert.Contains(listener.Text, "工程包临时文件清理失败", "清理异常必须保留可观察诊断");
                }
                finally
                {
                    Trace.Listeners.Remove(listener);
                    foreach (string temp in Directory.GetFiles(workDirectory, "*.tmp-*"))
                    {
                        File.Delete(temp);
                    }
                }
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        private sealed class CollectingTraceListener : TraceListener
        {
            private readonly StringBuilder _builder = new StringBuilder();

            public string Text
            {
                get { return _builder.ToString(); }
            }

            public override void Write(string message)
            {
                _builder.Append(message);
            }

            public override void WriteLine(string message)
            {
                _builder.AppendLine(message);
            }
        }

        private sealed class ReplaceAndCleanupFailureOperations : IPackageFileOperations
        {
            public int DeleteAttempts { get; private set; }

            public bool FileExists(string path)
            {
                return File.Exists(path);
            }

            public void WriteAllBytes(string path, byte[] content)
            {
                File.WriteAllBytes(path, content);
            }

            public void Replace(string sourcePath, string destinationPath)
            {
                throw new IOException("原始替换失败");
            }

            public void Move(string sourcePath, string destinationPath)
            {
                File.Move(sourcePath, destinationPath);
            }

            public void Delete(string path)
            {
                DeleteAttempts++;
                throw new IOException("模拟清理失败");
            }
        }
    }
}
