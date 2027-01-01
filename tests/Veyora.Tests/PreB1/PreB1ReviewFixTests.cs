using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Core.Contracts;
using Veyora.Flow;
using Veyora.Station6418.Domain;
using Veyora.Station6418.Domain.FlowAdapters;

namespace Veyora.Tests.PreB1
{
    /// <summary>
    /// Pre-B1 盲审修复回归（行为类）：覆盖 P1-1/P1-2 与 P2-5～P2-9，外加删除/改名/布局/跳过分支/6418 同名重建场景。
    /// 所有断言均先于修复在独立过程目录确认红灯，不削弱任何既有断言。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class PreB1ReviewFixTests
    {
        [TestMethod]
        public void DeleteNestedSubtree_ReportsDescendantReferences_AndExtensionScansBeforeRemovalWithTargetName()
        {
            ProjectDocument<JObject> document = BuildUpgradedReferenceDocument();
            ProjectFlow<JObject> flow = document.Flows.Single();
            Dictionary<string, ProjectNode> byName = FlowNodeIdentity.WalkNodes(flow.Nodes).ToDictionary(node => node.Name);
            ProjectNode condition = byName["条件A"];
            ProjectNode innerCompute = byName["内层计算A"];
            ProjectNode innerAssign = byName["内层赋值A"];
            ProjectNode loopCompute = byName["循环计算A"];

            NodeDeleteResult nested = NodeReferenceService.DeleteNode(flow, condition.Id);
            CollectionAssert.Contains(nested.RemovedNodeIds.ToList(), innerCompute.Id);
            CollectionAssert.Contains(nested.RemovedNodeIds.ToList(), innerAssign.Id);
            Assert.IsTrue(
                nested.AffectedReferences.Any(item => item.SourceNodeId == loopCompute.Id
                    && item.TargetNodeId == innerCompute.Id
                    && item.ParameterPath == "Parameters.expression"),
                "删除嵌套子树必须报告剩余节点指向被删子孙节点的引用（循环计算A -> 内层计算A）");

            // 扩展扫描必须在删除前执行，并能解析被删节点显示名；嵌套子节点的工站引用同样需要报告。
            ProjectDocument<StationData> stationDocument = BuildUpgradedStationDocumentWithNestedReference();
            ProjectFlow<StationData> stationFlow = stationDocument.Flows.Single();
            ProjectNode nestedCondition = FlowNodeIdentity.WalkNodes(stationFlow.Nodes).Single(node => node.Name == "条件根");
            ProjectNode nestedCircle = FlowNodeIdentity.WalkNodes(stationFlow.Nodes).Single(node => node.Name == "内层测圆0");
            Assert.AreEqual(nestedCircle.Id, stationFlow.Station.Settings.Datum);

            NodeDeleteResult stationDelete = NodeReferenceService.DeleteNode(
                stationDocument, stationFlow, nestedCondition.Id, new[] { new Station6418ProjectReferenceExtension() });
            NodeReferenceOccurrence datumOccurrence = stationDelete.AffectedReferences
                .FirstOrDefault(item => item.ParameterPath == "Station.Settings.Datum");
            Assert.IsNotNull(datumOccurrence, "删除嵌套子树必须报告工站设置指向被删子孙节点的引用");
            Assert.AreEqual(nestedCircle.Id, datumOccurrence.TargetNodeId);
            Assert.AreEqual(innerComputeNameForNestedStation(), datumOccurrence.TargetNodeName,
                "扩展扫描在删除前执行时必须能解析被删节点显示名");
        }

        [TestMethod]
        public void RenameConflictWithNodeId_FailsAtomicallyWithoutChangingNameOrRoiKeys()
        {
            ProjectDocument<JObject> document = BuildUpgradedReferenceDocument();
            ProjectFlow<JObject> flow = document.Flows.Single();
            Dictionary<string, ProjectNode> byName = FlowNodeIdentity.WalkNodes(flow.Nodes).ToDictionary(node => node.Name);
            ProjectNode matching = byName["匹配A"];
            ProjectNode source = byName["源A"];
            string originalName = matching.Name;
            JObject originalRois = (JObject)matching.Parameters["mRoiList"];
            List<string> originalKeys = originalRois.Properties().Select(property => property.Name).ToList();

            InvalidOperationException conflict = Assert.ThrowsException<InvalidOperationException>(
                () => NodeReferenceService.RenameNode(flow, matching.Id, source.Id));
            StringAssert.Contains(conflict.Message, source.Id);

            Assert.AreEqual(originalName, matching.Name, "改名冲突失败后节点显示名必须保持原值");
            CollectionAssert.AreEqual(originalKeys, originalRois.Properties().Select(property => property.Name).ToList(),
                "改名冲突失败后节点局部 ROI 键必须保持原样");
            Assert.IsTrue(((JObject)matching.Parameters["mRoiList"]).Property("匹配ASearch") != null);
            Assert.IsNull(((JObject)matching.Parameters["mRoiList"]).Property(source.Id + "Search"));
            Assert.AreEqual(matching.Id, FlowNodeIdentity.Attach(flow).Nodes.Single(node => node.Id == matching.Id).Id,
                "失败后流程身份快照必须仍可正常重建");

            InvalidOperationException selfId = Assert.ThrowsException<InvalidOperationException>(
                () => NodeReferenceService.RenameNode(flow, matching.Id, matching.Id));
            StringAssert.Contains(selfId.Message, matching.Id);
            Assert.AreEqual(originalName, matching.Name);
            CollectionAssert.AreEqual(originalKeys, originalRois.Properties().Select(property => property.Name).ToList());

            // 合法改名仍工作，避免过度限制。
            NodeReferenceService.RenameNode(flow, matching.Id, "匹配B");
            Assert.AreEqual("匹配B", matching.Name);
            Assert.IsNotNull(((JObject)matching.Parameters["mRoiList"]).Property("匹配BSearch"));
            Assert.IsNull(((JObject)matching.Parameters["mRoiList"]).Property("匹配ASearch"));
        }

        [TestMethod]
        public void UnknownToolRoiKeysRemainUntouched_AndMatchingRoisKeyIsRenamedAndCopied()
        {
            ProjectDocument<JObject> document = BuildUpgradedUnknownToolAndRoisDocument();
            ProjectFlow<JObject> flow = document.Flows.Single();
            Dictionary<string, ProjectNode> byName = FlowNodeIdentity.WalkNodes(flow.Nodes).ToDictionary(node => node.Name);
            ProjectNode unknown = byName["未知工具"];
            ProjectNode matching = byName["匹配Rois"];

            NodeReferenceService.RenameNode(flow, unknown.Id, "改名工具");
            JObject unknownRois = (JObject)unknown.Parameters["mRoiList"];
            Assert.IsNotNull(unknownRois.Property("未知工具Search"), "未知工具 mRoiList 键不得被改名误改");
            Assert.IsNotNull(unknownRois.Property("未知工具Templet"));
            Assert.IsNull(unknownRois.Property("改名工具Search"));
            JObject unknownRoisAlias = (JObject)unknown.Parameters["rois"];
            Assert.IsNotNull(unknownRoisAlias.Property("未知工具Search"));

            NodeCopyResult unknownCopy = NodeReferenceService.CopyNode(flow, unknown.Id);
            JObject copiedUnknownRois = (JObject)unknownCopy.Node.Parameters["mRoiList"];
            Assert.IsNotNull(copiedUnknownRois.Property("未知工具Search"), "复制未知工具不得改写其 ROI 键");
            Assert.IsNull(copiedUnknownRois.Property(unknownCopy.Node.Name + "Search"));

            NodeReferenceService.RenameNode(flow, matching.Id, "匹配Rois改名");
            JObject rois = (JObject)matching.Parameters["rois"];
            Assert.IsNotNull(rois.Property("匹配Rois改名Search"), "Matching 使用 rois 键时改名必须更新节点局部键");
            Assert.IsNotNull(rois.Property("匹配Rois改名Templet"));
            Assert.IsNull(rois.Property("匹配RoisSearch"));

            NodeCopyResult roisCopy = NodeReferenceService.CopyNode(flow, matching.Id);
            JObject copiedRois = (JObject)roisCopy.Node.Parameters["rois"];
            Assert.IsNotNull(copiedRois.Property(roisCopy.Node.Name + "Search"), "复制 Matching 的 rois 键必须按新显示名生成键");
            Assert.IsNull(copiedRois.Property("匹配Rois改名Search"));
        }

        [TestMethod]
        public void Station6418NodeMap_InIdModeUsesOnlyNodeIds_AndLegacyNamesRemainCompatible()
        {
            Type judgeType = typeof(StationData).Assembly.GetType("Veyora.Station6418.Domain.Inspection.ScrewJudgeService", true);
            MethodInfo buildMap = judgeType.GetMethod("BuildUpstreamNodeMap", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(buildMap);

            var idModeFlow = new ProjectFlow<StationData> { Name = "ID模式" };
            idModeFlow.Nodes.Add(Node(ToolTypeIds.Camera, "旧显示名", "n_0001"));
            idModeFlow.Nodes.Add(Node(ToolTypeIds.Camera, "n_0002", "n_0050"));
            idModeFlow.Nodes.Add(Node(ToolTypeIds.Delay, "另一节点", "n_0003"));

            var idMap = (Dictionary<string, ProjectNode>)buildMap.Invoke(null, new object[] { idModeFlow });
            Assert.IsNotNull(idMap);
            Assert.IsTrue(idMap.ContainsKey("n_0001") && idMap.ContainsKey("@n_0001"));
            Assert.IsTrue(idMap.ContainsKey("n_0050") && idMap.ContainsKey("@n_0050"));
            Assert.IsTrue(idMap.ContainsKey("n_0003") && idMap.ContainsKey("@n_0003"));
            Assert.AreEqual("旧显示名", idMap["n_0001"].Name);
            Assert.IsFalse(idMap.ContainsKey("旧显示名"), "v3 节点映射不得混入显示名键");
            Assert.IsFalse(idMap.ContainsKey("n_0002"), "显示名恰为旧 ID 的新节点不得以显示名键占用旧 ID");
            Assert.IsFalse(idMap.ContainsKey("另一节点"));
            Assert.AreEqual("n_0050", idMap["@n_0050"].Id);

            var legacyFlow = new ProjectFlow<StationData> { Name = "legacy模式" };
            legacyFlow.Nodes.Add(Node(ToolTypeIds.Camera, "采集0", null));
            legacyFlow.Nodes.Add(Node(ToolTypeIds.Camera, "采集1", null));
            var legacyMap = (Dictionary<string, ProjectNode>)buildMap.Invoke(null, new object[] { legacyFlow });
            Assert.IsTrue(legacyMap.ContainsKey("采集0") && legacyMap.ContainsKey("采集1"), "legacy 无 ID 流程必须保留名称索引兼容");
        }

        [TestMethod]
        public async Task LoopConditionSkippedBranch_ClearsPreviousIterationBusPortsAndDescendants()
        {
            const string legacy = @"{
  ""schemaVersion"": 2,
  ""Flows"": [
    {
      ""Name"": ""跳过清理"",
      ""Variables"": { ""Numbers"": {}, ""Integers"": {}, ""Flags"": {}, ""Text"": {} },
      ""Nodes"": [
        {
          ""ToolTypeId"": ""Loop"",
          ""Name"": ""循环"",
          ""IsEnabled"": true,
          ""Parameters"": { ""mForMode"": 0, ""mStarStr"": ""1"", ""mOverStr"": ""2"", ""maxIterations"": 5 },
          ""Body"": [
            {
              ""ToolTypeId"": ""Condition"",
              ""Name"": ""外层分支"",
              ""IsEnabled"": true,
              ""Parameters"": { ""mFuncStr1"": ""循环:Index"", ""mFuncType1"": ""小于"", ""mFuncData1"": ""2"" },
              ""Then"": [
                {
                  ""ToolTypeId"": ""Condition"",
                  ""Name"": ""内层分支"",
                  ""IsEnabled"": true,
                  ""Parameters"": { ""mFuncStr1"": ""循环:Index"", ""mFuncType1"": ""大于"", ""mFuncData1"": ""0"" },
                  ""Then"": [
                    { ""ToolTypeId"": ""DataCompute"", ""Name"": ""旧值节点"", ""IsEnabled"": true, ""Parameters"": { ""expression"": ""7"", ""output"": ""old"" } }
                  ],
                  ""Else"": []
                }
              ],
              ""Else"": []
            }
          ]
        }
      ]
    }
  ]
}";
            ProjectDocument<JObject> document = ProjectJson.Read<JObject>(legacy);
            ProjectIdentityMigration.Upgrade(document);
            ProjectFlow<JObject> flow = document.Flows.Single();
            Dictionary<string, ProjectNode> byName = FlowNodeIdentity.WalkNodes(flow.Nodes).ToDictionary(node => node.Name);
            ProjectNode outer = byName["外层分支"];
            ProjectNode inner = byName["内层分支"];
            ProjectNode oldValue = byName["旧值节点"];

            using (var executor = new FlowExecutor(FlowNodeHandlerRegistry.CreateBuiltIn(), null))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, null, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.IsTrue(result.Value.NodeReports.Any(r => r.NodeId == oldValue.Id && r.WasExecuted));
                Assert.IsTrue(result.Value.NodeReports.Any(r => r.NodeId == oldValue.Id && !r.WasExecuted),
                    "第二轮外层条件为假时，Then 子节点应记录为跳过");

                Assert.IsFalse(executor.DataBus.TryGet<double>(oldValue.Id, "Result", out _),
                    "跳过分支后旧值节点上一轮总线端口必须清空（按节点 ID）");
                Assert.IsFalse(executor.DataBus.TryGet<double>("旧值节点", "Result", out _),
                    "跳过分支后旧值节点上一轮总线端口必须清空（按显示名别名）");
                Assert.IsFalse(executor.DataBus.TryGet<bool>(inner.Id, "Result", out _),
                    "跳过分支内嵌套条件的上一轮 Result 同样必须清空");
                Assert.IsTrue(executor.Variables.TryGetNumber("old", out double oldVariable));
                Assert.AreEqual(7.0, oldVariable);
                _ = outer;
            }
        }

