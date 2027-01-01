using System;
using System.Collections.Generic;
using System.Globalization;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.Services;

namespace Veyora.Studio.Wpf.Editing.Drop
{
    /// <summary>
    /// 工具卡拖入的节点创建服务：以真实平台工具目录的默认参数模板，在当前流程末尾创建带永久 ID 的节点，
    /// 并把节点左上角坐标写入 <c>extensions["studio.layout"]</c>（按节点 ID 键控）。
    /// 严格校验工程可编辑性（未打开/只读保护/非 v3）、当前流程归属、工具目录与落点；任何失败完整回滚，
    /// 不修改既有节点参数或引用，也不产生自动连线。纯逻辑、不依赖 WPF 控件，可供无窗口测试直接验证。
    /// </summary>
    public sealed class ToolNodeCreationService
    {
        private readonly Dictionary<string, VisionToolDescriptor> _descriptors;

        /// <summary>由真实平台工具目录描述构造创建服务（按 ToolTypeId 索引，跳过空项）。</summary>
        public ToolNodeCreationService(IEnumerable<VisionToolDescriptor> toolDescriptors)
        {
            if (toolDescriptors == null)
            {
                throw new ArgumentNullException(nameof(toolDescriptors));
            }

            _descriptors = new Dictionary<string, VisionToolDescriptor>(StringComparer.Ordinal);
            foreach (VisionToolDescriptor descriptor in toolDescriptors)
            {
                if (descriptor != null)
                {
                    _descriptors[descriptor.ToolTypeId] = descriptor;
                }
            }
        }

        /// <summary>目录中已登记的工具数量。</summary>
        public int ToolCount => _descriptors.Count;

        /// <summary>按工具类型标识查找真实目录描述。</summary>
        public bool TryGetDescriptor(string toolTypeId, out VisionToolDescriptor descriptor)
        {
            descriptor = null;
            return !string.IsNullOrEmpty(toolTypeId) && _descriptors.TryGetValue(toolTypeId, out descriptor);
        }

