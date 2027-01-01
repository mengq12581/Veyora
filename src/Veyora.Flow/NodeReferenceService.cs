using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;

using Newtonsoft.Json.Linq;

namespace Veyora.Flow
{
    /// <summary>节点改名操作结果：节点 ID 不变，仅记录节点局部参数键（如自身匹配 ROI 键）变化。</summary>
    public sealed class NodeRenameResult
    {
        internal NodeRenameResult(string nodeId, string oldName, string newName, List<NodeReferenceRewrite> localRewrites)
        {
            NodeId = nodeId ?? string.Empty;
            OldName = oldName ?? string.Empty;
            NewName = newName ?? string.Empty;
            LocalRewrites = new ReadOnlyCollection<NodeReferenceRewrite>(localRewrites ?? new List<NodeReferenceRewrite>());
        }

        /// <summary>节点稳定 ID（改名后不变）。</summary>
        public string NodeId { get; }

        /// <summary>旧显示名。</summary>
        public string OldName { get; }

        /// <summary>新显示名。</summary>
        public string NewName { get; }

        /// <summary>节点局部键改写记录（跨节点引用使用 ID，无需改写）。</summary>
        public IReadOnlyList<NodeReferenceRewrite> LocalRewrites { get; }
    }

    /// <summary>节点复制结果：副本子树、旧 ID→新 ID 映射与内部引用改写记录。</summary>
    public sealed class NodeCopyResult
    {
        internal NodeCopyResult(ProjectNode node, Dictionary<string, string> nodeIdMap, List<NodeReferenceRewrite> rewrites)
        {
            Node = node;
            NodeIdMap = new ReadOnlyDictionary<string, string>(nodeIdMap ?? new Dictionary<string, string>(StringComparer.Ordinal));
            Rewrites = new ReadOnlyCollection<NodeReferenceRewrite>(rewrites ?? new List<NodeReferenceRewrite>());
        }

        /// <summary>复制出的新子树根节点（未自动挂入流程）。</summary>
        public ProjectNode Node { get; }

        /// <summary>复制子树内 旧节点 ID → 新节点 ID 映射。</summary>
        public IReadOnlyDictionary<string, string> NodeIdMap { get; }

        /// <summary>内部引用重映射记录。</summary>
        public IReadOnlyList<NodeReferenceRewrite> Rewrites { get; }
    }

    /// <summary>节点删除结果：影响清单、被删除 ID 与清理的布局条目；不会静默改写其他节点引用。</summary>
    public sealed class NodeDeleteResult
    {
        internal NodeDeleteResult(
            string nodeId,
            string nodeName,
            List<string> removedNodeIds,
            List<NodeReferenceOccurrence> affectedReferences,
            List<string> removedLayoutNodes)
        {
            NodeId = nodeId ?? string.Empty;
            NodeName = nodeName ?? string.Empty;
            RemovedNodeIds = new ReadOnlyCollection<string>(removedNodeIds ?? new List<string>());
            AffectedReferences = new ReadOnlyCollection<NodeReferenceOccurrence>(affectedReferences ?? new List<NodeReferenceOccurrence>());
            RemovedLayoutNodes = new ReadOnlyCollection<string>(removedLayoutNodes ?? new List<string>());
        }

        /// <summary>被删除的根节点 ID。</summary>
        public string NodeId { get; }

        /// <summary>被删除的根节点显示名。</summary>
        public string NodeName { get; }

        /// <summary>本次删除的全部节点 ID（含嵌套子树）。</summary>
        public IReadOnlyList<string> RemovedNodeIds { get; }

        /// <summary>剩余节点与扩展字段中指向被删节点的引用列表。</summary>
        public IReadOnlyList<NodeReferenceOccurrence> AffectedReferences { get; }

        /// <summary>被清理的布局条目对应节点 ID。</summary>
        public IReadOnlyList<string> RemovedLayoutNodes { get; }
    }

