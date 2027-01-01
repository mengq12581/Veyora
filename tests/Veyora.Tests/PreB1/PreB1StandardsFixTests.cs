using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Station6418.Domain;
using Veyora.Station6418.Domain.FlowAdapters;

namespace Veyora.Tests.PreB1
{
    /// <summary>
    /// Pre-B1 规范轴（Standards）修复回归：F1 迁移失败零污染与同实例重试、F5 v2 显式 id:null、
    /// F6 布局数值/结构入口校验、F8 finally 释放异常不遮蔽本轮结果；同时验证安全避让 n_0001 名称冲突。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class PreB1StandardsFixTests
    {
        [TestMethod]
        public void Upgrade_InvalidLegacyName_FailsCleanlyWithoutChangingDocument_AndCanRetryAfterCorrection()
        {
            string workDirectory = CreateTempDirectory("standards-f1-name");
            try
            {
                string sourcePath = Path.Combine(workDirectory, "legacy-at-name.rvproj.json");
                ProjectDocument<StationData> legacy = BuildLegacyStationDocument("@foo", "正常节点", layoutNodeKey: "@foo");
                string legacyText = ProjectJson.Write(legacy);
                File.WriteAllText(sourcePath, legacyText, new UTF8Encoding(false));
                byte[] diskBefore = File.ReadAllBytes(sourcePath);

                ProjectDocument<StationData> document = ProjectJson.ReadFile<StationData>(sourcePath);
                Assert.AreEqual(2, document.SourceSchemaVersion);
                Assert.AreEqual(Path.GetFullPath(sourcePath), document.SourcePath);
                string beforeJson = ProjectJson.Write(document);
                JToken beforeExtensions = document.Extensions[StudioLayoutService.ExtensionKey].DeepClone();

                InvalidDataException error = Assert.ThrowsException<InvalidDataException>(
                    () => ProjectIdentityMigration.Upgrade(document, new[] { new Station6418ProjectReferenceExtension() }));
                StringAssert.Contains(error.Message, "@");

                Assert.AreEqual(2, document.SchemaVersion, "失败后版本不得变为 v3");
                Assert.AreEqual(2, document.SourceSchemaVersion, "失败后来源版本必须保持");
                Assert.AreEqual(Path.GetFullPath(sourcePath), document.SourcePath, "失败后来源路径必须保持");
                ProjectNode invalidNode = FlowNodeIdentity.WalkNodes(document.Flows.Single().Nodes).Single(node => node.Name == "@foo");
                Assert.IsNull(invalidNode.Id, "失败后不得残留部分分配的节点 ID");
                Assert.IsTrue(FlowNodeIdentity.WalkNodes(document.Flows.Single().Nodes).All(node => node.Id == null));
                Assert.AreEqual(beforeJson, ProjectJson.Write(document), "失败后内存文档序列化必须逐字不变");
                Assert.IsTrue(JToken.DeepEquals(beforeExtensions, document.Extensions[StudioLayoutService.ExtensionKey]),
                    "失败后布局扩展不得改变");
                Assert.AreEqual("@foo", document.Flows.Single().Station.Settings.Datum, "失败后工站扩展字段不得改变");
                CollectionAssert.AreEqual(diskBefore, File.ReadAllBytes(sourcePath), "失败不得触碰磁盘原件");

                // 纠正输入后同一实例重试成功。
                invalidNode.Name = "修正名";
                document.Flows.Single().Station.Settings.Datum = "修正名";
                document.Extensions[StudioLayoutService.ExtensionKey]["flows"]["流程"] = new JObject
                {
                    ["viewport"] = new JObject { ["offsetX"] = 0.0, ["offsetY"] = 0.0, ["zoom"] = 1.0 },
                    ["nodes"] = new JObject
                    {
                        ["修正名"] = new JObject { ["x"] = 5.0, ["y"] = 6.0, ["collapsed"] = false }
                    }
                };
                ProjectIdentityMigrationReport retry = ProjectIdentityMigration.Upgrade(
                    document, new[] { new Station6418ProjectReferenceExtension() });
                Assert.AreEqual(3, document.SchemaVersion);
                Assert.AreEqual(2, document.SourceSchemaVersion);
                Assert.AreEqual(4, retry.NodesAssigned);
                ProjectNode corrected = FlowNodeIdentity.WalkNodes(document.Flows.Single().Nodes).Single(node => node.Name == "修正名");
                Assert.IsTrue(NodeIds.IsValid(corrected.Id));
                Assert.AreEqual(corrected.Id, document.Flows.Single().Station.Settings.Datum);
                Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(document, "流程", corrected.Id, out NodeLayoutEntry layout));
                Assert.AreEqual(5.0, layout.X);
                CollectionAssert.AreEqual(diskBefore, File.ReadAllBytes(sourcePath));
            }
            finally
            {
                DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void Upgrade_LegacyNameMatchingCandidateId_AvoidsConflictSafelyAndProducesValidV3()
        {
            ProjectDocument<StationData> legacy = BuildLegacyStationDocument("n_0001", "另一节点", layoutNodeKey: "n_0001");
            string legacyText = ProjectJson.Write(legacy);
            ProjectDocument<StationData> document = ProjectJson.Read<StationData>(legacyText);

            ProjectIdentityMigrationReport report = ProjectIdentityMigration.Upgrade(
                document, new[] { new Station6418ProjectReferenceExtension() });
            Assert.AreEqual(3, document.SchemaVersion);
            Assert.AreEqual(4, report.NodesAssigned);

            ProjectFlow<StationData> flow = document.Flows.Single();
            ProjectNode namedAsId = FlowNodeIdentity.WalkNodes(flow.Nodes).Single(node => node.Name == "n_0001");
            ProjectNode other = FlowNodeIdentity.WalkNodes(flow.Nodes).Single(node => node.Name == "另一节点");
            Assert.IsTrue(NodeIds.IsValid(namedAsId.Id));
            Assert.IsTrue(NodeIds.IsValid(other.Id));
            Assert.AreNotEqual("n_0001", namedAsId.Id, "ID 分配必须安全避让与显示名冲突的候选序号");
            Assert.AreNotEqual(namedAsId.Id, other.Id);
            Assert.AreNotEqual("n_0001", other.Id, "任何节点 ID 都不得与本流程显示名冲突");
            Assert.AreEqual("n_0001", namedAsId.Name);

            string json = ProjectJson.Write(document);
            ProjectDocument<StationData> reopened = ProjectJson.Read<StationData>(json);
            Assert.AreEqual(3, reopened.SchemaVersion);
            Assert.AreEqual(json, ProjectJson.Write(reopened));
            ProjectNode reopenedNamed = FlowNodeIdentity.WalkNodes(reopened.Flows.Single().Nodes).Single(node => node.Name == "n_0001");
            Assert.AreEqual(namedAsId.Id, reopenedNamed.Id);
            Assert.AreEqual(namedAsId.Id, reopened.Flows.Single().Station.Settings.Datum);
            Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(reopened, flow.Name, namedAsId.Id, out NodeLayoutEntry layout));
            Assert.AreEqual(11.0, layout.X);
        }

        [TestMethod]
        public void Upgrade_ExtensionApplyErrorOrThrow_RestoresWholeInMemoryDocumentAndAllowsRetry()
        {
            foreach (bool throwInstead in new[] { false, true })
            {
                ProjectDocument<StationData> legacy = BuildLegacyStationDocument("采集节点", "另一节点", layoutNodeKey: "采集节点");
                ProjectDocument<StationData> document = ProjectJson.Read<StationData>(ProjectJson.Write(legacy));
                string beforeJson = ProjectJson.Write(document);
                JToken beforeExtensions = document.Extensions[StudioLayoutService.ExtensionKey].DeepClone();
                JToken originalLayoutToken = document.Extensions[StudioLayoutService.ExtensionKey];
                ScrewSettings beforeSettings = document.Flows.Single().Station.Settings;
                string beforeDatum = beforeSettings.Datum;

                var extension = new FailingApplyExtension(throwInstead);
                Exception caught = null;
                try
                {
                    ProjectIdentityMigration.Upgrade(document, new IProjectReferenceExtension[] { extension });
                }
                catch (Exception ex)
                {
                    caught = ex;
                }

                Assert.IsNotNull(caught, "扩展应用失败必须显式抛出");
                Assert.IsInstanceOfType(caught, typeof(InvalidDataException), "扩展应用失败应转为 InvalidDataException，实际 " + caught.GetType().Name + "：" + caught.Message);
                Assert.AreEqual(2, document.SchemaVersion, "失败后版本必须恢复为 v2");
                Assert.AreEqual(2, document.SourceSchemaVersion);
                Assert.IsTrue(FlowNodeIdentity.WalkNodes(document.Flows.Single().Nodes).All(node => node.Id == null),
                    "失败后所有节点 ID 必须回滚为空");
                Assert.AreEqual(beforeDatum, document.Flows.Single().Station.Settings.Datum, "失败后扩展写入的工站字段必须回滚");
                Assert.AreEqual(beforeDatum, beforeSettings.Datum, "失败后原工站对象引用不得被扩展中途写入污染");
                Assert.IsTrue(JToken.DeepEquals(beforeExtensions, originalLayoutToken),
                    "失败后原扩展 JToken 引用不得被中途修改");
                Assert.IsTrue(JToken.DeepEquals(beforeExtensions, document.Extensions[StudioLayoutService.ExtensionKey]),
                    "失败后布局扩展必须回滚到迁移前");
                Assert.AreEqual(beforeJson, ProjectJson.Write(document), "失败后内存文档必须恢复到逐字一致");

                // 纠正扩展输入后同一实例重试成功。
                extension.Fail = false;
                ProjectIdentityMigrationReport retry = ProjectIdentityMigration.Upgrade(document, new IProjectReferenceExtension[] { extension });
                Assert.AreEqual(3, document.SchemaVersion);
                Assert.AreEqual(4, retry.NodesAssigned);
                Assert.AreEqual(4, FlowNodeIdentity.WalkNodes(document.Flows.Single().Nodes).Count(), "原嵌套节点结构必须保留");
                Assert.AreEqual("applied", document.Flows.Single().Station.Settings.Datum);
                string upgradedJson = ProjectJson.Write(document);
                Assert.AreEqual(upgradedJson, ProjectJson.Write(ProjectJson.Read<StationData>(upgradedJson)));
            }
        }

        [TestMethod]
        public void V2ExplicitNullId_IsRejectedOnRead_WhileLegacyWithoutIdStillReads()
        {
            const string v2NullId = "{\"schemaVersion\":2,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"id\":null,\"ToolTypeId\":\"Delay\",\"Name\":\"n\",\"Parameters\":{}}]}]}";
            Assert.ThrowsException<InvalidDataException>(() => ProjectJson.Read<JObject>(v2NullId));

            const string v2NestedNullId = "{\"schemaVersion\":2,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"ToolTypeId\":\"Condition\",\"Name\":\"c\",\"Parameters\":{},\"Then\":[{\"id\":null,\"ToolTypeId\":\"Delay\",\"Name\":\"n\",\"Parameters\":{}}],\"Else\":[]}]}]}";
            Assert.ThrowsException<InvalidDataException>(() => ProjectJson.Read<JObject>(v2NestedNullId));

            const string v2Valid = "{\"schemaVersion\":2,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"ToolTypeId\":\"Delay\",\"Name\":\"n\",\"Parameters\":{}}]}]}";
            ProjectDocument<JObject> parsed = ProjectJson.Read<JObject>(v2Valid);
            Assert.AreEqual(2, parsed.SchemaVersion);
            Assert.IsNull(parsed.Flows.Single().Nodes.Single().Id);
        }

        [TestMethod]
        public void InvalidStudioLayoutValues_AreRejectedAtReadWriteAndUpgrade()
        {
            const string zoomZero = "{\"schemaVersion\":3,\"extensions\":{\"studio.layout\":{\"version\":1,\"flows\":{\"f\":{\"viewport\":{\"offsetX\":0,\"offsetY\":0,\"zoom\":0},\"nodes\":{}}}}},\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"id\":\"n_0001\",\"ToolTypeId\":\"Delay\",\"Name\":\"a\",\"Parameters\":{}}]}]}";
            Assert.ThrowsException<InvalidDataException>(() => ProjectJson.Read<JObject>(zoomZero));

            const string badX = "{\"schemaVersion\":3,\"extensions\":{\"studio.layout\":{\"version\":1,\"flows\":{\"f\":{\"nodes\":{\"n_0001\":{\"x\":\"bad\"}}}}}},\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"id\":\"n_0001\",\"ToolTypeId\":\"Delay\",\"Name\":\"a\",\"Parameters\":{}}]}]}";
            Assert.ThrowsException<InvalidDataException>(() => ProjectJson.Read<JObject>(badX));

            var document = ProjectJson.Read<JObject>("{\"schemaVersion\":3,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"id\":\"n_0001\",\"ToolTypeId\":\"Delay\",\"Name\":\"a\",\"Parameters\":{}}]}]}");
            document.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
            {
                [StudioLayoutService.ExtensionKey] = new JObject
                {
                    ["version"] = 1,
                    ["flows"] = new JObject
                    {
                        ["f"] = new JObject
                        {
                            ["viewport"] = new JObject { ["zoom"] = -0.5 }
                        }
                    }
                }
            };
            Assert.ThrowsException<InvalidDataException>(() => ProjectJson.Write(document));

            ProjectDocument<StationData> legacy = BuildLegacyStationDocument("采集节点", "另一节点", layoutNodeKey: "采集节点");
            legacy.Extensions[StudioLayoutService.ExtensionKey]["flows"]["流程"]["nodes"]["采集节点"]["x"] = "bad";
            JToken invalidLayoutState = legacy.Extensions[StudioLayoutService.ExtensionKey].DeepClone();
            Assert.ThrowsException<InvalidDataException>(() => ProjectIdentityMigration.Upgrade(legacy));
            Assert.AreEqual(2, legacy.SchemaVersion);
            Assert.IsTrue(FlowNodeIdentity.WalkNodes(legacy.Flows.Single().Nodes).All(node => node.Id == null));
            Assert.IsTrue(JToken.DeepEquals(invalidLayoutState, legacy.Extensions[StudioLayoutService.ExtensionKey]),
                "非法布局升级失败不得改变内存文档");
            Assert.AreEqual("采集节点", legacy.Flows.Single().Station.Settings.Datum);
        }

        [TestMethod, Timeout(15000)]
        public async Task FlowExecutor_BusDisposeExceptionDuringClosedRun_DoesNotMaskRunResult()
        {
            var resource = new ThrowingDisposable();
            var box = new FlowExecutor[1];
            FlowNodeHandlerRegistry registry = FlowNodeHandlerRegistry.CreateBuiltIn();
            registry.Register(new InlineHandler(ToolTypeIds.Camera, request =>
            {
                request.DataBus.Set(request.RuntimeNodeKey, "Image", resource, true);
                box[0].Dispose();
                return OperationResult.Ok();
            }));
            var flow = new ProjectFlow<object> { Name = "释放异常" };
            flow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = ToolTypeIds.Camera,
                Name = "采集",
                Parameters = new JObject()
            });

