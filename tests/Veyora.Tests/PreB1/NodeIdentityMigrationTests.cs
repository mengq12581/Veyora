using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Tests.Platform;

namespace Veyora.Tests.PreB1
{
    /// <summary>
    /// Pre-B1 2B：旧 v1/v2 到节点 ID 模式（schemaVersion 3）的确定性迁移、来源版本与升级另存规则、
    /// 重名/重复 ID/未知扩展/未知工具处理，以及结构化引用改写（禁止全局文本替换）。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class NodeIdentityMigrationTests
    {
        [TestMethod]
        public void LegacyV2_Upgrade_MigratesLinksExpressionsNestedBlocksAndUnknownSectionsDeterministically()
        {
            ProjectDocument<JObject> legacy = BuildLegacyDocument();
            string legacyJson = ProjectJson.Write(legacy);
            Assert.AreEqual(2, legacy.SchemaVersion);

            ProjectDocument<JObject> first = ProjectJson.Read<JObject>(legacyJson);
            Assert.AreEqual(2, first.SourceSchemaVersion);
            Assert.AreEqual(2, first.SchemaVersion);

            ProjectIdentityMigrationReport report = ProjectIdentityMigration.Upgrade(first);
            Assert.AreEqual(3, first.SchemaVersion);
            Assert.AreEqual(2, first.SourceSchemaVersion, "升级不得丢失源版本号");
            Assert.AreEqual(11, report.NodesAssigned);

            ProjectFlow<JObject> flow = first.Flows.Single();
            Dictionary<string, ProjectNode> byName = FlowNodeIdentity.WalkNodes(flow.Nodes).ToDictionary(node => node.Name);
            Assert.AreEqual("n_0001", byName["图像采集0"].Id);
            Assert.AreEqual("n_0002", byName["模板匹配0"].Id);
            Assert.AreEqual("n_0003", byName["亮度检查0"].Id);
            Assert.AreEqual("n_0004", byName["数据计算0"].Id);
            Assert.AreEqual("n_0005", byName["变量赋值0"].Id);
            Assert.AreEqual("n_0006", byName["条件0"].Id);
            Assert.AreEqual("n_0007", byName["内层计算0"].Id);
            Assert.AreEqual("n_0008", byName["否则延时0"].Id);
            Assert.AreEqual("n_0009", byName["循环0"].Id);
            Assert.AreEqual("n_0010", byName["循环赋值0"].Id);
            Assert.AreEqual("n_0011", byName["外部工具0"].Id);

            ProjectNode matching = byName["模板匹配0"];
            Assert.AreEqual("@n_0001:Image", (string)matching.Parameters["mImages"]);
            Assert.AreEqual("数据链接", (string)matching.Parameters["mLinkRoi"]);
            Assert.IsNotNull(((JObject)matching.Parameters["mRoiList"])["模板匹配0Search"], "节点局部 ROI 键保持不变");
            Assert.IsNotNull(((JObject)matching.Parameters["mRoiList"])["模板匹配0Templet"]);

            ProjectNode compute = byName["数据计算0"];
            Assert.AreEqual("@n_0003:Mean + 1.5 * Max(@n_0001:Width, 2)", (string)compute.Parameters["expression"]);
            Assert.AreEqual("结果", (string)compute.Parameters["output"]);

            ProjectNode assign = byName["变量赋值0"];
            Assert.AreEqual("@n_0003:Max", (string)assign.Parameters["value"]);
            Assert.AreEqual("文本", (string)assign.Parameters["target"], "非引用字段不得被误改写");
            Assert.AreEqual("亮度检查0:Mean + 图像采集0:Width", (string)assign.Parameters["note"], "未知扩展参数必须保持原样");

            var condition = (ConditionBlockNode)byName["条件0"];
            Assert.AreEqual("@n_0003:Mean", (string)condition.Parameters["mFuncStr1"]);
            Assert.AreEqual("大于", (string)condition.Parameters["mFuncType1"]);
            Assert.AreEqual("10", (string)condition.Parameters["mFuncData1"], "字面量操作数保持原样");
            Assert.AreEqual("@n_0003:Max", (string)condition.Parameters["mFuncStr2"]);
            Assert.AreEqual("@n_0003:Mean - 1", (string)condition.Then.Single().Parameters["expression"]);

            var loop = (LoopBlockNode)byName["循环0"];
            Assert.AreEqual("1", (string)loop.Parameters["mStarStr"]);
            Assert.AreEqual("3", (string)loop.Parameters["mOverStr"]);
            Assert.AreEqual("@n_0009:Index", (string)loop.Body.Single().Parameters["value"]);
            JArray legacyOperations = (JArray)loop.Body.Single().Parameters["mChar_Info"];
            Assert.AreEqual("@n_0003:Mean", (string)legacyOperations[0]["Link1"]);
            Assert.AreEqual("@n_0001:Width", (string)legacyOperations[0]["Link2"]);
            Assert.AreEqual("乘", (string)legacyOperations[0]["CharType"]);

            ProjectNode unknownTool = byName["外部工具0"];
            Assert.AreEqual("Acme.UnknownTool", unknownTool.ToolTypeId);
            Assert.AreEqual("图像采集0:Image", (string)unknownTool.Parameters["ref"], "未知工具参数不得按内建 schema 改写");
            Assert.AreEqual("模板匹配0", (string)unknownTool.Parameters["note"]);

            Assert.IsTrue(JToken.DeepEquals(new JObject { ["enabled"] = true, ["nested"] = new JArray(1, 2) },
                first.Extensions["acme.unknown-extension"]));
            Assert.IsTrue(JToken.DeepEquals(new JObject { ["reserved"] = "保留" }, first.Hmi));

            string firstJson = ProjectJson.Write(first);
            StringAssert.Contains(firstJson, "\"schemaVersion\": 3");
            StringAssert.Contains(firstJson, "\"id\": \"n_0001\"");
            Assert.IsFalse(firstJson.Contains("\"mImages\": \"图像采集0:Image\""), "内建工具的旧名称链接必须迁移为 ID 引用");

            ProjectDocument<JObject> reopened = ProjectJson.Read<JObject>(firstJson);
            Assert.AreEqual(3, reopened.SourceSchemaVersion);
            Assert.AreEqual(3, reopened.SchemaVersion);
            Assert.AreEqual(firstJson, ProjectJson.Write(reopened), "v3 保存复开必须逐字节稳定");
            Assert.AreEqual(ProjectJson.Write(first), ProjectJson.Write(reopened));

            ProjectDocument<JObject> secondPass = ProjectJson.Read<JObject>(legacyJson);
            ProjectIdentityMigration.Upgrade(secondPass);
            Assert.AreEqual(firstJson, ProjectJson.Write(secondPass), "同一输入两次升级必须产生相同 ID 与文本");
        }

        [TestMethod]
        public void Upgrade_RewritesExpressionsTokenWise_WithoutGlobalReplacement()
        {
            var flow = new ProjectFlow<JObject> { Name = "表达式" };
            flow.Nodes.Add(Node(ToolTypeIds.Camera, "A"));
            flow.Nodes.Add(Node(ToolTypeIds.Camera, "A1"));
            flow.Nodes.Add(Node(ToolTypeIds.DataCompute, "计算0", new JObject
            {
                ["expression"] = "Abs(A:Width) + A1:Width + base + \"A:Width\" + 'literal-text'"
            }));
            flow.Nodes.Add(Node(ToolTypeIds.Assign, "赋值0", new JObject
            {
                ["target"] = "A",
                ["value"] = "$base"
            }));
            var document = new ProjectDocument<JObject>();
            document.Flows.Add(flow);

            ProjectDocument<JObject> parsed = ProjectJson.Read<JObject>(ProjectJson.Write(document));
            ProjectIdentityMigration.Upgrade(parsed);

            Dictionary<string, ProjectNode> byName = FlowNodeIdentity.WalkNodes(parsed.Flows.Single().Nodes).ToDictionary(node => node.Name);
            string idA = byName["A"].Id;
            string idA1 = byName["A1"].Id;
            Assert.AreEqual("Abs(@" + idA + ":Width) + @" + idA1 + ":Width + base + \"@" + idA + ":Width\" + 'literal-text'",
                (string)byName["计算0"].Parameters["expression"]);
            Assert.AreEqual("$base", (string)byName["赋值0"].Parameters["value"]);
            Assert.AreEqual("A", (string)byName["赋值0"].Parameters["target"]);

            ProjectDocument<JObject> reopened = ProjectJson.Read<JObject>(ProjectJson.Write(parsed));
            Assert.AreEqual(ProjectJson.Write(parsed), ProjectJson.Write(reopened));
        }

        [TestMethod]
        public void V1AndV2Files_UpgradeSaveAsRules_AndOriginalsStayByteIdentical()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("preb1-save-as");
            try
            {
                const string v1 = @"{
  ""schemaVersion"": 1,
  ""Flows"": [
    {
      ""Name"": ""旧流程"",
      ""Variables"": { ""Numbers"": {}, ""Integers"": {}, ""Flags"": {}, ""Text"": {} },
      ""Nodes"": [
        { ""Kind"": ""Camera"", ""Name"": ""采集0"", ""IsEnabled"": true, ""Parameters"": { ""mImageSource"": ""指定图像"" } },
        { ""Kind"": ""DataCompute"", ""Name"": ""计算0"", ""IsEnabled"": true, ""Parameters"": { ""expression"": ""采集0:Width + 1"" } }
      ]
    }
  ]
}";
                string v1Path = Path.Combine(workDirectory, "legacy-v1.rvproj.json");
                File.WriteAllText(v1Path, v1, new UTF8Encoding(false));
                byte[] v1Before = File.ReadAllBytes(v1Path);

                ProjectDocument<JObject> fromV1 = ProjectJson.ReadFile<JObject>(v1Path);
                Assert.AreEqual(1, fromV1.SourceSchemaVersion);
                Assert.AreEqual(2, fromV1.SchemaVersion);
                Assert.AreEqual(Path.GetFullPath(v1Path), fromV1.SourcePath);
                Assert.ThrowsException<ProjectSaveRequiresSaveAsException>(
                    () => ProjectJson.WriteFile(v1Path, fromV1));
                CollectionAssert.AreEqual(v1Before, File.ReadAllBytes(v1Path), "v1 原件不得被覆盖");

                ProjectIdentityMigration.Upgrade(fromV1);
                Assert.AreEqual(3, fromV1.SchemaVersion);
                Assert.AreEqual(1, fromV1.SourceSchemaVersion);
                Assert.ThrowsException<ProjectSaveRequiresSaveAsException>(
                    () => ProjectJson.WriteFile(v1Path, fromV1));
                CollectionAssert.AreEqual(v1Before, File.ReadAllBytes(v1Path));

                string upgradedPath = Path.Combine(workDirectory, "legacy-v1-upgraded.rvproj.json");
                ProjectJson.WriteFile(upgradedPath, fromV1);
                CollectionAssert.AreEqual(v1Before, File.ReadAllBytes(v1Path), "另存不得改动 v1 原件");
                string upgradedText = File.ReadAllText(upgradedPath);
                StringAssert.Contains(upgradedText, "\"schemaVersion\": 3");
                StringAssert.Contains(upgradedText, "\"id\": \"n_0001\"");
                StringAssert.Contains(upgradedText, "@n_0001:Width");

                ProjectDocument<JObject> reopened = ProjectJson.ReadFile<JObject>(upgradedPath);
                Assert.AreEqual(3, reopened.SourceSchemaVersion);
                Assert.AreEqual(3, reopened.SchemaVersion);
                Assert.AreEqual(upgradedText, ProjectJson.Write(reopened));
                reopened.Flows.Single().Name = "改名后流程";
                ProjectJson.WriteFile(upgradedPath, reopened);
                Assert.AreEqual("改名后流程", ProjectJson.ReadFile<JObject>(upgradedPath).Flows.Single().Name,
                    "v3 来源允许原地正常保存");

                ProjectDocument<JObject> legacyV2 = BuildLegacyDocument();
                string v2Path = Path.Combine(workDirectory, "legacy-v2.rvproj.json");
                ProjectJson.WriteFile(v2Path, legacyV2);
                byte[] v2Before = File.ReadAllBytes(v2Path);
                ProjectDocument<JObject> fromV2 = ProjectJson.ReadFile<JObject>(v2Path);
                Assert.AreEqual(2, fromV2.SourceSchemaVersion);
                ProjectIdentityMigration.Upgrade(fromV2);
                Assert.ThrowsException<ProjectSaveRequiresSaveAsException>(
                    () => ProjectJson.WriteFile(v2Path, fromV2));
                CollectionAssert.AreEqual(v2Before, File.ReadAllBytes(v2Path), "v2 升级必须另存，不得覆盖原件");
                string v3Path = Path.Combine(workDirectory, "legacy-v2-upgraded.rvproj.json");
                ProjectJson.WriteFile(v3Path, fromV2);
                CollectionAssert.AreEqual(v2Before, File.ReadAllBytes(v2Path));
                Assert.AreEqual(3, ProjectJson.ReadFile<JObject>(v3Path).SourceSchemaVersion);
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void FiveLegacyBaselineProjects_UpgradeDeterministically_AndOriginalsStayUntouched()
        {
            string[] projectNames = { "6418-demo", "6418-multi", "6418-products", "6418-双件模拟验收", "carrier-54" };
            string workDirectory = PlatformTestKit.CreateTempDirectory("preb1-five-upgrade");
            try
            {
                foreach (string name in projectNames)
                {
                    string sourcePath = Path.Combine(PlatformTestKit.ResolveBaselineRoot(), "migrated-rvproj", name + ".rvproj.json");
                    byte[] before = File.ReadAllBytes(sourcePath);
                    string beforeHash = Sha256(before);

                    ProjectDocument<JObject> document = ProjectJson.ReadFile<JObject>(sourcePath);
                    Assert.AreEqual(1, document.SourceSchemaVersion, name);
                    ProjectIdentityMigrationReport report = ProjectIdentityMigration.Upgrade(document);
                    Assert.AreEqual(3, document.SchemaVersion, name);
                    Assert.AreEqual(19, report.NodesAssigned, name);

                    string outputPath = Path.Combine(workDirectory, name + ".v3.rvproj.json");
                    ProjectJson.WriteFile(outputPath, document);
                    ProjectDocument<JObject> reopened = ProjectJson.ReadFile<JObject>(outputPath);
                    Assert.AreEqual(ProjectJson.Write(document), ProjectJson.Write(reopened), name + " 升级保存复开必须稳定");

                    HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
                    foreach (ProjectNode node in FlowNodeIdentity.WalkNodes(reopened.Flows.Single().Nodes))
                    {
                        Assert.IsTrue(NodeIds.IsValid(node.Id), name + " 节点 " + node.Name + " 缺少合法 ID");
                        Assert.IsTrue(ids.Add(node.Id), name + " 节点 ID 重复：" + node.Id);
                        string parameters = node.Parameters.ToString(Newtonsoft.Json.Formatting.None);
                        if (node.ToolTypeId != ToolTypeIds.Condition && node.ToolTypeId != ToolTypeIds.DataCompute)
                        {
                            Assert.IsFalse(parameters.Contains("\"图像采集0:") || parameters.Contains("\"位置修正0:"),
                                name + " 节点 " + node.Name + " 仍残留旧名称链接");
                        }
                    }

                    Assert.AreEqual(beforeHash, Sha256(File.ReadAllBytes(sourcePath)), name + " 原件不得被改动");
                }
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void V3Validation_RejectsDuplicateIdsDuplicateNamesAndPartialOrInvalidIds()
        {
            string[] invalidV3 =
            {
                // 缺失 id
                "{\"schemaVersion\":3,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"ToolTypeId\":\"Delay\",\"Name\":\"n\",\"Parameters\":{}}]}]}",
                // 非法 id
                "{\"schemaVersion\":3,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"id\":\"1bad\",\"ToolTypeId\":\"Delay\",\"Name\":\"n\",\"Parameters\":{}}]}]}",
                "{\"schemaVersion\":3,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"id\":\"n-1\",\"ToolTypeId\":\"Delay\",\"Name\":\"n\",\"Parameters\":{}}]}]}",
                "{\"schemaVersion\":3,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"id\":\"@n_1\",\"ToolTypeId\":\"Delay\",\"Name\":\"n\",\"Parameters\":{}}]}]}",
                // 部分节点无 id
                "{\"schemaVersion\":3,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"id\":\"n_1\",\"ToolTypeId\":\"Delay\",\"Name\":\"a\",\"Parameters\":{}},{\"ToolTypeId\":\"Delay\",\"Name\":\"b\",\"Parameters\":{}}]}]}",
                // 同流程重复 id
                "{\"schemaVersion\":3,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"id\":\"n_1\",\"ToolTypeId\":\"Delay\",\"Name\":\"a\",\"Parameters\":{}},{\"id\":\"n_1\",\"ToolTypeId\":\"Delay\",\"Name\":\"b\",\"Parameters\":{}}]}]}",
                // 跨流程重复 id
                "{\"schemaVersion\":3,\"Flows\":[{\"Name\":\"f1\",\"Nodes\":[{\"id\":\"n_1\",\"ToolTypeId\":\"Delay\",\"Name\":\"a\",\"Parameters\":{}}]},{\"Name\":\"f2\",\"Nodes\":[{\"id\":\"n_1\",\"ToolTypeId\":\"Delay\",\"Name\":\"b\",\"Parameters\":{}}]}]}",
                // 同流程重名（顶层与嵌套）
                "{\"schemaVersion\":3,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"id\":\"n_1\",\"ToolTypeId\":\"Delay\",\"Name\":\"同名\",\"Parameters\":{}},{\"id\":\"n_2\",\"ToolTypeId\":\"Delay\",\"Name\":\"同名\",\"Parameters\":{}}]}]}",
                "{\"schemaVersion\":3,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"id\":\"n_1\",\"ToolTypeId\":\"Condition\",\"Name\":\"条件\",\"Parameters\":{},\"Then\":[{\"id\":\"n_2\",\"ToolTypeId\":\"Delay\",\"Name\":\"条件\",\"Parameters\":{}}],\"Else\":[]}]}]}",
                // 显示名与 ID 命名空间冲突
                "{\"schemaVersion\":3,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"id\":\"n_1\",\"ToolTypeId\":\"Delay\",\"Name\":\"@n_2\",\"Parameters\":{}},{\"id\":\"n_2\",\"ToolTypeId\":\"Delay\",\"Name\":\"b\",\"Parameters\":{}}]}]}",
                "{\"schemaVersion\":3,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"id\":\"n_1\",\"ToolTypeId\":\"Delay\",\"Name\":\"n_2\",\"Parameters\":{}},{\"id\":\"n_2\",\"ToolTypeId\":\"Delay\",\"Name\":\"b\",\"Parameters\":{}}]}]}",
                // v2 非法携带节点 id
                "{\"schemaVersion\":2,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"id\":\"n_1\",\"ToolTypeId\":\"Delay\",\"Name\":\"n\",\"Parameters\":{}}]}]}"
            };

            foreach (string json in invalidV3)
            {
                Assert.ThrowsException<InvalidDataException>(() => ProjectJson.Read<JObject>(json), json);
            }

            // 同流程重名在旧 v2 也必须显式拒绝（不得静默同名覆盖）
            const string legacyDuplicate = "{\"schemaVersion\":2,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"ToolTypeId\":\"Delay\",\"Name\":\"同名\",\"Parameters\":{}},{\"ToolTypeId\":\"Delay\",\"Name\":\"同名\",\"Parameters\":{}}]}]}";
            Assert.ThrowsException<InvalidDataException>(() => ProjectJson.Read<JObject>(legacyDuplicate));

            // 不同流程允许显示名相同（ID 仍须全工程唯一）
            const string crossFlowNames = "{\"schemaVersion\":3,\"Flows\":[{\"Name\":\"f1\",\"Nodes\":[{\"id\":\"n_1\",\"ToolTypeId\":\"Delay\",\"Name\":\"同名\",\"Parameters\":{}}]},{\"Name\":\"f2\",\"Nodes\":[{\"id\":\"n_2\",\"ToolTypeId\":\"Delay\",\"Name\":\"同名\",\"Parameters\":{}}]}]}";
            ProjectDocument<JObject> valid = ProjectJson.Read<JObject>(crossFlowNames);
            Assert.AreEqual(2, valid.Flows.Count);
            Assert.AreEqual(crossFlowNames.Length > 0 ? ProjectJson.Write(valid) : string.Empty,
                ProjectJson.Write(ProjectJson.Read<JObject>(ProjectJson.Write(valid))));

            // 构造非法对象写侧同样拒绝
            ProjectDocument<JObject> document = ProjectJson.Read<JObject>(crossFlowNames);
            document.Flows[1].Nodes[0].Id = "n_1";
            Assert.ThrowsException<InvalidDataException>(() => ProjectJson.Write(document));
        }

        [TestMethod]
        public void Upgrade_UnresolvedOrAmbiguousLegacyReferences_FailExplicitlyWithoutPartialMutation()
        {
            var unresolvedFlow = new ProjectFlow<JObject> { Name = "未解析" };
            unresolvedFlow.Nodes.Add(Node(ToolTypeIds.Camera, "采集0"));
            unresolvedFlow.Nodes.Add(Node(ToolTypeIds.Matching, "匹配0", new JObject
            {
                ["mImages"] = "缺失节点:Image"
            }));
            var unresolved = new ProjectDocument<JObject>();
            unresolved.Flows.Add(unresolvedFlow);
            string before = ProjectJson.Write(unresolved);
            InvalidDataException unresolvedError = Assert.ThrowsException<InvalidDataException>(
                () => ProjectIdentityMigration.Upgrade(unresolved));
            StringAssert.Contains(unresolvedError.Message, "缺失节点");
            Assert.AreEqual(2, unresolved.SchemaVersion);
            Assert.IsNull(unresolvedFlow.Nodes[0].Id);
            Assert.IsNull(unresolvedFlow.Nodes[1].Id);
            Assert.AreEqual("缺失节点:Image", (string)unresolvedFlow.Nodes[1].Parameters["mImages"]);
            Assert.AreEqual(before, ProjectJson.Write(unresolved), "迁移失败不得留下部分修改");

            var duplicateFlow = new ProjectFlow<JObject> { Name = "歧义" };
            duplicateFlow.Nodes.Add(Node(ToolTypeIds.Camera, "同名"));
            duplicateFlow.Nodes.Add(Node(ToolTypeIds.DataCompute, "同名", new JObject { ["expression"] = "同名:Width" }));
            var duplicate = new ProjectDocument<JObject>();
            duplicate.Flows.Add(duplicateFlow);
            InvalidDataException duplicateError = Assert.ThrowsException<InvalidDataException>(
                () => ProjectIdentityMigration.Upgrade(duplicate));
            StringAssert.Contains(duplicateError.Message, "重名");
            Assert.IsNull(duplicateFlow.Nodes[0].Id);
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

        private static ProjectDocument<JObject> BuildLegacyDocument()
        {
            var flow = new ProjectFlow<JObject> { Name = "迁移流程" };
            flow.Nodes.Add(Node(ToolTypeIds.Camera, "图像采集0", new JObject
            {
                ["mImageSource"] = "指定图像",
                ["mLikeDistCal"] = "数据链接"
            }));
            flow.Nodes.Add(Node(ToolTypeIds.Matching, "模板匹配0", new JObject
            {
                ["mImages"] = "图像采集0:Image",
                ["mLinkRoi"] = "数据链接",
                ["mRoiList"] = new JObject
                {
                    ["模板匹配0Search"] = new JObject { ["row1"] = 0.0, ["col1"] = 0.0, ["row2"] = 10.0, ["col2"] = 10.0 },
                    ["模板匹配0Templet"] = new JObject { ["row1"] = 1.0, ["col1"] = 1.0, ["row2"] = 9.0, ["col2"] = 9.0 }
                }
            }));
            flow.Nodes.Add(Node(ToolTypeIds.LumaCheck, "亮度检查0", new JObject
            {
                ["mImages"] = "模板匹配0:Image",
                ["mRoi"] = "图像采集0:Image"
            }));
            flow.Nodes.Add(Node(ToolTypeIds.DataCompute, "数据计算0", new JObject
            {
                ["expression"] = "亮度检查0:Mean + 1.5 * Max(图像采集0:Width, 2)",
                ["output"] = "结果"
            }));
            flow.Nodes.Add(Node(ToolTypeIds.Assign, "变量赋值0", new JObject
            {
                ["target"] = "文本",
                ["value"] = "亮度检查0:Max",
                ["note"] = "亮度检查0:Mean + 图像采集0:Width"
            }));
            var condition = new ConditionBlockNode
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
            };
            condition.Then.Add(Node(ToolTypeIds.DataCompute, "内层计算0", new JObject
            {
                ["expression"] = "亮度检查0:Mean - 1"
            }));
            condition.Else.Add(Node(ToolTypeIds.Delay, "否则延时0", new JObject { ["durationMs"] = 0 }));
            flow.Nodes.Add(condition);
            var loop = new LoopBlockNode
            {
                Name = "循环0",
                Parameters = new JObject
                {
                    ["mForMode"] = 0,
                    ["mStarStr"] = "1",
                    ["mOverStr"] = "3"
                }
            };
            loop.Body.Add(Node(ToolTypeIds.Assign, "循环赋值0", new JObject
            {
                ["target"] = "idx",
                ["value"] = "循环0:Index",
                ["mChar_Info"] = new JArray
                {
                    new JObject { ["Link1"] = "亮度检查0:Mean", ["Link2"] = "图像采集0:Width", ["CharType"] = "乘" }
                }
            }));
            flow.Nodes.Add(loop);
            flow.Nodes.Add(Node("Acme.UnknownTool", "外部工具0", new JObject
            {
                ["ref"] = "图像采集0:Image",
                ["note"] = "模板匹配0"
            }));

            var document = new ProjectDocument<JObject>
            {
                Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
                {
                    ["acme.unknown-extension"] = new JObject { ["enabled"] = true, ["nested"] = new JArray(1, 2) }
                },
                Hmi = new JObject { ["reserved"] = "保留" }
            };
            document.Flows.Add(flow);
            return document;
        }

        private static string Sha256(byte[] content)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(content));
            }
        }
    }
}
