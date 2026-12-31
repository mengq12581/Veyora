using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Platform;

namespace Veyora.Tests.Platform
{
    /// <summary>
    /// v1 严格读取、v2 版本化往返、未知工具诊断与原件保护回归；
    /// 本文件不引用 Veyora.Station6418.Domain，验证格式层不依赖 6418 领域程序集。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class ProjectFormatV2Tests
    {
        private static string GoldenRoot => PlatformTestKit.ResolveBaselineRoot();
        private const string UnknownToolId = "Acme.UnknownTool";

        [TestMethod]
        public void FiveMigratedProjects_LoadMigrateAndRoundTripWithoutModifyingSource()
        {
            string[] projectNames = { "6418-demo", "6418-multi", "6418-products", "6418-双件模拟验收", "carrier-54" };
            foreach (string name in projectNames)
            {
                string path = Path.Combine(GoldenRoot, "migrated-rvproj", name + ".rvproj.json");
                byte[] before = File.ReadAllBytes(path);
                string beforeHash = ComputeHash(before);

                ProjectDocument<JObject> document = ProjectJson.Read<JObject>(File.ReadAllText(path));
                ProjectFlow<JObject> flow = document.Flows.Single();
                Assert.IsNotNull(flow.Station, name + " 必须保留 6418 工站配置槽位。");
                List<ProjectNode> nodes = PlatformTestKit.Walk(flow.Nodes).ToList();
                Assert.AreEqual(19, nodes.Count, name);
                foreach (ProjectNode node in nodes)
                {
                    Assert.IsTrue(ToolTypeIds.IsLegacySchemaV1Kind(node.ToolTypeId),
                        name + " 节点 " + node.Name + " 的旧类型 " + node.ToolTypeId + " 未被 1:1 迁移。");
                }

                Assert.AreEqual(ProjectJson.CurrentSchemaVersion, document.SchemaVersion);
                string migrated = ProjectJson.Write(document);
                StringAssert.Contains(migrated, "\"schemaVersion\": 2");
                StringAssert.Contains(migrated, "\"ToolTypeId\": \"Camera\"");
                Assert.IsFalse(migrated.Contains("\"Kind\""), name + " 写出 v2 时不得残留封闭 Kind 字段。");

                ProjectDocument<JObject> reopened = ProjectJson.Read<JObject>(migrated);
                Assert.AreEqual(migrated, ProjectJson.Write(reopened), name + " v2 往返必须逐字节稳定。");
                Assert.AreEqual(beforeHash, ComputeHash(File.ReadAllBytes(path)), name + " 源文件不得被读取或迁移修改。");
            }
        }

        [TestMethod]
        public void V1StrictReader_AcceptsLegacyTreeAndMigratesNestedStructure()
        {
            const string legacy = @"{
  ""schemaVersion"": 1,
  ""Flows"": [
    {
      ""Name"": ""旧流程"",
      ""Variables"": { ""Numbers"": { ""offset"": 1.25 }, ""Integers"": {}, ""Flags"": {}, ""Text"": {} },
      ""Nodes"": [
        { ""Kind"": ""Camera"", ""Name"": ""采集0"", ""IsEnabled"": true, ""Parameters"": { ""mImageSource"": ""指定图像"" } },
        {
          ""Kind"": ""Loop"",
          ""Name"": ""循环0"",
          ""IsEnabled"": true,
          ""Parameters"": { ""mCount"": 2 },
          ""Body"": [
            {
              ""Kind"": ""Condition"",
              ""Name"": ""条件0"",
              ""IsEnabled"": true,
              ""Parameters"": { ""mFuncStr1"": ""x"", ""mFuncType1"": ""大于"", ""mFuncData1"": ""1"" },
              ""Then"": [ { ""Kind"": ""ScrewResult"", ""Name"": ""判定0"", ""IsEnabled"": true, ""Parameters"": {} } ],
              ""Else"": []
            }
          ]
        }
      ]
    }
  ]
}";

            ProjectDocument<JObject> document = ProjectJson.Read<JObject>(legacy);
            Assert.AreEqual(2, document.SchemaVersion);
            ProjectFlow<JObject> flow = document.Flows.Single();
            Assert.AreEqual("旧流程", flow.Name);
            Assert.AreEqual(1.25, flow.Variables.Numbers["offset"]);
            var loop = (LoopBlockNode)flow.Nodes.Single(node => node.ToolTypeId == ToolTypeIds.Loop);
            Assert.AreEqual(ToolTypeIds.Loop, loop.ToolTypeId);
            var condition = (ConditionBlockNode)loop.Body.Single();
            Assert.AreEqual(ToolTypeIds.Condition, condition.ToolTypeId);
            Assert.AreEqual("ScrewResult", condition.Then.Single().ToolTypeId);

            string v2 = ProjectJson.Write(document);
            ProjectDocument<JObject> reopened = ProjectJson.Read<JObject>(v2);
            Assert.AreEqual(v2, ProjectJson.Write(reopened));
            StringAssert.Contains(v2, "\"ToolTypeId\": \"ScrewResult\"");
        }