            box[0] = new FlowExecutor(registry, null);
            OperationResult<FlowRunReport> result = await box[0].ExecuteFlowAsync(flow, null, CancellationToken.None);
            Assert.IsTrue(result.IsSuccess, "在途关闭时总线释放异常不得覆盖本轮成功结果：" + result.Message);
            Assert.IsNotNull(result.Value);
            Assert.AreEqual(1, resource.DisposeAttempts, "接管资源释放应只尝试一次");
            Assert.IsTrue(result.Value.TryGetNodeReport("采集", out NodeExecutionReport report));
            Assert.AreEqual(string.Empty, report.NodeId);
            box[0].Dispose();
        }

        private static string CreateTempDirectory(string prefix)
        {
            string root = Environment.GetEnvironmentVariable("VEYORA_TEST_TEMP_ROOT");
            if (string.IsNullOrWhiteSpace(root))
            {
                root = Path.Combine(Path.GetTempPath(), "preb1-standards");
            }

            string path = Path.Combine(root, prefix + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }

        private static void DeleteDirectoryIfExists(string path)
        {
            if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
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

        private static ProjectDocument<StationData> BuildLegacyStationDocument(string datumName, string otherName, string layoutNodeKey)
        {
            var flow = new ProjectFlow<StationData> { Name = "流程" };
            flow.Nodes.Add(Node(ToolTypeIds.Camera, datumName, new JObject { ["mImageSource"] = "指定图像" }));
            flow.Nodes.Add(Node(ToolTypeIds.Matching, "模板匹配0", new JObject
            {
                ["mImages"] = "数据链接",
                ["mModelType"] = "形状模板"
            }));
            var condition = new ConditionBlockNode
            {
                Name = "条件根",
                Parameters = new JObject { ["mFuncStr1"] = "数据链接", ["mFuncType1"] = "大于", ["mFuncData1"] = "0" }
            };
            condition.Then.Add(Node(ToolTypeIds.Delay, otherName, new JObject { ["durationMs"] = 1 }));
            flow.Nodes.Add(condition);
            flow.Station = new StationData
            {
                Settings = new ScrewSettings
                {
                    Color = ScrewColor.Silver,
                    BlackLimit = 80.0,
                    RadiusTolerance = 2.0,
                    Datum = datumName
                }
            };
            var document = new ProjectDocument<StationData>
            {
                Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
                {
                    [StudioLayoutService.ExtensionKey] = new JObject
                    {
                        ["version"] = 1,
                        ["flows"] = new JObject
                        {
                            ["流程"] = new JObject
                            {
                                ["viewport"] = new JObject { ["offsetX"] = 0.0, ["offsetY"] = 0.0, ["zoom"] = 1.0 },
                                ["nodes"] = new JObject
                                {
                                    [layoutNodeKey] = new JObject { ["x"] = 11.0, ["y"] = 12.0, ["collapsed"] = false }
                                }
                            }
                        }
                    },
                    ["acme.unknown"] = new JObject { ["keep"] = true }
                }
            };
            document.Flows.Add(flow);
            return document;
        }

        private sealed class FailingApplyExtension : IProjectReferenceExtension
        {
            private readonly bool _throwInstead;

            public FailingApplyExtension(bool throwInstead)
            {
                _throwInstead = throwInstead;
            }

            public bool Fail { get; set; } = true;

            public string ExtensionId
            {
                get { return "test.failing-apply"; }
            }

            public void ValidateFlowMigration<TStation>(ProjectFlow<TStation> flow, ProjectReferenceMigrationContext context)
            {
            }

            public void ApplyFlowMigration<TStation>(ProjectFlow<TStation> flow, ProjectReferenceMigrationContext context)
            {
                if (!Fail)
                {
                    StationData station = (object)flow.Station as StationData;
                    if (station != null && station.Settings != null)
                    {
                        station.Settings.Datum = "applied";
                    }

                    return;
                }

                StationData failingStation = (object)flow.Station as StationData;
                if (failingStation != null && failingStation.Settings != null)
                {
                    failingStation.Settings.Datum = "部分污染";
                }

                if (_throwInstead)
                {
                    throw new InvalidOperationException("模拟扩展应用阶段异常");
                }

                context.AddError("TEST_APPLY_FAILED", "模拟扩展应用阶段报错");
            }

            public void CollectFlowReferences<TStation>(ProjectFlow<TStation> flow, string targetNodeId, ProjectReferenceCollectionContext context)
            {
            }
        }

        private sealed class ThrowingDisposable : IDisposable
        {
            public int DisposeAttempts { get; private set; }

            public void Dispose()
            {
                DisposeAttempts++;
                throw new InvalidOperationException("模拟资源释放异常");
            }
        }

        private sealed class InlineHandler : IFlowNodeHandler
        {
            private readonly Func<FlowNodeExecutionRequest, OperationResult> _action;

            public InlineHandler(string toolTypeId, Func<FlowNodeExecutionRequest, OperationResult> action)
            {
                ToolTypeId = toolTypeId;
                _action = action;
            }

            public string ToolTypeId { get; }

            public Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct)
            {
                return Task.FromResult(_action(request));
            }
        }
    }
}