        [TestMethod]
        public void LayoutLegacyKeyMigration_HandlesKeySwapChainWithoutFalseConflict()
        {
            // 直接验证布局迁移辅助的置换链：旧键 "n_0002"→"n_0001" 与 "A"→"n_0002" 同时存在时，
            // 第一目标键尚未迁走不得被误判为冲突，应用阶段须先移旧键再写新键。
            Type layoutType = typeof(StudioLayoutService);
            MethodInfo plan = layoutType.GetMethod("PlanLegacyLayoutKeyMigration", BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo apply = layoutType.GetMethod("ApplyLegacyLayoutKeyMigration", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.IsNotNull(plan);
            Assert.IsNotNull(apply);

            var extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
            {
                [StudioLayoutService.ExtensionKey] = new JObject
                {
                    ["version"] = 1,
                    ["flows"] = new JObject
                    {
                        ["置换流程"] = new JObject
                        {
                            ["viewport"] = new JObject { ["offsetX"] = 1.0, ["offsetY"] = 2.0, ["zoom"] = 1.0 },
                            ["nodes"] = new JObject
                            {
                                ["n_0002"] = new JObject { ["x"] = 11.0, ["y"] = 12.0, ["collapsed"] = false },
                                ["A"] = new JObject { ["x"] = 21.0, ["y"] = 22.0, ["collapsed"] = true }
                            }
                        }
                    }
                }
            };
            var maps = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal)
            {
                ["置换流程"] = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["n_0002"] = "n_0001",
                    ["A"] = "n_0002"
                }
            };
            var errors = new List<string>();
            object changes = plan.Invoke(null, new object[] { extensions, maps, errors });
            Assert.IsNotNull(changes);
            Assert.AreEqual(0, errors.Count, "置换链不得误报布局键冲突：" + string.Join(";", errors));
            apply.Invoke(null, new object[] { extensions, changes });

            JObject nodes = (JObject)extensions[StudioLayoutService.ExtensionKey]["flows"]["置换流程"]["nodes"];
            Assert.IsNull(nodes.Property("A"), "旧名称键 A 迁移后不得残留");
            Assert.AreEqual(2, nodes.Properties().Count());
            Assert.AreEqual(11.0, (double)nodes["n_0001"]["x"]);
            Assert.AreEqual(21.0, (double)nodes["n_0002"]["x"]);
            Assert.AreEqual(true, (bool)nodes["n_0002"]["collapsed"]);
        }

