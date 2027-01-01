using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Tests.Platform;

namespace Veyora.Tests.PreB1
{
    /// <summary>
    /// Pre-B1 2B：改名为零引用重写、复制生成新 ID 并重映射内部引用、删除影响清单与悬空显式失败、
    /// v3 旧名称引用禁止；全部基于结构化引用解析，不做全局文本替换。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class NodeReferenceServiceTests
    {
        [TestMethod]
        public void Rename_KeepsIdAndIdReferences_NoGlobalTextReplacement_AndUpdatesOnlyOwnRoiKeys()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("preb1-rename");
            try
            {
                ProjectDocument<JObject> document = BuildUpgradedDocument();
                ProjectFlow<JObject> flow = document.Flows.Single();
                Dictionary<string, ProjectNode> byName = FlowNodeIdentity.WalkNodes(flow.Nodes).ToDictionary(node => node.Name);

                ProjectNode source = byName["源A"];
                ProjectNode source2 = byName["源A1"];
                ProjectNode matching = byName["匹配A"];
                ProjectNode compute = byName["计算A"];
                string sourceId = source.Id;
                string matchingId = matching.Id;
                string computeId = compute.Id;

                // 在节点参数中放入与旧名相同的普通文本，改名不得改写它。
                compute.Parameters["note"] = "源A:Mean 源A 计算A";
                matching.Parameters["mNote"] = "源A";
                StudioLayoutService.SetNodeLayout(document, flow, matchingId, 120.5, 88.25, true);
                StudioLayoutService.SetViewport(document, flow, 10.0, -20.0, 1.5);
                string matchingImageBeforeRename = (string)matching.Parameters["mImages"];
                Assert.AreEqual("@" + sourceId + ":Image", matchingImageBeforeRename, "改名前的引用基线");

                NodeRenameResult sourceRename = NodeReferenceService.RenameNode(flow, sourceId, "新源");
                Assert.AreEqual(sourceId, source.Id, "改名不得更换节点 ID");
                Assert.AreEqual("新源", source.Name);
                Assert.IsFalse(sourceRename.LocalRewrites.Count > 0);

                // 引用以 ID 保存，改名后无需重写任何跨节点引用。
                Assert.AreEqual("@" + sourceId + ":Width + 1", (string)compute.Parameters["expression"]);
                StringAssert.Contains((string)compute.Parameters["expression"], "@" + sourceId + ":Width");
                Assert.AreEqual("源A:Mean 源A 计算A", (string)compute.Parameters["note"], "普通文本不得被全局替换");
                Assert.AreEqual("源A", (string)matching.Parameters["mNote"]);
                Assert.AreEqual("指定图像", (string)source2.Parameters["mImageSource"]);
                Assert.AreEqual("n_0002", source2.Id);
                Assert.AreEqual("@" + sourceId + ":Image", (string)matching.Parameters["mImages"]);
                Assert.AreEqual(matchingImageBeforeRename, (string)matching.Parameters["mImages"], "改名后 ID 引用必须与改名前的 ID 引用一致");

                // 匹配节点的本地 ROI 键随自身显示名更新；其他节点文本不动。
                NodeRenameResult matchRename = NodeReferenceService.RenameNode(flow, matchingId, "匹配B");
                Assert.AreEqual("匹配B", matching.Name);
                JObject roiList = (JObject)matching.Parameters["mRoiList"];
                Assert.IsNull(roiList["匹配ASearch"]);
                Assert.IsNotNull(roiList["匹配BSearch"]);
                Assert.IsNotNull(roiList["匹配BTemplet"]);
                Assert.AreEqual(2, matchRename.LocalRewrites.Count);
                Assert.AreEqual("源A", (string)matching.Parameters["mNote"], "改名不得改写与命名无关的参数文本");

                // 布局按 ID 保留，改名后条目与视口不变。
                Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(document, flow.Name, matchingId, out NodeLayoutEntry layout));
                Assert.AreEqual(120.5, layout.X);
                Assert.AreEqual(88.25, layout.Y);
                Assert.IsTrue(layout.Collapsed);
                Assert.IsTrue(StudioLayoutService.TryGetViewport(document, flow.Name, out ViewportLayoutEntry viewport));
                Assert.AreEqual(10.0, viewport.OffsetX);
                Assert.AreEqual(-20.0, viewport.OffsetY);
                Assert.AreEqual(1.5, viewport.Zoom);

                // 重名/非法名拒绝且不改动节点。
                Assert.ThrowsException<InvalidOperationException>(
                    () => NodeReferenceService.RenameNode(flow, sourceId, "源A1"));
                Assert.ThrowsException<InvalidOperationException>(
                    () => NodeReferenceService.RenameNode(flow, sourceId, "@非法"));
                Assert.ThrowsException<InvalidOperationException>(
                    () => NodeReferenceService.RenameNode(flow, sourceId, "   "));
                Assert.AreEqual("新源", source.Name);

                // 嵌套节点改名同样只改自身，引用保持 ID。
                ProjectNode inner = byName["内层计算A"];
                string innerId = inner.Id;
                NodeReferenceService.RenameNode(flow, innerId, "内层新名");
                Assert.AreEqual(innerId, inner.Id);
                StringAssert.Contains((string)byName["循环计算A"].Parameters["expression"], "@" + innerId + ":Result");

                string path = Path.Combine(workDirectory, "renamed.rvproj.json");
                ProjectJson.WriteFile(path, document);
                ProjectDocument<JObject> reopened = ProjectJson.ReadFile<JObject>(path);
                Dictionary<string, ProjectNode> reopenedByName = FlowNodeIdentity.WalkNodes(reopened.Flows.Single().Nodes)
                    .ToDictionary(node => node.Name);
                Assert.AreEqual("@n_0001:Image", (string)reopenedByName["匹配B"].Parameters["mImages"]);
                Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(reopened, reopened.Flows.Single().Name, matchingId, out NodeLayoutEntry reopenedLayout));
                Assert.AreEqual(120.5, reopenedLayout.X);
                Assert.IsTrue(StudioLayoutService.TryGetViewport(reopened, reopened.Flows.Single().Name, out ViewportLayoutEntry reopenedViewport));
                Assert.AreEqual(1.5, reopenedViewport.Zoom);
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void CopyNestedSubtree_GeneratesFreshIdsNamesAndRemapsOnlyInternalReferences()
        {
            ProjectDocument<JObject> document = BuildUpgradedDocument();
            ProjectFlow<JObject> flow = document.Flows.Single();
            Dictionary<string, ProjectNode> byName = FlowNodeIdentity.WalkNodes(flow.Nodes).ToDictionary(node => node.Name);
            ProjectNode condition = byName["条件A"];
            ProjectNode innerCompute = byName["内层计算A"];
            ProjectNode innerAssign = byName["内层赋值A"];
            ProjectNode source = byName["源A"];
            ProjectNode matching = byName["匹配A"];
            StudioLayoutService.SetNodeLayout(document, flow, condition.Id, 300.0, 200.0);

            NodeCopyResult copy = NodeReferenceService.CopyNode(flow, condition.Id);
            var copiedCondition = (ConditionBlockNode)copy.Node;
            Assert.AreNotEqual(condition.Id, copiedCondition.Id);
            Assert.IsTrue(copiedCondition.Id != innerCompute.Id && copiedCondition.Id != innerAssign.Id);
            Assert.AreEqual(3, copy.NodeIdMap.Count, "复制子树全部节点生成新 ID");
            Assert.AreEqual(copy.NodeIdMap[condition.Id], copiedCondition.Id);
            Assert.AreEqual("条件A_1", copiedCondition.Name);

            ProjectNode copiedInner = copiedCondition.Then.Single();
            ProjectNode copiedAssign = copiedCondition.Else.Single();
            Assert.AreEqual(copy.NodeIdMap[innerCompute.Id], copiedInner.Id);
            Assert.AreEqual(copy.NodeIdMap[innerAssign.Id], copiedAssign.Id);
            Assert.AreEqual("内层计算A_1", copiedInner.Name);
            Assert.AreEqual("内层赋值A_1", copiedAssign.Name);

            // 内部引用重映射到新 ID；外部引用保持原 ID。
            StringAssert.Contains((string)copiedInner.Parameters["expression"], "@" + copy.NodeIdMap[innerAssign.Id] + ":Result");
            StringAssert.Contains((string)copiedInner.Parameters["expression"], "@" + source.Id + ":Width");
            Assert.AreEqual("@" + copy.NodeIdMap[condition.Id] + ":Result", (string)copiedAssign.Parameters["value"]);

            // 原节点及其引用保持不变。
            StringAssert.Contains((string)innerCompute.Parameters["expression"], "@" + innerAssign.Id + ":Result");
            StringAssert.Contains((string)innerCompute.Parameters["expression"], "@" + source.Id + ":Width");
            Assert.AreEqual("@" + condition.Id + ":Result", (string)((ConditionBlockNode)condition).Else.Single().Parameters["value"]);

            // 节点局部匹配 ROI 键按新显示名复制。
            NodeCopyResult matchCopy = NodeReferenceService.CopyNode(flow, matching.Id);
            var copiedMatching = (ProjectNode)matchCopy.Node;
            JObject copiedRoi = (JObject)copiedMatching.Parameters["mRoiList"];
            StringAssert.Contains(copiedMatching.Name, "匹配A_");
            Assert.IsNotNull(copiedRoi[copiedMatching.Name + "Search"]);
            Assert.IsNull(copiedRoi["匹配ASearch"], "副本不得保留原节点名 ROI 键");
            Assert.AreEqual("@n_0001:Image", (string)copiedMatching.Parameters["mImages"]);

            // 新节点未写入布局表；原条件节点布局仍按其 ID 保留。
            Assert.IsFalse(StudioLayoutService.TryGetNodeLayout(document, flow.Name, copiedCondition.Id, out _));
            Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(document, flow.Name, condition.Id, out NodeLayoutEntry originalLayout));
            Assert.AreEqual(300.0, originalLayout.X);