        /// <summary>
        /// 尝试在工程当前流程创建节点。
        /// 落点几何无效返回 Rejected(<see cref="ToolDropErrorCodes.InvalidPosition"/>)；
        /// 落点在画布外返回 Cancelled(<see cref="ToolDragCancelReason.OutsideCanvas"/>)；
        /// 工程未打开、只读保护、非 v3、非当前流程、未知工具或写入失败返回 Rejected，且文档零修改。
        /// </summary>
        public ToolDropResult CreateNode(
            StudioProjectSessionData session,
            ProjectFlow<JObject> currentFlow,
            string toolTypeId,
            DropSurface surface)
        {
            if (!DropPointMapper.IsSurfaceValid(surface))
            {
                return ToolDropResult.Rejected(
                    ToolDropErrorCodes.InvalidPosition,
                    "拖入落点几何无效：画布尺寸、视口或指针坐标不是有效有限数值。",
                    toolTypeId);
            }

            if (!DropPointMapper.IsInsideHost(surface))
            {
                return ToolDropResult.Cancelled(ToolDragCancelReason.OutsideCanvas, toolTypeId);
            }

            if (session == null || session.Document == null)
            {
                return ToolDropResult.Rejected(ToolDropErrorCodes.NoProject, "当前未打开工程，无法创建节点。", toolTypeId);
            }

            if (session.IsReadOnlyProtected)
            {
                string reason = string.IsNullOrWhiteSpace(session.ProtectionReason)
                    ? "工程含未安装扩展的数据"
                    : session.ProtectionReason;
                return ToolDropResult.Rejected(
                    ToolDropErrorCodes.ReadOnlyProtected,
                    "当前工程处于只读保护，禁止创建节点：" + reason,
                    toolTypeId);
            }

            ProjectDocument<JObject> document = session.Document;
            if (document.SchemaVersion != ProjectJson.NodeIdentitySchemaVersion)
            {
                return ToolDropResult.Rejected(
                    ToolDropErrorCodes.SchemaUnsupported,
                    "仅节点 ID 模式（schemaVersion 3）工程支持拖入创建节点，当前 schemaVersion="
                        + document.SchemaVersion.ToString(CultureInfo.InvariantCulture) + "。",
                    toolTypeId);
            }

            if (currentFlow == null)
            {
                return ToolDropResult.Rejected(ToolDropErrorCodes.NoCurrentFlow, "当前没有选中流程，无法创建节点。", toolTypeId);
            }

            if (!ReferencesFlow(document.Flows, currentFlow))
            {
                return ToolDropResult.Rejected(
                    ToolDropErrorCodes.FlowNotCurrent,
                    "目标流程不属于当前工程文档，拒绝向非当前流程写入节点。",
                    toolTypeId);
            }

            if (currentFlow.Nodes == null)
            {
                return ToolDropResult.Rejected(ToolDropErrorCodes.FlowInvalid, "当前流程的节点列表缺失，无法创建节点。", toolTypeId);
            }

            VisionToolDescriptor descriptor;
            if (string.IsNullOrWhiteSpace(toolTypeId) || !_descriptors.TryGetValue(toolTypeId, out descriptor))
            {
                return ToolDropResult.Rejected(
                    ToolDropErrorCodes.UnknownTool,
                    "真实工具目录中不存在工具类型：" + (string.IsNullOrWhiteSpace(toolTypeId) ? "(空)" : toolTypeId),
                    toolTypeId);
            }

            string baseName = descriptor.DisplayName == null ? string.Empty : descriptor.DisplayName.Trim();
            if (baseName.Length == 0 || baseName[0] == NodeIds.ReferencePrefix)
            {
                return ToolDropResult.Rejected(
                    ToolDropErrorCodes.ToolNameInvalid,
                    "工具显示名不能用作节点显示名：" + (descriptor.DisplayName ?? "(空)"),
                    descriptor.ToolTypeId);
            }

            double worldX;
            double worldY;
            double nodeX;
            double nodeY;
            if (!DropPointMapper.TryMapToWorld(surface, out worldX, out worldY)
                || !DropPointMapper.TryMapToNodeOrigin(surface, out nodeX, out nodeY))
            {
                return ToolDropResult.Rejected(
                    ToolDropErrorCodes.InvalidPosition,
                    "拖入落点无法换算为流程画布世界坐标。",
                    descriptor.ToolTypeId);
            }

            JObject defaultParameters;
            try
            {
                JObject createdDefaults = descriptor.CreateDefaultParameters();
                // 深拷贝隔离目录模板与节点实例：后续参数编辑（B-2）修改节点参数时不得回写共享目录对象。
                defaultParameters = createdDefaults == null ? new JObject() : (JObject)createdDefaults.DeepClone();
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                return ToolDropResult.Rejected(
                    ToolDropErrorCodes.DefaultParametersFailed,
                    "读取工具默认参数模板失败（" + descriptor.ToolTypeId + "）：" + ex.Message,
                    descriptor.ToolTypeId);
            }

            string nodeId = NodeIds.AllocateNextId(document);
            if (!NodeIds.IsValid(nodeId))
            {
                return ToolDropResult.Rejected(
                    ToolDropErrorCodes.CreateFailed,
                    "节点 ID 分配结果无效：" + (nodeId ?? "(空)"),
                    descriptor.ToolTypeId);
            }

            string nodeName;
            try
            {
                nodeName = AllocateDisplayName(currentFlow, document, baseName, nodeId);
            }
            catch (InvalidOperationException ex)
            {
                return ToolDropResult.Rejected(ToolDropErrorCodes.NameAllocationFailed, ex.Message, descriptor.ToolTypeId);
            }

            ProjectNode node = CreateNodeInstance(descriptor.ToolTypeId);
            node.Id = nodeId;
            node.ToolTypeId = descriptor.ToolTypeId;
            node.Name = nodeName;
            node.IsEnabled = true;
            node.Parameters = defaultParameters;
            node.ModelPath = null;
            node.CalibrationRef = null;

            return ApplyAtomically(document, currentFlow, node, descriptor, nodeX, nodeY, worldX, worldY);
        }

        private static ToolDropResult ApplyAtomically(
            ProjectDocument<JObject> document,
            ProjectFlow<JObject> currentFlow,
            ProjectNode node,
            VisionToolDescriptor descriptor,
            double nodeX,
            double nodeY,
            double worldX,
            double worldY)
        {
            int originalNodeCount = currentFlow.Nodes.Count;
            bool hadExtensions = document.Extensions != null;
            bool hadLayoutKey = false;
            JToken originalLayout = null;
            if (hadExtensions)
            {
                JToken existing;
                if (document.Extensions.TryGetValue(StudioLayoutService.ExtensionKey, out existing))
                {
                    hadLayoutKey = true;
                    originalLayout = existing == null ? null : existing.DeepClone();
                }
            }

            try
            {
                currentFlow.Nodes.Add(node);

                try
                {
                    // 先写入按节点 ID 键控的布局，再做流程身份校验；两步任一失败都回到创建前状态。
                    StudioLayoutService.SetNodeLayout(document, currentFlow, node.Id, nodeX, nodeY, false);
                }
                catch (Exception ex) when (IsRecoverable(ex))
                {
                    Rollback(currentFlow, document, node, originalNodeCount, hadExtensions, hadLayoutKey, originalLayout);
                    return ToolDropResult.Rejected(
                        ToolDropErrorCodes.LayoutInvalid,
                        "写入节点布局失败，已回滚创建：" + ex.Message,
                        descriptor.ToolTypeId);
                }

                try
                {
                    FlowNodeIdentity.Attach(currentFlow);
                }
                catch (Exception ex) when (IsRecoverable(ex))
                {
                    Rollback(currentFlow, document, node, originalNodeCount, hadExtensions, hadLayoutKey, originalLayout);
                    return ToolDropResult.Rejected(
                        ToolDropErrorCodes.FlowInvariant,
                        "创建节点后流程身份校验失败，已回滚创建：" + ex.Message,
                        descriptor.ToolTypeId);
                }
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                Rollback(currentFlow, document, node, originalNodeCount, hadExtensions, hadLayoutKey, originalLayout);
                return ToolDropResult.Rejected(
                    ToolDropErrorCodes.CreateFailed,
                    "创建节点失败，已回滚：" + ex.Message,
                    descriptor.ToolTypeId);
            }

            return ToolDropResult.Created(descriptor, currentFlow, node, worldX, worldY, nodeX, nodeY);
        }