    /// <summary>
    /// 节点结构操作服务：改名零跨节点引用重写、复制生成新 ID 并重映射内部引用、
    /// 删除返回影响清单且悬空引用显式失败；全部通过结构化引用解析，禁止全局文本替换。
    /// </summary>
    public static class NodeReferenceService
    {
        /// <summary>改名：保持节点 ID 与全部 ID 引用不变，仅更新自身显示名与节点局部 ROI 键。</summary>
        public static NodeRenameResult RenameNode<TStation>(ProjectFlow<TStation> flow, string nodeId, string newName)
        {
            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            NodeIdentitySnapshot snapshot = FlowNodeIdentity.Attach(flow);
            if (!snapshot.IsIdMode)
            {
                throw new InvalidOperationException("节点改名需要节点 ID 模式（schemaVersion 3），请先升级工程。");
            }

            ProjectNode node;
            if (!snapshot.TryGetById(nodeId, out node))
            {
                throw new InvalidOperationException("流程中不存在节点 ID：" + (nodeId ?? "(空)"));
            }

            string normalized = newName == null ? string.Empty : newName.Trim();
            if (normalized.Length == 0)
            {
                throw new InvalidOperationException("节点显示名不能为空。");
            }

            if (normalized[0] == NodeIds.ReferencePrefix)
            {
                throw new InvalidOperationException("节点显示名不得以 '@' 开头：" + normalized);
            }

            ProjectNode idConflict;
            if (snapshot.TryGetById(normalized, out idConflict))
            {
                throw new InvalidOperationException("节点显示名不得与流程内节点 ID 冲突：" + normalized);
            }

            ProjectNode conflict;
            if (snapshot.TryGetByName(normalized, out conflict) && !ReferenceEquals(conflict, node))
            {
                throw new InvalidOperationException("流程中已存在同名节点：" + normalized);
            }

            string oldName = node.Name;
            var rewrites = new List<NodeReferenceRewrite>();
            if (string.Equals(oldName, normalized, StringComparison.Ordinal))
            {
                return new NodeRenameResult(node.Id, oldName, normalized, rewrites);
            }

            node.Name = normalized;
            RenameLocalRoiKeys(node, oldName, normalized, rewrites);
            FlowNodeIdentity.Attach(flow);
            return new NodeRenameResult(node.Id, oldName, normalized, rewrites);
        }

        /// <summary>
        /// 文档级复制节点及其嵌套子树：自动扫描全工程跨流程已占 ID 与目标流程显示名，确保新 ID/新显示名
        /// 不与任何已有节点 ID 或显示名冲突；内部引用重映射规则与流程级重载一致。
        /// </summary>
        public static NodeCopyResult CopyNode<TStation>(ProjectDocument<TStation> document, ProjectFlow<TStation> flow, string nodeId)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            var documentIds = new HashSet<string>(StringComparer.Ordinal);
            var documentNames = new HashSet<string>(StringComparer.Ordinal);
            if (document.Flows != null)
            {
                foreach (ProjectFlow<TStation> item in document.Flows)
                {
                    if (item == null)
                    {
                        continue;
                    }

                    foreach (ProjectNode node in FlowNodeIdentity.WalkNodes(item.Nodes))
                    {
                        if (!string.IsNullOrEmpty(node.Id))
                        {
                            documentIds.Add(node.Id);
                        }

                        if (!string.IsNullOrEmpty(node.Name))
                        {
                            documentNames.Add(node.Name);
                        }
                    }
                }
            }

            return CopyNodeCore(flow, nodeId, documentIds, documentNames);
        }

        /// <summary>
        /// 复制节点及其嵌套子树：为所有副本生成新 ID 与唯一显示名，仅把复制集合内部引用重映射到新 ID，
        /// 外部引用保持指向原节点；副本不复制布局条目。文档级调用请使用文档重载以覆盖跨流程 ID 占用。
        /// </summary>
        public static NodeCopyResult CopyNode<TStation>(
            ProjectFlow<TStation> flow,
            string nodeId,
            IEnumerable<string> reservedNodeIds = null)
        {
            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            return CopyNodeCore(flow, nodeId, reservedNodeIds, null);
        }