        [TestMethod]
        public void V1StrictReader_RejectsInvalidVersionsKindsFieldsAndPaths()
        {
            string[] invalidDocuments =
            {
                "{}",
                "{\"schemaVersion\":\"1\"}",
                "{\"schemaVersion\":1.0}",
                "{\"schemaVersion\":3,\"Flows\":[]}",
                "{\"schemaVersion\":2}",
                "{\"schemaVersion\":1,\"Metadata\":{},\"Flows\":[{\"Name\":\"f\",\"Nodes\":[]}]}",
                "{\"schemaVersion\":1,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"Kind\":\"NotAKind\",\"Name\":\"n\",\"Parameters\":{}}]}]}",
                "{\"schemaVersion\":1,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"Kind\":13,\"Name\":\"n\",\"Parameters\":{}}]}]}",
                "{\"schemaVersion\":1,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"Kind\":\"Camera\",\"ToolTypeId\":\"Camera\",\"Name\":\"n\",\"Parameters\":{}}]}]}",
                "{\"schemaVersion\":1,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"Kind\":\"Camera\",\"Name\":\"n\",\"Parameters\":{},\"Unexpected\":1}]}]}",
                "{\"schemaVersion\":1,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"Kind\":\"Camera\",\"Name\":\"n\",\"Parameters\":{},\"ModelPath\":\"models/../escape.shm\"}]}]}",
                "{\"schemaVersion\":1,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"Kind\":\"Condition\",\"Name\":\"c\",\"Parameters\":{}}]}]}",
                "{\"schemaVersion\":1,\"schemaVersion\":1,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[]}]}",
                "{\"schemaVersion\":2,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"ToolTypeId\":\"bad tool\",\"Name\":\"n\",\"Parameters\":{}}]}]}",
                "{\"schemaVersion\":2,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"ToolTypeId\":13,\"Name\":\"n\",\"Parameters\":{}}]}]}",
                "{\"schemaVersion\":2,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"Name\":\"n\",\"Parameters\":{}}]}]}",
                "{\"schemaVersion\":2,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"Kind\":\"Camera\",\"Name\":\"n\",\"Parameters\":{}}]}]}",
                "{\"schemaVersion\":2,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"ToolTypeId\":\"Camera\",\"Name\":\"n\",\"Parameters\":{},\"Unexpected\":1}]}]}"
            };

            foreach (string json in invalidDocuments)
            {
                Assert.ThrowsException<InvalidDataException>(() => ProjectJson.Read<JObject>(json), json);
            }
        }

