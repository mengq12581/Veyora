using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.Editing.Nodes;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// 节点右键菜单组件与强类型请求定向测试（纯逻辑、不开实窗）：B1-09 菜单项顺序与能力保护、
    /// B1-15 禁用/启用文案与状态、只读保护、参数能力校验与 Execute 分派。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class NodeEditMenuTests
    {
        private readonly NodeEditService _service = new NodeEditService();
        private readonly NodeEditMenuBuilder _builder = new NodeEditMenuBuilder();

        [TestMethod]
        public void BuildMenu_ExposesB109ItemsInOrder_WithCapabilityGatingAndTypedRequests()
        {
            ProjectDocument<JObject> document = NodeEditTestFixtures.BuildDocument();
            ProjectFlow<JObject> flow = NodeEditTestFixtures.Flow(document);

            NodeEditMenu menu = _builder.Build(document, flow, "n_0002", NodeParameterClipboard.Empty);

            Assert.AreEqual("n_0002", menu.NodeId);
            Assert.AreEqual("匹配1", menu.NodeName);
            Assert.AreEqual(ToolTypeIds.Matching, menu.ToolTypeId);
            Assert.IsTrue(menu.IsNodeResolved);
            Assert.IsTrue(menu.IsNodeEnabled);
            Assert.IsFalse(menu.IsBlocked);
            CollectionAssert.AreEqual(
                new[]
                {
                    NodeEditAction.Disconnect,
                    NodeEditAction.Delete,
                    NodeEditAction.Copy,
                    NodeEditAction.CopyParameters,
                    NodeEditAction.PasteParameters,
                    NodeEditAction.Rename,
                    NodeEditAction.SetEnabled
                },
                menu.Items.Select(item => item.Action).ToArray());
            CollectionAssert.AreEqual(
                new[] { "断开连接", "删除", "复制", "复制参数", "粘贴参数", "重命名", "禁用" },
                menu.Items.Select(item => item.Label).ToArray());

            NodeEditMenuItem disconnect = menu.Find(NodeEditAction.Disconnect);
            Assert.IsFalse(disconnect.IsAvailable);
            Assert.AreEqual(NodeEditErrorCodes.CapabilityDisconnectNotInstalled, disconnect.UnavailableCode);
            Assert.IsNull(disconnect.Request);

            NodeEditMenuItem delete = menu.Find(NodeEditAction.Delete);
            Assert.IsTrue(delete.IsAvailable);
            Assert.IsInstanceOfType(delete.Request, typeof(DeleteNodeEditRequest));
            Assert.AreEqual("n_0002", delete.Request.NodeId);
            Assert.IsFalse(((DeleteNodeEditRequest)delete.Request).ImpactAcknowledged);

            NodeEditMenuItem copy = menu.Find(NodeEditAction.Copy);
            Assert.IsTrue(copy.IsAvailable);
            Assert.IsInstanceOfType(copy.Request, typeof(CopyNodeEditRequest));
            Assert.AreEqual("n_0002", copy.Request.NodeId);

            NodeEditMenuItem copyParameters = menu.Find(NodeEditAction.CopyParameters);
            Assert.IsTrue(copyParameters.IsAvailable);
            Assert.IsInstanceOfType(copyParameters.Request, typeof(CopyParametersEditRequest));
            Assert.AreEqual("n_0002", copyParameters.Request.NodeId);

            NodeEditMenuItem paste = menu.Find(NodeEditAction.PasteParameters);
            Assert.IsFalse(paste.IsAvailable, "空剪贴板时粘贴参数应按真实能力置灰");
            Assert.AreEqual(NodeEditErrorCodes.ClipboardEmpty, paste.UnavailableCode);
            Assert.IsInstanceOfType(paste.Request, typeof(PasteParametersEditRequest));
            Assert.AreSame(NodeParameterClipboard.Empty, ((PasteParametersEditRequest)paste.Request).Clipboard);
            Assert.IsFalse(((PasteParametersEditRequest)paste.Request).Clipboard.HasValue);

            NodeEditMenuItem rename = menu.Find(NodeEditAction.Rename);
            Assert.IsTrue(rename.IsAvailable);
            Assert.IsInstanceOfType(rename.Request, typeof(RenameNodeEditRequest));
            Assert.IsNull(((RenameNodeEditRequest)rename.Request).NewName);

            NodeEditMenuItem setEnabled = menu.Find(NodeEditAction.SetEnabled);
            Assert.IsTrue(setEnabled.IsAvailable);
            Assert.IsInstanceOfType(setEnabled.Request, typeof(SetNodeEnabledEditRequest));
            Assert.IsFalse(((SetNodeEnabledEditRequest)setEnabled.Request).IsEnabled);

            NodeParameterClipboard clipboard = _service.CopyParameters(document, flow, "n_0002");
            NodeEditMenu pasteMenu = _builder.Build(document, flow, "n_0003", clipboard);
            NodeEditMenuItem pasteReady = pasteMenu.Find(NodeEditAction.PasteParameters);
            Assert.IsTrue(pasteReady.IsAvailable);
            Assert.IsInstanceOfType(pasteReady.Request, typeof(PasteParametersEditRequest));
            Assert.AreSame(clipboard, ((PasteParametersEditRequest)pasteReady.Request).Clipboard);

            NodeEditMenu wrongTypeMenu = _builder.Build(document, flow, "n_0004", clipboard);
            NodeEditMenuItem wrongTypePaste = wrongTypeMenu.Find(NodeEditAction.PasteParameters);
            Assert.IsFalse(wrongTypePaste.IsAvailable);
            Assert.AreEqual(NodeEditErrorCodes.ParameterTypeMismatch, wrongTypePaste.UnavailableCode);
        }

        [TestMethod]
        public void BuildMenu_ToggleLabelFollowsB115State_AndNestedMissingOrProtectedTargetsAreUnavailable()
        {
            ProjectDocument<JObject> document = NodeEditTestFixtures.BuildDocument();
            ProjectFlow<JObject> flow = NodeEditTestFixtures.Flow(document);

            _service.SetNodeEnabled(document, flow, "n_0002", false);
            NodeEditMenu disabledMenu = _builder.Build(document, flow, "n_0002", null);
            Assert.IsFalse(disabledMenu.IsNodeEnabled);
            NodeEditMenuItem enableItem = disabledMenu.Find(NodeEditAction.SetEnabled);
            Assert.IsTrue(enableItem.IsAvailable);
            Assert.AreEqual("启用", enableItem.Label);
            Assert.IsTrue(((SetNodeEnabledEditRequest)enableItem.Request).IsEnabled);
            Assert.IsTrue(disabledMenu.Find(NodeEditAction.Rename).IsAvailable);
            Assert.IsTrue(disabledMenu.Find(NodeEditAction.Copy).IsAvailable);
            Assert.IsTrue(disabledMenu.Find(NodeEditAction.Delete).IsAvailable);
            Assert.IsTrue(disabledMenu.Find(NodeEditAction.CopyParameters).IsAvailable);

            NodeEditMenu nestedMenu = _builder.Build(document, flow, "n_0006", null);
            Assert.IsFalse(nestedMenu.IsNodeResolved);
            Assert.IsTrue(nestedMenu.IsBlocked);
            Assert.AreEqual(NodeEditErrorCodes.NotTopLevel, nestedMenu.BlockCode);
            foreach (NodeEditAction action in ImplementedActions())
            {
                NodeEditMenuItem item = nestedMenu.Find(action);
                Assert.IsFalse(item.IsAvailable, "嵌套节点 " + action + " 应不可用");
                Assert.AreEqual(NodeEditErrorCodes.NotTopLevel, item.UnavailableCode);
                Assert.IsNotNull(item.Request, "能力不可用条目仍应携带强类型请求，由服务端再次拒绝");
            }

            Assert.IsFalse(nestedMenu.Find(NodeEditAction.Disconnect).IsAvailable);
            Assert.AreEqual(NodeEditErrorCodes.CapabilityDisconnectNotInstalled, nestedMenu.Find(NodeEditAction.Disconnect).UnavailableCode);

            NodeEditMenu missingMenu = _builder.Build(document, flow, "n_9999", null);
            Assert.IsTrue(missingMenu.IsBlocked);
            Assert.AreEqual(NodeEditErrorCodes.NodeNotFound, missingMenu.BlockCode);
            Assert.IsFalse(missingMenu.Find(NodeEditAction.Delete).IsAvailable);
            Assert.AreEqual(NodeEditErrorCodes.NodeNotFound, missingMenu.Find(NodeEditAction.Delete).UnavailableCode);

            NodeEditMenu protectedMenu = _builder.Build(document, flow, "n_0002", null, isReadOnlyProtected: true, protectionReason: "存在无法回收的随包资源");
            Assert.IsTrue(protectedMenu.IsBlocked);
            Assert.AreEqual(NodeEditErrorCodes.ReadOnlyProtected, protectedMenu.BlockCode);
            Assert.AreEqual("存在无法回收的随包资源", protectedMenu.BlockReason);
            Assert.IsFalse(protectedMenu.Find(NodeEditAction.Delete).IsAvailable);
            Assert.AreEqual(NodeEditErrorCodes.ReadOnlyProtected, protectedMenu.Find(NodeEditAction.Delete).UnavailableCode);
            Assert.IsFalse(protectedMenu.Find(NodeEditAction.PasteParameters).IsAvailable);
            Assert.AreEqual(NodeEditErrorCodes.ReadOnlyProtected, protectedMenu.Find(NodeEditAction.PasteParameters).UnavailableCode);
            Assert.AreEqual(NodeEditErrorCodes.ReadOnlyProtected, protectedMenu.Find(NodeEditAction.SetEnabled).UnavailableCode);

            ProjectDocument<JObject> contentProtected = NodeEditTestFixtures.BuildDocument();
            contentProtected.Extensions["unknown.ext"] = new JObject { ["a"] = 1 };
            NodeEditMenu contentMenu = _builder.Build(contentProtected, NodeEditTestFixtures.Flow(contentProtected), "n_0002", null);
            Assert.IsTrue(contentMenu.IsBlocked);
            Assert.AreEqual(NodeEditErrorCodes.ProjectProtected, contentMenu.BlockCode);
            Assert.IsFalse(contentMenu.Find(NodeEditAction.Delete).IsAvailable);
            Assert.AreEqual(NodeEditErrorCodes.ProjectProtected, contentMenu.Find(NodeEditAction.Delete).UnavailableCode);
        }

        [TestMethod]
        public void BuildMenu_CopyAndPasteCapabilitiesReflectParameterValidity()
        {
            ProjectDocument<JObject> invalidDocument = NodeEditTestFixtures.BuildDocument(withLayout: false);
            ProjectFlow<JObject> invalidFlow = NodeEditTestFixtures.Flow(invalidDocument);
            NodeEditTestFixtures.Node(invalidDocument, "n_0002").Parameters["mImages"] = "@n_9999:Image";
            FlowNodeIdentity.Attach(invalidFlow);
            NodeEditMenu invalidMenu = _builder.Build(invalidDocument, invalidFlow, "n_0002", null);
            NodeEditMenuItem invalidCopy = invalidMenu.Find(NodeEditAction.Copy);
            Assert.IsFalse(invalidCopy.IsAvailable);
            Assert.AreEqual(NodeEditErrorCodes.ParametersInvalid, invalidCopy.UnavailableCode);
            NodeEditMenuItem invalidCopyParameters = invalidMenu.Find(NodeEditAction.CopyParameters);
            Assert.IsFalse(invalidCopyParameters.IsAvailable);
            Assert.AreEqual(NodeEditErrorCodes.ParametersInvalid, invalidCopyParameters.UnavailableCode);
            Assert.IsTrue(invalidMenu.Find(NodeEditAction.Rename).IsAvailable);
            Assert.IsTrue(invalidMenu.Find(NodeEditAction.Delete).IsAvailable);

            ProjectDocument<JObject> document = NodeEditTestFixtures.BuildDocument();
            ProjectFlow<JObject> flow = NodeEditTestFixtures.Flow(document);
            NodeParameterClipboard clipboard = _service.CopyParameters(document, flow, "n_0002");
            _service.DeleteNode(document, flow, "n_0001", impactAcknowledged: true);
            NodeEditMenu danglingMenu = _builder.Build(document, flow, "n_0003", clipboard);
            NodeEditMenuItem danglingPaste = danglingMenu.Find(NodeEditAction.PasteParameters);
            Assert.IsFalse(danglingPaste.IsAvailable);
            Assert.AreEqual(NodeEditErrorCodes.ParametersInvalid, danglingPaste.UnavailableCode);
        }

        [TestMethod]
        public void Execute_DispatchesTypedRequests_AndRejectsMissingNewNameOrUnconfirmedDelete()
        {
            ProjectDocument<JObject> document = NodeEditTestFixtures.BuildDocument();
            ProjectFlow<JObject> flow = NodeEditTestFixtures.Flow(document);

            NodeEditResult copyResult = _service.Execute(document, flow, new CopyNodeEditRequest("n_0002"));
            Assert.IsInstanceOfType(copyResult, typeof(NodeCopyEditResult));
            Assert.AreEqual(NodeEditAction.Copy, copyResult.Action);
            Assert.IsNotNull(((NodeCopyEditResult)copyResult).NewNodeId);

            NodeEditException missingName = Assert.ThrowsException<NodeEditException>(
                () => _service.Execute(document, flow, new RenameNodeEditRequest("n_0002")));
            Assert.AreEqual(NodeEditErrorCodes.NewNameRequired, missingName.ErrorCode);
            NodeEditResult renameResult = _service.Execute(document, flow, new RenameNodeEditRequest("n_0002").WithNewName("匹配甲"));
            Assert.IsInstanceOfType(renameResult, typeof(NodeRenameEditResult));
            Assert.AreEqual("匹配甲", ((NodeRenameEditResult)renameResult).NewName);

            NodeEditResult enableResult = _service.Execute(document, flow, new SetNodeEnabledEditRequest("n_0002", false));
            Assert.IsInstanceOfType(enableResult, typeof(NodeEnabledEditResult));
            Assert.IsFalse(((NodeEnabledEditResult)enableResult).IsEnabled);

            NodeEditResult copyParametersResult = _service.Execute(document, flow, new CopyParametersEditRequest("n_0002"));
            Assert.IsInstanceOfType(copyParametersResult, typeof(NodeCopyParametersEditResult));
            NodeParameterClipboard clipboard = ((NodeCopyParametersEditResult)copyParametersResult).Clipboard;
            Assert.IsTrue(clipboard.HasValue);
            Assert.AreEqual("匹配甲", clipboard.SourceNodeName);

            NodeEditResult pasteResult = _service.Execute(document, flow, new PasteParametersEditRequest("n_0003", clipboard));
            Assert.IsInstanceOfType(pasteResult, typeof(NodePasteParametersEditResult));
            Assert.IsTrue(((NodePasteParametersEditResult)pasteResult).Changed);

            NodeDeletePreview preview = _service.PreviewDelete(document, flow, "n_0002");
            DeleteNodeEditRequest unconfirmedRequest = preview.CreateRequest();
            Assert.IsFalse(unconfirmedRequest.ImpactAcknowledged);
            NodeEditException unconfirmed = Assert.ThrowsException<NodeEditException>(
                () => _service.Execute(document, flow, unconfirmedRequest));
            Assert.AreEqual(NodeEditErrorCodes.DeleteRequiresConfirmation, unconfirmed.ErrorCode);
            NodeEditResult deleteResult = _service.Execute(document, flow, preview.CreateRequest(impactAcknowledged: true));
            Assert.IsInstanceOfType(deleteResult, typeof(NodeDeleteEditResult));
            Assert.IsFalse(flow.Nodes.Any(node => node.Id == "n_0002"));
        }

        private static NodeEditAction[] ImplementedActions()
        {
            return new[]
            {
                NodeEditAction.Delete,
                NodeEditAction.Copy,
                NodeEditAction.CopyParameters,
                NodeEditAction.PasteParameters,
                NodeEditAction.Rename,
                NodeEditAction.SetEnabled
            };
        }
    }
}