        [TestMethod]
        public void BinderValidation_UnattachedV3NodeAndOverrides_DoNotBypassReferenceRules()
        {
            // 未 Attach 的 v3 节点：语法与旧名称引用仍须显式拒绝。
            var unattachedLegacyName = new ProjectNode
            {
                Id = "n_0001",
                ToolTypeId = ToolTypeIds.Matching,
                Name = "未挂接匹配",
                Parameters = new JObject { ["mImages"] = "源:Image" }
            };
            OperationResult legacyNameBound = NodeParameterBinder.BindMatching(unattachedLegacyName, null);
            Assert.IsFalse(legacyNameBound.IsSuccess, "未 Attach 的 v3 节点不得绕过旧名称引用拒绝");
            Assert.AreEqual("PARAM_NODE_REF_NAME_FORBIDDEN", legacyNameBound.ErrorCode);

            var unattachedMalformed = new ProjectNode
            {
                Id = "n_0001",
                ToolTypeId = ToolTypeIds.Matching,
                Name = "未挂接坏引用",
                Parameters = new JObject { ["mImages"] = "@bad-id:Image" }
            };
            OperationResult malformedBound = NodeParameterBinder.BindMatching(unattachedMalformed, null);
            Assert.IsFalse(malformedBound.IsSuccess);
            Assert.AreEqual("PARAM_NODE_REF_INVALID", malformedBound.ErrorCode);

            var unattachedValid = new ProjectNode
            {
                Id = "n_0001",
                ToolTypeId = ToolTypeIds.Matching,
                Name = "未挂接合法引用",
                Parameters = new JObject { ["mImages"] = "@n_0001:Image" }
            };
            OperationResult validBound = NodeParameterBinder.BindMatching(unattachedValid, null);
            Assert.IsTrue(validBound.IsSuccess, "语法合法的 @id:端口 引用在未 Attach 时应通过语法校验：" + validBound.Message);

            // 运行期覆盖注入旧名称引用必须被同规则拒绝。
            const string v3 = @"{
  ""schemaVersion"": 3,
  ""Flows"": [
    {
      ""Name"": ""覆盖注入"",
      ""Nodes"": [
        { ""id"": ""n_0001"", ""ToolTypeId"": ""Camera"", ""Name"": ""源"", ""IsEnabled"": true, ""Parameters"": { ""mImageSource"": ""指定图像"" } },
        { ""id"": ""n_0002"", ""ToolTypeId"": ""Matching"", ""Name"": ""匹配"", ""IsEnabled"": true, ""Parameters"": { ""mImages"": ""@n_0001:Image"" } },
        { ""id"": ""n_0003"", ""ToolTypeId"": ""DataCompute"", ""Name"": ""计算"", ""IsEnabled"": true, ""Parameters"": { ""expression"": ""@n_0001:Width + 1"" } }
      ]
    }
  ]
}";
            ProjectDocument<JObject> document = ProjectJson.Read<JObject>(v3);
            Dictionary<string, ProjectNode> byName = FlowNodeIdentity.WalkNodes(document.Flows.Single().Nodes).ToDictionary(node => node.Name);
            var overrides = new FlowRunOverrides(new Dictionary<string, IReadOnlyDictionary<string, object>>(StringComparer.Ordinal)
            {
                ["匹配"] = new Dictionary<string, object>(StringComparer.Ordinal) { ["mImages"] = "源:Image" },
                ["计算"] = new Dictionary<string, object>(StringComparer.Ordinal) { ["expression"] = "源:Width + 1" }
            });