            // 复制出来的子树挂入流程后可正常保存/重开并解析引用。
            flow.Nodes.Add(copiedCondition);
            FlowNodeIdentity.Attach(flow);
            string workDirectory = PlatformTestKit.CreateTempDirectory("preb1-copy");
            try
            {
                string path = Path.Combine(workDirectory, "copied-subtree.rvproj.json");
                ProjectJson.WriteFile(path, document);
                ProjectDocument<JObject> reopened = ProjectJson.ReadFile<JObject>(path);
                FlowNodeIdentity.WalkNodes(reopened.Flows.Single().Nodes).ToDictionary(node => node.Name);
                Assert.IsTrue(reopened.Flows.Single().Nodes.OfType<ConditionBlockNode>().Any(node => node.Id == copiedCondition.Id && node.Name == "条件A_1"));
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void DeleteNode_ReportsImpact_RemovesOnlyTargetLayout_AndDanglingIdFailsExplicitly()
        {
            ProjectDocument<JObject> document = BuildUpgradedDocument();
            ProjectFlow<JObject> flow = document.Flows.Single();
            Dictionary<string, ProjectNode> byName = FlowNodeIdentity.WalkNodes(flow.Nodes).ToDictionary(node => node.Name);
            ProjectNode source = byName["源A"];
            ProjectNode compute = byName["计算A"];
            ProjectNode matching = byName["匹配A"];
            ProjectNode kept = byName["源A1"];
            StudioLayoutService.SetNodeLayout(document, flow, source.Id, 1.0, 2.0);
            StudioLayoutService.SetNodeLayout(document, flow, kept.Id, 3.0, 4.0);
            StudioLayoutService.SetViewport(document, flow, 5.0, 6.0, 1.25);

            NodeDeleteResult result = NodeReferenceService.DeleteNode(document, flow, source.Id);
            Assert.AreEqual(source.Id, result.NodeId);
            Assert.IsTrue(result.RemovedNodeIds.Contains(source.Id));
            Assert.IsTrue(result.AffectedReferences.Count >= 3, "应报告全部引用删除节点的参数位置");
            Assert.IsTrue(result.AffectedReferences.Any(occurrence => occurrence.SourceNodeName == "匹配A"
                && occurrence.ParameterPath == "Parameters.mImages"));
            Assert.IsTrue(result.AffectedReferences.Any(occurrence => occurrence.SourceNodeName == "计算A"
                && occurrence.ParameterPath == "Parameters.expression"));
            CollectionAssert.Contains(result.RemovedLayoutNodes.ToList(), source.Id);
            Assert.IsFalse(StudioLayoutService.TryGetNodeLayout(document, flow.Name, source.Id, out _));
            Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(document, flow.Name, kept.Id, out NodeLayoutEntry keptLayout));
            Assert.AreEqual(3.0, keptLayout.X);
            Assert.IsTrue(StudioLayoutService.TryGetViewport(document, flow.Name, out ViewportLayoutEntry viewport));
            Assert.AreEqual(1.25, viewport.Zoom);

            // 悬空引用保持原样，不静默重绑；即便新增与已删节点同名的节点也不得错绑。
            Assert.AreEqual("@n_0001:Image", (string)matching.Parameters["mImages"]);
            Assert.AreEqual("源A", source.Name);
            flow.Nodes.Add(new ProjectNode
            {
                Id = "n_0050",
                ToolTypeId = ToolTypeIds.Camera,
                Name = "源A",
                Parameters = new JObject { ["mImageSource"] = "指定图像" }
            });
            FlowNodeIdentity.Attach(flow);

            OperationResult bound = NodeParameterBinder.BindMatching(matching, null);
            Assert.IsFalse(bound.IsSuccess);
            Assert.AreEqual("PARAM_NODE_REF_UNRESOLVED", bound.ErrorCode);
            StringAssert.Contains(bound.Message, "n_0001");
            StringAssert.Contains(bound.Message, "匹配A");

            OperationResult computeBound = NodeParameterBinder.BindDataCompute(compute, null);
            Assert.IsFalse(computeBound.IsSuccess);
            Assert.AreEqual("PARAM_NODE_REF_UNRESOLVED", computeBound.ErrorCode);
            StringAssert.Contains(computeBound.Message, "n_0001");

            // 删除嵌套子树：移除条件块及其全部后代，并报告删除 ID。
            ProjectNode condition = byName["条件A"];
            var nestedIds = new HashSet<string>(StringComparer.Ordinal) { condition.Id, byName["内层计算A"].Id, byName["内层赋值A"].Id };
            NodeDeleteResult nested = NodeReferenceService.DeleteNode(flow, condition.Id);
            foreach (string id in nestedIds)
            {
                CollectionAssert.Contains(nested.RemovedNodeIds.ToList(), id);
            }

            CollectionAssert.DoesNotContain(FlowNodeIdentity.WalkNodes(flow.Nodes).Select(node => node.Id).ToList(), condition.Id);
        }

