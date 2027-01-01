using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Platform.Projects;

namespace Veyora.Tests.Platform
{
    /// <summary>
    /// 单文件工程包边界与安全回归：损坏/缺件/不支持版本、路径越界、重名、包大小与解压量限制、
    /// 写入原子性与锁定目标保护。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class ProjectPackageSecurityTests
    {
        private static VyPackageOptions NewOptions(string workDirectory)
        {
            return new VyPackageOptions { WorkRootDirectory = Path.Combine(workDirectory, "vy-work") };
        }

        private static byte[] BuildProjectJson(int schemaVersion, string modelPath, params string[] calibrationResources)
        {
            var flow = new ProjectFlow<JObject> { Name = "流程" };
            var node = new ProjectNode
            {
                ToolTypeId = ToolTypeIds.Matching,
                Name = "匹配0",
                ModelPath = modelPath,
                Parameters = new JObject { ["mModelType"] = "形状模板" }
            };
            if (schemaVersion == 3)
            {
                node.Id = "n_0001";
            }

            flow.Nodes.Add(node);
            var document = new ProjectDocument<JObject>();
            document.SchemaVersion = schemaVersion;
            document.Flows.Add(flow);
            if (calibrationResources != null && calibrationResources.Length > 0)
            {
                document.Calibrations = calibrationResources
                    .Select((resource, index) => new ProjectCalibrationConfig
                    {
                        Id = "calib" + index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        Kind = "NinePoint",
                        Data = new JObject { ["resource"] = resource }
                    })
                    .ToList();
            }

            return PackageTestKit.Bytes(ProjectJson.Write(document));
        }

        private static string Manifest(int formatVersion, string kind, int schemaVersion, byte[] projectBytes, IEnumerable<TestManifestResource> resources, string projectShaOverride = null, long? projectSizeOverride = null)
        {
            return PackageTestKit.BuildManifestJson(formatVersion, kind, "project.rvproj.json", schemaVersion,
                projectShaOverride ?? PackageTestKit.Sha256Hex(projectBytes),
                projectSizeOverride ?? projectBytes.Length, resources);
        }

        private static void AssertOpenRejected(string packagePath, VyPackageOptions options, string expectedCode)
        {
            using (var session = new ProjectSession<JObject>(options))
            {
                OperationResult result = session.Open(packagePath);
                Assert.IsFalse(result.IsSuccess, "应拒绝并返回 " + expectedCode);
                Assert.AreEqual(expectedCode, result.ErrorCode, result.Message);
                Assert.IsFalse(session.IsOpen);
                Assert.IsNull(session.Document);
            }

            if (!string.IsNullOrWhiteSpace(options.WorkRootDirectory) && Directory.Exists(options.WorkRootDirectory))
            {
                Assert.AreEqual(0, Directory.GetDirectories(options.WorkRootDirectory).Length, "被拒绝的包不得遗留解压资源根");
            }
        }

        [TestMethod]
        public void Open_RejectsMissingCorruptInvalidManifestAndUnsupportedVersions()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-open-invalid");
            try
            {
                VyPackageOptions options = NewOptions(workDirectory);
                byte[] projectBytes = BuildProjectJson(3, "models/a.shm");
                var resource = new TestManifestResource("models/a.shm", "model", PackageTestKit.Bytes("A"));
                string validPath = Path.Combine(workDirectory, "valid.vy");
                PackageTestKit.WriteConformingPackage(validPath, projectBytes, 3, new[] { resource });

                AssertOpenRejected(Path.Combine(workDirectory, "missing.vy"), options, ProjectPackageErrorCodes.NotFound);

                string corruptPath = Path.Combine(workDirectory, "corrupt.vy");
                File.WriteAllBytes(corruptPath, new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x01, 0x02, 0x03 });
                AssertOpenRejected(corruptPath, options, ProjectPackageErrorCodes.Corrupt);

                string noManifestPath = Path.Combine(workDirectory, "no-manifest.vy");
                PackageTestKit.WriteZip(noManifestPath, new[]
                {
                    new TestZipItem(ProjectPackageFormat.ProjectEntryName, projectBytes),
                    new TestZipItem("models/a.shm", resource.Content)
                });
                AssertOpenRejected(noManifestPath, options, ProjectPackageErrorCodes.Corrupt);

                string badManifestJsonPath = Path.Combine(workDirectory, "bad-manifest-json.vy");
                PackageTestKit.WriteZip(badManifestJsonPath, new[]
                {
                    new TestZipItem(ProjectPackageFormat.ManifestEntryName, PackageTestKit.Bytes("{ not json")),
                    new TestZipItem(ProjectPackageFormat.ProjectEntryName, projectBytes),
                    new TestZipItem("models/a.shm", resource.Content)
                });
                AssertOpenRejected(badManifestJsonPath, options, ProjectPackageErrorCodes.InvalidManifest);

                string missingFieldPath = Path.Combine(workDirectory, "missing-field.vy");
                PackageTestKit.WriteZip(missingFieldPath, new[]
                {
                    new TestZipItem(ProjectPackageFormat.ManifestEntryName, PackageTestKit.Bytes("{\"formatVersion\":1,\"kind\":\"veyora-vy\"}")),
                    new TestZipItem(ProjectPackageFormat.ProjectEntryName, projectBytes),
                    new TestZipItem("models/a.shm", resource.Content)
                });
                AssertOpenRejected(missingFieldPath, options, ProjectPackageErrorCodes.InvalidManifest);

                string unknownFieldPath = Path.Combine(workDirectory, "unknown-field.vy");
                string unknownFieldManifest = Manifest(1, "veyora-vy", 3, projectBytes, new[] { resource });
                JObject mutated = JObject.Parse(unknownFieldManifest);
                mutated["unexpected"] = true;
                PackageTestKit.WriteConformingPackage(unknownFieldPath, projectBytes, 3, new[] { resource }, null, mutated.ToString());
                AssertOpenRejected(unknownFieldPath, options, ProjectPackageErrorCodes.InvalidManifest);

                string wrongKindPath = Path.Combine(workDirectory, "wrong-kind.vy");
                PackageTestKit.WriteConformingPackage(wrongKindPath, projectBytes, 3, new[] { resource }, null,
                    Manifest(1, "other-kind", 3, projectBytes, new[] { resource }));
                AssertOpenRejected(wrongKindPath, options, ProjectPackageErrorCodes.InvalidManifest);

                string newFormatPath = Path.Combine(workDirectory, "format-v2.vy");
                PackageTestKit.WriteConformingPackage(newFormatPath, projectBytes, 3, new[] { resource }, null,
                    Manifest(2, "veyora-vy", 3, projectBytes, new[] { resource }));
                AssertOpenRejected(newFormatPath, options, ProjectPackageErrorCodes.UnsupportedVersion);

                string unsupportedProjectJson = "{\"schemaVersion\":4,\"Flows\":[{\"Name\":\"f\",\"Variables\":{\"Numbers\":{},\"Integers\":{},\"Flags\":{},\"Text\":{}},\"Nodes\":[]}]}";
                byte[] unsupportedProjectBytes = PackageTestKit.Bytes(unsupportedProjectJson);
                string unsupportedProjectPath = Path.Combine(workDirectory, "project-v4.vy");
                PackageTestKit.WriteConformingPackage(unsupportedProjectPath, unsupportedProjectBytes, 4, new TestManifestResource[0]);
                AssertOpenRejected(unsupportedProjectPath, options, ProjectPackageErrorCodes.UnsupportedProject);

                string mismatchedVersionPath = Path.Combine(workDirectory, "project-mismatch.vy");
                PackageTestKit.WriteConformingPackage(mismatchedVersionPath, projectBytes, 3, new[] { resource }, null,
                    Manifest(1, "veyora-vy", 2, projectBytes, new[] { resource }));
                AssertOpenRejected(mismatchedVersionPath, options, ProjectPackageErrorCodes.InvalidManifest);
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void Open_RejectsPathTraversalDuplicateNamesUnexpectedEntriesAndMissingOrTamperedResources()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-security");
            try
            {
                VyPackageOptions options = NewOptions(workDirectory);
                byte[] projectBytes = BuildProjectJson(3, "models/a.shm");
                var goodResource = new TestManifestResource("models/a.shm", "model", PackageTestKit.Bytes("A"));
                string projectManifest = Manifest(1, "veyora-vy", 3, projectBytes, new[] { goodResource });
                byte[] manifestBytes = PackageTestKit.Bytes(projectManifest);

                // 1) 清单资源路径越界。
                string traversalManifestPath = Path.Combine(workDirectory, "traversal-manifest.vy");
                var traversalResource = new TestManifestResource("../evil.shm", "model", PackageTestKit.Bytes("X"));
                PackageTestKit.WriteZip(traversalManifestPath, new[]
                {
                    new TestZipItem(ProjectPackageFormat.ManifestEntryName, PackageTestKit.Bytes(Manifest(1, "veyora-vy", 3, projectBytes, new[] { traversalResource }))),
                    new TestZipItem(ProjectPackageFormat.ProjectEntryName, projectBytes),
                    new TestZipItem("../evil.shm", traversalResource.Content)
                });
                AssertOpenRejected(traversalManifestPath, options, ProjectPackageErrorCodes.PathInvalid);

                // 2) ZIP 条目路径越界/反斜杠/盘符。
                foreach (string badName in new[] { "../evil.txt", "models/../../evil.txt", "models\\evil.shm", "C:/evil.shm", "/abs/evil.shm", "models/a.shm:ads" })
                {
                    string badEntryPath = Path.Combine(workDirectory, "bad-entry-" + Math.Abs(badName.GetHashCode()).ToString(System.Globalization.CultureInfo.InvariantCulture) + ".vy");
                    PackageTestKit.WriteZip(badEntryPath, new[]
                    {
                        new TestZipItem(ProjectPackageFormat.ManifestEntryName, manifestBytes),
                        new TestZipItem(ProjectPackageFormat.ProjectEntryName, projectBytes),
                        new TestZipItem("models/a.shm", goodResource.Content),
                        new TestZipItem(badName, PackageTestKit.Bytes("bad"))
                    });
                    AssertOpenRejected(badEntryPath, options, ProjectPackageErrorCodes.PathInvalid);
                }

                // 3) 完全相同条目名与仅大小写不同的重名条目。
                string duplicateZipPath = Path.Combine(workDirectory, "duplicate-zip.vy");
                PackageTestKit.WriteZip(duplicateZipPath, new[]
                {
                    new TestZipItem(ProjectPackageFormat.ManifestEntryName, manifestBytes),
                    new TestZipItem(ProjectPackageFormat.ProjectEntryName, projectBytes),
                    new TestZipItem("models/a.shm", goodResource.Content),
                    new TestZipItem("models/a.shm", PackageTestKit.Bytes("B"))
                });
                AssertOpenRejected(duplicateZipPath, options, ProjectPackageErrorCodes.DuplicateEntry);

                string caseDuplicateZipPath = Path.Combine(workDirectory, "case-duplicate-zip.vy");
                PackageTestKit.WriteZip(caseDuplicateZipPath, new[]
                {
                    new TestZipItem(ProjectPackageFormat.ManifestEntryName, manifestBytes),
                    new TestZipItem(ProjectPackageFormat.ProjectEntryName, projectBytes),
                    new TestZipItem("models/a.shm", goodResource.Content),
                    new TestZipItem("models/A.shm", PackageTestKit.Bytes("B"))
                });
                AssertOpenRejected(caseDuplicateZipPath, options, ProjectPackageErrorCodes.DuplicateEntry);

                // 4) 清单中重复资源路径。
                string duplicateManifestPath = Path.Combine(workDirectory, "duplicate-manifest.vy");
                var duplicateResources = new[]
                {
                    new TestManifestResource("models/a.shm", "model", PackageTestKit.Bytes("A")),
                    new TestManifestResource("models/a.shm", "model", PackageTestKit.Bytes("A"))
                };
                PackageTestKit.WriteZip(duplicateManifestPath, new[]
                {
                    new TestZipItem(ProjectPackageFormat.ManifestEntryName, PackageTestKit.Bytes(Manifest(1, "veyora-vy", 3, projectBytes, duplicateResources))),
                    new TestZipItem(ProjectPackageFormat.ProjectEntryName, projectBytes),
                    new TestZipItem("models/a.shm", goodResource.Content)
                });
                AssertOpenRejected(duplicateManifestPath, options, ProjectPackageErrorCodes.DuplicateEntry);

                // 5) 未列入清单的多余文件。
                string extraEntryPath = Path.Combine(workDirectory, "extra-entry.vy");
                PackageTestKit.WriteZip(extraEntryPath, new[]
                {
                    new TestZipItem(ProjectPackageFormat.ManifestEntryName, manifestBytes),
                    new TestZipItem(ProjectPackageFormat.ProjectEntryName, projectBytes),
                    new TestZipItem("models/a.shm", goodResource.Content),
                    new TestZipItem("models/extra.shm", PackageTestKit.Bytes("extra"))
                });
                AssertOpenRejected(extraEntryPath, options, ProjectPackageErrorCodes.UnexpectedEntry);

                // 6) 清单声明了资源但包内缺件。
                string missingZipResourcePath = Path.Combine(workDirectory, "missing-zip-resource.vy");
                PackageTestKit.WriteZip(missingZipResourcePath, new[]
                {
                    new TestZipItem(ProjectPackageFormat.ManifestEntryName, manifestBytes),
                    new TestZipItem(ProjectPackageFormat.ProjectEntryName, projectBytes)
                });
                AssertOpenRejected(missingZipResourcePath, options, ProjectPackageErrorCodes.MissingResource);

                // 7) 工程引用了未随包的模型。
                string noResourcePath = Path.Combine(workDirectory, "missing-ref.vy");
                PackageTestKit.WriteConformingPackage(noResourcePath, projectBytes, 3, new TestManifestResource[0]);
                AssertOpenRejected(noResourcePath, options, ProjectPackageErrorCodes.MissingResource);

                // 8) 工程引用了未随包的标定资源。
                byte[] calibProject = BuildProjectJson(3, null, "calibrations/九点.json");
                string missingCalibrationPath = Path.Combine(workDirectory, "missing-calib.vy");
                PackageTestKit.WriteConformingPackage(missingCalibrationPath, calibProject, 3, new TestManifestResource[0]);
                AssertOpenRejected(missingCalibrationPath, options, ProjectPackageErrorCodes.MissingResource);

                // 9) 工程正文/资源被篡改或大小不符。
                string projectHashPath = Path.Combine(workDirectory, "project-hash.vy");
                PackageTestKit.WriteConformingPackage(projectHashPath, projectBytes, 3, new[] { goodResource }, null,
                    Manifest(1, "veyora-vy", 3, projectBytes, new[] { goodResource }, new string('0', 64)));
                AssertOpenRejected(projectHashPath, options, ProjectPackageErrorCodes.HashMismatch);

                string projectSizePath = Path.Combine(workDirectory, "project-size.vy");
                PackageTestKit.WriteConformingPackage(projectSizePath, projectBytes, 3, new[] { goodResource }, null,
                    Manifest(1, "veyora-vy", 3, projectBytes, new[] { goodResource }, null, projectBytes.Length + 1));
                AssertOpenRejected(projectSizePath, options, ProjectPackageErrorCodes.HashMismatch);

                string resourceHashPath = Path.Combine(workDirectory, "resource-hash.vy");
                var tampered = new TestManifestResource("models/a.shm", "model", PackageTestKit.Bytes("A")) { Sha256 = new string('F', 64) };
                PackageTestKit.WriteConformingPackage(resourceHashPath, projectBytes, 3, new[] { tampered });
                AssertOpenRejected(resourceHashPath, options, ProjectPackageErrorCodes.HashMismatch);

                // 10) 资源角色与路径前缀不符。
                string wrongRolePath = Path.Combine(workDirectory, "wrong-role.vy");
                var wrongRole = new TestManifestResource("calibrations/c.json", "model", PackageTestKit.Bytes("C"));
                byte[] calibProjectBytes = BuildProjectJson(3, null, "calibrations/c.json");
                PackageTestKit.WriteConformingPackage(wrongRolePath, calibProjectBytes, 3, new[] { wrongRole });
                AssertOpenRejected(wrongRolePath, options, ProjectPackageErrorCodes.InvalidManifest);
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void PackageSizeEntryCountCompressionAndWriteLimits_AreEnforced()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-limits");
            try
            {
                byte[] projectBytes = BuildProjectJson(3, "models/a.shm");
                var smallResource = new TestManifestResource("models/a.shm", "model", PackageTestKit.Bytes("A"));
                string smallPackage = Path.Combine(workDirectory, "small.vy");
                PackageTestKit.WriteConformingPackage(smallPackage, projectBytes, 3, new[] { smallResource });
                byte[] smallBytes = File.ReadAllBytes(smallPackage);

                string bigResourcePath = Path.Combine(workDirectory, "big.vy");
                byte[] bigContent = new byte[65536];
                var bigResource = new TestManifestResource("models/a.shm", "model", bigContent);
                string bigManifest = Manifest(1, "veyora-vy", 3, projectBytes, new[] { bigResource });
                PackageTestKit.WriteConformingPackage(bigResourcePath, projectBytes, 3, new[] { bigResource });
                Assert.IsTrue(new FileInfo(bigResourcePath).Length < bigContent.Length, "测试前提：零填充资源压缩后包体应显著小于解压体积");

                VyPackageOptions tooSmallFile = NewOptions(workDirectory);
                tooSmallFile.MaxPackageBytes = smallBytes.Length - 1;
                AssertOpenRejected(smallPackage, tooSmallFile, ProjectPackageErrorCodes.TooLarge);

                VyPackageOptions tooFewEntries = NewOptions(workDirectory);
                tooFewEntries.MaxEntries = 2;
                AssertOpenRejected(smallPackage, tooFewEntries, ProjectPackageErrorCodes.TooManyEntries);

                VyPackageOptions tinyManifest = NewOptions(workDirectory);
                tinyManifest.MaxManifestBytes = 16;
                AssertOpenRejected(smallPackage, tinyManifest, ProjectPackageErrorCodes.EntryTooLarge);

                VyPackageOptions tinyEntry = NewOptions(workDirectory);
                tinyEntry.MaxEntryUncompressedBytes = 1024;
                AssertOpenRejected(bigResourcePath, tinyEntry, ProjectPackageErrorCodes.EntryTooLarge);

                long individualTotal = PackageTestKit.Bytes(bigManifest).Length + projectBytes.Length + bigContent.Length;
                VyPackageOptions tinyTotal = NewOptions(workDirectory);
                tinyTotal.MaxTotalUncompressedBytes = individualTotal - 1;
                tinyTotal.MaxEntryUncompressedBytes = 128 * 1024;
                AssertOpenRejected(bigResourcePath, tinyTotal, ProjectPackageErrorCodes.UncompressedTooLarge);

                // 写入侧同样受限，且失败不触碰既有目标文件。
                string sourceDir = Path.Combine(workDirectory, "write-limit-src");
                Directory.CreateDirectory(Path.Combine(sourceDir, "models"));
                File.WriteAllBytes(Path.Combine(sourceDir, "models", "big.bin"), bigContent);
                ProjectDocument<JObject> document = PackageFlowFixtures.BuildGenericV3Document("images/x.png", new[] { "models/big.bin" }, null);
                byte[] documentBytes = PackageTestKit.Bytes(ProjectJson.Write(document));
                string target = Path.Combine(workDirectory, "existing.vy");
                File.Copy(smallPackage, target);
                byte[] targetBefore = File.ReadAllBytes(target);

                VyPackageOptions writeTinyEntry = NewOptions(workDirectory);
                writeTinyEntry.MaxEntryUncompressedBytes = 1024;
                ProjectPackageException entryError = Assert.ThrowsException<ProjectPackageException>(
                    () => VyPackageWriter.WriteFile(target, document, sourceDir, writeTinyEntry));
                Assert.AreEqual(ProjectPackageErrorCodes.EntryTooLarge, entryError.ErrorCode);
                CollectionAssert.AreEqual(targetBefore, File.ReadAllBytes(target), "写入超限失败不得改动既有目标");

                VyPackageOptions writeTinyTotal = NewOptions(workDirectory);
                writeTinyTotal.MaxTotalUncompressedBytes = documentBytes.Length + bigContent.Length - 1;
                ProjectPackageException totalError = Assert.ThrowsException<ProjectPackageException>(
                    () => VyPackageWriter.WriteFile(target, document, sourceDir, writeTinyTotal));
                Assert.AreEqual(ProjectPackageErrorCodes.UncompressedTooLarge, totalError.ErrorCode);
                CollectionAssert.AreEqual(targetBefore, File.ReadAllBytes(target));

                VyPackageOptions writeTinyPackage = NewOptions(workDirectory);
                writeTinyPackage.MaxPackageBytes = 16;
                ProjectPackageException packageError = Assert.ThrowsException<ProjectPackageException>(
                    () => VyPackageWriter.WriteFile(target, document, sourceDir, writeTinyPackage));
                Assert.AreEqual(ProjectPackageErrorCodes.TooLarge, packageError.ErrorCode);
                CollectionAssert.AreEqual(targetBefore, File.ReadAllBytes(target));
                Assert.AreEqual(0, Directory.GetFiles(workDirectory, "*.tmp-*").Length, "写入失败不得遗留临时文件");
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void Write_RejectsMissingModelInvalidCalibrationAndCaseDuplicatePaths_WithoutLeavingTarget()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-write-invalid");
            try
            {
                string sourceDir = Path.Combine(workDirectory, "src");
                Directory.CreateDirectory(Path.Combine(sourceDir, "models"));
                File.WriteAllBytes(Path.Combine(sourceDir, "models", "A.shm"), PackageTestKit.Bytes("A"));
                File.WriteAllBytes(Path.Combine(sourceDir, "models", "x.json"), PackageTestKit.Bytes("X"));
                Directory.CreateDirectory(Path.Combine(sourceDir, "calibrations"));
                string target = Path.Combine(workDirectory, "should-not-exist.vy");

                // 1) 引用的模型文件缺失。
                ProjectDocument<JObject> missingModel = PackageFlowFixtures.BuildGenericV3Document("images/x.png", new[] { "models/missing.shm" }, null);
                ProjectPackageException missing = Assert.ThrowsException<ProjectPackageException>(
                    () => VyPackageWriter.WriteFile(target, missingModel, sourceDir));
                Assert.AreEqual(ProjectPackageErrorCodes.MissingResource, missing.ErrorCode);
                Assert.IsFalse(File.Exists(target), "缺少资源时不得生成目标包");

                // 2) 标定资源路径不在 calibrations/ 下或含越界片段。
                foreach (string badCalibration in new[] { "models/x.json", "calibrations/../x.json", "calibrations\\x.json", "C:/x.json", "calibrations/../../evil.json" })
                {
                    ProjectDocument<JObject> badCalib = PackageFlowFixtures.BuildGenericV3Document("images/x.png", null, badCalibration);
                    ProjectPackageException error = Assert.ThrowsException<ProjectPackageException>(
                        () => VyPackageWriter.WriteFile(target, badCalib, sourceDir), badCalibration);
                    Assert.AreEqual(ProjectPackageErrorCodes.PathInvalid, error.ErrorCode, badCalibration);
                    Assert.IsFalse(File.Exists(target), badCalibration);
                }

                // 3) 仅大小写不同的两个资源引用（Windows 下指向同一文件）必须按重名拒绝。
                ProjectDocument<JObject> caseDuplicate = PackageFlowFixtures.BuildGenericV3Document("images/x.png", new[] { "models/A.shm", "models/a.shm" }, null);
                ProjectPackageException duplicate = Assert.ThrowsException<ProjectPackageException>(
                    () => VyPackageWriter.WriteFile(target, caseDuplicate, sourceDir));
                Assert.AreEqual(ProjectPackageErrorCodes.DuplicateEntry, duplicate.ErrorCode);
                Assert.IsFalse(File.Exists(target));

                // 4) 既有目标文件不被失败写入破坏。
                string existing = Path.Combine(workDirectory, "existing.vy");
                File.WriteAllBytes(existing, new byte[] { 7, 7, 7 });
                byte[] before = File.ReadAllBytes(existing);
                ProjectPackageException existingError = Assert.ThrowsException<ProjectPackageException>(
                    () => VyPackageWriter.WriteFile(existing, missingModel, sourceDir));
                Assert.AreEqual(ProjectPackageErrorCodes.MissingResource, existingError.ErrorCode);
                CollectionAssert.AreEqual(before, File.ReadAllBytes(existing));
                Assert.AreEqual(0, Directory.GetFiles(workDirectory, "*.tmp-*").Length);
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void LockedTargets_FailProtected_AndOpenRecoversAfterUnlock()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("vy-locked");
            try
            {
                string jsonPath = Path.Combine(workDirectory, "源", "demo.rvproj.json");
                Directory.CreateDirectory(Path.GetDirectoryName(jsonPath));
                Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(jsonPath), "models"));
                File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(jsonPath), "models", "a.shm"), PackageTestKit.Bytes("model-a"));
                ProjectDocument<JObject> document = PackageFlowFixtures.BuildGenericV3Document("images/x.png", new[] { "models/a.shm" }, null);
                ProjectJson.WriteFile(jsonPath, document);

                VyPackageOptions options = NewOptions(workDirectory);
                string lockedPackage = Path.Combine(workDirectory, "locked.vy");
                VyPackageWriter.WriteFile(lockedPackage, document, Path.GetDirectoryName(jsonPath), options);
                byte[] packageBefore = File.ReadAllBytes(lockedPackage);

                // 1) 目标 .vy 被独占锁定时，会话另存失败且不改动目标、不改动会话、不遗留临时文件。
                using (var session = new ProjectSession<JObject>(options))
                {
                    Assert.IsTrue(session.Open(jsonPath).IsSuccess);
                    using (var lockStream = new FileStream(lockedPackage, FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        OperationResult saved = session.SaveAs(lockedPackage);
                        Assert.IsFalse(saved.IsSuccess);
                        Assert.AreEqual(ProjectSessionErrorCodes.FileLocked, saved.ErrorCode, saved.Message);
                        Assert.IsTrue(string.Equals(Path.GetFullPath(jsonPath), session.FilePath, StringComparison.OrdinalIgnoreCase));
                        Assert.IsTrue(session.IsOpen);
                        Assert.IsFalse(session.HasUnsavedChanges);
                        Assert.AreEqual(0, Directory.GetFiles(workDirectory, "*.tmp-*").Length, "保存失败不得遗留临时文件");

                        // 被锁定的包在独占锁下打开应显式失败，且不遗留解压资源根。
                        using (var blocked = new ProjectSession<JObject>(options))
                        {
                            OperationResult opened = blocked.Open(lockedPackage);
                            Assert.IsFalse(opened.IsSuccess);
                            Assert.AreEqual(ProjectSessionErrorCodes.FileLocked, opened.ErrorCode, opened.Message);
                            Assert.IsFalse(blocked.IsOpen);
                        }
                    }

                    CollectionAssert.AreEqual(packageBefore, File.ReadAllBytes(lockedPackage), "锁定目标失败不得改动原包字节");
                    OperationResult unlockedSave = session.SaveAs(lockedPackage);
                    Assert.IsTrue(unlockedSave.IsSuccess, unlockedSave.ErrorCode + " " + unlockedSave.Message);
                    using (var reopened = new ProjectSession<JObject>(options))
                    {
                        OperationResult opened = reopened.Open(lockedPackage);
                        Assert.IsTrue(opened.IsSuccess, opened.ErrorCode + " " + opened.Message);
                    }
                }

                // 2) 目标 .rvproj.json 被锁定时另存失败且不改动原件。
                string lockedJson = Path.Combine(workDirectory, "locked.rvproj.json");
                File.WriteAllText(lockedJson, ProjectJson.Write(document), PackageTestKit.Utf8NoBom);
                byte[] jsonBefore = File.ReadAllBytes(lockedJson);
                using (var session = new ProjectSession<JObject>(options))
                {
                    Assert.IsTrue(session.Open(jsonPath).IsSuccess);
                    using (var lockStream = new FileStream(lockedJson, FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        OperationResult saved = session.SaveAs(lockedJson);
                        Assert.IsFalse(saved.IsSuccess);
                        Assert.IsTrue(saved.ErrorCode == ProjectSessionErrorCodes.FileLocked || saved.ErrorCode == ProjectSessionErrorCodes.SaveFailed,
                            "实际错误码：" + saved.ErrorCode + " " + saved.Message);
                        Assert.IsTrue(string.Equals(Path.GetFullPath(jsonPath), session.FilePath, StringComparison.OrdinalIgnoreCase));
                    }

                    CollectionAssert.AreEqual(jsonBefore, File.ReadAllBytes(lockedJson));
                }

                Assert.AreEqual(0, Directory.GetFiles(workDirectory, "*.tmp-*").Length);
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }
    }
}
