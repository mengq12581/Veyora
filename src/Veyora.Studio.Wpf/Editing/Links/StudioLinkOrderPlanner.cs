using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.Services;

namespace Veyora.Studio.Wpf.Editing.Links
{
    /// <summary>
    /// 预检分析结果：公开预检结果 + 仅供服务应用阶段定位使用的父容器与源/目标节点引用
    /// （引用只在同一次同步调用内使用，不长期持有）。
    /// </summary>
    internal sealed class StudioLinkAnalysis
    {
        internal StudioLinkAnalysis(
            StudioLinkPrecheckResult result,
            List<ProjectNode> container,
            ProjectNode fromNode,
            ProjectNode toNode)
        {
            Result = result;
            Container = container;
            FromNode = fromNode;
            ToNode = toNode;
        }

        internal StudioLinkPrecheckResult Result { get; }

        internal List<ProjectNode> Container { get; }

        internal ProjectNode FromNode { get; }

        internal ProjectNode ToNode { get; }
    }

    /// <summary>
    /// 手动连线重排预检核心：只读遍历流程树、校验永久 ID 与嵌套/引用约束、计算目标容器新顺序与依赖冲突；
    /// 不修改文档、流程、节点、参数或扩展，应用阶段由服务按本分析结果原位重排。
    /// </summary>
    internal static class StudioLinkOrderPlanner
    {
        private const int MaxNestingDepth = 64;

        internal static StudioLinkAnalysis Analyze(
            ProjectDocument<JObject> document,
            ProjectFlow<JObject> flow,
            string fromNodeId,
            string toNodeId)
        {
            if (!IsFlowInDocument(document, flow))
            {
                return Reject(StudioLinkErrorCodes.FlowNotInDocument, "目标流程不属于给定工程文档，拒绝连线重排。");
            }

            if (document.SchemaVersion != ProjectJson.NodeIdentitySchemaVersion)
            {
                return Reject(
                    StudioLinkErrorCodes.RequiresNodeIdMode,
                    "手动连线重排仅支持节点永久 ID 模式（schemaVersion 3）；旧版本工程必须先另存升级，当前未修改任何内容。");
            }

            string idErrorCode;
            string idErrorMessage;
            if (!ValidateNodeIdArgument(fromNodeId, "起点（上游）", out idErrorCode, out idErrorMessage))
            {
                return Reject(idErrorCode, idErrorMessage);
            }

            if (!ValidateNodeIdArgument(toNodeId, "终点（下游）", out idErrorCode, out idErrorMessage))
            {
                return Reject(idErrorCode, idErrorMessage);
            }

            List<string> unsupportedExtensionKeys = CollectUnsupportedExtensionKeys(document);
            if (unsupportedExtensionKeys.Count > 0)
            {
                return Reject(
                    StudioLinkErrorCodes.UnsupportedExtensionData,
                    "工程含 studio.layout / studio.comms 之外的顶层扩展键（" + string.Join("、", unsupportedExtensionKeys)
                        + "），可能包含无法结构化扫描的节点引用，拒绝连线重排。");
            }

            if (flow.Station != null && flow.Station.HasValues)
            {
                return Reject(
                    StudioLinkErrorCodes.UnsupportedStationData,
                    "流程「" + (flow.Name ?? string.Empty) + "」含非空工站数据，可能包含工站层节点引用，拒绝连线重排。");
            }

            var state = new WalkState();
            WalkList(flow.Nodes, "Flow", 0, state);
            if (state.ErrorCode == null)
            {
                ValidateNameIdSeparation(state);
            }

            if (state.ErrorCode != null)
            {
                return Reject(state.ErrorCode, state.ErrorMessage);
            }

            NodeEntry fromEntry;
            if (!state.ById.TryGetValue(fromNodeId, out fromEntry))
            {
                return ResolveMissingNode(document, flow, fromNodeId, "起点（上游）");
            }

            NodeEntry toEntry;
            if (!state.ById.TryGetValue(toNodeId, out toEntry))
            {
                return ResolveMissingNode(document, flow, toNodeId, "终点（下游）");
            }

            if (ReferenceEquals(fromEntry.Node, toEntry.Node))
            {
                return Reject(
                    StudioLinkErrorCodes.SelfLoop,
                    "节点 " + fromEntry.Node.Name + "（" + fromEntry.Node.Id + "）不能与自身连线（自环）。");
            }

            if (!ReferenceEquals(fromEntry.Container, toEntry.Container))
            {
                return Reject(
                    StudioLinkErrorCodes.NestingBoundary,
                    "源节点 " + fromEntry.Node.Name + "（" + fromEntry.Node.Id + "，位于 " + fromEntry.ContainerPath
                        + "）与目标节点 " + toEntry.Node.Name + "（" + toEntry.Node.Id + "，位于 " + toEntry.ContainerPath
                        + "）不在同一嵌套层级；手动连线只允许在同一父容器的兄弟节点之间重排，不得破坏嵌套结构。");
            }

            List<ProjectNode> beforeNodes = new List<ProjectNode>(fromEntry.Container);
            int fromIndex = fromEntry.IndexInContainer;
            int toIndex = toEntry.IndexInContainer;
            bool isNoOp = toIndex == fromIndex + 1;
            List<ProjectNode> afterNodes = new List<ProjectNode>(beforeNodes);
            if (!isNoOp)
            {
                afterNodes.RemoveAt(toIndex);
                // 目标位于源之前时，移除目标会使源下标前移一位；插入到源的下一位即“紧随源之后”。
                int shiftedFromIndex = toIndex < fromIndex ? fromIndex - 1 : fromIndex;
                afterNodes.Insert(shiftedFromIndex + 1, toEntry.Node);
            }

            List<StudioLinkDependencyConflict> conflicts;
            try
            {
                conflicts = FindNewlyBrokenDependencies(flow, state, fromEntry.Container, afterNodes);
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is InvalidOperationException)
            {
                return Reject(StudioLinkErrorCodes.FlowInvalid, "流程节点引用结构校验失败，无法完成数据依赖预检：" + ex.Message);
            }

            if (conflicts.Count > 0)
            {
                return new StudioLinkAnalysis(
                    StudioLinkPrecheckResult.Rejected(
                        StudioLinkErrorCodes.BreaksDataDependency,
                        BuildDependencyMessage(conflicts),
                        conflicts),
                    null,
                    null,
                    null);
            }

            var plan = new StudioLinkPlan(
                fromEntry.Node.Id,
                fromEntry.Node.Name,
                toEntry.Node.Id,
                toEntry.Node.Name,
                fromEntry.ContainerPath,
                BuildNodeIds(beforeNodes),
                BuildNodeIds(afterNodes),
                isNoOp);
            return new StudioLinkAnalysis(
                StudioLinkPrecheckResult.Allowed(plan),
                fromEntry.Container,
                fromEntry.Node,
                toEntry.Node);
        }