            OperationResult matchingOverride = NodeParameterBinder.BindMatching(byName["匹配"], overrides);
            Assert.IsFalse(matchingOverride.IsSuccess, "运行覆盖注入旧名称链接必须被拒绝");
            Assert.AreEqual("PARAM_NODE_REF_NAME_FORBIDDEN", matchingOverride.ErrorCode);

            OperationResult computeOverride = NodeParameterBinder.BindDataCompute(byName["计算"], overrides);
            Assert.IsFalse(computeOverride.IsSuccess, "运行覆盖注入旧名称表达式必须被拒绝");
            Assert.AreEqual("PARAM_NODE_REF_NAME_FORBIDDEN", computeOverride.ErrorCode);

            var validOverrides = new FlowRunOverrides(new Dictionary<string, IReadOnlyDictionary<string, object>>(StringComparer.Ordinal)
            {
                ["匹配"] = new Dictionary<string, object>(StringComparer.Ordinal) { ["mImages"] = "@n_0001:Image" },
                ["计算"] = new Dictionary<string, object>(StringComparer.Ordinal) { ["expression"] = "@n_0001:Width + 2" }
            });
            Assert.IsTrue(NodeParameterBinder.BindMatching(byName["匹配"], validOverrides).IsSuccess);
            Assert.IsTrue(NodeParameterBinder.BindDataCompute(byName["计算"], validOverrides).IsSuccess);
        }

        private static string innerComputeNameForNestedStation()
        {
            return "内层测圆0";
        }

        private static ProjectNode Node(string toolTypeId, string name, string id = null, JObject parameters = null)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = toolTypeId,
                Name = name,
                Parameters = parameters ?? new JObject()
            };
        }

        private static ProjectDocument<JObject> BuildUpgradedReferenceDocument()
        {
            var flow = new ProjectFlow<JObject> { Name = "引用流程" };
            flow.Nodes.Add(Node(ToolTypeIds.Camera, "源A", null, new JObject { ["mImageSource"] = "指定图像" }));
            flow.Nodes.Add(Node(ToolTypeIds.Camera, "源A1", null, new JObject { ["mImageSource"] = "指定图像" }));
            flow.Nodes.Add(Node(ToolTypeIds.Matching, "匹配A", null, new JObject
            {
                ["mImages"] = "源A:Image",
                ["mRoiList"] = new JObject
                {
                    ["匹配ASearch"] = new JObject { ["row1"] = 0.0, ["col1"] = 0.0, ["row2"] = 10.0, ["col2"] = 10.0 },
                    ["匹配ATemplet"] = new JObject { ["row1"] = 1.0, ["col1"] = 1.0, ["row2"] = 9.0, ["col2"] = 9.0 }
                }
            }));
            flow.Nodes.Add(Node(ToolTypeIds.DataCompute, "计算A", null, new JObject { ["expression"] = "源A:Width + 1" }));
            var condition = new ConditionBlockNode
            {
                Name = "条件A",
                Parameters = new JObject
                {
                    ["mFuncStr1"] = "计算A:Result",
                    ["mFuncType1"] = "大于",
                    ["mFuncData1"] = "0"
                }
            };
            condition.Then.Add(Node(ToolTypeIds.DataCompute, "内层计算A", null, new JObject { ["expression"] = "源A:Width + 1" }));
            condition.Else.Add(Node(ToolTypeIds.Assign, "内层赋值A", null, new JObject { ["target"] = "flag", ["value"] = "条件A:Result" }));
            flow.Nodes.Add(condition);
            var loop = new LoopBlockNode
            {
                Name = "循环A",
                Parameters = new JObject { ["mForMode"] = 0, ["mStarStr"] = "1", ["mOverStr"] = "2" }
            };
            loop.Body.Add(Node(ToolTypeIds.DataCompute, "循环计算A", null, new JObject { ["expression"] = "内层计算A:Result + 循环A:Index" }));
            flow.Nodes.Add(loop);
            var document = new ProjectDocument<JObject>();
            document.Flows.Add(flow);
            ProjectDocument<JObject> parsed = ProjectJson.Read<JObject>(ProjectJson.Write(document));
            ProjectIdentityMigration.Upgrade(parsed);
            return parsed;
        }

        private static ProjectDocument<StationData> BuildUpgradedStationDocumentWithNestedReference()
        {
            var flow = new ProjectFlow<StationData> { Name = "6418嵌套引用" };
            flow.Nodes.Add(Node(ToolTypeIds.Camera, "源"));
            var condition = new ConditionBlockNode
            {
                Name = "条件根",
                Parameters = new JObject { ["mFuncStr1"] = "源:Width", ["mFuncType1"] = "大于", ["mFuncData1"] = "0" }
            };
            condition.Then.Add(Node(ToolTypeIds.MeasureCircle, "内层测圆0", null, new JObject { ["mImages"] = "源:Image" }));
            flow.Nodes.Add(condition);
            flow.Station = new StationData
            {
                Settings = new ScrewSettings
                {
                    Color = ScrewColor.Silver,
                    BlackLimit = 80.0,
                    RadiusTolerance = 2.0,
                    Datum = "内层测圆0"
                }
            };
            var document = new ProjectDocument<StationData>();
            document.Flows.Add(flow);
            ProjectDocument<StationData> parsed = ProjectJson.Read<StationData>(ProjectJson.Write(document));
            ProjectIdentityMigration.Upgrade(parsed, new[] { new Station6418ProjectReferenceExtension() });
            return parsed;
        }

        private static ProjectDocument<JObject> BuildUpgradedUnknownToolAndRoisDocument()
        {
            var flow = new ProjectFlow<JObject> { Name = "未知工具ROI" };
            flow.Nodes.Add(Node("Acme.UnknownTool", "未知工具", null, new JObject
            {
                ["mRoiList"] = new JObject
                {
                    ["未知工具Search"] = new JObject { ["row1"] = 0.0 },
                    ["未知工具Templet"] = new JObject { ["row1"] = 1.0 }
                },
                ["rois"] = new JObject
                {
                    ["未知工具Search"] = new JObject { ["row1"] = 2.0 }
                }
            }));
            flow.Nodes.Add(Node(ToolTypeIds.Matching, "匹配Rois", null, new JObject
            {
                ["mImages"] = "数据链接",
                ["rois"] = new JObject
                {
                    ["匹配RoisSearch"] = new JObject { ["row1"] = 0.0, ["col1"] = 0.0, ["row2"] = 10.0, ["col2"] = 10.0 },
                    ["匹配RoisTemplet"] = new JObject { ["row1"] = 1.0, ["col1"] = 1.0, ["row2"] = 9.0, ["col2"] = 9.0 }
                }
            }));
            var document = new ProjectDocument<JObject>();
            document.Flows.Add(flow);
            ProjectDocument<JObject> parsed = ProjectJson.Read<JObject>(ProjectJson.Write(document));
            ProjectIdentityMigration.Upgrade(parsed);
            return parsed;
        }
    }
}
