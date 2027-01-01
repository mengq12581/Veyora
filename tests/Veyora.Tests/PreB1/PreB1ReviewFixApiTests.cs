using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Flow;

namespace Veyora.Tests.PreB1
{
    /// <summary>
    /// Pre-B1 盲审修复回归（新入口类）：覆盖 P1-3（显式 v3 新建与公开确定性 ID 分配）
    /// 与 P1-4（文档级复制跨流程不重号、副本显示名避开现有节点 ID）。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class PreB1ReviewFixApiTests
    {
        [TestMethod]
        public void CreateNodeIdentityDocument_DefaultsToV3_AndAllocateNextIdIsPublicDeterministicDocumentWide()
        {
            ProjectDocument<JObject> document = ProjectJson.CreateNodeIdentityDocument<JObject>();
            Assert.AreEqual(ProjectJson.NodeIdentitySchemaVersion, document.SchemaVersion);
            Assert.AreEqual(3, document.SchemaVersion);

            var flow = new ProjectFlow<JObject> { Name = "新建v3流程" };
            document.Flows.Add(flow);
            string firstId = NodeIds.AllocateNextId(document);
            Assert.AreEqual("n_0001", firstId);
            flow.Nodes.Add(new ProjectNode
            {
                Id = firstId,
                ToolTypeId = ToolTypeIds.DataCompute,
                Name = "计算",
                Parameters = new JObject { ["expression"] = "1 + 1" }
            });
            string secondId = NodeIds.AllocateNextId(document);
            Assert.AreEqual("n_0002", secondId);
            flow.Nodes.Add(new ProjectNode
            {
                Id = secondId,
                ToolTypeId = ToolTypeIds.Delay,
                Name = "延时",
                Parameters = new JObject { ["durationMs"] = 0 }
            });

            string json = ProjectJson.Write(document);
            StringAssert.Contains(json, "\"schemaVersion\": 3");
            StringAssert.Contains(json, "\"id\": \"n_0001\"");
            ProjectDocument<JObject> reopened = ProjectJson.Read<JObject>(json);
            Assert.AreEqual(3, reopened.SchemaVersion);
            Assert.AreEqual(json, ProjectJson.Write(reopened));

            // 跨流程跳过已占用序号：已有 n_0001、n_0003 时下一个应为 n_0002，随后 n_0004。
            ProjectDocument<JObject> sparse = ProjectJson.CreateNodeIdentityDocument<JObject>();
            var flowA = new ProjectFlow<JObject> { Name = "流程A" };
            flowA.Nodes.Add(new ProjectNode { Id = "n_0001", ToolTypeId = ToolTypeIds.Delay, Name = "a", Parameters = new JObject() });
            var flowB = new ProjectFlow<JObject> { Name = "流程B" };
            flowB.Nodes.Add(new ProjectNode { Id = "n_0003", ToolTypeId = ToolTypeIds.Delay, Name = "b", Parameters = new JObject() });
            sparse.Flows.Add(flowA);
            sparse.Flows.Add(flowB);
            string next = NodeIds.AllocateNextId(sparse);
            Assert.AreEqual("n_0002", next, "ID 分配必须扫描全工程跨流程并选择最小未占用序号");
            flowB.Nodes.Add(new ProjectNode { Id = next, ToolTypeId = ToolTypeIds.Delay, Name = "c", Parameters = new JObject() });
            Assert.AreEqual("n_0004", NodeIds.AllocateNextId(sparse));

            // 保持既有 new ProjectDocument<T>() 默认 v2 兼容旧调用方与回归。
            Assert.AreEqual(2, new ProjectDocument<JObject>().SchemaVersion);
        }

        [TestMethod]
        public void DocumentCopyNode_AllocatesProjectWideUniqueId_AndNameAvoidsExistingNodeIds()
        {
            ProjectDocument<JObject> document = ProjectJson.CreateNodeIdentityDocument<JObject>();
            var flow1 = new ProjectFlow<JObject> { Name = "f1" };
            flow1.Nodes.Add(new ProjectNode { Id = "n_0001", ToolTypeId = ToolTypeIds.Camera, Name = "n", Parameters = new JObject { ["mImageSource"] = "指定图像" } });
            flow1.Nodes.Add(new ProjectNode { Id = "n_0002", ToolTypeId = ToolTypeIds.Delay, Name = "x", Parameters = new JObject { ["durationMs"] = 1 } });
            var flow2 = new ProjectFlow<JObject> { Name = "f2" };
            flow2.Nodes.Add(new ProjectNode { Id = "n_0003", ToolTypeId = ToolTypeIds.Delay, Name = "y", Parameters = new JObject { ["durationMs"] = 1 } });
            document.Flows.Add(flow1);
            document.Flows.Add(flow2);

            NodeCopyResult crossFlowCopy = NodeReferenceService.CopyNode(document, flow1, "n_0001");
            Assert.AreEqual("n_0004", crossFlowCopy.Node.Id, "文档级复制必须避开其他流程已占用 ID");
            Assert.IsFalse(new[] { "n_0001", "n_0002", "n_0003" }.Contains(crossFlowCopy.Node.Id));
            flow1.Nodes.Add(crossFlowCopy.Node);
            string json = ProjectJson.Write(document);
            ProjectDocument<JObject> reopened = ProjectJson.Read<JObject>(json);
            Assert.AreEqual(3, FlowNodeIdentity.WalkNodes(reopened.Flows[0].Nodes).Count());
            Assert.AreEqual(1, FlowNodeIdentity.WalkNodes(reopened.Flows[1].Nodes).Count());

            // 副本显示名不得与现有节点 ID 冲突（节点名 "n"，已有节点 ID "n_1"；候选 "n_1" 必须避开）。
            ProjectDocument<JObject> conflictDoc = ProjectJson.CreateNodeIdentityDocument<JObject>();
            var conflictFlow = new ProjectFlow<JObject> { Name = "名称冲突" };
            conflictFlow.Nodes.Add(new ProjectNode { Id = "n_0001", ToolTypeId = ToolTypeIds.Delay, Name = "n", Parameters = new JObject { ["durationMs"] = 1 } });
            conflictFlow.Nodes.Add(new ProjectNode { Id = "n_1", ToolTypeId = ToolTypeIds.Delay, Name = "existing", Parameters = new JObject { ["durationMs"] = 1 } });
            conflictDoc.Flows.Add(conflictFlow);
            NodeCopyResult nameCopy = NodeReferenceService.CopyNode(conflictDoc, conflictFlow, "n_0001");
            Assert.AreNotEqual("n_1", nameCopy.Node.Name, "生成的副本显示名不得与流程内现有节点 ID 冲突");
            Assert.IsFalse(conflictFlow.Nodes.Any(node => string.Equals(node.Id, nameCopy.Node.Name, StringComparison.Ordinal)
                || string.Equals(node.Name, nameCopy.Node.Name, StringComparison.Ordinal)));
            conflictFlow.Nodes.Add(nameCopy.Node);
            string conflictJson = ProjectJson.Write(conflictDoc);
            Assert.AreEqual(conflictJson, ProjectJson.Write(ProjectJson.Read<JObject>(conflictJson)));

            // 复制 Matching 节点时应沿用文档级唯一 ID 且保留名称唯一性。
            ProjectDocument<JObject> matchingDoc = ProjectJson.CreateNodeIdentityDocument<JObject>();
            var matchingFlow = new ProjectFlow<JObject> { Name = "匹配复制" };
            matchingFlow.Nodes.Add(new ProjectNode
            {
                Id = "n_0001",
                ToolTypeId = ToolTypeIds.Matching,
                Name = "匹配0",
                Parameters = new JObject
                {
                    ["mImages"] = "数据链接",
                    ["mRoiList"] = new JObject { ["匹配0Search"] = new JObject { ["row1"] = 0.0 } }
                }
            });
            matchingDoc.Flows.Add(matchingFlow);
            NodeCopyResult matchingCopy = NodeReferenceService.CopyNode(matchingDoc, matchingFlow, "n_0001");
            Assert.AreEqual("n_0002", matchingCopy.Node.Id);
            matchingFlow.Nodes.Add(matchingCopy.Node);
            string matchingJson = ProjectJson.Write(matchingDoc);
            Assert.AreEqual(matchingJson, ProjectJson.Write(ProjectJson.Read<JObject>(matchingJson)));
        }
    }
}