        private static StudioLinkAnalysis Reject(string errorCode, string message)
        {
            return new StudioLinkAnalysis(StudioLinkPrecheckResult.Rejected(errorCode, message, null), null, null, null);
        }

        private static bool IsFlowInDocument(ProjectDocument<JObject> document, ProjectFlow<JObject> flow)
        {
            if (document.Flows == null)
            {
                return false;
            }

            for (int i = 0; i < document.Flows.Count; i++)
            {
                if (ReferenceEquals(document.Flows[i], flow))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ValidateNodeIdArgument(string nodeId, string role, out string errorCode, out string errorMessage)
        {
            if (string.IsNullOrWhiteSpace(nodeId))
            {
                errorCode = StudioLinkErrorCodes.NodeIdRequired;
                errorMessage = "连线" + role + "节点 ID 不能为空。";
                return false;
            }

            if (!NodeIds.IsValid(nodeId))
            {
                errorCode = StudioLinkErrorCodes.NodeIdInvalid;
                errorMessage = "连线" + role + "节点 ID 格式无效：" + nodeId;
                return false;
            }

            errorCode = null;
            errorMessage = null;
            return true;
        }

        private static List<string> CollectUnsupportedExtensionKeys(ProjectDocument<JObject> document)
        {
            var keys = new List<string>();
            if (document.Extensions == null)
            {
                return keys;
            }

            foreach (KeyValuePair<string, JToken> pair in document.Extensions)
            {
                if (!StudioKnownExtensionKeys.IsKnownStudioKey(pair.Key))
                {
                    keys.Add(pair.Key ?? string.Empty);
                }
            }

            keys.Sort(StringComparer.Ordinal);
            return keys;
        }

        private static void WalkList(List<ProjectNode> nodes, string containerPath, int depth, WalkState state)
        {
            if (state.ErrorCode != null)
            {
                return;
            }

            if (nodes == null)
            {
                Fail(state, "流程节点列表缺失：" + containerPath);
                return;
            }

            if (depth > MaxNestingDepth)
            {
                Fail(state, "流程嵌套超过允许深度（" + MaxNestingDepth.ToString(CultureInfo.InvariantCulture) + "）：" + containerPath);
                return;
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                ProjectNode node = nodes[i];
                string location = containerPath + "[" + i.ToString(CultureInfo.InvariantCulture) + "]";
                if (node == null)
                {
                    Fail(state, "流程节点列表包含空节点：" + location);
                    return;
                }

                string name = node.Name;
                if (string.IsNullOrWhiteSpace(name))
                {
                    Fail(state, "节点缺少显示名：" + location);
                    return;
                }

                if (name[0] == NodeIds.ReferencePrefix)
                {
                    Fail(state, "节点显示名不得以 '@' 开头：" + name);
                    return;
                }

                ConditionBlockNode condition = node as ConditionBlockNode;
                LoopBlockNode loop = node as LoopBlockNode;
                bool isConditionTool = string.Equals(node.ToolTypeId, ToolTypeIds.Condition, StringComparison.Ordinal);
                bool isLoopTool = string.Equals(node.ToolTypeId, ToolTypeIds.Loop, StringComparison.Ordinal);
                if (!ToolTypeIds.IsValid(node.ToolTypeId)
                    || isConditionTool != (condition != null)
                    || isLoopTool != (loop != null))
                {
                    Fail(state, "节点结构或工具类型无效：" + name + "（" + (node.ToolTypeId ?? "(缺失)") + "）");
                    return;
                }

                if (!IsBuiltInTool(node.ToolTypeId))
                {
                    state.ErrorCode = StudioLinkErrorCodes.UnsupportedTool;
                    state.ErrorMessage = "流程含首轮不支持连线的非内置工具 " + node.ToolTypeId + "（节点 " + name
                        + "），无法通过内置引用白名单确认其数据依赖，拒绝重排。";
                    return;
                }

                string id = node.Id;
                if (!NodeIds.IsValid(id))
                {
                    Fail(state, "schemaVersion 3 节点缺少合法持久 ID：" + name + "（" + (id ?? "(缺失)") + "）");
                    return;
                }

                if (state.ById.ContainsKey(id))
                {
                    Fail(state, "同一流程内节点 ID 重复：" + id + "（节点 " + name + "）");
                    return;
                }

                if (!state.Names.Add(name))
                {
                    Fail(state, "同一流程内节点显示名重复：" + name);
                    return;
                }

                var entry = new NodeEntry(node, nodes, containerPath, i);
                state.Entries.Add(entry);
                state.ById.Add(id, entry);

                if (condition != null)
                {
                    string blockPath = "Condition[" + id + "]";
                    WalkList(condition.Then, blockPath + ".Then", depth + 1, state);
                    WalkList(condition.Else, blockPath + ".Else", depth + 1, state);
                }
                else if (loop != null)
                {
                    WalkList(loop.Body, "Loop[" + id + "].Body", depth + 1, state);
                }

                if (state.ErrorCode != null)
                {
                    return;
                }
            }
        }

        private static void ValidateNameIdSeparation(WalkState state)
        {
            foreach (NodeEntry entry in state.Entries)
            {
                string name = entry.Node.Name;
                if (state.ById.ContainsKey(name) || state.ById.ContainsKey(NodeIds.ReferencePrefix + name))
                {
                    Fail(state, "节点显示名与节点 ID 引用命名空间冲突：" + name);
                    return;
                }
            }
        }

        private static void Fail(WalkState state, string message)
        {
            state.ErrorCode = StudioLinkErrorCodes.FlowInvalid;
            state.ErrorMessage = message;
        }

        private static bool IsBuiltInTool(string toolTypeId)
        {
            IReadOnlyList<string> builtIns = ToolTypeIds.BuiltInToolIds;
            for (int i = 0; i < builtIns.Count; i++)
            {
                if (string.Equals(builtIns[i], toolTypeId, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static StudioLinkAnalysis ResolveMissingNode(
            ProjectDocument<JObject> document,
            ProjectFlow<JObject> flow,
            string nodeId,
            string role)
        {
            string otherFlowName = FindOtherFlowContainingNode(document, flow, nodeId);
            if (otherFlowName != null)
            {
                return Reject(
                    StudioLinkErrorCodes.CrossFlowNode,
                    "连线" + role + "节点 " + nodeId + " 不属于目标流程「" + (flow.Name ?? string.Empty)
                        + "」，而是位于其他流程「" + otherFlowName + "」；禁止跨流程连线。");
            }

            return Reject(
                StudioLinkErrorCodes.NodeNotFound,
                "流程「" + (flow.Name ?? string.Empty) + "」中不存在连线" + role + "节点 ID：" + nodeId);
        }

        private static string FindOtherFlowContainingNode(
            ProjectDocument<JObject> document,
            ProjectFlow<JObject> targetFlow,
            string nodeId)
        {
            if (document.Flows == null)
            {
                return null;
            }

            for (int i = 0; i < document.Flows.Count; i++)
            {
                ProjectFlow<JObject> other = document.Flows[i];
                if (other == null || ReferenceEquals(other, targetFlow))
                {
                    continue;
                }

                if (ContainsNodeId(other.Nodes, nodeId, 0))
                {
                    return string.IsNullOrWhiteSpace(other.Name) ? "(未命名流程)" : other.Name;
                }
            }

            return null;
        }

        private static bool ContainsNodeId(List<ProjectNode> nodes, string nodeId, int depth)
        {
            if (nodes == null || depth > MaxNestingDepth)
            {
                return false;
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                ProjectNode node = nodes[i];
                if (node == null)
                {
                    continue;
                }

                if (string.Equals(node.Id, nodeId, StringComparison.Ordinal))
                {
                    return true;
                }

                ConditionBlockNode condition = node as ConditionBlockNode;
                if (condition != null)
                {
                    if (ContainsNodeId(condition.Then, nodeId, depth + 1)
                        || ContainsNodeId(condition.Else, nodeId, depth + 1))
                    {
                        return true;
                    }

                    continue;
                }

                LoopBlockNode loop = node as LoopBlockNode;
                if (loop != null && ContainsNodeId(loop.Body, nodeId, depth + 1))
                {
                    return true;
                }
            }

            return false;
        }

        private static List<StudioLinkDependencyConflict> FindNewlyBrokenDependencies(
            ProjectFlow<JObject> flow,
            WalkState state,
            List<ProjectNode> container,
            List<ProjectNode> plannedContainer)
        {
            var beforeIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < state.Entries.Count; i++)
            {
                beforeIndex[state.Entries[i].Node.Id] = i;
            }

            var afterOrder = new List<ProjectNode>();
            CollectPreorder(flow.Nodes, container, plannedContainer, afterOrder, 0);
            if (afterOrder.Count != state.Entries.Count)
            {
                throw new InvalidOperationException("重排后的流程遍历节点数与重排前不一致。");
            }

            var afterIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < afterOrder.Count; i++)
            {
                afterIndex[afterOrder[i].Id] = i;
            }

            var conflicts = new List<StudioLinkDependencyConflict>();
            for (int i = 0; i < state.Entries.Count; i++)
            {
                NodeEntry producer = state.Entries[i];
                string producerId = producer.Node.Id;
                // 复用 Flow 层公开的结构化引用扫描（内置工具白名单 + 表达式链接 token），不自行做全局文本扫描。
                IReadOnlyList<NodeReferenceOccurrence> occurrences = NodeReferenceService.FindReferences(flow, producerId);
                for (int j = 0; j < occurrences.Count; j++)
                {
                    NodeReferenceOccurrence occurrence = occurrences[j];
                    if (occurrence == null)
                    {
                        continue;
                    }

                    string consumerId = occurrence.SourceNodeId;
                    if (string.IsNullOrEmpty(consumerId) || string.Equals(consumerId, producerId, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    NodeEntry consumer;
                    if (!state.ById.TryGetValue(consumerId, out consumer))
                    {
                        continue;
                    }

                    int producerBefore = beforeIndex[producerId];
                    int consumerBefore = beforeIndex[consumer.Node.Id];
                    if (producerBefore >= consumerBefore)
                    {
                        // 原本就不满足“生产者先于消费者”的旧问题不属于本次重排破坏，不追溯也不扩大拒绝范围。
                        continue;
                    }

                    int producerAfter = afterIndex[producerId];
                    int consumerAfter = afterIndex[consumer.Node.Id];
                    if (producerAfter > consumerAfter)
                    {
                        conflicts.Add(new StudioLinkDependencyConflict(
                            consumer.Node.Id,
                            consumer.Node.Name,
                            producerId,
                            producer.Node.Name,
                            occurrence.ParameterPath,
                            occurrence.RawReference));
                    }
                }
            }

            conflicts.Sort(CompareConflicts);
            return conflicts;
        }

        private static void CollectPreorder(
            List<ProjectNode> nodes,
            List<ProjectNode> overrideContainer,
            List<ProjectNode> overrideNodes,
            List<ProjectNode> result,
            int depth)
        {
            if (nodes == null || depth > MaxNestingDepth)
            {
                return;
            }

            List<ProjectNode> source = ReferenceEquals(nodes, overrideContainer) ? overrideNodes : nodes;
            for (int i = 0; i < source.Count; i++)
            {
                ProjectNode node = source[i];
                if (node == null)
                {
                    continue;
                }

                result.Add(node);
                ConditionBlockNode condition = node as ConditionBlockNode;
                if (condition != null)
                {
                    CollectPreorder(condition.Then, overrideContainer, overrideNodes, result, depth + 1);
                    CollectPreorder(condition.Else, overrideContainer, overrideNodes, result, depth + 1);
                    continue;
                }

                LoopBlockNode loop = node as LoopBlockNode;
                if (loop != null)
                {
                    CollectPreorder(loop.Body, overrideContainer, overrideNodes, result, depth + 1);
                }
            }
        }

        private static int CompareConflicts(StudioLinkDependencyConflict left, StudioLinkDependencyConflict right)
        {
            int result = string.CompareOrdinal(left.ConsumerNodeId, right.ConsumerNodeId);
            if (result != 0)
            {
                return result;
            }

            result = string.CompareOrdinal(left.ProducerNodeId, right.ProducerNodeId);
            if (result != 0)
            {
                return result;
            }

            result = string.CompareOrdinal(left.ParameterPath, right.ParameterPath);
            if (result != 0)
            {
                return result;
            }

            return string.CompareOrdinal(left.RawReference, right.RawReference);
        }

        private static string BuildDependencyMessage(IList<StudioLinkDependencyConflict> conflicts)
        {
            StudioLinkDependencyConflict first = conflicts[0];
            return "连线重排会破坏现有数据依赖（共 " + conflicts.Count.ToString(CultureInfo.InvariantCulture)
                + " 处）；例如消费节点 " + first.ConsumerNodeName + "（" + first.ConsumerNodeId + "）的 "
                + first.ParameterPath + " 引用 " + first.RawReference + "，重排后该消费节点将先于生产者 "
                + first.ProducerNodeName + "（" + first.ProducerNodeId + "）执行；已拒绝且未修改任何节点顺序或参数。";
        }

        private static List<string> BuildNodeIds(List<ProjectNode> nodes)
        {
            var ids = new List<string>(nodes.Count);
            for (int i = 0; i < nodes.Count; i++)
            {
                ids.Add(nodes[i].Id);
            }

            return ids;
        }

        private sealed class WalkState
        {
            internal List<NodeEntry> Entries { get; } = new List<NodeEntry>();

            internal Dictionary<string, NodeEntry> ById { get; } = new Dictionary<string, NodeEntry>(StringComparer.Ordinal);

            internal HashSet<string> Names { get; } = new HashSet<string>(StringComparer.Ordinal);

            internal string ErrorCode { get; set; }

            internal string ErrorMessage { get; set; }
        }

        private sealed class NodeEntry
        {
            internal NodeEntry(ProjectNode node, List<ProjectNode> container, string containerPath, int indexInContainer)
            {
                Node = node;
                Container = container;
                ContainerPath = containerPath;
                IndexInContainer = indexInContainer;
            }

            internal ProjectNode Node { get; }

            internal List<ProjectNode> Container { get; }

            internal string ContainerPath { get; }

            internal int IndexInContainer { get; }
        }
    }
}