        [TestMethod]
        public void V3_LegacyNameOrMalformedReference_IsRejectedExplicitly_AndLegacyFlowsKeepWorking()
        {
            const string v3WithNameLinks = @"{
  ""schemaVersion"": 3,
  ""Flows"": [
    {
      ""Name"": ""v3含名称引用"",
      ""Nodes"": [
        { ""id"": ""n_0001"", ""ToolTypeId"": ""Camera"", ""Name"": ""源"", ""IsEnabled"": true, ""Parameters"": { ""mImageSource"": ""指定图像"" } },
        { ""id"": ""n_0002"", ""ToolTypeId"": ""Matching"", ""Name"": ""匹配"", ""IsEnabled"": true, ""Parameters"": { ""mImages"": ""源:Image"" } },
        { ""id"": ""n_0003"", ""ToolTypeId"": ""DataCompute"", ""Name"": ""计算"", ""IsEnabled"": true, ""Parameters"": { ""expression"": ""源:Width + 1"" } },
        { ""id"": ""n_0004"", ""ToolTypeId"": ""Matching"", ""Name"": ""坏引用"", ""IsEnabled"": true, ""Parameters"": { ""mImages"": ""@bad-id:Image"" } }
      ]
    }
  ]
}";
            ProjectDocument<JObject> document = ProjectJson.Read<JObject>(v3WithNameLinks);
            Dictionary<string, ProjectNode> byName = FlowNodeIdentity.WalkNodes(document.Flows.Single().Nodes).ToDictionary(node => node.Name);

