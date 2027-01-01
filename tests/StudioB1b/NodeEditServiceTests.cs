using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Studio.Wpf.Editing.Nodes;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// 节点编辑服务定向测试（纯逻辑、不开实窗）：顶层节点复制新 ID、重命名、删除前影响提示与确认、
    /// 禁用/启用、同类参数复制粘贴及失败不改文档约束。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class NodeEditServiceTests
    {
        private readonly NodeEditService _service = new NodeEditService();

        [TestMethod]
        public void CopyNode_TopLevelCondition_AssignsNewIdsAndName_RemapsInternalReferencesOnly_AndDoesNotCopyLayout()
        {
            ProjectDocument<JObject> document = NodeEditTestFixtures.BuildDocument();
            ProjectFlow<JObject> flow = NodeEditTestFixtures.Flow(document);
            var existingIds = new HashSet<string>(
                FlowNodeIdentity.WalkNodes(document.Flows.SelectMany(item => item.Nodes)).Select(node => node.Id),
                StringComparer.Ordinal);
            int nodeCountBefore = flow.Nodes.Count;

            NodeCopyEditResult result = _service.CopyNode(document, flow, "n_0005");

            Assert.AreEqual(NodeEditAction.Copy, result.Action);
            Assert.AreEqual("n_0005", result.NodeId);
            Assert.AreEqual("条件1", result.NodeName);
            Assert.AreEqual("条件1_1", result.NewNodeName);
            Assert.AreNotEqual("n_0005", result.NewNodeId);
            Assert.IsTrue(NodeIds.IsValid(result.NewNodeId));
            Assert.IsFalse(existingIds.Contains(result.NewNodeId));
            Assert.AreEqual(2, result.NodeIdMap.Count);
            Assert.AreEqual(result.NewNodeId, result.NodeIdMap["n_0005"]);
            string newChildId = result.NodeIdMap["n_0006"];
            Assert.IsTrue(NodeIds.IsValid(newChildId));
            Assert.IsFalse(existingIds.Contains(newChildId));

            Assert.AreEqual(nodeCountBefore + 1, flow.Nodes.Count);
            Assert.AreSame(result.Node, flow.Nodes[flow.Nodes.Count - 1]);
            Assert.IsInstanceOfType(result.Node, typeof(ConditionBlockNode));
            var copiedCondition = (ConditionBlockNode)result.Node;
            Assert.AreEqual("n_0005", result.NodeId);
            ProjectNode copiedChild = copiedCondition.Then.Single();
            Assert.AreEqual(newChildId, copiedChild.Id);
            Assert.AreEqual("内层计算_1", copiedChild.Name);
            Assert.AreEqual("@" + result.NewNodeId + ":Result + @n_0001:Width", (string)copiedChild.Parameters["expression"]);
            Assert.AreEqual("@n_0004:Result", (string)copiedCondition.Parameters["mFuncStr1"]);

            ProjectNode original = NodeEditTestFixtures.Node(document, "n_0005");
            Assert.AreEqual("@n_0005:Result + @n_0001:Width", (string)((ConditionBlockNode)original).Then.Single().Parameters["expression"]);
            Assert.AreEqual("@n_0004:Result", (string)original.Parameters["mFuncStr1"]);

            Assert.IsFalse(StudioLayoutService.TryGetNodeLayout(document, flow.Name, result.NewNodeId, out _));
            Assert.IsFalse(StudioLayoutService.TryGetNodeLayout(document, flow.Name, newChildId, out _));
            NodeLayoutEntry originalLayout;
            Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(document, flow.Name, "n_0005", out originalLayout));
            Assert.AreEqual(700.0, originalLayout.X, 1e-9);
            Assert.AreEqual(800.0, originalLayout.Y, 1e-9);

            OperationResult childBind = NodeParameterBinder.Bind(copiedChild, null);
            Assert.IsTrue(childBind.IsSuccess, childBind.Message);

            ProjectDocument<JObject> reopened = ProjectJson.Read<JObject>(ProjectJson.Write(document));
            Assert.IsTrue(reopened.Flows[0].Nodes.Any(node => node.Id == result.NewNodeId && node.Name == "条件1_1"));
        }

        [TestMethod]
        public void CopyNode_TopLevelMatching_RemapsOwnRoiKeys_AndPreservesExternalReferences()
        {
            ProjectDocument<JObject> document = NodeEditTestFixtures.BuildDocument();
            ProjectFlow<JObject> flow = NodeEditTestFixtures.Flow(document);

            NodeCopyEditResult result = _service.CopyNode(document, flow, "n_0002");

            Assert.AreEqual("匹配1_1", result.NewNodeName);
            Assert.AreEqual("@n_0001:Image", (string)result.Node.Parameters["mImages"]);
            JObject roi = (JObject)result.Node.Parameters["mRoiList"];
            Assert.IsNotNull(roi["匹配1_1Search"]);
            Assert.IsNotNull(roi["匹配1_1Templet"]);
            Assert.IsNull(roi["匹配1Search"]);
            Assert.IsNull(roi["匹配1Templet"]);

            Assert.AreEqual("@n_0002:Image", (string)NodeEditTestFixtures.Node(document, "n_0003").Parameters["mImages"]);
            Assert.IsTrue(NodeParameterBinder.Bind(result.Node, null).IsSuccess);
        }

        [TestMethod]
        public void CopyNode_NestedNodeOrMissingNode_IsRejectedExplicitly_WithoutModifyingDocument()
        {
            ProjectDocument<JObject> document = NodeEditTestFixtures.BuildDocument();
            ProjectFlow<JObject> flow = NodeEditTestFixtures.Flow(document);
            string before = NodeEditTestFixtures.Snapshot(document);

            NodeEditException nested = Assert.ThrowsException<NodeEditException>(() => _service.CopyNode(document, flow, "n_0006"));
            Assert.AreEqual(NodeEditErrorCodes.NotTopLevel, nested.ErrorCode);
            Assert.AreEqual(before, NodeEditTestFixtures.Snapshot(document));

            NodeEditException missing = Assert.ThrowsException<NodeEditException>(() => _service.CopyNode(document, flow, "n_9999"));
            Assert.AreEqual(NodeEditErrorCodes.NodeNotFound, missing.ErrorCode);
            Assert.AreEqual(before, NodeEditTestFixtures.Snapshot(document));
        }

        [TestMethod]
        public void CopyNode_RejectsNonIdModeProtectedDocumentsAndForeignFlow_WithoutMutation()
        {
            var legacy = new ProjectDocument<JObject>();
            var legacyFlow = new ProjectFlow<JObject> { Name = "旧流程" };
            legacyFlow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = ToolTypeIds.Camera,
                Name = "相机",
                Parameters = new JObject { ["mImageSource"] = "指定图像" }
            });
            legacy.Flows.Add(legacyFlow);
            NodeEditException legacyError = Assert.ThrowsException<NodeEditException>(() => _service.CopyNode(legacy, legacyFlow, "n_0001"));
            Assert.AreEqual(NodeEditErrorCodes.RequiresNodeIdMode, legacyError.ErrorCode);

            ProjectDocument<JObject> protectedDocument = NodeEditTestFixtures.BuildDocument();
            protectedDocument.Flows[0].Nodes.Add(new ProjectNode
            {
                Id = "n_0010",
                ToolTypeId = "ScrewResult",
                Name = "锁付判定",
                Parameters = new JObject()
            });
            FlowNodeIdentity.Attach(protectedDocument.Flows[0]);
            string protectedBefore = NodeEditTestFixtures.Snapshot(protectedDocument);
            NodeEditException protectedError = Assert.ThrowsException<NodeEditException>(
                () => _service.CopyNode(protectedDocument, protectedDocument.Flows[0], "n_0001"));
            Assert.AreEqual(NodeEditErrorCodes.ProjectProtected, protectedError.ErrorCode);
            Assert.AreEqual(protectedBefore, NodeEditTestFixtures.Snapshot(protectedDocument));

            ProjectDocument<JObject> stationDocument = NodeEditTestFixtures.BuildDocument();
            stationDocument.Flows[0].Station = new JObject { ["head"] = "图像源" };
            string stationBefore = NodeEditTestFixtures.Snapshot(stationDocument);
            NodeEditException stationError = Assert.ThrowsException<NodeEditException>(
                () => _service.CopyNode(stationDocument, stationDocument.Flows[0], "n_0001"));
            Assert.AreEqual(NodeEditErrorCodes.ProjectProtected, stationError.ErrorCode);
            Assert.AreEqual(stationBefore, NodeEditTestFixtures.Snapshot(stationDocument));

            ProjectDocument<JObject> extensionDocument = NodeEditTestFixtures.BuildDocument();
            extensionDocument.Extensions["other.extension"] = new JObject { ["keep"] = true };
            string extensionBefore = NodeEditTestFixtures.Snapshot(extensionDocument);
            NodeEditException extensionError = Assert.ThrowsException<NodeEditException>(
                () => _service.CopyNode(extensionDocument, extensionDocument.Flows[0], "n_0001"));
            Assert.AreEqual(NodeEditErrorCodes.ProjectProtected, extensionError.ErrorCode);
            Assert.AreEqual(extensionBefore, NodeEditTestFixtures.Snapshot(extensionDocument));

            ProjectDocument<JObject> document = NodeEditTestFixtures.BuildDocument();
            var foreignFlow = new ProjectFlow<JObject> { Name = "外来流程" };
            foreignFlow.Nodes.Add(new ProjectNode
            {
                Id = "n_0100",
                ToolTypeId = ToolTypeIds.Camera,
                Name = "外来相机",
                Parameters = new JObject { ["mImageSource"] = "指定图像" }
            });
            string foreignBefore = NodeEditTestFixtures.Snapshot(document);
            NodeEditException foreignError = Assert.ThrowsException<NodeEditException>(
                () => _service.CopyNode(document, foreignFlow, "n_0100"));
            Assert.AreEqual(NodeEditErrorCodes.FlowNotInDocument, foreignError.ErrorCode);
            Assert.AreEqual(foreignBefore, NodeEditTestFixtures.Snapshot(document));
        }

        [TestMethod]
        public void CopyNode_MalformedLayout_IsRejectedExplicitly_WithoutMutation()
        {
            ProjectDocument<JObject> document = NodeEditTestFixtures.BuildDocument(withLayout: false);
            document.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
            {
                [StudioLayoutService.ExtensionKey] = new JObject
                {
                    ["version"] = 1,
                    ["flows"] = new JObject
                    {
                        [NodeEditTestFixtures.Flow1Name] = new JObject
                        {
                            ["nodes"] = new JObject
                            {
                                ["n_0001"] = new JObject { ["x"] = "bad" }
                            }
                        }
                    }
                }
            };
            ProjectFlow<JObject> flow = NodeEditTestFixtures.Flow(document);
            int nodeCountBefore = flow.Nodes.Count;
            string nodesBefore = string.Join("|", flow.Nodes.Select(node => node.Id + ":" + node.Name));

            NodeEditException error = Assert.ThrowsException<NodeEditException>(() => _service.CopyNode(document, flow, "n_0001"));

            Assert.AreEqual(NodeEditErrorCodes.LayoutInvalid, error.ErrorCode);
            Assert.AreEqual(nodeCountBefore, flow.Nodes.Count);
            Assert.AreEqual(nodesBefore, string.Join("|", flow.Nodes.Select(node => node.Id + ":" + node.Name)));
        }

        [TestMethod]
        public void RenameNode_KeepsIdAndReferences_UpdatesOwnRoiKeys_AndRejectsInvalidNamesWithoutMutation()
        {
            ProjectDocument<JObject> document = NodeEditTestFixtures.BuildDocument();
            ProjectFlow<JObject> flow = NodeEditTestFixtures.Flow(document);
            ProjectNode matching = NodeEditTestFixtures.Node(document, "n_0002");

            NodeRenameEditResult result = _service.RenameNode(document, flow, "n_0002", "  匹配A  ");

            Assert.AreEqual(NodeEditAction.Rename, result.Action);
            Assert.AreEqual("n_0002", result.NodeId);
            Assert.AreEqual("匹配1", result.OldName);
            Assert.AreEqual("匹配A", result.NewName);
            Assert.AreEqual("匹配A", result.NodeName);
            Assert.IsTrue(result.Changed);
            Assert.AreEqual("n_0002", matching.Id);
            Assert.AreEqual("匹配A", matching.Name);
            Assert.AreEqual(2, result.LocalRewrites.Count);
            JObject roi = (JObject)matching.Parameters["mRoiList"];
            Assert.IsNull(roi["匹配1Search"]);
            Assert.IsNull(roi["匹配1Templet"]);
            Assert.IsNotNull(roi["匹配ASearch"]);
            Assert.IsNotNull(roi["匹配ATemplet"]);
            Assert.AreEqual("@n_0002:Image", (string)NodeEditTestFixtures.Node(document, "n_0003").Parameters["mImages"]);
            Assert.AreEqual("@n_0002:Score + 1", (string)NodeEditTestFixtures.Node(document, "n_0004").Parameters["expression"]);
            Assert.IsTrue(NodeParameterBinder.Bind(NodeEditTestFixtures.Node(document, "n_0003"), null).IsSuccess);
            Assert.IsTrue(NodeParameterBinder.Bind(NodeEditTestFixtures.Node(document, "n_0004"), null).IsSuccess);

            NodeRenameEditResult unchanged = _service.RenameNode(document, flow, "n_0002", "匹配A");
            Assert.IsFalse(unchanged.Changed);
            Assert.AreEqual(0, unchanged.LocalRewrites.Count);

            string beforeFailures = NodeEditTestFixtures.Snapshot(document);
            NodeEditException duplicate = Assert.ThrowsException<NodeEditException>(
                () => _service.RenameNode(document, flow, "n_0002", "匹配2"));
            Assert.AreEqual(NodeEditErrorCodes.RenameNameConflict, duplicate.ErrorCode);
            Assert.AreEqual(beforeFailures, NodeEditTestFixtures.Snapshot(document));

            NodeEditException idConflict = Assert.ThrowsException<NodeEditException>(
                () => _service.RenameNode(document, flow, "n_0002", "n_0003"));
            Assert.AreEqual(NodeEditErrorCodes.RenameNameConflict, idConflict.ErrorCode);
            Assert.AreEqual(beforeFailures, NodeEditTestFixtures.Snapshot(document));

            NodeEditException prefix = Assert.ThrowsException<NodeEditException>(
                () => _service.RenameNode(document, flow, "n_0002", "@坏名字"));
            Assert.AreEqual(NodeEditErrorCodes.RenameNamePrefixForbidden, prefix.ErrorCode);
            Assert.AreEqual(beforeFailures, NodeEditTestFixtures.Snapshot(document));

            NodeEditException empty = Assert.ThrowsException<NodeEditException>(
                () => _service.RenameNode(document, flow, "n_0002", "   "));
            Assert.AreEqual(NodeEditErrorCodes.RenameNameEmpty, empty.ErrorCode);
            Assert.AreEqual(beforeFailures, NodeEditTestFixtures.Snapshot(document));

            NodeEditException nested = Assert.ThrowsException<NodeEditException>(
                () => _service.RenameNode(document, flow, "n_0006", "内层改名"));
            Assert.AreEqual(NodeEditErrorCodes.NotTopLevel, nested.ErrorCode);
            Assert.AreEqual(beforeFailures, NodeEditTestFixtures.Snapshot(document));
            Assert.AreEqual("匹配A", matching.Name);
        }

        [TestMethod]
        public void SetNodeEnabled_TogglesAndReportsStatus_DisabledCopyStaysDisabled_AndFailuresDoNotMutate()
        {
            ProjectDocument<JObject> document = NodeEditTestFixtures.BuildDocument();
            ProjectFlow<JObject> flow = NodeEditTestFixtures.Flow(document);
            ProjectNode matching = NodeEditTestFixtures.Node(document, "n_0002");

            NodeEnabledEditResult disabled = _service.SetNodeEnabled(document, flow, "n_0002", false);

            Assert.AreEqual(NodeEditAction.SetEnabled, disabled.Action);
            Assert.AreEqual("n_0002", disabled.NodeId);
            Assert.AreEqual("匹配1", disabled.NodeName);
            Assert.IsTrue(disabled.WasEnabled);
            Assert.IsFalse(disabled.IsEnabled);
            Assert.IsTrue(disabled.Changed);
            Assert.AreEqual("已禁用", disabled.StatusText);
            Assert.IsFalse(matching.IsEnabled);
            ProjectDocument<JObject> reopened = ProjectJson.Read<JObject>(ProjectJson.Write(document));
            Assert.IsFalse(NodeEditTestFixtures.Node(reopened, "n_0002").IsEnabled);

            NodeEnabledEditResult repeated = _service.SetNodeEnabled(document, flow, "n_0002", false);
            Assert.IsFalse(repeated.WasEnabled);
            Assert.IsFalse(repeated.IsEnabled);
            Assert.IsFalse(repeated.Changed);
            Assert.AreEqual("已禁用", repeated.StatusText);

            NodeCopyEditResult copied = _service.CopyNode(document, flow, "n_0002");
            Assert.IsFalse(copied.Node.IsEnabled, "复制副本应保留源节点的禁用状态");

            NodeEnabledEditResult enabled = _service.SetNodeEnabled(document, flow, "n_0002", true);
            Assert.IsTrue(enabled.WasEnabled == false);
            Assert.IsTrue(enabled.IsEnabled);
            Assert.IsTrue(enabled.Changed);
            Assert.AreEqual("启用", enabled.StatusText);

            string beforeFailures = NodeEditTestFixtures.Snapshot(document);
            NodeEditException nested = Assert.ThrowsException<NodeEditException>(
                () => _service.SetNodeEnabled(document, flow, "n_0006", false));
            Assert.AreEqual(NodeEditErrorCodes.NotTopLevel, nested.ErrorCode);
            Assert.AreEqual(beforeFailures, NodeEditTestFixtures.Snapshot(document));

            NodeEditException missing = Assert.ThrowsException<NodeEditException>(
                () => _service.SetNodeEnabled(document, flow, "n_9999", false));
            Assert.AreEqual(NodeEditErrorCodes.NodeNotFound, missing.ErrorCode);
            Assert.AreEqual(beforeFailures, NodeEditTestFixtures.Snapshot(document));
        }

        [TestMethod]
        public void PreviewDelete_ReportsRemainingReferencesAndLayouts_ThenUnconfirmedRejected_ConfirmedDeletesWithoutRewriting()
        {
            ProjectDocument<JObject> document = NodeEditTestFixtures.BuildDocument();
            ProjectFlow<JObject> flow = NodeEditTestFixtures.Flow(document);
            string beforePreview = NodeEditTestFixtures.Snapshot(document);

            NodeDeletePreview preview = _service.PreviewDelete(document, flow, "n_0002");

            Assert.AreEqual("n_0002", preview.NodeId);
            Assert.AreEqual("匹配1", preview.NodeName);
            CollectionAssert.AreEqual(new[] { "n_0002" }, preview.RemovedNodeIds.ToArray());
            CollectionAssert.AreEqual(new[] { "n_0002" }, preview.RemovedLayoutNodeIds.ToArray());
            Assert.IsTrue(preview.HasImpact);
            Assert.AreEqual(2, preview.AffectedReferences.Count);
            NodeReferenceOccurrence imageReference = preview.AffectedReferences.Single(item => item.SourceNodeId == "n_0003");
            Assert.AreEqual("匹配2", imageReference.SourceNodeName);
            Assert.AreEqual("Parameters.mImages", imageReference.ParameterPath);
            Assert.AreEqual("@n_0002:Image", imageReference.RawReference);
            Assert.AreEqual("n_0002", imageReference.TargetNodeId);
            Assert.AreEqual("Image", imageReference.Port);
            NodeReferenceOccurrence expressionReference = preview.AffectedReferences.Single(item => item.SourceNodeId == "n_0004");
            Assert.AreEqual("Parameters.expression", expressionReference.ParameterPath);
            Assert.AreEqual("@n_0002:Score + 1", expressionReference.RawReference);
            Assert.AreEqual("Score", expressionReference.Port);
            Assert.AreEqual(beforePreview, NodeEditTestFixtures.Snapshot(document), "仅预览不得改动文档");

            NodeEditException unconfirmed = Assert.ThrowsException<NodeEditException>(
                () => _service.DeleteNode(document, flow, "n_0002", impactAcknowledged: false));
            Assert.AreEqual(NodeEditErrorCodes.DeleteRequiresConfirmation, unconfirmed.ErrorCode);
            Assert.IsNotNull(unconfirmed.DeletePreview);
            Assert.AreEqual(2, unconfirmed.DeletePreview.AffectedReferences.Count);
            Assert.AreEqual(beforePreview, NodeEditTestFixtures.Snapshot(document), "未确认拒绝不得改动文档");

            NodeDeleteEditResult deleted = _service.DeleteNode(document, flow, "n_0002", impactAcknowledged: true);
            Assert.AreEqual(NodeEditAction.Delete, deleted.Action);
            Assert.AreEqual("n_0002", deleted.NodeId);
            Assert.AreEqual("匹配1", deleted.NodeName);
            CollectionAssert.AreEqual(new[] { "n_0002" }, deleted.RemovedNodeIds.ToArray());
            CollectionAssert.AreEqual(new[] { "n_0002" }, deleted.RemovedLayoutNodes.ToArray());
            Assert.AreEqual(2, deleted.AffectedReferences.Count);
            Assert.IsFalse(flow.Nodes.Any(node => node.Id == "n_0002"));
            Assert.IsFalse(StudioLayoutService.TryGetNodeLayout(document, flow.Name, "n_0002", out _));
            Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(document, flow.Name, "n_0001", out _));
            Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(document, flow.Name, "n_0003", out _));
            ViewportLayoutEntry viewport;
            Assert.IsTrue(StudioLayoutService.TryGetViewport(document, flow.Name, out viewport));
            Assert.AreEqual(1.25, viewport.Zoom, 1e-9);

            Assert.AreEqual("@n_0002:Image", (string)NodeEditTestFixtures.Node(document, "n_0003").Parameters["mImages"]);
            Assert.AreEqual("@n_0002:Score + 1", (string)NodeEditTestFixtures.Node(document, "n_0004").Parameters["expression"]);
            OperationResult bind = NodeParameterBinder.Bind(NodeEditTestFixtures.Node(document, "n_0003"), null);
            Assert.IsFalse(bind.IsSuccess);
            Assert.AreEqual("PARAM_NODE_REF_UNRESOLVED", bind.ErrorCode);
        }

        [TestMethod]
        public void PreviewDelete_ConditionSubtree_ExcludesRemovedSubtreeReferences_AndDeletesWithoutConfirmationWhenNoRemainingImpact()
        {
            ProjectDocument<JObject> document = NodeEditTestFixtures.BuildDocument();
            ProjectFlow<JObject> flow = NodeEditTestFixtures.Flow(document);

            NodeDeletePreview preview = _service.PreviewDelete(document, flow, "n_0005");

            CollectionAssert.AreEqual(new[] { "n_0005", "n_0006" }, preview.RemovedNodeIds.ToArray());
            CollectionAssert.AreEqual(new[] { "n_0005", "n_0006" }, preview.RemovedLayoutNodeIds.ToArray());
            Assert.IsFalse(preview.HasImpact, "被删子树内部引用（内层计算→条件）不应算作剩余影响");
            Assert.AreEqual(0, preview.AffectedReferences.Count);

            NodeDeleteEditResult deleted = _service.DeleteNode(document, flow, "n_0005", impactAcknowledged: false);

            CollectionAssert.AreEqual(new[] { "n_0005", "n_0006" }, deleted.RemovedNodeIds.ToArray());
            CollectionAssert.AreEqual(new[] { "n_0005", "n_0006" }, deleted.RemovedLayoutNodes.ToArray());
            Assert.AreEqual(0, deleted.AffectedReferences.Count);
            Assert.IsFalse(flow.Nodes.Any(node => node.Id == "n_0005"));
            Assert.IsFalse(FlowNodeIdentity.WalkNodes(flow.Nodes).Any(node => node.Id == "n_0006"));
            Assert.IsFalse(StudioLayoutService.TryGetNodeLayout(document, flow.Name, "n_0005", out _));
            Assert.IsFalse(StudioLayoutService.TryGetNodeLayout(document, flow.Name, "n_0006", out _));
            Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(document, flow.Name, "n_0001", out _));
            Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(document, flow.Name, "n_0004", out _));
            ViewportLayoutEntry viewport;
            Assert.IsTrue(StudioLayoutService.TryGetViewport(document, flow.Name, out viewport));
            Assert.AreEqual(5.0, viewport.OffsetX, 1e-9);
            Assert.AreEqual(-6.0, viewport.OffsetY, 1e-9);
            Assert.AreEqual(1.25, viewport.Zoom, 1e-9);
        }

        [TestMethod]
        public void PreviewAndDelete_IncludeExtensionReferences_RejectNestedTarget_AndKeepDocumentOnRejection()
        {
            ProjectDocument<JObject> document = NodeEditTestFixtures.BuildDocument();
            ProjectFlow<JObject> flow = NodeEditTestFixtures.Flow(document);
            var extension = new FixedReferenceExtension("n_0004");

            NodeDeletePreview preview = _service.PreviewDelete(document, flow, "n_0004", new[] { extension });
            Assert.AreEqual(2, preview.AffectedReferences.Count);
            Assert.IsTrue(preview.AffectedReferences.Any(item => item.ParameterPath == "Station.datum" && item.RawReference == "@n_0004:Image"));
            Assert.IsTrue(preview.AffectedReferences.Any(item => item.SourceNodeId == "n_0005" && item.ParameterPath == "Parameters.mFuncStr1"));

            string before = NodeEditTestFixtures.Snapshot(document);
            NodeEditException unconfirmed = Assert.ThrowsException<NodeEditException>(
                () => _service.DeleteNode(document, flow, "n_0004", impactAcknowledged: false, extensions: new[] { extension }));
            Assert.AreEqual(NodeEditErrorCodes.DeleteRequiresConfirmation, unconfirmed.ErrorCode);
            Assert.AreEqual(before, NodeEditTestFixtures.Snapshot(document));

            NodeDeleteEditResult deleted = _service.DeleteNode(document, flow, "n_0004", impactAcknowledged: true, extensions: new[] { extension });
            Assert.AreEqual(2, deleted.AffectedReferences.Count);
            Assert.IsTrue(deleted.AffectedReferences.Any(item => item.ParameterPath == "Station.datum"));
            Assert.IsFalse(flow.Nodes.Any(node => node.Id == "n_0004"));

            ProjectDocument<JObject> nestedDocument = NodeEditTestFixtures.BuildDocument();
            ProjectFlow<JObject> nestedFlow = NodeEditTestFixtures.Flow(nestedDocument);
            string nestedBefore = NodeEditTestFixtures.Snapshot(nestedDocument);
            NodeEditException previewNested = Assert.ThrowsException<NodeEditException>(
                () => _service.PreviewDelete(nestedDocument, nestedFlow, "n_0006"));
            Assert.AreEqual(NodeEditErrorCodes.NotTopLevel, previewNested.ErrorCode);
            Assert.AreEqual(nestedBefore, NodeEditTestFixtures.Snapshot(nestedDocument));

            NodeEditException deleteNested = Assert.ThrowsException<NodeEditException>(
                () => _service.DeleteNode(nestedDocument, nestedFlow, "n_0006", impactAcknowledged: true));
            Assert.AreEqual(NodeEditErrorCodes.NotTopLevel, deleteNested.ErrorCode);
            Assert.AreEqual(nestedBefore, NodeEditTestFixtures.Snapshot(nestedDocument));
        }

        [TestMethod]
        public void PreviewDelete_ReportsTargetNodesReferencedByRemainingDescendantReference()
        {
            ProjectDocument<JObject> document = NodeEditTestFixtures.BuildDocument();
            ProjectFlow<JObject> flow = NodeEditTestFixtures.Flow(document);

            NodeDeletePreview preview = _service.PreviewDelete(document, flow, "n_0001");

            Assert.AreEqual(2, preview.AffectedReferences.Count);
            Assert.IsTrue(preview.AffectedReferences.Any(item => item.SourceNodeId == "n_0002" && item.ParameterPath == "Parameters.mImages"));
            Assert.IsTrue(preview.AffectedReferences.Any(item => item.SourceNodeId == "n_0006" && item.ParameterPath == "Parameters.expression"));
            CollectionAssert.AreEqual(new[] { "n_0001" }, preview.RemovedLayoutNodeIds.ToArray());
        }

        [TestMethod]
        public void CopyParameters_CapturesImmutableSnapshot_AndPasteSameType_RemapsOwnRoiKeys_PreservesReferences()
        {
            ProjectDocument<JObject> document = NodeEditTestFixtures.BuildDocument();
            ProjectFlow<JObject> flow = NodeEditTestFixtures.Flow(document);
            ProjectNode target = NodeEditTestFixtures.Node(document, "n_0003");
            target.ModelPath = "models/keep.shm";
            target.CalibrationRef = "calib-keep";
            target.IsEnabled = false;

            NodeParameterClipboard clipboard = _service.CopyParameters(document, flow, "n_0002");

            Assert.IsTrue(clipboard.HasValue);
            Assert.AreSame(document, clipboard.SourceDocument);
            Assert.AreEqual(NodeEditTestFixtures.Flow1Name, clipboard.SourceFlowName);
            Assert.AreEqual("n_0002", clipboard.SourceNodeId);
            Assert.AreEqual("匹配1", clipboard.SourceNodeName);
            Assert.AreEqual(ToolTypeIds.Matching, clipboard.ToolTypeId);
            JObject snapshot = clipboard.Parameters;
            Assert.AreEqual("@n_0001:Image", (string)snapshot["mImages"]);
            JObject snapshotRoi = (JObject)snapshot["mRoiList"];
            Assert.IsNotNull(snapshotRoi["匹配1Search"]);
            Assert.IsNotNull(snapshotRoi["匹配1Templet"]);
            snapshot["mImages"] = "tampered";
            snapshotRoi.Remove("匹配1Search");
            JObject freshSnapshot = clipboard.Parameters;
            Assert.AreEqual("@n_0001:Image", (string)freshSnapshot["mImages"], "剪贴板快照必须不可被外部修改");
            Assert.IsNotNull(((JObject)freshSnapshot["mRoiList"])["匹配1Search"]);

            NodePasteParametersEditResult pasted = _service.PasteParameters(document, flow, "n_0003", clipboard);

            Assert.AreEqual(NodeEditAction.PasteParameters, pasted.Action);
            Assert.AreEqual("n_0003", pasted.NodeId);
            Assert.AreEqual("匹配2", pasted.NodeName);
            Assert.AreEqual("n_0002", pasted.SourceNodeId);
            Assert.AreEqual("匹配1", pasted.SourceNodeName);
            Assert.AreEqual(ToolTypeIds.Matching, pasted.ToolTypeId);
            Assert.IsTrue(pasted.Changed);
            Assert.AreEqual(2, pasted.LocalRewrites.Count);
            Assert.IsTrue(pasted.LocalRewrites.Any(item => item.OldValue == "匹配1Search" && item.NewValue == "匹配2Search"));
            Assert.IsTrue(pasted.LocalRewrites.Any(item => item.OldValue == "匹配1Templet" && item.NewValue == "匹配2Templet"));

            Assert.AreEqual("@n_0001:Image", (string)target.Parameters["mImages"]);
            JObject targetRoi = (JObject)target.Parameters["mRoiList"];
            Assert.IsNotNull(targetRoi["匹配2Search"]);
            Assert.IsNotNull(targetRoi["匹配2Templet"]);
            Assert.IsNull(targetRoi["匹配1Search"]);
            Assert.IsNull(targetRoi["匹配1Templet"]);
            Assert.AreEqual("n_0003", target.Id);
            Assert.AreEqual("匹配2", target.Name);
            Assert.AreEqual("models/keep.shm", target.ModelPath, "参数复制粘贴不得覆盖模型路径");
            Assert.AreEqual("calib-keep", target.CalibrationRef, "参数复制粘贴不得覆盖标定引用");
            Assert.IsFalse(target.IsEnabled, "参数复制粘贴不得覆盖启用状态");
            Assert.IsTrue(NodeParameterBinder.Bind(target, null).IsSuccess);

            JObject sourceRoi = (JObject)NodeEditTestFixtures.Node(document, "n_0002").Parameters["mRoiList"];
            Assert.IsNotNull(sourceRoi["匹配1Search"], "源节点参数不得被粘贴改动");
            Assert.IsNotNull(sourceRoi["匹配1Templet"]);

            NodePasteParametersEditResult repeated = _service.PasteParameters(document, flow, "n_0003", clipboard);
            Assert.IsFalse(repeated.Changed);
            Assert.AreEqual(0, repeated.LocalRewrites.Count);
        }

        [TestMethod]
        public void PasteParameters_RejectsEmptyWrongTypeCrossFlowCrossDocumentAndDangling_WithoutMutation()
        {
            ProjectDocument<JObject> document = NodeEditTestFixtures.BuildDocument();
            ProjectFlow<JObject> flow1 = NodeEditTestFixtures.Flow(document);
            ProjectFlow<JObject> flow2 = NodeEditTestFixtures.Flow(document, NodeEditTestFixtures.Flow2Name);
            string before = NodeEditTestFixtures.Snapshot(document);

            NodeEditException empty = Assert.ThrowsException<NodeEditException>(
                () => _service.PasteParameters(document, flow1, "n_0003", NodeParameterClipboard.Empty));
            Assert.AreEqual(NodeEditErrorCodes.ClipboardEmpty, empty.ErrorCode);
            Assert.AreEqual(before, NodeEditTestFixtures.Snapshot(document));

            NodeEditException nullClipboard = Assert.ThrowsException<NodeEditException>(
                () => _service.PasteParameters(document, flow1, "n_0003", null));
            Assert.AreEqual(NodeEditErrorCodes.ClipboardEmpty, nullClipboard.ErrorCode);
            Assert.AreEqual(before, NodeEditTestFixtures.Snapshot(document));

            NodeParameterClipboard clipboard = _service.CopyParameters(document, flow1, "n_0002");

            NodeEditException wrongType = Assert.ThrowsException<NodeEditException>(
                () => _service.PasteParameters(document, flow1, "n_0004", clipboard));
            Assert.AreEqual(NodeEditErrorCodes.ParameterTypeMismatch, wrongType.ErrorCode);
            Assert.AreEqual(before, NodeEditTestFixtures.Snapshot(document));

            NodeEditException crossFlow = Assert.ThrowsException<NodeEditException>(
                () => _service.PasteParameters(document, flow2, "n_0008", clipboard));
            Assert.AreEqual(NodeEditErrorCodes.ClipboardFlowMismatch, crossFlow.ErrorCode);
            Assert.AreEqual(before, NodeEditTestFixtures.Snapshot(document));

            ProjectDocument<JObject> otherDocument = NodeEditTestFixtures.BuildDocument();
            string otherBefore = NodeEditTestFixtures.Snapshot(otherDocument);
            NodeEditException crossDocument = Assert.ThrowsException<NodeEditException>(
                () => _service.PasteParameters(otherDocument, NodeEditTestFixtures.Flow(otherDocument), "n_0003", clipboard));
            Assert.AreEqual(NodeEditErrorCodes.ClipboardDocumentMismatch, crossDocument.ErrorCode);
            Assert.AreEqual(otherBefore, NodeEditTestFixtures.Snapshot(otherDocument));

            ProjectDocument<JObject> danglingDocument = NodeEditTestFixtures.BuildDocument();
            ProjectFlow<JObject> danglingFlow = NodeEditTestFixtures.Flow(danglingDocument);
            NodeParameterClipboard danglingClipboard = _service.CopyParameters(danglingDocument, danglingFlow, "n_0002");
            _service.DeleteNode(danglingDocument, danglingFlow, "n_0001", impactAcknowledged: true);
            string afterDelete = NodeEditTestFixtures.Snapshot(danglingDocument);
            NodeEditException dangling = Assert.ThrowsException<NodeEditException>(
                () => _service.PasteParameters(danglingDocument, danglingFlow, "n_0003", danglingClipboard));
            Assert.AreEqual(NodeEditErrorCodes.ParametersInvalid, dangling.ErrorCode);
            Assert.AreEqual("PARAM_NODE_REF_UNRESOLVED", dangling.DetailCode);
            Assert.AreEqual(afterDelete, NodeEditTestFixtures.Snapshot(danglingDocument), "粘贴校验失败不得改动目标节点");

            ProjectDocument<JObject> invalidDocument = NodeEditTestFixtures.BuildDocument(withLayout: false);
            ProjectFlow<JObject> invalidFlow = NodeEditTestFixtures.Flow(invalidDocument);
            NodeEditTestFixtures.Node(invalidDocument, "n_0004").Parameters["expression"] = "@n_9999:Result";
            FlowNodeIdentity.Attach(invalidFlow);
            string invalidBefore = NodeEditTestFixtures.Snapshot(invalidDocument);
            NodeEditException invalidSource = Assert.ThrowsException<NodeEditException>(
                () => _service.CopyParameters(invalidDocument, invalidFlow, "n_0004"));
            Assert.AreEqual(NodeEditErrorCodes.ParametersInvalid, invalidSource.ErrorCode);
            Assert.AreEqual("PARAM_NODE_REF_UNRESOLVED", invalidSource.DetailCode);
            Assert.AreEqual(invalidBefore, NodeEditTestFixtures.Snapshot(invalidDocument));
        }

        [TestMethod]
        public void PasteParameters_MatchingRoiKeyConflict_IsRejectedWithoutMutation_AndArrayRoiIsRemapped()
        {
            ProjectDocument<JObject> document = NodeEditTestFixtures.BuildDocument(withLayout: false);
            ProjectFlow<JObject> flow = NodeEditTestFixtures.Flow(document);
            ProjectNode source = NodeEditTestFixtures.Node(document, "n_0002");
            ((JObject)source.Parameters["mRoiList"])["匹配2Search"] = new JObject { ["row1"] = 2.0, ["col1"] = 2.0, ["row2"] = 8.0, ["col2"] = 8.0 };
            NodeParameterClipboard clipboard = _service.CopyParameters(document, flow, source.Id);
            ProjectNode target = NodeEditTestFixtures.Node(document, "n_0003");
            string targetBefore = target.Parameters.ToString();

            NodeEditException conflict = Assert.ThrowsException<NodeEditException>(
                () => _service.PasteParameters(document, flow, "n_0003", clipboard));

            Assert.AreEqual(NodeEditErrorCodes.ParameterRoiConflict, conflict.ErrorCode);
            Assert.AreEqual(targetBefore, target.Parameters.ToString());
            Assert.IsNotNull(((JObject)target.Parameters["mRoiList"])["匹配2Search"]);

            ProjectDocument<JObject> arrayDocument = NodeEditTestFixtures.BuildDocument(withLayout: false);
            ProjectFlow<JObject> arrayFlow = NodeEditTestFixtures.Flow(arrayDocument);
            ProjectNode arraySource = NodeEditTestFixtures.Node(arrayDocument, "n_0002");
            arraySource.Parameters["rois"] = new JArray
            {
                new JObject { ["Name"] = "匹配1Search", ["Type"] = "rect" },
                new JObject { ["name"] = "匹配1Templet", ["Type"] = "rect" }
            };
            arraySource.Parameters.Remove("mRoiList");
            NodeParameterClipboard arrayClipboard = _service.CopyParameters(arrayDocument, arrayFlow, "n_0002");

            NodePasteParametersEditResult arrayPasted = _service.PasteParameters(arrayDocument, arrayFlow, "n_0003", arrayClipboard);

            Assert.IsTrue(arrayPasted.Changed);
            JArray pastedRois = (JArray)NodeEditTestFixtures.Node(arrayDocument, "n_0003").Parameters["rois"];
            Assert.AreEqual("匹配2Search", (string)pastedRois[0]["Name"]);
            Assert.AreEqual("匹配2Templet", (string)pastedRois[1]["name"]);
        }

        [TestMethod]
        public void CopyNode_RejectsSourceWithUnresolvedReference_WithoutMutation()
        {
            ProjectDocument<JObject> document = NodeEditTestFixtures.BuildDocument();
            ProjectFlow<JObject> flow = NodeEditTestFixtures.Flow(document);
            NodeEditTestFixtures.Node(document, "n_0002").Parameters["mImages"] = "@n_9999:Image";
            FlowNodeIdentity.Attach(flow);
            string before = NodeEditTestFixtures.Snapshot(document);
            int nodeCountBefore = flow.Nodes.Count;

            NodeEditException error = Assert.ThrowsException<NodeEditException>(() => _service.CopyNode(document, flow, "n_0002"));

            Assert.AreEqual(NodeEditErrorCodes.ParametersInvalid, error.ErrorCode);
            Assert.AreEqual("PARAM_NODE_REF_UNRESOLVED", error.DetailCode);
            Assert.AreEqual(before, NodeEditTestFixtures.Snapshot(document));
            Assert.AreEqual(nodeCountBefore, flow.Nodes.Count);
        }

        [TestMethod]
        public void MatchingLocalRoiKeyConflict_OnRenameOrCopy_IsRejectedExplicitly_WithoutMutation()
        {
            ProjectDocument<JObject> renameDocument = NodeEditTestFixtures.BuildDocument(withLayout: false);
            ProjectFlow<JObject> renameFlow = NodeEditTestFixtures.Flow(renameDocument);
            ProjectNode renameSource = NodeEditTestFixtures.Node(renameDocument, "n_0002");
            ((JObject)renameSource.Parameters["mRoiList"])["新匹配Search"] = new JObject { ["row1"] = 3.0, ["col1"] = 3.0, ["row2"] = 7.0, ["col2"] = 7.0 };
            string renameBefore = NodeEditTestFixtures.Snapshot(renameDocument);

            NodeEditException renameError = Assert.ThrowsException<NodeEditException>(
                () => _service.RenameNode(renameDocument, renameFlow, "n_0002", "新匹配"));

            Assert.AreEqual(NodeEditErrorCodes.LocalRoiKeyConflict, renameError.ErrorCode);
            Assert.AreEqual(renameBefore, NodeEditTestFixtures.Snapshot(renameDocument));
            Assert.AreEqual("匹配1", NodeEditTestFixtures.Node(renameDocument, "n_0002").Name);

            ProjectDocument<JObject> copyDocument = NodeEditTestFixtures.BuildDocument(withLayout: false);
            ProjectFlow<JObject> copyFlow = NodeEditTestFixtures.Flow(copyDocument);
            ProjectNode copySource = NodeEditTestFixtures.Node(copyDocument, "n_0002");
            ((JObject)copySource.Parameters["mRoiList"])["匹配1_1Search"] = new JObject { ["row1"] = 4.0, ["col1"] = 4.0, ["row2"] = 6.0, ["col2"] = 6.0 };
            string copyBefore = NodeEditTestFixtures.Snapshot(copyDocument);
            int nodeCountBefore = copyFlow.Nodes.Count;

            NodeEditException copyError = Assert.ThrowsException<NodeEditException>(() => _service.CopyNode(copyDocument, copyFlow, "n_0002"));

            Assert.AreEqual(NodeEditErrorCodes.LocalRoiKeyConflict, copyError.ErrorCode);
            Assert.AreEqual(copyBefore, NodeEditTestFixtures.Snapshot(copyDocument));
            Assert.AreEqual(nodeCountBefore, copyFlow.Nodes.Count);
        }

        private sealed class FixedReferenceExtension : IProjectReferenceExtension
        {
            private readonly string _targetNodeId;

            public FixedReferenceExtension(string targetNodeId)
            {
                _targetNodeId = targetNodeId;
            }

            public string ExtensionId => "test.extension";

            public void ValidateFlowMigration<TStation>(ProjectFlow<TStation> flow, ProjectReferenceMigrationContext context)
            {
            }

            public void ApplyFlowMigration<TStation>(ProjectFlow<TStation> flow, ProjectReferenceMigrationContext context)
            {
            }

            public void CollectFlowReferences<TStation>(ProjectFlow<TStation> flow, string targetNodeId, ProjectReferenceCollectionContext context)
            {
                if (string.Equals(targetNodeId, _targetNodeId, StringComparison.Ordinal))
                {
                    context.AddOccurrence(new NodeReferenceOccurrence(
                        string.Empty,
                        "工站设置",
                        "Station.datum",
                        "@" + targetNodeId + ":Image",
                        targetNodeId,
                        "目标节点",
                        "Image"));
                }
            }
        }
    }
}
