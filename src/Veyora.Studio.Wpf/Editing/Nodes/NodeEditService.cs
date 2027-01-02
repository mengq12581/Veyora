using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Studio.Wpf.Services;

namespace Veyora.Studio.Wpf.Editing.Nodes
{
    /// <summary>
    /// Studio 节点编辑服务（纯逻辑、零界面依赖）：以 <see cref="ProjectDocument{T}"/>（<c>T = JObject</c>）、
    /// 目标流程与节点永久 ID 为输入，复用 <see cref="NodeReferenceService"/> 完成顶层节点复制新 ID、重命名、
    /// 删除前影响提示与确认删除、禁用/启用、同类参数复制粘贴。
    /// 变更入口先执行内容级工程能力保护（节点 ID 模式、内置工具范围、studio.layout 结构与内容级只读保护检查），
    /// 对无法安全处理的情形以稳定错误码显式拒绝，并保证失败时文档不发生任何数据改动；
    /// 会话级只读保护（如工程包含 Studio 无法重新收集的随包资源）不由变更入口接收参数，
    /// 由调用方（ViewModel/菜单能力评估）在调用前拦截，其中 <see cref="EvaluateCapabilities"/> 接受
    /// <c>isReadOnlyProtected</c>/<c>protectionReason</c> 供菜单置灰使用。
    /// </summary>
    public sealed class NodeEditService
    {
        private static readonly NodeEditAction[] CapabilityActions =
        {
            NodeEditAction.Delete,
            NodeEditAction.Copy,
            NodeEditAction.CopyParameters,
            NodeEditAction.PasteParameters,
            NodeEditAction.Rename,
            NodeEditAction.SetEnabled
        };

        /// <summary>
        /// 执行强类型节点编辑请求（菜单组件生成、供后续界面命令直接分派）：
        /// 按请求类型分派到对应服务方法，保持与直接调用一致的能力保护、显式拒绝与失败不改文档语义。
        /// </summary>
        public NodeEditResult Execute(
            ProjectDocument<JObject> document,
            ProjectFlow<JObject> flow,
            NodeEditRequest request,
            IEnumerable<IProjectReferenceExtension> extensions = null)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            switch (request)
            {
                case CopyNodeEditRequest copy:
                    return CopyNode(document, flow, copy.NodeId);

                case RenameNodeEditRequest rename:
                    if (string.IsNullOrWhiteSpace(rename.NewName))
                    {
                        throw new NodeEditException(NodeEditErrorCodes.NewNameRequired, "重命名请求缺少新显示名，请先由界面收集用户输入。");
                    }

                    return RenameNode(document, flow, rename.NodeId, rename.NewName);

                case DeleteNodeEditRequest delete:
                    return DeleteNode(document, flow, delete.NodeId, delete.ImpactAcknowledged, extensions);

                case SetNodeEnabledEditRequest setEnabled:
                    return SetNodeEnabled(document, flow, setEnabled.NodeId, setEnabled.IsEnabled);

                case CopyParametersEditRequest copyParameters:
                    NodeParameterClipboard copied = CopyParameters(document, flow, copyParameters.NodeId);
                    return new NodeCopyParametersEditResult(copied.SourceNodeId, copied.SourceNodeName, copied);

                case PasteParametersEditRequest paste:
                    return PasteParameters(document, flow, paste.NodeId, paste.Clipboard);

                default:
                    throw new NodeEditException(
                        NodeEditErrorCodes.UnsupportedRequest,
                        "不支持的节点编辑请求类型：" + request.GetType().Name);
            }
        }

        /// <summary>
        /// 评估节点编辑能力（供菜单组件与后续命令启用状态使用）：不抛业务异常，
        /// 文档/目标被阻断或动作不可安全执行时以稳定原因码与中文原因返回不可用。
        /// 只读分析，不修改文档。
        /// </summary>
        public NodeEditCapabilities EvaluateCapabilities(
            ProjectDocument<JObject> document,
            ProjectFlow<JObject> flow,
            string nodeId,
            NodeParameterClipboard clipboard = null,
            bool isReadOnlyProtected = false,
            string protectionReason = null)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            ProjectNode target;
            EditBlock block = TryResolveTarget(document, flow, nodeId, isReadOnlyProtected, protectionReason, out target);
            if (block != null)
            {
                return BuildBlockedCapabilities(nodeId, block);
            }

            var byAction = new Dictionary<NodeEditAction, NodeEditCapability>();
            byAction[NodeEditAction.Delete] = Available(NodeEditAction.Delete);
            byAction[NodeEditAction.Rename] = Available(NodeEditAction.Rename);
            byAction[NodeEditAction.SetEnabled] = Available(NodeEditAction.SetEnabled);

            EditBlock subtreeBlock = ValidateSubtreeParameters(flow, target);
            if (subtreeBlock == null)
            {
                byAction[NodeEditAction.Copy] = Available(NodeEditAction.Copy);
            }
            else
            {
                byAction[NodeEditAction.Copy] = Unavailable(
                    NodeEditAction.Copy,
                    subtreeBlock.Code,
                    "复制节点被拒绝：" + subtreeBlock.Reason);
            }

            string errorCode;
            string errorMessage;
            if (TryProbeBind(flow, target.Id, target.Parameters, out errorCode, out errorMessage))
            {
                byAction[NodeEditAction.CopyParameters] = Available(NodeEditAction.CopyParameters);
            }
            else
            {
                byAction[NodeEditAction.CopyParameters] = Unavailable(
                    NodeEditAction.CopyParameters,
                    NodeEditErrorCodes.ParametersInvalid,
                    "复制参数被拒绝：源节点参数无法通过绑定校验：" + errorMessage);
            }

            JObject candidate;
            List<NodeReferenceRewrite> rewrites;
            EditBlock pasteBlock = BuildPasteCandidate(document, flow, target, clipboard, out candidate, out rewrites);
            if (pasteBlock == null)
            {
                byAction[NodeEditAction.PasteParameters] = Available(NodeEditAction.PasteParameters);
            }
            else
            {
                byAction[NodeEditAction.PasteParameters] = Unavailable(
                    NodeEditAction.PasteParameters,
                    pasteBlock.Code,
                    pasteBlock.Reason);
            }

            var items = new List<NodeEditCapability>(CapabilityActions.Length);
            foreach (NodeEditAction action in CapabilityActions)
            {
                NodeEditCapability capability;
                if (byAction.TryGetValue(action, out capability) && capability != null)
                {
                    items.Add(capability);
                }
            }