            OperationResult matching = NodeParameterBinder.BindMatching(byName["匹配"], null);
            Assert.IsFalse(matching.IsSuccess);
            Assert.AreEqual("PARAM_NODE_REF_NAME_FORBIDDEN", matching.ErrorCode);
            StringAssert.Contains(matching.Message, "源:Image");

            OperationResult compute = NodeParameterBinder.BindDataCompute(byName["计算"], null);
            Assert.IsFalse(compute.IsSuccess);
            Assert.AreEqual("PARAM_NODE_REF_NAME_FORBIDDEN", compute.ErrorCode);
            StringAssert.Contains(compute.Message, "源:Width");

            OperationResult malformed = NodeParameterBinder.BindMatching(byName["坏引用"], null);
            Assert.IsFalse(malformed.IsSuccess);
            Assert.AreEqual("PARAM_NODE_REF_INVALID", malformed.ErrorCode);

            // 旧 v1/v2 无 ID 流程保持按名称引用可用。
            var legacyFlow = new ProjectFlow<JObject> { Name = "旧流程" };
            legacyFlow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = ToolTypeIds.Camera,
                Name = "源",
                Parameters = new JObject { ["mImageSource"] = "指定图像" }
            });
            legacyFlow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = ToolTypeIds.DataCompute,
                Name = "计算",
                Parameters = new JObject { ["expression"] = "源:Width + 1" }
            });
            var legacyDoc = new ProjectDocument<JObject>();
            legacyDoc.Flows.Add(legacyFlow);
            ProjectDocument<JObject> legacy = ProjectJson.Read<JObject>(ProjectJson.Write(legacyDoc));
            Assert.IsTrue(NodeParameterBinder.BindDataCompute(FlowNodeIdentity.WalkNodes(legacy.Flows.Single().Nodes).Last(), null).IsSuccess);
            Assert.IsNull(FlowNodeIdentity.WalkNodes(legacy.Flows.Single().Nodes).First().Id);
        }

        private static ProjectDocument<JObject> BuildUpgradedDocument()
        {
            var flow = new ProjectFlow<JObject> { Name = "引用流程" };
            flow.Nodes.Add(Node(ToolTypeIds.Camera, "源A", new JObject { ["mImageSource"] = "指定图像" }));
            flow.Nodes.Add(Node(ToolTypeIds.Camera, "源A1", new JObject { ["mImageSource"] = "指定图像" }));
            flow.Nodes.Add(Node(ToolTypeIds.Matching, "匹配A", new JObject
            {
                ["mImages"] = "源A:Image",
                ["mRoiList"] = new JObject
                {
                    ["匹配ASearch"] = new JObject { ["row1"] = 0.0, ["col1"] = 0.0, ["row2"] = 10.0, ["col2"] = 10.0 },
                    ["匹配ATemplet"] = new JObject { ["row1"] = 1.0, ["col1"] = 1.0, ["row2"] = 9.0, ["col2"] = 9.0 }
                }
            }));
            flow.Nodes.Add(Node(ToolTypeIds.LumaCheck, "亮度A", new JObject
            {
                ["mImages"] = "匹配A:Image",
                ["mRoi"] = "源A1:Image"
            }));
            flow.Nodes.Add(Node(ToolTypeIds.DataCompute, "计算A", new JObject
            {
                ["expression"] = "源A:Width + 1"
            }));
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
            condition.Then.Add(Node(ToolTypeIds.DataCompute, "内层计算A", new JObject
            {
                ["expression"] = "内层赋值A:Result + 源A:Width"
            }));
            condition.Else.Add(Node(ToolTypeIds.Assign, "内层赋值A", new JObject
            {
                ["target"] = "flag",
                ["value"] = "条件A:Result"
            }));
            flow.Nodes.Add(condition);
            var loop = new LoopBlockNode
            {
                Name = "循环A",
                Parameters = new JObject
                {
                    ["mForMode"] = 0,
                    ["mStarStr"] = "1",
                    ["mOverStr"] = "2"
                }
            };
            loop.Body.Add(Node(ToolTypeIds.DataCompute, "循环计算A", new JObject
            {
                ["expression"] = "内层计算A:Result + 循环A:Index"
            }));
            flow.Nodes.Add(loop);

            var document = new ProjectDocument<JObject>
            {
                Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
                {
                    ["other.extension"] = new JObject { ["keep"] = true }
                }
            };
            document.Flows.Add(flow);
            ProjectDocument<JObject> parsed = ProjectJson.Read<JObject>(ProjectJson.Write(document));
            ProjectIdentityMigration.Upgrade(parsed);
            return parsed;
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
    }
}