        [TestMethod]
        public void V2OptionalSections_RoundTripAndPreserveUnknownExtensionKeys()
        {
            var document = new ProjectDocument<JObject>
            {
                Metadata = new ProjectMetadata { Name = "通用视觉方案", Description = "B-0 格式边界样例" },
                Cameras = new List<ProjectCameraConfig>
                {
                    new ProjectCameraConfig
                    {
                        Id = "cam0",
                        Kind = "Offline",
                        Settings = new JObject { ["directory"] = "images" }
                    }
                },
                Calibrations = new List<ProjectCalibrationConfig>
                {
                    new ProjectCalibrationConfig
                    {
                        Id = "calib0",
                        Kind = "NinePoint",
                        Data = new JObject { ["points"] = new JArray() }
                    }
                },
                Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
                {
                    ["future.plugin"] = new JObject { ["enabled"] = true, ["nested"] = new JObject { ["items"] = new JArray(1, 2, 3) } }
                },
                Hmi = new JObject { ["reservedForPhaseC"] = true }
            };
            var flow = new ProjectFlow<JObject> { Name = "扩展方案流程" };
            flow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = "Acme.ExtensibleTool",
                Name = "扩展工具0",
                Parameters = new JObject { ["threshold"] = 12.5, ["tags"] = new JArray("a", "b") }
            });
            document.Flows.Add(flow);

            string workDirectory = PlatformTestKit.CreateTempDirectory("format");
            try
            {
                string path = Path.Combine(workDirectory, "optional-sections.rvproj.json");
                ProjectJson.WriteFile(path, document);
                string json = File.ReadAllText(path);
                StringAssert.Contains(json, "\"extensions\"");
                StringAssert.Contains(json, "\"hmi\"");
                StringAssert.Contains(json, "\"future.plugin\"");
                StringAssert.Contains(json, "\"reservedForPhaseC\"");

                ProjectDocument<JObject> reopened = ProjectJson.ReadFile<JObject>(path);
                Assert.AreEqual("通用视觉方案", reopened.Metadata.Name);
                Assert.AreEqual("B-0 格式边界样例", reopened.Metadata.Description);
                Assert.AreEqual(1, reopened.Cameras.Count);
                Assert.AreEqual("cam0", reopened.Cameras[0].Id);
                Assert.AreEqual(1, reopened.Calibrations.Count);
                Assert.IsTrue(JToken.DeepEquals(document.Extensions["future.plugin"], reopened.Extensions["future.plugin"]));
                Assert.IsTrue(JToken.DeepEquals(document.Hmi, reopened.Hmi));
                Assert.AreEqual("Acme.ExtensibleTool", reopened.Flows.Single().Nodes.Single().ToolTypeId);
                Assert.AreEqual(json, ProjectJson.Write(reopened));
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public async Task UnknownTool_ReportsClearDiagnosticAndNeverDamagesOriginalFile()
        {
            var flow = new ProjectFlow<JObject> { Name = "未知工具流程" };
            flow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = UnknownToolId,
                Name = "外部工具0",
                Parameters = new JObject { ["threshold"] = 3.5, ["nested"] = new JObject { ["key"] = "保留" } }
            });
            var document = new ProjectDocument<JObject>
            {
                Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
                {
                    ["unknown.extension"] = new JObject { ["kept"] = true }
                }
            };
            document.Flows.Add(flow);

            string workDirectory = PlatformTestKit.CreateTempDirectory("format");
            try
            {
                string path = Path.Combine(workDirectory, "unknown-tool.rvproj.json");
                ProjectJson.WriteFile(path, document);
                string originalJson = File.ReadAllText(path);
                byte[] originalBytes = File.ReadAllBytes(path);

                ProjectDocument<JObject> reopened = ProjectJson.ReadFile<JObject>(path);
                ProjectNode node = reopened.Flows.Single().Nodes.Single();
                Assert.AreEqual(UnknownToolId, node.ToolTypeId);
                Assert.AreEqual(3.5, (double)node.Parameters["threshold"]);
                Assert.AreEqual("保留", (string)node.Parameters["nested"]["key"]);
                Assert.IsTrue(JToken.DeepEquals(document.Extensions["unknown.extension"], reopened.Extensions["unknown.extension"]));
                Assert.AreEqual(originalJson, ProjectJson.Write(reopened), "未知工具节点与扩展键必须无损往返。");

                ToolParameterBinderRegistry binders = ToolParameterBinderRegistry.CreateBuiltIn();
                OperationResult bindResult = binders.Bind(node);
                Assert.IsFalse(bindResult.IsSuccess);
                Assert.AreEqual("PARAM_UNKNOWN_TOOL", bindResult.ErrorCode);
                StringAssert.Contains(bindResult.Message, UnknownToolId);
                StringAssert.Contains(bindResult.Message, "外部工具0");

                using (var modelCache = new HalconModelCache())
                using (var executor = new FlowExecutor(PlatformToolRegistry.Create(null, modelCache, workDirectory).Handlers, null))
                {
                    OperationResult<FlowRunReport> run = await executor.ExecuteFlowAsync(
                        reopened.Flows.Single(),
                        new FlowExecutionOptions(NodeFailurePolicy.StopOnFailure, null, "unknown-tool"),
                        CancellationToken.None);
                    Assert.IsFalse(run.IsSuccess);
                    Assert.IsNotNull(run.Value);
                    NodeExecutionReport report;
                    Assert.IsTrue(run.Value.TryGetNodeReport("外部工具0", out report));
                    Assert.IsFalse(report.Result.IsSuccess);
                    Assert.AreEqual("FLOW_HANDLER_MISSING", report.Result.ErrorCode);
                    StringAssert.Contains(report.Result.Message, UnknownToolId);
                    StringAssert.Contains(report.Result.Message, "外部工具0");
                }

                CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(path), "加载与运行未知工具不得改动原件。");
                Assert.AreEqual(1, Directory.GetFiles(workDirectory).Length, "目录中不得残留临时或损坏副本。");
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void WriteFile_FailedValidationLeavesExistingProjectUntouched()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("format");
            try
            {
                string path = Path.Combine(workDirectory, "atomic.rvproj.json");
                var valid = new ProjectDocument<JObject>();
                ProjectFlow<JObject> validFlow = new ProjectFlow<JObject> { Name = "有效流程" };
                validFlow.Nodes.Add(new ProjectNode { ToolTypeId = ToolTypeIds.Delay, Name = "延时0", Parameters = new JObject { ["durationMs"] = 1 } });
                valid.Flows.Add(validFlow);
                ProjectJson.WriteFile(path, valid);
                byte[] before = File.ReadAllBytes(path);

                var invalid = new ProjectDocument<JObject>();
                ProjectFlow<JObject> invalidFlow = new ProjectFlow<JObject> { Name = "无效流程" };
                invalidFlow.Nodes.Add(new ProjectNode { ToolTypeId = "bad tool", Name = "坏节点", Parameters = new JObject() });
                invalid.Flows.Add(invalidFlow);
                Assert.ThrowsException<InvalidDataException>(() => ProjectJson.WriteFile(path, invalid));

                CollectionAssert.AreEqual(before, File.ReadAllBytes(path), "校验失败不得覆盖既有工程原件。");
                Assert.AreEqual(1, Directory.GetFiles(workDirectory).Length, "校验失败不得遗留临时文件。");
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void V2CamerasAndCalibrations_RejectNullBlankAndDuplicateIdsOnWriteAndRead()
        {
            ProjectDocument<JObject> document = CreateNamedDocument("v2校验");
            document.Cameras = new List<ProjectCameraConfig> { null };
            Assert.ThrowsException<InvalidDataException>(() => ProjectJson.Write(document));
            document.Cameras = new List<ProjectCameraConfig> { new ProjectCameraConfig { Id = "   " } };
            Assert.ThrowsException<InvalidDataException>(() => ProjectJson.Write(document));
            document.Cameras = new List<ProjectCameraConfig>
            {
                new ProjectCameraConfig { Id = "cam0" },
                new ProjectCameraConfig { Id = "cam0" }
            };
            Assert.ThrowsException<InvalidDataException>(() => ProjectJson.Write(document));
            document.Cameras = null;

            document.Calibrations = new List<ProjectCalibrationConfig> { null };
            Assert.ThrowsException<InvalidDataException>(() => ProjectJson.Write(document));
            document.Calibrations = new List<ProjectCalibrationConfig> { new ProjectCalibrationConfig { Id = string.Empty } };
            Assert.ThrowsException<InvalidDataException>(() => ProjectJson.Write(document));
            document.Calibrations = new List<ProjectCalibrationConfig>
            {
                new ProjectCalibrationConfig { Id = "calib0" },
                new ProjectCalibrationConfig { Id = "calib0" }
            };
            Assert.ThrowsException<InvalidDataException>(() => ProjectJson.Write(document));
            document.Calibrations = null;

            string[] invalidJson =
            {
                "{\"schemaVersion\":2,\"cameras\":[null],\"Flows\":[{\"Name\":\"f\",\"Nodes\":[]}]}",
                "{\"schemaVersion\":2,\"cameras\":[{\"id\":\"  \"}],\"Flows\":[{\"Name\":\"f\",\"Nodes\":[]}]}",
                "{\"schemaVersion\":2,\"cameras\":[{\"id\":\"cam0\"},{\"id\":\"cam0\"}],\"Flows\":[{\"Name\":\"f\",\"Nodes\":[]}]}",
                "{\"schemaVersion\":2,\"calibrations\":[null],\"Flows\":[{\"Name\":\"f\",\"Nodes\":[]}]}",
                "{\"schemaVersion\":2,\"calibrations\":[{\"id\":\"\"}],\"Flows\":[{\"Name\":\"f\",\"Nodes\":[]}]}",
                "{\"schemaVersion\":2,\"calibrations\":[{\"id\":\"calib0\"},{\"id\":\"calib0\"}],\"Flows\":[{\"Name\":\"f\",\"Nodes\":[]}]}"
            };
            foreach (string json in invalidJson)
            {
                Assert.ThrowsException<InvalidDataException>(() => ProjectJson.Read<JObject>(json), json);
            }

            document.Cameras = new List<ProjectCameraConfig>
            {
                new ProjectCameraConfig { Id = "cam0", Kind = "Offline" },
                new ProjectCameraConfig { Id = "cam1", Kind = "Offline" }
            };
            document.Calibrations = new List<ProjectCalibrationConfig>
            {
                new ProjectCalibrationConfig { Id = "calib0", Kind = "NinePoint" },
                new ProjectCalibrationConfig { Id = "calib1", Kind = "Measure" }
            };
            ProjectDocument<JObject> reopened = ProjectJson.Read<JObject>(ProjectJson.Write(document));
            Assert.AreEqual(2, reopened.Cameras.Count);
            Assert.AreEqual(2, reopened.Calibrations.Count);
            Assert.AreEqual("cam1", reopened.Cameras[1].Id);
            Assert.AreEqual("calib1", reopened.Calibrations[1].Id);
        }

        [TestMethod]
        public void Extensions_SerializationIsDeterministicRegardlessOfInsertionOrder()
        {
            ProjectDocument<JObject> first = CreateNamedDocument("扩展顺序");
            first.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
            {
                ["zeta"] = new JObject { ["value"] = 3 },
                ["alpha"] = new JObject { ["value"] = 1 },
                ["middle"] = new JArray("x", "y")
            };
            ProjectDocument<JObject> second = CreateNamedDocument("扩展顺序");
            second.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
            {
                ["middle"] = new JArray("x", "y"),
                ["zeta"] = new JObject { ["value"] = 3 },
                ["alpha"] = new JObject { ["value"] = 1 }
            };

            string firstJson = ProjectJson.Write(first);
            string secondJson = ProjectJson.Write(second);
            Assert.AreEqual(firstJson, secondJson, "扩展键插入顺序不同也必须输出逐字节一致的 JSON");
            int alphaIndex = firstJson.IndexOf("\"alpha\"", StringComparison.Ordinal);
            int middleIndex = firstJson.IndexOf("\"middle\"", StringComparison.Ordinal);
            int zetaIndex = firstJson.IndexOf("\"zeta\"", StringComparison.Ordinal);
            Assert.IsTrue(alphaIndex >= 0 && alphaIndex < middleIndex && middleIndex < zetaIndex, "扩展键必须按 Ordinal 升序输出");
            Assert.AreEqual(firstJson, ProjectJson.Write(ProjectJson.Read<JObject>(firstJson)));
        }

        [TestMethod]
        public void WriteFile_OverwriteExistingProject_ReplacesAtomically()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("atomic-overwrite");
            try
            {
                string path = Path.Combine(workDirectory, "project.rvproj.json");
                ProjectJson.WriteFile(path, CreateNamedDocument("第一版"));
                ProjectJson.WriteFile(path, CreateNamedDocument("第二版"));

                Assert.AreEqual("第二版", ProjectJson.ReadFile<JObject>(path).Flows.Single().Name);
                Assert.AreEqual(1, Directory.GetFiles(workDirectory).Length, "覆盖保存后目录只能保留目标工程");
                Assert.AreEqual(0, Directory.GetFiles(workDirectory, "*.tmp-*").Length);
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void WriteFile_ReplaceFailure_PreservesOriginalBytesAndRemovesTempFile()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("atomic-replace-fail");
            try
            {
                string path = Path.Combine(workDirectory, "project.rvproj.json");
                ProjectJson.WriteFile(path, CreateNamedDocument("原件"));
                byte[] before = File.ReadAllBytes(path);

                IOException error = Assert.ThrowsException<IOException>(
                    () => ProjectJson.WriteFile(path, CreateNamedDocument("覆盖"), new FailingReplaceOperations()));
                Assert.AreEqual("模拟替换失败", error.Message);
                CollectionAssert.AreEqual(before, File.ReadAllBytes(path), "替换失败不得改动原件");
                Assert.AreEqual(1, Directory.GetFiles(workDirectory).Length, "替换失败后不得残留临时文件");
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void WriteFile_CleanupFailure_DoesNotMaskOriginalException()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("atomic-cleanup-fail");
            try
            {
                string path = Path.Combine(workDirectory, "project.rvproj.json");
                ProjectJson.WriteFile(path, CreateNamedDocument("原件"));
                byte[] before = File.ReadAllBytes(path);
                var operations = new ReplaceAndCleanupFailureOperations();
                try
                {
                    IOException error = Assert.ThrowsException<IOException>(
                        () => ProjectJson.WriteFile(path, CreateNamedDocument("覆盖"), operations));
                    Assert.AreEqual("原始替换失败", error.Message, "清理异常不得遮蔽原始替换异常");
                    Assert.AreEqual(1, operations.DeleteAttempts);
                    Assert.IsInstanceOfType(error.Data["TempFileCleanupException"], typeof(IOException));
                    CollectionAssert.AreEqual(before, File.ReadAllBytes(path), "失败时原件字节必须保持不变");
                }
                finally
                {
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

        [TestMethod]
        public void WriteFile_LockedTarget_LeavesOriginalBytesAndNoTempFiles()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("atomic-locked");
            try
            {
                string path = Path.Combine(workDirectory, "locked.rvproj.json");
                ProjectJson.WriteFile(path, CreateNamedDocument("原件"));
                byte[] before = File.ReadAllBytes(path);
                using (var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    bool failed = false;
                    try
                    {
                        ProjectJson.WriteFile(path, CreateNamedDocument("覆盖"));
                    }
                    catch (IOException)
                    {
                        failed = true;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        failed = true;
                    }

                    Assert.IsTrue(failed, "目标被独占占用时替换必须失败而不是静默成功");
                }

                CollectionAssert.AreEqual(before, File.ReadAllBytes(path), "替换失败不得改动原件字节");
                Assert.AreEqual(1, Directory.GetFiles(workDirectory).Length, "替换失败后不得残留临时文件");
                Assert.AreEqual("原件", ProjectJson.ReadFile<JObject>(path).Flows.Single().Name);
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        private static ProjectDocument<JObject> CreateNamedDocument(string flowName)
        {
            var document = new ProjectDocument<JObject>();
            var flow = new ProjectFlow<JObject> { Name = flowName };
            flow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = ToolTypeIds.Delay,
                Name = "延时0",
                Parameters = new JObject { ["durationMs"] = 1 }
            });
            document.Flows.Add(flow);
            return document;
        }

        private static string ComputeHash(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(bytes));
            }
        }

        private sealed class FailingReplaceOperations : IProjectFileOperations
        {
            public bool FileExists(string path)
            {
                return File.Exists(path);
            }

            public void WriteAllText(string path, string contents)
            {
                File.WriteAllText(path, contents, new UTF8Encoding(false));
            }

            public void Replace(string sourcePath, string destinationPath)
            {
                throw new IOException("模拟替换失败");
            }

            public void Move(string sourcePath, string destinationPath)
            {
                File.Move(sourcePath, destinationPath);
            }

            public void Delete(string path)
            {
                File.Delete(path);
            }
        }

        private sealed class ReplaceAndCleanupFailureOperations : IProjectFileOperations
        {
            public int DeleteAttempts { get; private set; }

            public bool FileExists(string path)
            {
                return File.Exists(path);
            }

            public void WriteAllText(string path, string contents)
            {
                File.WriteAllText(path, contents, new UTF8Encoding(false));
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