            return new NodeEditCapabilities(
                nodeId,
                target.Name ?? string.Empty,
                target.ToolTypeId ?? string.Empty,
                true,
                target.IsEnabled,
                false,
                string.Empty,
                string.Empty,
                items);
        }

        private static NodeEditCapability Available(NodeEditAction action)
        {
            return new NodeEditCapability(action, true, null, null);
        }

        private static NodeEditCapability Unavailable(NodeEditAction action, string code, string reason)
        {
            return new NodeEditCapability(action, false, code, reason);
        }

        private static NodeEditCapabilities BuildBlockedCapabilities(string nodeId, EditBlock block)
        {
            var items = new List<NodeEditCapability>(CapabilityActions.Length);
            foreach (NodeEditAction action in CapabilityActions)
            {
                items.Add(new NodeEditCapability(action, false, block.Code, block.Reason));
            }

            return new NodeEditCapabilities(
                nodeId,
                string.Empty,
                string.Empty,
                false,
                false,
                true,
                block.Code,
                block.Reason,
                items);
        }

        /// <summary>
        /// 复制顶层节点及其嵌套子树：为副本生成新永久 ID 与唯一显示名（<c>原名_1</c> 递增），
        /// 仅重映射复制集合内部引用并更新 Matching 局部 ROI 键；不复制布局条目，外部引用保持指向原节点。
        /// 嵌套节点、受保护工程、非 ID 模式或布局无效时显式拒绝且不改动文档。
        /// </summary>
        public NodeCopyEditResult CopyNode(ProjectDocument<JObject> document, ProjectFlow<JObject> flow, string nodeId)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            ProjectNode target;
            EditBlock block = TryResolveTarget(document, flow, nodeId, false, null, out target);
            if (block != null)
            {
                throw block.ToException();
            }

            EditBlock parameterBlock = ValidateSubtreeParameters(flow, target);
            if (parameterBlock != null)
            {
                throw parameterBlock.ToException();
            }

            var nodesSnapshot = new List<ProjectNode>(flow.Nodes);
            string sourceName = target.Name ?? string.Empty;
            try
            {
                // 文档级重载会扫描全工程流程的已占 ID 与显示名，保证跨流程唯一。
                NodeCopyResult copy = NodeReferenceService.CopyNode(document, flow, nodeId);
                if (copy == null || copy.Node == null)
                {
                    throw new NodeEditException(NodeEditErrorCodes.CoreRejected, "节点复制未返回有效副本。");
                }

                // 内核复制在局部 ROI 键冲突时会跳过改名；此处显式识别残留旧名键并拒绝，避免副本局部键不一致。
                if (string.Equals(target.ToolTypeId, ToolTypeIds.Matching, StringComparison.Ordinal)
                    && HasStaleMatchingRoiKeys(copy.Node, sourceName))
                {
                    throw new NodeEditException(
                        NodeEditErrorCodes.LocalRoiKeyConflict,
                        "复制 Matching 节点时局部 ROI 键与副本新显示名冲突，拒绝不安全复制。");
                }

                // NodeReferenceService 只返回未挂载的副本；由编辑服务追加到顶层并刷新身份快照。
                flow.Nodes.Add(copy.Node);
                FlowNodeIdentity.Attach(flow);
                return new NodeCopyEditResult(nodeId, sourceName, copy);
            }
            catch (NodeEditException ex)
            {
                RestoreFlowNodes(flow, nodesSnapshot, ex);
                throw;
            }
            catch (Exception ex)
            {
                var wrapped = new NodeEditException(NodeEditErrorCodes.CoreRejected, "复制节点失败：" + ex.Message, null, ex);
                RestoreFlowNodes(flow, nodesSnapshot, wrapped);
                throw wrapped;
            }
        }

        /// <summary>
        /// 重命名顶层节点：保持永久 ID 与全部跨节点 ID 引用不变，仅更新自身显示名与 Matching 局部 ROI 键；
        /// 空名、'@' 前缀、与流程内名称或节点 ID 冲突时显式拒绝且不改动文档。
        /// </summary>
        public NodeRenameEditResult RenameNode(ProjectDocument<JObject> document, ProjectFlow<JObject> flow, string nodeId, string newName)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            ProjectNode target;
            EditBlock block = TryResolveTarget(document, flow, nodeId, false, null, out target);
            if (block != null)
            {
                throw block.ToException();
            }

            string normalized = newName == null ? string.Empty : newName.Trim();
            if (normalized.Length == 0)
            {
                throw new NodeEditException(NodeEditErrorCodes.RenameNameEmpty, "节点显示名不能为空。");
            }

            if (normalized[0] == NodeIds.ReferencePrefix)
            {
                throw new NodeEditException(NodeEditErrorCodes.RenameNamePrefixForbidden, "节点显示名不得以 '@' 开头：" + normalized);
            }

            NodeIdentitySnapshot snapshot = FlowNodeIdentity.Attach(flow);
            ProjectNode idConflict;
            if (snapshot.TryGetById(normalized, out idConflict))
            {
                throw new NodeEditException(NodeEditErrorCodes.RenameNameConflict, "节点显示名不得与流程内节点 ID 冲突：" + normalized);
            }

            ProjectNode nameConflict;
            if (snapshot.TryGetByName(normalized, out nameConflict) && !ReferenceEquals(nameConflict, target))
            {
                throw new NodeEditException(NodeEditErrorCodes.RenameNameConflict, "流程中已存在同名节点：" + normalized);
            }

            string oldName = target.Name ?? string.Empty;
            if (string.Equals(oldName, normalized, StringComparison.Ordinal))
            {
                return new NodeRenameEditResult(nodeId, oldName, normalized, new List<NodeReferenceRewrite>(), false);
            }

            // 内核改名遇局部 ROI 键冲突会跳过该键；先显式拒绝，避免部分改名造成的局部键不一致。
            EditBlock roiBlock = CheckMatchingRoiKeyConflict(target, oldName, normalized);
            if (roiBlock != null)
            {
                throw roiBlock.ToException();
            }

            var nodeSnapshot = new NodeStateSnapshot(target);
            try
            {
                NodeRenameResult result = NodeReferenceService.RenameNode(flow, nodeId, normalized);
                return new NodeRenameEditResult(
                    nodeId,
                    result.OldName,
                    result.NewName,
                    result.LocalRewrites,
                    !string.Equals(result.OldName, result.NewName, StringComparison.Ordinal));
            }
            catch (Exception ex)
            {
                NodeEditException primary = ex as NodeEditException
                    ?? new NodeEditException(NodeEditErrorCodes.CoreRejected, "重命名节点失败：" + ex.Message, null, ex);
                nodeSnapshot.Restore(primary);
                RestoreFlowIdentity(flow, primary);
                throw primary;
            }
        }

        /// <summary>
        /// 设置顶层节点启用状态（B1-15）：禁用节点仍保留在流程中但不参与执行，重新启用后恢复；
        /// 仅改变 <see cref="ProjectNode.IsEnabled"/>，不触碰引用、布局与参数。
        /// </summary>
        public NodeEnabledEditResult SetNodeEnabled(ProjectDocument<JObject> document, ProjectFlow<JObject> flow, string nodeId, bool isEnabled)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            ProjectNode target;
            EditBlock block = TryResolveTarget(document, flow, nodeId, false, null, out target);
            if (block != null)
            {
                throw block.ToException();
            }

            bool wasEnabled = target.IsEnabled;
            string nodeName = target.Name ?? string.Empty;
            bool changed = wasEnabled != isEnabled;
            if (changed)
            {
                try
                {
                    target.IsEnabled = isEnabled;
                }
                catch (Exception ex)
                {
                    target.IsEnabled = wasEnabled;
                    throw new NodeEditException(NodeEditErrorCodes.CoreRejected, "切换节点启用状态失败：" + ex.Message, null, ex);
                }
            }

            return new NodeEnabledEditResult(nodeId, nodeName, wasEnabled, isEnabled, changed);
        }

        /// <summary>
        /// 复制顶层节点参数到内存剪贴板：捕获前先以探针绑定校验源节点参数（引用悬空、旧名称引用、
        /// 畸形引用或类型错误时显式拒绝），成功返回不可变深拷贝快照。
        /// </summary>
        public NodeParameterClipboard CopyParameters(ProjectDocument<JObject> document, ProjectFlow<JObject> flow, string nodeId)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            ProjectNode target;
            EditBlock block = TryResolveTarget(document, flow, nodeId, false, null, out target);
            if (block != null)
            {
                throw block.ToException();
            }

            string errorCode;
            string errorMessage;
            if (!TryProbeBind(flow, target.Id, target.Parameters, out errorCode, out errorMessage))
            {
                throw new NodeEditException(
                    NodeEditErrorCodes.ParametersInvalid,
                    "源节点 " + target.Name + " 的参数无法通过绑定校验，拒绝复制参数：" + errorMessage,
                    errorCode);
            }

            return new NodeParameterClipboard(
                document,
                flow.Name,
                target.Id,
                target.Name ?? string.Empty,
                target.ToolTypeId ?? string.Empty,
                target.Parameters ?? new JObject());
        }

        /// <summary>
        /// 将剪贴板参数粘贴到同类型顶层节点：仅允许同一工程文档、同一流程、同一工具类型；
        /// Matching 参数按源/目标显示名重映射节点局部 ROI 键（冲突时显式拒绝），
        /// 粘贴前以探针绑定校验引用与参数结构；仅替换目标节点 Parameters，不改名、不改 ID、
        /// 不改模型/标定引用与启用状态；任何失败均不改动文档。
        /// </summary>
        public NodePasteParametersEditResult PasteParameters(
            ProjectDocument<JObject> document,
            ProjectFlow<JObject> flow,
            string nodeId,
            NodeParameterClipboard clipboard)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            ProjectNode target;
            EditBlock block = TryResolveTarget(document, flow, nodeId, false, null, out target);
            if (block != null)
            {
                throw block.ToException();
            }

            JObject candidate;
            List<NodeReferenceRewrite> rewrites;
            EditBlock candidateBlock = BuildPasteCandidate(document, flow, target, clipboard, out candidate, out rewrites);
            if (candidateBlock != null)
            {
                throw candidateBlock.ToException();
            }

            bool changed = target.Parameters == null || !JToken.DeepEquals(target.Parameters, candidate);
            var snapshot = new NodeStateSnapshot(target);
            try
            {
                target.Parameters = candidate;
                return new NodePasteParametersEditResult(
                    nodeId,
                    target.Name ?? string.Empty,
                    clipboard.SourceNodeId,
                    clipboard.SourceNodeName,
                    clipboard.ToolTypeId,
                    changed ? rewrites : new List<NodeReferenceRewrite>(),
                    changed);
            }
            catch (Exception ex)
            {
                NodeEditException primary = ex as NodeEditException
                    ?? new NodeEditException(NodeEditErrorCodes.CoreRejected, "粘贴参数失败：" + ex.Message, null, ex);
                snapshot.Restore(primary);
                RestoreFlowIdentity(flow, primary);
                throw primary;
            }
        }

        /// <summary>
        /// 删除前影响预览：结构化扫描流程内剩余节点与扩展字段中指向被删节点（含嵌套子孙）的全部引用，
        /// 并列出将清理的布局条目；不修改文档，供界面在删除前提示用户。
        /// </summary>
        public NodeDeletePreview PreviewDelete(
            ProjectDocument<JObject> document,
            ProjectFlow<JObject> flow,
            string nodeId,
            IEnumerable<IProjectReferenceExtension> extensions = null)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            ProjectNode target;
            EditBlock block = TryResolveTarget(document, flow, nodeId, false, null, out target);
            if (block != null)
            {
                throw block.ToException();
            }

            return BuildDeletePreview(document, flow, target, extensions);
        }

        /// <summary>
        /// 删除顶层节点（含其嵌套子树）：存在剩余引用影响时必须显式确认，否则以
        /// <see cref="NodeEditErrorCodes.DeleteRequiresConfirmation"/> 拒绝并随异常返回影响预览；
        /// 确认后经 <see cref="NodeReferenceService.DeleteNode{TStation}(ProjectDocument{TStation}, ProjectFlow{TStation}, string, IEnumerable{IProjectReferenceExtension})"/>
        /// 移除节点、清理对应布局条目且不改写剩余引用（悬空引用显式暴露，不静默断链）。
        /// </summary>
        public NodeDeleteEditResult DeleteNode(
            ProjectDocument<JObject> document,
            ProjectFlow<JObject> flow,
            string nodeId,
            bool impactAcknowledged,
            IEnumerable<IProjectReferenceExtension> extensions = null)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            ProjectNode target;
            EditBlock block = TryResolveTarget(document, flow, nodeId, false, null, out target);
            if (block != null)
            {
                throw block.ToException();
            }

            NodeDeletePreview preview = BuildDeletePreview(document, flow, target, extensions);
            if (preview.HasImpact && !impactAcknowledged)
            {
                throw new NodeEditException(
                    NodeEditErrorCodes.DeleteRequiresConfirmation,
                    "删除节点 " + preview.NodeName + "（" + preview.NodeId + "）会影响 "
                    + preview.AffectedReferences.Count + " 处引用，请先核对影响清单并显式确认后再删除。",
                    null,
                    null,
                    preview);
            }

            var snapshot = new DocumentFlowSnapshot(document, flow);
            try
            {
                NodeDeleteResult result = NodeReferenceService.DeleteNode(document, flow, nodeId, extensions);
                return new NodeDeleteEditResult(
                    nodeId,
                    result.NodeName,
                    result.RemovedNodeIds,
                    result.AffectedReferences,
                    result.RemovedLayoutNodes);
            }
            catch (NodeEditException ex)
            {
                snapshot.Restore(ex);
                throw;
            }
            catch (Exception ex)
            {
                var wrapped = new NodeEditException(NodeEditErrorCodes.CoreRejected, "删除节点失败：" + ex.Message, null, ex);
                snapshot.Restore(wrapped);
                throw wrapped;
            }
        }

        /// <summary>
        /// 解析并校验编辑目标：按只读保护、文档/流程一致性、内容只读保护、节点 ID 模式、
        /// 流程身份快照与 studio.layout 结构顺序检查，最后定位顶层目标节点。
        /// 返回 null 表示可安全编辑；否则返回携带稳定错误码的阻断信息。
        /// </summary>
        private static EditBlock TryResolveTarget(
            ProjectDocument<JObject> document,
            ProjectFlow<JObject> flow,
            string nodeId,
            bool isReadOnlyProtected,
            string protectionReason,
            out ProjectNode target)
        {
            target = null;
            if (isReadOnlyProtected)
            {
                string reason = string.IsNullOrWhiteSpace(protectionReason)
                    ? "当前工程处于只读保护，禁止编辑节点。"
                    : protectionReason;
                return new EditBlock(NodeEditErrorCodes.ReadOnlyProtected, reason);
            }

            if (document.Flows == null)
            {
                return new EditBlock(NodeEditErrorCodes.DocumentInvalid, "工程缺少流程列表，拒绝节点编辑。");
            }

            bool inDocument = false;
            foreach (ProjectFlow<JObject> item in document.Flows)
            {
                if (ReferenceEquals(item, flow))
                {
                    inDocument = true;
                    break;
                }
            }

            if (!inDocument)
            {
                return new EditBlock(NodeEditErrorCodes.FlowNotInDocument, "目标流程不属于当前工程文档，拒绝节点编辑。");
            }

            if (string.IsNullOrWhiteSpace(flow.Name))
            {
                return new EditBlock(NodeEditErrorCodes.FlowInvalid, "目标流程名称为空，无法安全定位布局与引用。");
            }

            int sameNameCount = 0;
            foreach (ProjectFlow<JObject> item in document.Flows)
            {
                if (item == null)
                {
                    return new EditBlock(NodeEditErrorCodes.DocumentInvalid, "工程流程列表包含空项，拒绝节点编辑。");
                }

                if (string.Equals(item.Name, flow.Name, StringComparison.Ordinal))
                {
                    sameNameCount++;
                }
            }

            if (sameNameCount > 1)
            {
                return new EditBlock(NodeEditErrorCodes.FlowInvalid, "工程内存在重名流程：" + flow.Name + "，无法安全定位节点编辑边界。");
            }

            if (flow.Nodes == null)
            {
                return new EditBlock(NodeEditErrorCodes.FlowInvalid, "目标流程节点列表缺失，拒绝节点编辑。");
            }

            // 内容只读保护先于版本检查：未安装扩展的旧版 6418 工程应按只读保护拒绝，而非提示升级。
            EditBlock protection = CheckDocumentProtection(document);
            if (protection != null)
            {
                return protection;
            }

            if (document.SchemaVersion != ProjectJson.NodeIdentitySchemaVersion)
            {
                return new EditBlock(NodeEditErrorCodes.RequiresNodeIdMode, "节点编辑需要节点 ID 模式（schemaVersion 3），请先升级工程。");
            }

            NodeIdentitySnapshot targetSnapshot = null;
            foreach (ProjectFlow<JObject> item in document.Flows)
            {
                if (item == null)
                {
                    return new EditBlock(NodeEditErrorCodes.DocumentInvalid, "工程流程列表包含空项，拒绝节点编辑。");
                }

                if (item.Nodes == null)
                {
                    return new EditBlock(NodeEditErrorCodes.FlowInvalid, "流程节点列表缺失：" + (item.Name ?? "(空)"));
                }

                NodeIdentitySnapshot snapshot;
                try
                {
                    snapshot = FlowNodeIdentity.Attach(item);
                }
                catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException)
                {
                    return new EditBlock(NodeEditErrorCodes.FlowInvalid, "流程节点身份校验失败：" + ex.Message);
                }

                // 空流程在 v3 文档中合法（无节点即无 ID）；非空流程必须全部处于节点 ID 模式。
                if (item.Nodes.Count > 0 && !snapshot.IsIdMode)
                {
                    return new EditBlock(NodeEditErrorCodes.RequiresNodeIdMode,
                        "流程 " + item.Name + " 处于旧名称引用模式，节点编辑需要节点 ID 模式（schemaVersion 3）。");
                }

                if (ReferenceEquals(item, flow))
                {
                    targetSnapshot = snapshot;
                }
            }

            if (targetSnapshot == null)
            {
                return new EditBlock(NodeEditErrorCodes.FlowNotInDocument, "目标流程不属于当前工程文档，拒绝节点编辑。");
            }

            EditBlock layoutBlock = CheckLayout(document);
            if (layoutBlock != null)
            {
                return layoutBlock;
            }

            ProjectNode resolved;
            if (!targetSnapshot.TryGetById(nodeId, out resolved))
            {
                return new EditBlock(NodeEditErrorCodes.NodeNotFound,
                    "流程 " + flow.Name + " 中不存在节点 ID：" + (string.IsNullOrEmpty(nodeId) ? "(空)" : nodeId));
            }

            if (!IsTopLevel(flow.Nodes, resolved))
            {
                return new EditBlock(NodeEditErrorCodes.NotTopLevel,
                    "节点 " + resolved.Name + "（" + resolved.Id + "）不是顶层节点，当前节点编辑仅支持顶层节点。");
            }

            target = resolved;
            return null;
        }

        /// <summary>识别与 Studio 只读保护一致的文档内数据：未知工具、非空工站数据、studio.layout / studio.comms 之外未知扩展键。</summary>
        private static EditBlock CheckDocumentProtection(ProjectDocument<JObject> document)
        {
            var unknownTools = new List<string>();
            bool hasStationData = false;
            foreach (ProjectFlow<JObject> flow in document.Flows)
            {
                if (flow == null)
                {
                    return new EditBlock(NodeEditErrorCodes.DocumentInvalid, "工程流程列表包含空项，拒绝节点编辑。");
                }

                if (flow.Station != null && flow.Station.HasValues)
                {
                    hasStationData = true;
                }

                if (flow.Nodes == null)
                {
                    continue;
                }

                foreach (ProjectNode node in FlowNodeIdentity.WalkNodes(flow.Nodes))
                {
                    if (node == null || string.IsNullOrEmpty(node.ToolTypeId))
                    {
                        continue;
                    }

                    if (!IsBuiltInTool(node.ToolTypeId) && !unknownTools.Contains(node.ToolTypeId))
                    {
                        unknownTools.Add(node.ToolTypeId);
                    }
                }
            }

            var unknownExtensions = new List<string>();
            if (document.Extensions != null)
            {
                foreach (string key in document.Extensions.Keys)
                {
                    if (!StudioKnownExtensionKeys.IsKnownStudioKey(key))
                    {
                        unknownExtensions.Add(key);
                    }
                }

                unknownExtensions.Sort(StringComparer.Ordinal);
            }

            if (!hasStationData && unknownTools.Count == 0 && unknownExtensions.Count == 0)
            {
                return null;
            }

            var parts = new List<string>();
            if (unknownTools.Count > 0)
            {
                parts.Add("未识别工具：" + string.Join("、", unknownTools));
            }

            if (hasStationData)
            {
                parts.Add("含工站数据");
            }

            if (unknownExtensions.Count > 0)
            {
                parts.Add("未知顶层扩展键：" + string.Join("、", unknownExtensions));
            }

            return new EditBlock(NodeEditErrorCodes.ProjectProtected,
                "工程含 Studio 未识别数据（" + string.Join("；", parts) + "），处于只读保护，禁止编辑节点。");
        }

        /// <summary>预校验 studio.layout 结构与数值边界；非法时在改动文档前显式失败，避免删除/复制中途破坏布局。</summary>
        private static EditBlock CheckLayout(ProjectDocument<JObject> document)
        {
            try
            {
                foreach (ProjectFlow<JObject> item in document.Flows)
                {
                    StudioLayoutService.TryGetViewport(document, item.Name, out _);
                    if (item.Nodes == null)
                    {
                        continue;
                    }

                    foreach (ProjectNode node in FlowNodeIdentity.WalkNodes(item.Nodes))
                    {
                        if (node != null && !string.IsNullOrEmpty(node.Id))
                        {
                            StudioLayoutService.TryGetNodeLayout(document, item.Name, node.Id, out _);
                        }
                    }
                }
            }
            catch (InvalidDataException ex)
            {
                return new EditBlock(NodeEditErrorCodes.LayoutInvalid, "工程布局扩展（studio.layout）无效：" + ex.Message);
            }

            return null;
        }

        /// <summary>
        /// 构造粘贴候选参数：校验剪贴板非空、同文档、同流程、同类型，执行 Matching 局部 ROI 键重映射，
        /// 再以探针绑定校验候选参数在当前流程中可解析；失败返回阻断信息且不触碰目标节点。
        /// </summary>
        private static EditBlock BuildPasteCandidate(
            ProjectDocument<JObject> document,
            ProjectFlow<JObject> flow,
            ProjectNode target,
            NodeParameterClipboard clipboard,
            out JObject candidate,
            out List<NodeReferenceRewrite> rewrites)
        {
            candidate = null;
            rewrites = new List<NodeReferenceRewrite>();
            if (clipboard == null || !clipboard.HasValue)
            {
                return new EditBlock(NodeEditErrorCodes.ClipboardEmpty, "参数剪贴板为空，尚未复制任何节点参数。");
            }

            if (!ReferenceEquals(clipboard.SourceDocument, document))
            {
                return new EditBlock(NodeEditErrorCodes.ClipboardDocumentMismatch, "参数剪贴板来自其他工程文档，拒绝跨工程粘贴。");
            }

            if (!string.Equals(clipboard.SourceFlowName, flow.Name, StringComparison.Ordinal))
            {
                return new EditBlock(NodeEditErrorCodes.ClipboardFlowMismatch,
                    "参数剪贴板来自流程 " + clipboard.SourceFlowName + "，不能粘贴到流程 " + flow.Name + "，以免引用断链。");
            }

            if (!string.Equals(clipboard.ToolTypeId, target.ToolTypeId, StringComparison.Ordinal))
            {
                return new EditBlock(NodeEditErrorCodes.ParameterTypeMismatch,
                    "仅允许同类型节点之间粘贴参数：剪贴板为 " + clipboard.ToolTypeId + "，目标为 " + target.ToolTypeId + "。");
            }

            try
            {
                candidate = PreparePastedParameters(target, clipboard, rewrites);
            }
            catch (NodeEditException ex)
            {
                return new EditBlock(ex.ErrorCode, ex.Message, ex.DetailCode);
            }

            string errorCode;
            string errorMessage;
            if (!TryProbeBind(flow, target.Id, candidate, out errorCode, out errorMessage))
            {
                return new EditBlock(NodeEditErrorCodes.ParametersInvalid,
                    "粘贴后的目标节点参数无法通过绑定校验，拒绝粘贴：" + errorMessage,
                    errorCode);
            }

            return null;
        }

        /// <summary>深克隆剪贴板参数，并按源/目标显示名重映射 Matching 节点局部 ROI 键（仅 Matching 工具）。</summary>
        private static JObject PreparePastedParameters(
            ProjectNode target,
            NodeParameterClipboard clipboard,
            List<NodeReferenceRewrite> rewrites)
        {
            JObject candidate = clipboard.CloneParameters();
            if (!string.Equals(target.ToolTypeId, ToolTypeIds.Matching, StringComparison.Ordinal))
            {
                return candidate;
            }

            string oldName = clipboard.SourceNodeName ?? string.Empty;
            string newName = target.Name ?? string.Empty;
            if (oldName.Length == 0 || newName.Length == 0 || string.Equals(oldName, newName, StringComparison.Ordinal))
            {
                return candidate;
            }

            RemapRoiContainer(candidate, "mRoiList", oldName, newName, target, rewrites);
            RemapRoiContainer(candidate, "rois", oldName, newName, target, rewrites);
            return candidate;
        }

        private static void RemapRoiContainer(
            JObject parameters,
            string containerKey,
            string oldName,
            string newName,
            ProjectNode target,
            List<NodeReferenceRewrite> rewrites)
        {
            JToken token;
            if (!parameters.TryGetValue(containerKey, out token) || token == null)
            {
                return;
            }

            JObject roiObject = token as JObject;
            if (roiObject != null)
            {
                foreach (JProperty property in roiObject.Properties().ToList())
                {
                    string suffix = MatchingRoiSuffix(property.Name, oldName);
                    if (suffix == null)
                    {
                        continue;
                    }

                    string newKey = newName + suffix;
                    if (roiObject.Property(newKey) != null)
                    {
                        throw new NodeEditException(
                            NodeEditErrorCodes.ParameterRoiConflict,
                            "粘贴 Matching 参数时局部 ROI 键冲突：" + property.Name + " → " + newKey);
                    }

                    string oldKey = property.Name;
                    property.Replace(new JProperty(newKey, property.Value));
                    rewrites.Add(new NodeReferenceRewrite(
                        target.Id,
                        target.Name,
                        "Parameters." + containerKey + "." + oldKey,
                        oldKey,
                        newKey));
                }

                return;
            }

            JArray roiArray = token as JArray;
            if (roiArray != null)
            {
                foreach (JToken item in roiArray)
                {
                    JObject entry = item as JObject;
                    if (entry == null)
                    {
                        continue;
                    }

                    RemapRoiArrayName(entry, "Name", containerKey, oldName, newName, target, rewrites);
                    RemapRoiArrayName(entry, "name", containerKey, oldName, newName, target, rewrites);
                }
            }
        }

        private static void RemapRoiArrayName(
            JObject entry,
            string key,
            string containerKey,
            string oldName,
            string newName,
            ProjectNode target,
            List<NodeReferenceRewrite> rewrites)
        {
            JToken token;
            if (!entry.TryGetValue(key, out token))
            {
                return;
            }

            JValue value = token as JValue;
            if (value == null || value.Type != JTokenType.String)
            {
                return;
            }

            string oldValue = (string)value.Value;
            string suffix = MatchingRoiSuffix(oldValue, oldName);
            if (suffix == null)
            {
                return;
            }

            string newValue = newName + suffix;
            entry[key] = newValue;
            rewrites.Add(new NodeReferenceRewrite(
                target.Id,
                target.Name,
                "Parameters." + containerKey + "[].Name",
                oldValue,
                newValue));
        }

        private static string MatchingRoiSuffix(string key, string oldName)
        {
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(oldName)
                || !key.StartsWith(oldName, StringComparison.Ordinal))
            {
                return null;
            }

            string suffix = key.Substring(oldName.Length);
            if (string.Equals(suffix, "Search", StringComparison.OrdinalIgnoreCase)
                || string.Equals(suffix, "Templet", StringComparison.OrdinalIgnoreCase))
            {
                return suffix;
            }

            return null;
        }

        /// <summary>改名预检：Matching 节点局部 ROI 键按新显示名改名时若与既有键/名称冲突则显式拒绝。</summary>
        private static EditBlock CheckMatchingRoiKeyConflict(ProjectNode node, string oldName, string newName)
        {
            if (node == null || node.Parameters == null
                || !string.Equals(node.ToolTypeId, ToolTypeIds.Matching, StringComparison.Ordinal)
                || string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(newName)
                || string.Equals(oldName, newName, StringComparison.Ordinal))
            {
                return null;
            }

            EditBlock block = CheckRoiContainerConflict(node.Parameters, "mRoiList", oldName, newName);
            if (block != null)
            {
                return block;
            }

            return CheckRoiContainerConflict(node.Parameters, "rois", oldName, newName);
        }

        private static EditBlock CheckRoiContainerConflict(JObject parameters, string containerKey, string oldName, string newName)
        {
            JToken token;
            if (!parameters.TryGetValue(containerKey, out token) || token == null)
            {
                return null;
            }

            JObject roiObject = token as JObject;
            if (roiObject != null)
            {
                var planned = new HashSet<string>(StringComparer.Ordinal);
                foreach (JProperty property in roiObject.Properties())
                {
                    string suffix = MatchingRoiSuffix(property.Name, oldName);
                    if (suffix == null)
                    {
                        continue;
                    }

                    string newKey = newName + suffix;
                    if (roiObject.Property(newKey) != null || !planned.Add(newKey))
                    {
                        return new EditBlock(
                            NodeEditErrorCodes.LocalRoiKeyConflict,
                            "局部 ROI 键冲突：重命名 Matching 节点时 " + property.Name + " → " + newKey + " 与既有键冲突，拒绝不安全操作。");
                    }
                }

                return null;
            }

            JArray roiArray = token as JArray;
            if (roiArray != null)
            {
                var existing = new HashSet<string>(StringComparer.Ordinal);
                foreach (JToken item in roiArray)
                {
                    JObject entry = item as JObject;
                    if (entry == null)
                    {
                        continue;
                    }

                    AddRoiArrayName(entry, "Name", existing);
                    AddRoiArrayName(entry, "name", existing);
                }

                foreach (JToken item in roiArray)
                {
                    JObject entry = item as JObject;
                    if (entry == null)
                    {
                        continue;
                    }

                    foreach (string key in new[] { "Name", "name" })
                    {
                        JToken nameToken;
                        if (!entry.TryGetValue(key, out nameToken))
                        {
                            continue;
                        }

                        JValue value = nameToken as JValue;
                        if (value == null || value.Type != JTokenType.String)
                        {
                            continue;
                        }

                        string oldValue = (string)value.Value;
                        string suffix = MatchingRoiSuffix(oldValue, oldName);
                        if (suffix == null)
                        {
                            continue;
                        }

                        string newValue = newName + suffix;
                        if (existing.Contains(newValue) && !string.Equals(newValue, oldValue, StringComparison.Ordinal))
                        {
                            return new EditBlock(
                                NodeEditErrorCodes.LocalRoiKeyConflict,
                                "局部 ROI 键冲突：重命名 Matching 节点时 " + oldValue + " → " + newValue + " 与既有名称冲突，拒绝不安全操作。");
                        }
                    }
                }
            }

            return null;
        }

        private static void AddRoiArrayName(JObject entry, string key, HashSet<string> names)
        {
            JToken token;
            if (!entry.TryGetValue(key, out token))
            {
                return;
            }

            JValue value = token as JValue;
            if (value != null && value.Type == JTokenType.String)
            {
                names.Add((string)value.Value);
            }
        }

        /// <summary>复制后核验：Matching 副本仍残留源节点旧名 ROI 键说明内核因冲突跳过改名，应拒绝。</summary>
        private static bool HasStaleMatchingRoiKeys(ProjectNode node, string oldName)
        {
            if (node == null || node.Parameters == null || string.IsNullOrEmpty(oldName))
            {
                return false;
            }

            return ContainerHasStaleRoi(node.Parameters, "mRoiList", oldName)
                || ContainerHasStaleRoi(node.Parameters, "rois", oldName);
        }

        private static bool ContainerHasStaleRoi(JObject parameters, string containerKey, string oldName)
        {
            JToken token;
            if (!parameters.TryGetValue(containerKey, out token) || token == null)
            {
                return false;
            }

            JObject roiObject = token as JObject;
            if (roiObject != null)
            {
                foreach (JProperty property in roiObject.Properties())
                {
                    if (MatchingRoiSuffix(property.Name, oldName) != null)
                    {
                        return true;
                    }
                }

                return false;
            }

            JArray roiArray = token as JArray;
            if (roiArray != null)
            {
                foreach (JToken item in roiArray)
                {
                    JObject entry = item as JObject;
                    if (entry == null)
                    {
                        continue;
                    }

                    if (RoiArrayNameMatches(entry, "Name", oldName) || RoiArrayNameMatches(entry, "name", oldName))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool RoiArrayNameMatches(JObject entry, string key, string oldName)
        {
            JToken token;
            if (!entry.TryGetValue(key, out token))
            {
                return false;
            }

            JValue value = token as JValue;
            if (value == null || value.Type != JTokenType.String)
            {
                return false;
            }

            return MatchingRoiSuffix((string)value.Value, oldName) != null;
        }

        /// <summary>逐节点校验子树参数可绑定性（复制节点前使用）；失败返回 ParametersInvalid 阻断。</summary>
        private static EditBlock ValidateSubtreeParameters(ProjectFlow<JObject> flow, ProjectNode root)
        {
            foreach (ProjectNode node in FlowNodeIdentity.WalkNodes(new[] { root }))
            {
                if (node == null)
                {
                    continue;
                }

                string errorCode;
                string errorMessage;
                if (!TryProbeBind(flow, node.Id, node.Parameters, out errorCode, out errorMessage))
                {
                    return new EditBlock(
                        NodeEditErrorCodes.ParametersInvalid,
                        "节点 " + node.Name + " 的参数无法通过绑定校验，拒绝不安全操作：" + errorMessage,
                        errorCode);
                }
            }

            return null;
        }

        /// <summary>
        /// 探针绑定校验：克隆当前流程全部节点（保持节点 ID/显示名/类型）构成隔离探针流程，
        /// 仅替换目标节点参数后调用 <see cref="NodeParameterBinder.Bind"/>，复用内核引用白名单校验
        /// 悬空引用、旧名称引用、畸形引用与参数类型；不修改真实文档。
        /// </summary>
        private static bool TryProbeBind(
            ProjectFlow<JObject> flow,
            string targetNodeId,
            JObject candidateParameters,
            out string errorCode,
            out string errorMessage)
        {
            errorCode = string.Empty;
            errorMessage = string.Empty;
            var clones = new List<ProjectNode>();
            foreach (ProjectNode node in flow.Nodes)
            {
                if (node != null)
                {
                    clones.Add(CloneNodeForProbe(node, targetNodeId, candidateParameters));
                }
            }

            var probeFlow = new ProjectFlow<JObject>
            {
                Name = flow.Name ?? string.Empty,
                Nodes = clones
            };
            NodeIdentitySnapshot snapshot;
            try
            {
                snapshot = FlowNodeIdentity.Attach(probeFlow);
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException)
            {
                errorCode = NodeEditErrorCodes.FlowInvalid;
                errorMessage = "探针流程节点身份校验失败：" + ex.Message;
                return false;
            }

            ProjectNode probeTarget = null;
            foreach (ProjectNode node in snapshot.Nodes)
            {
                if (node != null && string.Equals(node.Id, targetNodeId, StringComparison.Ordinal))
                {
                    probeTarget = node;
                    break;
                }
            }

            if (probeTarget == null)
            {
                errorCode = NodeEditErrorCodes.NodeNotFound;
                errorMessage = "探针流程中未找到节点 ID：" + (targetNodeId ?? "(空)");
                return false;
            }

            OperationResult result = NodeParameterBinder.Bind(probeTarget, null);
            if (result != null && result.IsSuccess)
            {
                return true;
            }

            errorCode = result == null ? "PARAM_BINDING_NULL_RESULT" : (result.ErrorCode ?? string.Empty);
            errorMessage = result == null ? "探针参数绑定返回空结果。" : (result.Message ?? string.Empty);
            return false;
        }

        private static ProjectNode CloneNodeForProbe(ProjectNode source, string candidateNodeId, JObject candidateParameters)
        {
            bool isCandidate = string.Equals(source.Id, candidateNodeId, StringComparison.Ordinal);
            JObject parameters = isCandidate && candidateParameters != null
                ? (JObject)candidateParameters.DeepClone()
                : (source.Parameters == null ? new JObject() : (JObject)source.Parameters.DeepClone());

            var condition = source as ConditionBlockNode;
            if (condition != null)
            {
                var clonedCondition = new ConditionBlockNode
                {
                    Id = source.Id,
                    ToolTypeId = source.ToolTypeId,
                    Name = source.Name,
                    IsEnabled = source.IsEnabled,
                    ModelPath = source.ModelPath,
                    CalibrationRef = source.CalibrationRef,
                    Parameters = parameters
                };
                if (condition.ElseMarker != null)
                {
                    clonedCondition.ElseMarker = new BranchInfo
                    {
                        Name = condition.ElseMarker.Name,
                        IsEnabled = condition.ElseMarker.IsEnabled,
                        Parameters = condition.ElseMarker.Parameters == null
                            ? null
                            : (JObject)condition.ElseMarker.Parameters.DeepClone()
                    };
                }

                if (condition.Then != null)
                {
                    foreach (ProjectNode child in condition.Then)
                    {
                        if (child != null)
                        {
                            clonedCondition.Then.Add(CloneNodeForProbe(child, candidateNodeId, candidateParameters));
                        }
                    }
                }

                if (condition.Else != null)
                {
                    foreach (ProjectNode child in condition.Else)
                    {
                        if (child != null)
                        {
                            clonedCondition.Else.Add(CloneNodeForProbe(child, candidateNodeId, candidateParameters));
                        }
                    }
                }

                return clonedCondition;
            }

            var loop = source as LoopBlockNode;
            if (loop != null)
            {
                var clonedLoop = new LoopBlockNode
                {
                    Id = source.Id,
                    ToolTypeId = source.ToolTypeId,
                    Name = source.Name,
                    IsEnabled = source.IsEnabled,
                    ModelPath = source.ModelPath,
                    CalibrationRef = source.CalibrationRef,
                    Parameters = parameters
                };
                if (loop.Body != null)
                {
                    foreach (ProjectNode child in loop.Body)
                    {
                        if (child != null)
                        {
                            clonedLoop.Body.Add(CloneNodeForProbe(child, candidateNodeId, candidateParameters));
                        }
                    }
                }

                return clonedLoop;
            }

            return new ProjectNode
            {
                Id = source.Id,
                ToolTypeId = source.ToolTypeId,
                Name = source.Name,
                IsEnabled = source.IsEnabled,
                ModelPath = source.ModelPath,
                CalibrationRef = source.CalibrationRef,
                Parameters = parameters
            };
        }

        /// <summary>构造删除影响预览：按先序收集被删子树 ID，逐 ID 扫描引用并排除被删子树内部来源，去重保序。</summary>
        private static NodeDeletePreview BuildDeletePreview(
            ProjectDocument<JObject> document,
            ProjectFlow<JObject> flow,
            ProjectNode target,
            IEnumerable<IProjectReferenceExtension> extensions)
        {
            List<ProjectNode> subtree = FlowNodeIdentity.WalkNodes(new[] { target }).ToList();
            var removedIds = new List<string>(subtree.Count);
            var removedSet = new HashSet<string>(StringComparer.Ordinal);
            foreach (ProjectNode node in subtree)
            {
                if (node != null && !string.IsNullOrEmpty(node.Id) && removedSet.Add(node.Id))
                {
                    removedIds.Add(node.Id);
                }
            }

            List<IProjectReferenceExtension> participants = (extensions ?? Enumerable.Empty<IProjectReferenceExtension>())
                .Where(item => item != null)
                .ToList();
            var occurrences = new List<NodeReferenceOccurrence>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string removedId in removedIds)
            {
                IReadOnlyList<NodeReferenceOccurrence> found = NodeReferenceService.FindReferences(
                    flow,
                    removedId,
                    participants.Count > 0 ? participants : null);
                foreach (NodeReferenceOccurrence occurrence in found)
                {
                    if (occurrence == null)
                    {
                        continue;
                    }

                    // 被删子树内部来源（如子节点引用父条件块）随子树一并移除，不属于剩余引用影响。
                    if (!string.IsNullOrEmpty(occurrence.SourceNodeId) && removedSet.Contains(occurrence.SourceNodeId))
                    {
                        continue;
                    }

                    if (seen.Add(OccurrenceKey(occurrence)))
                    {
                        occurrences.Add(occurrence);
                    }
                }
            }

            var removedLayoutIds = new List<string>();
            foreach (string removedId in removedIds)
            {
                if (StudioLayoutService.TryGetNodeLayout(document, flow.Name, removedId, out _))
                {
                    removedLayoutIds.Add(removedId);
                }
            }

            return new NodeDeletePreview(target.Id, target.Name ?? string.Empty, removedIds, occurrences, removedLayoutIds);
        }

        private static string OccurrenceKey(NodeReferenceOccurrence item)
        {
            return item.SourceNodeId + "|" + item.SourceNodeName + "|" + item.ParameterPath + "|"
                + item.RawReference + "|" + item.TargetNodeId + "|" + item.Port;
        }

        private static bool IsBuiltInTool(string toolTypeId)
        {
            IReadOnlyList<string> builtIn = ToolTypeIds.BuiltInToolIds;
            for (int i = 0; i < builtIn.Count; i++)
            {
                if (string.Equals(builtIn[i], toolTypeId, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsTopLevel(List<ProjectNode> nodes, ProjectNode target)
        {
            if (nodes == null || target == null)
            {
                return false;
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                if (ReferenceEquals(nodes[i], target))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>刷新流程身份快照；失败时仅附加诊断到主异常 Data，不遮蔽原始失败。</summary>
        private static void RestoreFlowIdentity(ProjectFlow<JObject> flow, Exception primary)
        {
            try
            {
                FlowNodeIdentity.Attach(flow);
            }
            catch (Exception ex)
            {
                if (primary != null)
                {
                    primary.Data["NodeEditRestoreIdentityException"] = ex;
                }
            }
        }

        /// <summary>单节点可变字段快照：用于底层核心服务异常时的字段级回滚（显示名、启用状态、参数）。</summary>
        private sealed class NodeStateSnapshot
        {
            private readonly ProjectNode _node;
            private readonly string _name;
            private readonly bool _isEnabled;
            private readonly JObject _parameters;

            internal NodeStateSnapshot(ProjectNode node)
            {
                _node = node;
                _name = node.Name;
                _isEnabled = node.IsEnabled;
                _parameters = node.Parameters == null ? null : (JObject)node.Parameters.DeepClone();
            }

            internal void Restore(Exception primary)
            {
                try
                {
                    _node.Name = _name;
                    _node.IsEnabled = _isEnabled;
                    _node.Parameters = _parameters == null ? null : (JObject)_parameters.DeepClone();
                }
                catch (Exception ex)
                {
                    if (primary != null)
                    {
                        primary.Data["NodeEditRollbackException"] = ex;
                    }
                }
            }
        }

        /// <summary>
        /// 文档流程快照（顶层节点列表 + 扩展字典深克隆）：供删除等跨节点与布局的改动在底层失败时完整回滚，
        /// 保证“失败不改文档”。
        /// </summary>
        private sealed class DocumentFlowSnapshot
        {
            private readonly ProjectDocument<JObject> _document;
            private readonly ProjectFlow<JObject> _flow;
            private readonly List<ProjectNode> _nodes;
            private readonly bool _hadExtensions;
            private readonly Dictionary<string, JToken> _extensions;

            internal DocumentFlowSnapshot(ProjectDocument<JObject> document, ProjectFlow<JObject> flow)
            {
                _document = document;
                _flow = flow;
                _nodes = new List<ProjectNode>(flow.Nodes);
                _hadExtensions = document.Extensions != null;
                if (document.Extensions != null)
                {
                    _extensions = CloneExtensions(document.Extensions);
                }
            }

            internal void Restore(Exception primary)
            {
                try
                {
                    _flow.Nodes.Clear();
                    _flow.Nodes.AddRange(_nodes);
                    _document.Extensions = _hadExtensions ? CloneExtensions(_extensions) : null;
                    FlowNodeIdentity.Attach(_flow);
                }
                catch (Exception ex)
                {
                    if (primary != null)
                    {
                        primary.Data["NodeEditRollbackException"] = ex;
                    }
                }
            }

            private static Dictionary<string, JToken> CloneExtensions(Dictionary<string, JToken> source)
            {
                var clone = new Dictionary<string, JToken>(StringComparer.Ordinal);
                if (source != null)
                {
                    foreach (KeyValuePair<string, JToken> pair in source)
                    {
                        clone[pair.Key] = pair.Value == null ? null : pair.Value.DeepClone();
                    }
                }

                return clone;
            }
        }

        /// <summary>回滚顶层节点列表并刷新身份快照；回滚自身异常记录到主异常 Data，不遮蔽原始失败。</summary>
        private static void RestoreFlowNodes(ProjectFlow<JObject> flow, List<ProjectNode> nodesSnapshot, Exception primary)
        {
            try
            {
                flow.Nodes.Clear();
                flow.Nodes.AddRange(nodesSnapshot);
                FlowNodeIdentity.Attach(flow);
            }
            catch (Exception ex)
            {
                if (primary != null)
                {
                    primary.Data["NodeEditRollbackException"] = ex;
                }
            }
        }

        /// <summary>内部阻断描述：错误码、原因与底层细节码。</summary>
        private sealed class EditBlock
        {
            internal EditBlock(string code, string reason, string detailCode = null)
            {
                Code = code ?? "NODE_EDIT_ERROR";
                Reason = reason ?? string.Empty;
                DetailCode = detailCode ?? string.Empty;
            }

            internal string Code { get; }

            internal string Reason { get; }

            internal string DetailCode { get; }

            internal NodeEditException ToException()
            {
                return new NodeEditException(Code, Reason, DetailCode);
            }
        }
    }
}
