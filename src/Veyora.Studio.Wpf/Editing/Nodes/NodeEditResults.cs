using System.Collections.Generic;
using System.Collections.ObjectModel;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Editing.Nodes
{
    /// <summary>节点编辑结果基类：携带动作、目标节点 ID 与操作后的显示名。</summary>
    public abstract class NodeEditResult
    {
        /// <summary>初始化结果公共字段。</summary>
        protected NodeEditResult(NodeEditAction action, string nodeId, string nodeName)
        {
            Action = action;
            NodeId = nodeId ?? string.Empty;
            NodeName = nodeName ?? string.Empty;
        }

        /// <summary>本次执行的动作。</summary>
        public NodeEditAction Action { get; }

        /// <summary>请求目标节点的永久 ID。</summary>
        public string NodeId { get; }

        /// <summary>目标节点显示名（复制为源节点名，重命名为新名，删除为被删节点名）。</summary>
        public string NodeName { get; }
    }

    /// <summary>顶层节点复制结果：包含新子树根、旧 ID→新 ID 映射与内部引用改写记录。</summary>
    public sealed class NodeCopyEditResult : NodeEditResult
    {
        internal NodeCopyEditResult(string sourceNodeId, string sourceNodeName, NodeCopyResult copy)
            : base(NodeEditAction.Copy, sourceNodeId, sourceNodeName)
        {
            Node = copy.Node;
            NodeIdMap = copy.NodeIdMap;
            Rewrites = copy.Rewrites;
        }

        /// <summary>复制出的新子树根节点（已追加到流程顶层并刷新身份快照）。</summary>
        public ProjectNode Node { get; }

        /// <summary>复制子树内 旧节点 ID → 新节点 ID 映射。</summary>
        public IReadOnlyDictionary<string, string> NodeIdMap { get; }

        /// <summary>内部引用与局部 ROI 键改写记录。</summary>
        public IReadOnlyList<NodeReferenceRewrite> Rewrites { get; }

        /// <summary>副本根节点的新永久 ID。</summary>
        public string NewNodeId => Node.Id;

        /// <summary>副本根节点的唯一显示名。</summary>
        public string NewNodeName => Node.Name;
    }

    /// <summary>节点重命名结果：节点 ID 不变，跨节点 ID 引用无需改写，仅节点局部键可能变化。</summary>
    public sealed class NodeRenameEditResult : NodeEditResult
    {
        internal NodeRenameEditResult(
            string nodeId,
            string oldName,
            string newName,
            IReadOnlyList<NodeReferenceRewrite> localRewrites,
            bool changed)
            : base(NodeEditAction.Rename, nodeId, newName)
        {
            OldName = oldName ?? string.Empty;
            NewName = newName ?? string.Empty;
            LocalRewrites = localRewrites ?? new List<NodeReferenceRewrite>();
            Changed = changed;
        }

        /// <summary>改名前的显示名。</summary>
        public string OldName { get; }

        /// <summary>改名后的显示名（已去除首尾空白）。</summary>
        public string NewName { get; }

        /// <summary>节点局部键改写记录（如 Matching 的 ROI 键）。</summary>
        public IReadOnlyList<NodeReferenceRewrite> LocalRewrites { get; }

        /// <summary>显示名是否实际发生变化。</summary>
        public bool Changed { get; }
    }

    /// <summary>节点禁用/启用结果：如实反映状态切换与界面状态文案，不伪造执行结果。</summary>
    public sealed class NodeEnabledEditResult : NodeEditResult
    {
        internal NodeEnabledEditResult(string nodeId, string nodeName, bool wasEnabled, bool isEnabled, bool changed)
            : base(NodeEditAction.SetEnabled, nodeId, nodeName)
        {
            WasEnabled = wasEnabled;
            IsEnabled = isEnabled;
            Changed = changed;
        }

        /// <summary>操作前是否启用。</summary>
        public bool WasEnabled { get; }

        /// <summary>操作后是否启用。</summary>
        public bool IsEnabled { get; }

        /// <summary>启用状态是否实际发生变化。</summary>
        public bool Changed { get; }

        /// <summary>与工作台节点视图一致的启用状态文案：“启用”或“已禁用”。</summary>
        public string StatusText => IsEnabled ? "启用" : "已禁用";
    }

    /// <summary>
    /// 删除前影响预览：列出被删节点/嵌套子树的全部 ID、剩余节点与扩展字段中指向它们的引用，
    /// 以及将被清理的 studio.layout 节点条目；预览不修改文档，供界面在删除前提示用户确认。
    /// </summary>
    public sealed class NodeDeletePreview
    {
        internal NodeDeletePreview(
            string nodeId,
            string nodeName,
            List<string> removedNodeIds,
            List<NodeReferenceOccurrence> affectedReferences,
            List<string> removedLayoutNodeIds)
        {
            NodeId = nodeId ?? string.Empty;
            NodeName = nodeName ?? string.Empty;
            RemovedNodeIds = new ReadOnlyCollection<string>(removedNodeIds ?? new List<string>());
            AffectedReferences = new ReadOnlyCollection<NodeReferenceOccurrence>(affectedReferences ?? new List<NodeReferenceOccurrence>());
            RemovedLayoutNodeIds = new ReadOnlyCollection<string>(removedLayoutNodeIds ?? new List<string>());
        }

        /// <summary>被删除的顶层根节点 ID。</summary>
        public string NodeId { get; }

        /// <summary>被删除的顶层根节点显示名。</summary>
        public string NodeName { get; }

        /// <summary>本次删除将移除的全部节点 ID（含嵌套子孙，按先序）。</summary>
        public IReadOnlyList<string> RemovedNodeIds { get; }

        /// <summary>剩余节点与扩展字段中指向被删节点的引用（去重；不含被删子树内部引用）。</summary>
        public IReadOnlyList<NodeReferenceOccurrence> AffectedReferences { get; }

        /// <summary>将被清理的 studio.layout 节点条目对应 ID。</summary>
        public IReadOnlyList<string> RemovedLayoutNodeIds { get; }

        /// <summary>是否存在剩余引用影响；为 true 时删除必须显式确认。</summary>
        public bool HasImpact => AffectedReferences.Count > 0;

        /// <summary>根据本预览生成删除请求；存在影响时需使用 impactAcknowledged = true 再次提交。</summary>
        public DeleteNodeEditRequest CreateRequest(bool impactAcknowledged = false)
        {
            return new DeleteNodeEditRequest(NodeId, impactAcknowledged);
        }
    }

    /// <summary>节点删除结果：返回实际移除的节点 ID、引用影响清单与已清理的布局条目。</summary>
    public sealed class NodeDeleteEditResult : NodeEditResult
    {
        internal NodeDeleteEditResult(
            string nodeId,
            string nodeName,
            IReadOnlyList<string> removedNodeIds,
            IReadOnlyList<NodeReferenceOccurrence> affectedReferences,
            IReadOnlyList<string> removedLayoutNodes)
            : base(NodeEditAction.Delete, nodeId, nodeName)
        {
            RemovedNodeIds = removedNodeIds ?? new List<string>();
            AffectedReferences = affectedReferences ?? new List<NodeReferenceOccurrence>();
            RemovedLayoutNodes = removedLayoutNodes ?? new List<string>();
        }

        /// <summary>本次删除移除的全部节点 ID（含嵌套子孙）。</summary>
        public IReadOnlyList<string> RemovedNodeIds { get; }

        /// <summary>剩余节点与扩展字段中指向被删节点的引用（保持悬空原样，不静默改写）。</summary>
        public IReadOnlyList<NodeReferenceOccurrence> AffectedReferences { get; }

        /// <summary>已从 studio.layout 清理的节点条目 ID。</summary>
        public IReadOnlyList<string> RemovedLayoutNodes { get; }
    }

    /// <summary>参数复制结果：携带不可变参数剪贴板快照。</summary>
    public sealed class NodeCopyParametersEditResult : NodeEditResult
    {
        internal NodeCopyParametersEditResult(string nodeId, string nodeName, NodeParameterClipboard clipboard)
            : base(NodeEditAction.CopyParameters, nodeId, nodeName)
        {
            Clipboard = clipboard;
        }

        /// <summary>已捕获的参数剪贴板快照。</summary>
        public NodeParameterClipboard Clipboard { get; }
    }

    /// <summary>同类参数粘贴结果：记录来源节点、局部 ROI 键重映射记录与是否实际变化。</summary>
    public sealed class NodePasteParametersEditResult : NodeEditResult
    {
        internal NodePasteParametersEditResult(
            string nodeId,
            string nodeName,
            string sourceNodeId,
            string sourceNodeName,
            string toolTypeId,
            IReadOnlyList<NodeReferenceRewrite> localRewrites,
            bool changed)
            : base(NodeEditAction.PasteParameters, nodeId, nodeName)
        {
            SourceNodeId = sourceNodeId ?? string.Empty;
            SourceNodeName = sourceNodeName ?? string.Empty;
            ToolTypeId = toolTypeId ?? string.Empty;
            LocalRewrites = localRewrites ?? new List<NodeReferenceRewrite>();
            Changed = changed;
        }

        /// <summary>参数来源节点永久 ID。</summary>
        public string SourceNodeId { get; }

        /// <summary>参数来源节点显示名。</summary>
        public string SourceNodeName { get; }

        /// <summary>目标与来源共同的工具类型标识。</summary>
        public string ToolTypeId { get; }

        /// <summary>粘贴时执行的局部键改写（如 Matching ROI 键）；无实际变化时为空。</summary>
        public IReadOnlyList<NodeReferenceRewrite> LocalRewrites { get; }

        /// <summary>目标节点参数是否实际发生变化。</summary>
        public bool Changed { get; }
    }
}