        private static NodeCopyResult CopyNodeCore<TStation>(
            ProjectFlow<TStation> flow,
            string nodeId,
            IEnumerable<string> extraReservedIds,
            IEnumerable<string> extraReservedNames)
        {
            NodeIdentitySnapshot snapshot = FlowNodeIdentity.Attach(flow);
            if (!snapshot.IsIdMode)
            {
                throw new InvalidOperationException("节点复制需要节点 ID 模式（schemaVersion 3），请先升级工程。");
            }

            ProjectNode source;
            if (!snapshot.TryGetById(nodeId, out source))
            {
                throw new InvalidOperationException("流程中不存在节点 ID：" + (nodeId ?? "(空)"));
            }

            var reserved = new HashSet<string>(StringComparer.Ordinal);
            foreach (ProjectNode node in snapshot.Nodes)
            {
                if (!string.IsNullOrEmpty(node.Id))
                {
                    reserved.Add(node.Id);
                }

                if (!string.IsNullOrEmpty(node.Name))
                {
                    reserved.Add(node.Name);
                }
            }

            if (extraReservedIds != null)
            {
                foreach (string id in extraReservedIds)
                {
                    if (!string.IsNullOrEmpty(id))
                    {
                        reserved.Add(id);
                    }
                }
            }

            if (extraReservedNames != null)
            {
                foreach (string name in extraReservedNames)
                {
                    if (!string.IsNullOrEmpty(name))
                    {
                        reserved.Add(name);
                    }
                }
            }

            var allocator = new NodeIdAllocator(reserved);
            var usedNames = new HashSet<string>(snapshot.Nodes.Select(node => node.Name), StringComparer.Ordinal);
            foreach (string reservedValue in reserved)
            {
                usedNames.Add(reservedValue);
            }

            var idMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var nameMap = new Dictionary<ProjectNode, string>();
            var rewrites = new List<NodeReferenceRewrite>();

            ProjectNode clonedRoot = CloneWithFreshIdentity(source, allocator, usedNames, idMap, nameMap);
            var pairs = new List<NodePair>();
            CollectPairs(source, clonedRoot, pairs);
            var transformer = new CopyIdReferenceTransformer(idMap);
            foreach (NodePair pair in pairs)
            {
                string cloneId = pair.Clone.Id;
                JObject transformed = NodeReferenceSchema.TransformNodeParameters(
                    pair.Original, cloneId, transformer, rewrites, null);
                RenameLocalRoiKeys(pair.Clone, pair.Original.Name, pair.Clone.Name, rewrites, transformed);
                pair.Clone.Parameters = transformed;
            }

            return new NodeCopyResult(clonedRoot, idMap, rewrites);
        }

        /// <summary>删除节点（流程级）：移除节点/子树并返回引用影响清单，不改写剩余节点引用。</summary>
        public static NodeDeleteResult DeleteNode<TStation>(ProjectFlow<TStation> flow, string nodeId)
        {
            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            NodeIdentitySnapshot snapshot = FlowNodeIdentity.Attach(flow);
            ProjectNode target;
            if (!snapshot.TryGetById(nodeId, out target))
            {
                throw new InvalidOperationException("流程中不存在节点 ID：" + (nodeId ?? "(空)"));
            }

            RemoveCore(flow, snapshot, nodeId, target, out List<string> removedIds, out List<NodeReferenceOccurrence> occurrences);
            return new NodeDeleteResult(nodeId, target.Name, removedIds, occurrences, new List<string>());
        }