        private static void Rollback(
            ProjectFlow<JObject> flow,
            ProjectDocument<JObject> document,
            ProjectNode node,
            int originalNodeCount,
            bool hadExtensions,
            bool hadLayoutKey,
            JToken originalLayout)
        {
            // 只撤销本次追加的节点：优先按原追加位置移除，位置变化时按引用兜底，绝不误删既有节点。
            if (flow.Nodes.Count > originalNodeCount && ReferenceEquals(flow.Nodes[originalNodeCount], node))
            {
                flow.Nodes.RemoveAt(originalNodeCount);
            }
            else
            {
                flow.Nodes.Remove(node);
            }

            if (!hadExtensions)
            {
                document.Extensions = null;
            }
            else if (document.Extensions != null)
            {
                if (hadLayoutKey)
                {
                    document.Extensions[StudioLayoutService.ExtensionKey] = originalLayout;
                }
                else
                {
                    document.Extensions.Remove(StudioLayoutService.ExtensionKey);
                }
            }
        }

        private static ProjectNode CreateNodeInstance(string toolTypeId)
        {
            // 条件块/循环块在流程 JSON 与身份快照中必须是专用节点类型，不能退化为普通 ProjectNode。
            if (string.Equals(toolTypeId, ToolTypeIds.Condition, StringComparison.Ordinal))
            {
                return new ConditionBlockNode();
            }

            if (string.Equals(toolTypeId, ToolTypeIds.Loop, StringComparison.Ordinal))
            {
                return new LoopBlockNode();
            }

            return new ProjectNode();
        }

        private static string AllocateDisplayName(
            ProjectFlow<JObject> flow,
            ProjectDocument<JObject> document,
            string baseName,
            string newId)
        {
            // 显示名只在目标流程内要求唯一；同时避开全工程现有节点 ID 与新 ID，防止与 ID 引用命名空间冲突。
            var reserved = new HashSet<string>(StringComparer.Ordinal);
            foreach (ProjectNode node in FlowNodeIdentity.WalkNodes(flow.Nodes))
            {
                if (!string.IsNullOrEmpty(node.Name))
                {
                    reserved.Add(node.Name);
                }
            }

            if (document.Flows != null)
            {
                foreach (ProjectFlow<JObject> item in document.Flows)
                {
                    if (item == null)
                    {
                        continue;
                    }

                    foreach (ProjectNode node in FlowNodeIdentity.WalkNodes(item.Nodes))
                    {
                        if (!string.IsNullOrEmpty(node.Id))
                        {
                            reserved.Add(node.Id);
                        }
                    }
                }
            }

            reserved.Add(newId);
            for (int sequence = 1; sequence < int.MaxValue; sequence++)
            {
                string candidate = baseName + sequence.ToString(CultureInfo.InvariantCulture);
                if (candidate[0] != NodeIds.ReferencePrefix && !reserved.Contains(candidate))
                {
                    return candidate;
                }
            }

            throw new InvalidOperationException("无法为节点分配唯一显示名：" + baseName);
        }

        private static bool ReferencesFlow(List<ProjectFlow<JObject>> flows, ProjectFlow<JObject> currentFlow)
        {
            if (flows == null)
            {
                return false;
            }

            for (int i = 0; i < flows.Count; i++)
            {
                if (ReferenceEquals(flows[i], currentFlow))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsRecoverable(Exception ex)
        {
            return !(ex is OutOfMemoryException || ex is StackOverflowException || ex is AccessViolationException);
        }
    }
}
