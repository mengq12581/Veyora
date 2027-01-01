using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

using Newtonsoft.Json.Linq;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Editing.Nodes
{
    /// <summary>单个节点编辑动作的能力评估结果：可用，或给出稳定不可用原因码与中文说明。</summary>
    public sealed class NodeEditCapability
    {
        internal NodeEditCapability(NodeEditAction action, bool isAvailable, string reasonCode, string reason)
        {
            Action = action;
            IsAvailable = isAvailable;
            ReasonCode = isAvailable ? string.Empty : (reasonCode ?? string.Empty);
            Reason = isAvailable ? string.Empty : (reason ?? string.Empty);
        }

        /// <summary>动作种类。</summary>
        public NodeEditAction Action { get; }

        /// <summary>当前上下文是否可安全执行该动作。</summary>
        public bool IsAvailable { get; }

        /// <summary>不可用时的稳定原因码（可用时为空字符串）。</summary>
        public string ReasonCode { get; }

        /// <summary>不可用时的中文原因说明（可用时为空字符串）。</summary>
        public string Reason { get; }
    }

    /// <summary>
    /// 节点编辑能力评估集合：由 <see cref="NodeEditService.EvaluateCapabilities"/> 生成，
    /// 菜单组件据此显示可用/置灰项与原因，不照抄外部实机截图的置灰状态。
    /// </summary>
    public sealed class NodeEditCapabilities
    {
        private readonly Dictionary<NodeEditAction, NodeEditCapability> _byAction;

        internal NodeEditCapabilities(
            string nodeId,
            string nodeName,
            string toolTypeId,
            bool isNodeResolved,
            bool isNodeEnabled,
            bool isBlocked,
            string blockCode,
            string blockReason,
            List<NodeEditCapability> items)
        {
            NodeId = nodeId ?? string.Empty;
            NodeName = nodeName ?? string.Empty;
            ToolTypeId = toolTypeId ?? string.Empty;
            IsNodeResolved = isNodeResolved;
            IsNodeEnabled = isNodeEnabled;
            IsBlocked = isBlocked;
            BlockCode = blockCode ?? string.Empty;
            BlockReason = blockReason ?? string.Empty;
            List<NodeEditCapability> list = items ?? new List<NodeEditCapability>();
            Items = new ReadOnlyCollection<NodeEditCapability>(list);
            _byAction = new Dictionary<NodeEditAction, NodeEditCapability>();
            foreach (NodeEditCapability item in list)
            {
                if (item != null)
                {
                    _byAction[item.Action] = item;
                }
            }
        }

        /// <summary>目标节点永久 ID。</summary>
        public string NodeId { get; }

        /// <summary>目标节点显示名（目标无法解析时为空字符串）。</summary>
        public string NodeName { get; }

        /// <summary>目标节点工具类型标识（目标无法解析时为空字符串）。</summary>
        public string ToolTypeId { get; }

        /// <summary>是否已定位到可编辑的顶层目标节点。</summary>
        public bool IsNodeResolved { get; }

        /// <summary>目标节点当前是否启用（目标无法解析时为 false）。</summary>
        public bool IsNodeEnabled { get; }

        /// <summary>文档或目标节点是否被阻断（只读保护、非 ID 模式、节点不存在或非顶层等）。</summary>
        public bool IsBlocked { get; }

        /// <summary>整体阻断原因码；未阻断时为空字符串。</summary>
        public string BlockCode { get; }

        /// <summary>整体阻断原因说明；未阻断时为空字符串。</summary>
        public string BlockReason { get; }

        /// <summary>已实现动作的能力清单（不含断开连接占位）。</summary>
        public IReadOnlyList<NodeEditCapability> Items { get; }

        /// <summary>按动作查找能力；不存在返回 null。</summary>
        public NodeEditCapability Get(NodeEditAction action)
        {
            NodeEditCapability capability;
            return _byAction.TryGetValue(action, out capability) ? capability : null;
        }
    }

    /// <summary>节点右键菜单项：显示文案、可用状态、不可用原因与强类型请求。</summary>
    public sealed class NodeEditMenuItem
    {
        internal NodeEditMenuItem(
            NodeEditAction action,
            string label,
            bool isAvailable,
            string unavailableCode,
            string unavailableReason,
            NodeEditRequest request)
        {
            Action = action;
            Label = label ?? string.Empty;
            IsAvailable = isAvailable;
            UnavailableCode = isAvailable ? string.Empty : (unavailableCode ?? string.Empty);
            UnavailableReason = isAvailable ? string.Empty : (unavailableReason ?? string.Empty);
            Request = request;
        }

        /// <summary>动作种类。</summary>
        public NodeEditAction Action { get; }

        /// <summary>菜单显示文案（如“删除”“重命名”“禁用/启用”）。</summary>
        public string Label { get; }

        /// <summary>菜单项是否可用（不可用项应由界面置灰且不可触发）。</summary>
        public bool IsAvailable { get; }

        /// <summary>不可用原因码；可用时为空字符串。</summary>
        public string UnavailableCode { get; }

        /// <summary>不可用原因说明；可用时为空字符串。</summary>
        public string UnavailableReason { get; }

        /// <summary>供界面命令直接分派的强类型请求；断开连接占位项为 null。</summary>
        public NodeEditRequest Request { get; }
    }

    /// <summary>
    /// 节点右键菜单模型（纯数据、不依赖 WPF）：按 B1-09 基准顺序暴露菜单项与强类型请求，
    /// 供后续 ViewModel/View 绑定挂接；不修改文档。
    /// </summary>
    public sealed class NodeEditMenu
    {
        private readonly NodeEditCapabilities _capabilities;

        internal NodeEditMenu(NodeEditCapabilities capabilities, List<NodeEditMenuItem> items)
        {
            _capabilities = capabilities ?? throw new ArgumentNullException(nameof(capabilities));
            Items = new ReadOnlyCollection<NodeEditMenuItem>(items ?? new List<NodeEditMenuItem>());
        }

        /// <summary>目标节点永久 ID。</summary>
        public string NodeId => _capabilities.NodeId;

        /// <summary>目标节点显示名（目标无法解析时为空字符串）。</summary>
        public string NodeName => _capabilities.NodeName;

        /// <summary>目标节点工具类型标识（目标无法解析时为空字符串）。</summary>
        public string ToolTypeId => _capabilities.ToolTypeId;

        /// <summary>是否已定位到可编辑的顶层目标节点。</summary>
        public bool IsNodeResolved => _capabilities.IsNodeResolved;

        /// <summary>目标节点当前是否启用。</summary>
        public bool IsNodeEnabled => _capabilities.IsNodeEnabled;

        /// <summary>文档或目标节点是否被阻断。</summary>
        public bool IsBlocked => _capabilities.IsBlocked;

        /// <summary>整体阻断原因码；未阻断时为空字符串。</summary>
        public string BlockCode => _capabilities.BlockCode;

        /// <summary>整体阻断原因说明；未阻断时为空字符串。</summary>
        public string BlockReason => _capabilities.BlockReason;

        /// <summary>按 B1-09 顺序排列的菜单项。</summary>
        public IReadOnlyList<NodeEditMenuItem> Items { get; }

        /// <summary>按动作查找菜单项；不存在返回 null。</summary>
        public NodeEditMenuItem Find(NodeEditAction action)
        {
            for (int i = 0; i < Items.Count; i++)
            {
                if (Items[i] != null && Items[i].Action == action)
                {
                    return Items[i];
                }
            }

            return null;
        }
    }

    /// <summary>
    /// 节点右键菜单组件：根据服务的能力评估生成 B1-09 菜单项（断开连接、删除、复制、复制参数、
    /// 粘贴参数、重命名、禁用/启用）。断开连接所属连线切片尚未接入时显式标记为不可用；
    /// 其余菜单项的可用性完全由工程/节点能力决定（只读保护、ID 模式、顶层限制、同类型剪贴板等），
    /// 不推断或照抄外部软件的置灰原因。
    /// </summary>
    public sealed class NodeEditMenuBuilder
    {
        private readonly NodeEditService _service;

        /// <summary>创建菜单构建器；可注入共享的节点编辑服务实例。</summary>
        public NodeEditMenuBuilder(NodeEditService service = null)
        {
            _service = service ?? new NodeEditService();
        }

        /// <summary>
        /// 为指定节点构建右键菜单模型；只读分析，不修改文档。
        /// 若调用方会话处于只读保护（如工程包资源不可回收），应传入 <paramref name="isReadOnlyProtected"/> 与原因。
        /// </summary>
        public NodeEditMenu Build(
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

            NodeEditCapabilities capabilities = _service.EvaluateCapabilities(
                document,
                flow,
                nodeId,
                clipboard,
                isReadOnlyProtected,
                protectionReason);
            NodeParameterClipboard effectiveClipboard = clipboard ?? NodeParameterClipboard.Empty;

            var items = new List<NodeEditMenuItem>
            {
                new NodeEditMenuItem(
                    NodeEditAction.Disconnect,
                    "断开连接",
                    false,
                    NodeEditErrorCodes.CapabilityDisconnectNotInstalled,
                    "连接管理能力切片尚未接入，断开连接暂不可用。",
                    null),
                CreateItem(capabilities.Get(NodeEditAction.Delete), "删除", new DeleteNodeEditRequest(nodeId)),
                CreateItem(capabilities.Get(NodeEditAction.Copy), "复制", new CopyNodeEditRequest(nodeId)),
                CreateItem(capabilities.Get(NodeEditAction.CopyParameters), "复制参数", new CopyParametersEditRequest(nodeId)),
                CreateItem(capabilities.Get(NodeEditAction.PasteParameters), "粘贴参数", new PasteParametersEditRequest(nodeId, effectiveClipboard)),
                CreateItem(capabilities.Get(NodeEditAction.Rename), "重命名", new RenameNodeEditRequest(nodeId))
            };

            bool isResolved = capabilities.IsNodeResolved;
            string setEnabledLabel = isResolved && !capabilities.IsNodeEnabled ? "启用" : "禁用";
            bool desiredEnabled = isResolved && !capabilities.IsNodeEnabled;
            items.Add(CreateItem(
                capabilities.Get(NodeEditAction.SetEnabled),
                setEnabledLabel,
                new SetNodeEnabledEditRequest(nodeId, desiredEnabled)));

            return new NodeEditMenu(capabilities, items);
        }

        private static NodeEditMenuItem CreateItem(NodeEditCapability capability, string label, NodeEditRequest request)
        {
            if (capability == null)
            {
                return new NodeEditMenuItem(
                    request != null ? request.Action : NodeEditAction.Disconnect,
                    label,
                    false,
                    NodeEditErrorCodes.CoreRejected,
                    "缺少动作能力评估结果，暂不可用。",
                    request);
            }

            return new NodeEditMenuItem(
                capability.Action,
                label,
                capability.IsAvailable,
                capability.ReasonCode,
                capability.Reason,
                request);
        }
    }
}