        /// <summary>
        /// 删除节点（文档级）：附加清理 studio.layout 中对应 ID 的布局条目，不触碰视口与其他扩展，
        /// 并调用扩展层收集工站等扩展字段中的引用影响。
        /// </summary>
        public static NodeDeleteResult DeleteNode<TStation>(
            ProjectDocument<TStation> document,
            ProjectFlow<TStation> flow,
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

            NodeIdentitySnapshot snapshot = FlowNodeIdentity.Attach(flow);
            ProjectNode target;
            if (!snapshot.TryGetById(nodeId, out target))
            {
                throw new InvalidOperationException("流程中不存在节点 ID：" + (nodeId ?? "(空)"));
            }

            List<IProjectReferenceExtension> participants = (extensions ?? Enumerable.Empty<IProjectReferenceExtension>())
                .Where(item => item != null).ToList();
            List<string> removedIds = GetSubtreeIds(target);
            var extensionOccurrences = new List<NodeReferenceOccurrence>();
            if (participants.Count > 0)
            {
                // 扩展影响扫描必须在节点从流程树移除之前执行，才能解析被删节点显示名；
                // 且对被删子树内每个节点 ID 逐一扫描，避免漏报指向子孙节点的工站引用。
                var context = new ProjectReferenceCollectionContext(extensionOccurrences, new List<string>());
                foreach (IProjectReferenceExtension extension in participants)
                {
                    foreach (string removedId in removedIds)
                    {
                        extension.CollectFlowReferences(flow, removedId, context);
                    }
                }
            }

            RemoveCore(flow, snapshot, nodeId, target, out List<string> coreRemovedIds, out List<NodeReferenceOccurrence> occurrences);
            removedIds = coreRemovedIds;
            if (extensionOccurrences.Count > 0)
            {
                MergeUniqueOccurrences(occurrences, extensionOccurrences);
            }

            var removedLayout = new List<string>();
            foreach (string removedId in removedIds)
            {
                NodeLayoutEntry ignored;
                if (StudioLayoutService.TryGetNodeLayout(document, flow.Name, removedId, out ignored))
                {
                    removedLayout.Add(removedId);
                }
            }

            if (removedLayout.Count > 0)
            {
                StudioLayoutService.RemoveNodeLayouts(document, flow.Name, removedLayout);
            }

            return new NodeDeleteResult(nodeId, target.Name, removedIds, occurrences, removedLayout);
        }

        /// <summary>查找流程内（及扩展字段中）指向目标节点的全部引用，供删除/断链影响预览。</summary>
        public static IReadOnlyList<NodeReferenceOccurrence> FindReferences<TStation>(
            ProjectFlow<TStation> flow,
            string targetNodeId,
            IEnumerable<IProjectReferenceExtension> extensions = null)
        {
            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            NodeIdentitySnapshot snapshot = NodeIdentitySnapshot.Build(FlowNodeIdentity.WalkNodes(flow.Nodes));
            var occurrences = new List<NodeReferenceOccurrence>();
            foreach (ProjectNode node in snapshot.Nodes)
            {
                NodeReferenceSchema.CollectNodeReferenceOccurrences(node, snapshot, targetNodeId, occurrences);
            }

            if (extensions != null)
            {
                var context = new ProjectReferenceCollectionContext(occurrences, new List<string>());
                foreach (IProjectReferenceExtension extension in extensions)
                {
                    if (extension != null)
                    {
                        extension.CollectFlowReferences(flow, targetNodeId, context);
                    }
                }
            }

            return new ReadOnlyCollection<NodeReferenceOccurrence>(occurrences);
        }

        private static void RemoveCore<TStation>(
            ProjectFlow<TStation> flow,
            NodeIdentitySnapshot snapshot,
            string nodeId,
            ProjectNode target,
            out List<string> removedIds,
            out List<NodeReferenceOccurrence> occurrences)
        {
            List<ProjectNode> subtree = FlowNodeIdentity.WalkNodes(new[] { target }).ToList();
            removedIds = GetSubtreeIds(target);
            occurrences = new List<NodeReferenceOccurrence>();
            var removedSet = new HashSet<ProjectNode>(subtree);
            foreach (ProjectNode node in snapshot.Nodes)
            {
                if (removedSet.Contains(node))
                {
                    continue;
                }

                foreach (string removedId in removedIds)
                {
                    var found = new List<NodeReferenceOccurrence>();
                    NodeReferenceSchema.CollectNodeReferenceOccurrences(node, snapshot, removedId, found);
                    MergeUniqueOccurrences(occurrences, found);
                }
            }

            if (!TryRemoveFromList(flow.Nodes, target))
            {
                throw new InvalidOperationException("无法从流程树中移除节点：" + nodeId);
            }

            FlowNodeIdentity.Attach(flow);
        }

        private static List<string> GetSubtreeIds(ProjectNode target)
        {
            return FlowNodeIdentity.WalkNodes(new[] { target })
                .Select(node => !string.IsNullOrEmpty(node.Id) ? node.Id : node.Name)
                .ToList();
        }

        private static void MergeUniqueOccurrences(
            List<NodeReferenceOccurrence> targetList,
            List<NodeReferenceOccurrence> additions)
        {
            if (additions == null)
            {
                return;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (NodeReferenceOccurrence item in targetList)
            {
                seen.Add(OccurrenceKey(item));
            }

            foreach (NodeReferenceOccurrence item in additions)
            {
                if (item != null && seen.Add(OccurrenceKey(item)))
                {
                    targetList.Add(item);
                }
            }
        }

        private static string OccurrenceKey(NodeReferenceOccurrence item)
        {
            return item.SourceNodeId + "|" + item.SourceNodeName + "|" + item.ParameterPath + "|"
                + item.RawReference + "|" + item.TargetNodeId + "|" + item.Port;
        }

        private static bool TryRemoveFromList(List<ProjectNode> nodes, ProjectNode target)
        {
            if (nodes == null)
            {
                return false;
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                ProjectNode node = nodes[i];
                if (ReferenceEquals(node, target))
                {
                    nodes.RemoveAt(i);
                    return true;
                }

                ConditionBlockNode condition = node as ConditionBlockNode;
                if (condition != null
                    && (TryRemoveFromList(condition.Then, target) || TryRemoveFromList(condition.Else, target)))
                {
                    return true;
                }

                LoopBlockNode loop = node as LoopBlockNode;
                if (loop != null && TryRemoveFromList(loop.Body, target))
                {
                    return true;
                }
            }

            return false;
        }

        private static ProjectNode CloneWithFreshIdentity(
            ProjectNode original,
            NodeIdAllocator allocator,
            HashSet<string> usedNames,
            Dictionary<string, string> idMap,
            Dictionary<ProjectNode, string> nameMap)
        {
            string newId = allocator.NextId();
            usedNames.Add(newId);
            string newName = MakeUniqueName(original.Name, usedNames);
            allocator.Reserve(newName);
            idMap[original.Id] = newId;
            nameMap[original] = newName;

            ProjectNode clone;
            ConditionBlockNode originalCondition = original as ConditionBlockNode;
            LoopBlockNode originalLoop = original as LoopBlockNode;
            if (originalCondition != null)
            {
                clone = new ConditionBlockNode();
            }
            else if (originalLoop != null)
            {
                clone = new LoopBlockNode();
            }
            else
            {
                clone = new ProjectNode();
            }

            clone.Id = newId;
            clone.ToolTypeId = original.ToolTypeId;
            clone.Name = newName;
            clone.IsEnabled = original.IsEnabled;
            clone.ModelPath = original.ModelPath;
            clone.CalibrationRef = original.CalibrationRef;
            clone.Parameters = original.Parameters == null ? new JObject() : (JObject)original.Parameters.DeepClone();

            if (originalCondition != null)
            {
                var conditionClone = (ConditionBlockNode)clone;
                conditionClone.ElseMarker = originalCondition.ElseMarker;
                foreach (ProjectNode child in originalCondition.Then ?? new List<ProjectNode>())
                {
                    conditionClone.Then.Add(CloneWithFreshIdentity(child, allocator, usedNames, idMap, nameMap));
                }

                foreach (ProjectNode child in originalCondition.Else ?? new List<ProjectNode>())
                {
                    conditionClone.Else.Add(CloneWithFreshIdentity(child, allocator, usedNames, idMap, nameMap));
                }
            }
            else if (originalLoop != null)
            {
                var loopClone = (LoopBlockNode)clone;
                foreach (ProjectNode child in originalLoop.Body ?? new List<ProjectNode>())
                {
                    loopClone.Body.Add(CloneWithFreshIdentity(child, allocator, usedNames, idMap, nameMap));
                }
            }

            return clone;
        }

        private static void CollectPairs(ProjectNode original, ProjectNode clone, List<NodePair> pairs)
        {
            pairs.Add(new NodePair(original, clone));
            ConditionBlockNode originalCondition = original as ConditionBlockNode;
            if (originalCondition != null)
            {
                var cloneCondition = (ConditionBlockNode)clone;
                for (int i = 0; i < originalCondition.Then.Count; i++)
                {
                    CollectPairs(originalCondition.Then[i], cloneCondition.Then[i], pairs);
                }

                for (int i = 0; i < originalCondition.Else.Count; i++)
                {
                    CollectPairs(originalCondition.Else[i], cloneCondition.Else[i], pairs);
                }

                return;
            }

            LoopBlockNode originalLoop = original as LoopBlockNode;
            if (originalLoop != null)
            {
                var cloneLoop = (LoopBlockNode)clone;
                for (int i = 0; i < originalLoop.Body.Count; i++)
                {
                    CollectPairs(originalLoop.Body[i], cloneLoop.Body[i], pairs);
                }
            }
        }

        private static string MakeUniqueName(string baseName, HashSet<string> usedNames)
        {
            string name = baseName ?? string.Empty;
            if (usedNames.Add(name))
            {
                return name;
            }

            for (int index = 1; ; index++)
            {
                string candidate = name + "_" + index;
                if (usedNames.Add(candidate))
                {
                    return candidate;
                }
            }
        }

        private static void RenameLocalRoiKeys(
            ProjectNode node,
            string oldName,
            string newName,
            List<NodeReferenceRewrite> rewrites,
            JObject parametersOverride = null)
        {
            if (node == null || string.Equals(oldName, newName, StringComparison.Ordinal))
            {
                return;
            }

            // 仅 Matching 工具存在“节点局部 ROI 键随节点显示名”契约；未知工具参数必须原样保留。
            if (!string.Equals(node.ToolTypeId, ToolTypeIds.Matching, StringComparison.Ordinal))
            {
                return;
            }

            JObject parameters = parametersOverride ?? node.Parameters;
            if (parameters == null)
            {
                return;
            }

            RenameRoiContainer(parameters, "mRoiList", oldName, newName, node, rewrites);
            RenameRoiContainer(parameters, "rois", oldName, newName, node, rewrites);
        }

        private static void RenameRoiContainer(
            JObject parameters,
            string containerKey,
            string oldName,
            string newName,
            ProjectNode node,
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
                        continue;
                    }

                    string oldKey = property.Name;
                    property.Replace(new JProperty(newKey, property.Value));
                    rewrites.Add(new NodeReferenceRewrite(node.Id, newName, "Parameters." + containerKey + "." + oldKey, oldKey, newKey));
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

                    RenameRoiArrayName(entry, "Name", containerKey, oldName, newName, node, rewrites);
                    RenameRoiArrayName(entry, "name", containerKey, oldName, newName, node, rewrites);
                }
            }
        }

        private static void RenameRoiArrayName(
            JObject entry,
            string key,
            string containerKey,
            string oldName,
            string newName,
            ProjectNode node,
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
            rewrites.Add(new NodeReferenceRewrite(node.Id, newName, "Parameters." + containerKey + "[].Name", oldValue, newValue));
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

        private sealed class NodePair
        {
            internal NodePair(ProjectNode original, ProjectNode clone)
            {
                Original = original;
                Clone = clone;
            }

            internal ProjectNode Original { get; }

            internal ProjectNode Clone { get; }
        }

        private sealed class CopyIdReferenceTransformer : IReferenceTextTransformer
        {
            private readonly Dictionary<string, string> _idMap;

            internal CopyIdReferenceTransformer(Dictionary<string, string> idMap)
            {
                _idMap = idMap;
            }

            public string TransformLink(string rawValue, string parameterPath)
            {
                if (NodeReferenceSchema.IsUnconfiguredLink(rawValue))
                {
                    return rawValue;
                }

                string trimmed = rawValue.Trim();
                if (trimmed.Length == 0 || trimmed[0] == '$' || trimmed[0] != NodeIds.ReferencePrefix)
                {
                    return rawValue;
                }

                string id;
                string port;
                if (!NodeIds.TryParseIdReference(trimmed, out id, out port))
                {
                    return rawValue;
                }

                string mapped;
                return _idMap.TryGetValue(id, out mapped) ? NodeIds.FormatReference(mapped, port) : rawValue;
            }

            public string TransformExpression(string rawExpression, string parameterPath)
            {
                return NodeReferenceSchema.TransformExpressionTokens(
                    rawExpression,
                    delegate (string identifier)
                    {
                        return identifier.IndexOf(':') >= 0 || identifier[0] == NodeIds.ReferencePrefix
                            ? TransformLink(identifier, parameterPath)
                            : identifier;
                    },
                    delegate (string inner)
                    {
                        return inner.IndexOf(':') >= 0 || inner[0] == NodeIds.ReferencePrefix
                            ? TransformLink(inner, parameterPath)
                            : inner;
                    });
            }
        }
    }
}
