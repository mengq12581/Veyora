using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;

using Newtonsoft.Json.Linq;

namespace Veyora.Flow
{
    /// <summary>
    /// 扩展层引用迁移契约：6418 工站等专用字段由扩展实现迁移校验/应用与删除影响扫描，
    /// Flow 核心不感知任何工站类型。
    /// </summary>
    public interface IProjectReferenceExtension
    {
        /// <summary>扩展唯一标识。</summary>
        string ExtensionId { get; }

        /// <summary>升级前校验：不得修改流程，只通过 context 上报错误或记录计划。</summary>
        void ValidateFlowMigration<TStation>(ProjectFlow<TStation> flow, ProjectReferenceMigrationContext context);

        /// <summary>核心节点 ID 已分配后应用扩展字段迁移（如工站设置名称→节点 ID）。</summary>
        void ApplyFlowMigration<TStation>(ProjectFlow<TStation> flow, ProjectReferenceMigrationContext context);

        /// <summary>收集扩展字段中指向目标节点的引用，用于删除影响分析。</summary>
        void CollectFlowReferences<TStation>(ProjectFlow<TStation> flow, string targetNodeId, ProjectReferenceCollectionContext context);
    }

    /// <summary>迁移上下文：向扩展层提供旧名称→节点/新 ID 解析与改写记录上报。</summary>
    public sealed class ProjectReferenceMigrationContext
    {
        private readonly Dictionary<string, ProjectNode> _legacyNodesByName;
        private readonly Dictionary<ProjectNode, string> _assignedIds;
        private readonly List<NodeReferenceRewrite> _rewrites;
        private readonly List<string> _errors;

        internal ProjectReferenceMigrationContext(
            string flowName,
            Dictionary<string, ProjectNode> legacyNodesByName,
            Dictionary<ProjectNode, string> assignedIds,
            List<NodeReferenceRewrite> rewrites,
            List<string> errors)
        {
            FlowName = flowName ?? string.Empty;
            _legacyNodesByName = legacyNodesByName ?? new Dictionary<string, ProjectNode>(StringComparer.Ordinal);
            _assignedIds = assignedIds ?? new Dictionary<ProjectNode, string>();
            _rewrites = rewrites ?? new List<NodeReferenceRewrite>();
            _errors = errors ?? new List<string>();
        }

        /// <summary>当前升级流程名。</summary>
        public string FlowName { get; }

        /// <summary>按升级前的节点显示名查找节点（精确匹配，其次去空白匹配）。</summary>
        public bool TryGetLegacyNode(string legacyName, out ProjectNode node)
        {
            node = null;
            if (string.IsNullOrWhiteSpace(legacyName))
            {
                return false;
            }

            if (_legacyNodesByName.TryGetValue(legacyName, out node))
            {
                return true;
            }

            string trimmed = legacyName.Trim();
            if (!string.Equals(trimmed, legacyName, StringComparison.Ordinal)
                && _legacyNodesByName.TryGetValue(trimmed, out node))
            {
                return true;
            }

            node = null;
            return false;
        }

        /// <summary>解析旧名称对应的新节点 ID。</summary>
        public bool TryResolveLegacyNodeId(string legacyName, out string nodeId)
        {
            nodeId = null;
            ProjectNode node;
            if (!TryGetLegacyNode(legacyName, out node))
            {
                return false;
            }

            return _assignedIds.TryGetValue(node, out nodeId);
        }

        /// <summary>取节点已分配的升级后 ID。</summary>
        public string GetAssignedNodeId(ProjectNode node)
        {
            string id;
            if (node == null || !_assignedIds.TryGetValue(node, out id))
            {
                throw new InvalidOperationException("节点未分配升级后的 ID。");
            }

            return id;
        }

        /// <summary>记录一条扩展字段改写。</summary>
        public void RecordRewrite(string nodeId, string nodeName, string path, string oldValue, string newValue)
        {
            _rewrites.Add(new NodeReferenceRewrite(nodeId, nodeName, path, oldValue, newValue));
        }

        /// <summary>记录迁移错误；存在任意错误时升级失败且不修改文档。</summary>
        public void AddError(string code, string message)
        {
            _errors.Add((string.IsNullOrWhiteSpace(code) ? "EXT_REF_ERROR" : code) + ": " + message);
        }
    }

    /// <summary>删除影响扫描上下文：扩展层上报额外引用出现位置。</summary>
    public sealed class ProjectReferenceCollectionContext
    {
        private readonly List<NodeReferenceOccurrence> _occurrences;
        private readonly List<string> _errors;

        internal ProjectReferenceCollectionContext(List<NodeReferenceOccurrence> occurrences, List<string> errors)
        {
            _occurrences = occurrences ?? new List<NodeReferenceOccurrence>();
            _errors = errors ?? new List<string>();
        }

        /// <summary>上报一条扩展字段引用。</summary>
        public void AddOccurrence(NodeReferenceOccurrence occurrence)
        {
            if (occurrence != null)
            {
                _occurrences.Add(occurrence);
            }
        }

        /// <summary>上报扫描错误。</summary>
        public void AddError(string code, string message)
        {
            _errors.Add((string.IsNullOrWhiteSpace(code) ? "EXT_REF_COLLECT" : code) + ": " + message);
        }
    }

    /// <summary>节点 ID 升级结果报告。</summary>
    public sealed class ProjectIdentityMigrationReport
    {
        internal ProjectIdentityMigrationReport(int flowsUpgraded, int nodesAssigned, List<NodeReferenceRewrite> rewrites)
        {
            FlowsUpgraded = flowsUpgraded;
            NodesAssigned = nodesAssigned;
            Rewrites = new ReadOnlyCollection<NodeReferenceRewrite>(rewrites ?? new List<NodeReferenceRewrite>());
        }

        /// <summary>升级流程数。</summary>
        public int FlowsUpgraded { get; }

        /// <summary>本次分配的节点 ID 数。</summary>
        public int NodesAssigned { get; }

        /// <summary>全部结构化改写记录（含扩展层记录）。</summary>
        public IReadOnlyList<NodeReferenceRewrite> Rewrites { get; }
    }

    /// <summary>
    /// 确定性节点 ID 分配器：按最小未占用序号生成 <c>n_0001</c> 形式 ID，不写随机 GUID。
    /// </summary>
    internal sealed class NodeIdAllocator
    {
        private readonly HashSet<string> _used;
        private int _next = 1;

        internal NodeIdAllocator(IEnumerable<string> reservedIds)
        {
            _used = new HashSet<string>(StringComparer.Ordinal);
            if (reservedIds != null)
            {
                foreach (string id in reservedIds)
                {
                    if (!string.IsNullOrEmpty(id))
                    {
                        _used.Add(id);
                    }
                }
            }
        }

        internal void Reserve(string id)
        {
            if (!string.IsNullOrEmpty(id))
            {
                _used.Add(id);
            }
        }

        internal string NextId()
        {
            while (true)
            {
                string candidate = "n_" + _next.ToString("D4", CultureInfo.InvariantCulture);
                _next++;
                if (_used.Add(candidate))
                {
                    return candidate;
                }
            }
        }
    }

    /// <summary>
    /// 旧 v1/v2 工程升级为节点 ID 模式（schemaVersion 3）：
    /// 原地升级内存文档（不触碰磁盘），分配确定性 ID、结构化迁移全部已知引用与布局键、调用扩展层迁移；
    /// 任何歧义/未解析引用聚合报错且不留下部分修改。
    /// </summary>
    public static class ProjectIdentityMigration
    {
        /// <summary>
        /// 将内存工程升级到 schemaVersion 3；已为 v3 的工程只做校验与身份附加。
        /// </summary>
        public static ProjectIdentityMigrationReport Upgrade<TStation>(
            ProjectDocument<TStation> document,
            IEnumerable<IProjectReferenceExtension> extensions = null)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            List<IProjectReferenceExtension> participants = (extensions ?? Enumerable.Empty<IProjectReferenceExtension>())
                .Where(item => item != null)
                .ToList();

            if (document.SchemaVersion == ProjectJson.NodeIdentitySchemaVersion)
            {
                ProjectJson.ValidateDocument(document, ProjectJson.NodeIdentitySchemaVersion);
                foreach (ProjectFlow<TStation> existingFlow in document.Flows)
                {
                    FlowNodeIdentity.Attach(existingFlow);
                }

                return new ProjectIdentityMigrationReport(0, 0, new List<NodeReferenceRewrite>());
            }

            if (document.SchemaVersion != ProjectJson.CurrentSchemaVersion)
            {
                throw new InvalidDataException("不支持的工程 schemaVersion：" + document.SchemaVersion);
            }

            ProjectJson.ValidateDocument(document, ProjectJson.CurrentSchemaVersion);

            bool anyId = document.Flows.SelectMany(flow => FlowNodeIdentity.WalkNodes(flow.Nodes))
                .Any(node => !string.IsNullOrEmpty(node.Id));
            if (anyId)
            {
                throw new InvalidDataException("NODE_ID_UNEXPECTED: schemaVersion 2 工程包含节点 id，请核对 schemaVersion 与节点结构。");
            }

            var assignedIds = new Dictionary<ProjectNode, string>();
            var flowLegacyByName = new Dictionary<ProjectFlow<TStation>, Dictionary<string, ProjectNode>>();
            var flowAssignedIds = new Dictionary<ProjectFlow<TStation>, Dictionary<ProjectNode, string>>();
            var flowNameMaps = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            var plannedParameters = new Dictionary<ProjectNode, JObject>();
            var rewrites = new List<NodeReferenceRewrite>();
            var errors = new List<string>();
            var reservedNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (ProjectFlow<TStation> flow in document.Flows)
            {
                foreach (ProjectNode node in FlowNodeIdentity.WalkNodes(flow.Nodes))
                {
                    if (!string.IsNullOrEmpty(node.Name))
                    {
                        reservedNames.Add(node.Name);
                    }
                }
            }

            var allocator = new NodeIdAllocator(reservedNames);
            int nodesAssigned = 0;

            foreach (ProjectFlow<TStation> flow in document.Flows)
            {
                var legacyByName = new Dictionary<string, ProjectNode>(StringComparer.Ordinal);
                var flowIds = new Dictionary<ProjectNode, string>();
                List<ProjectNode> flowNodes = FlowNodeIdentity.WalkNodes(flow.Nodes).ToList();
                foreach (ProjectNode node in flowNodes)
                {
                    legacyByName[node.Name] = node;
                    string id = allocator.NextId();
                    assignedIds[node] = id;
                    flowIds[node] = id;
                    nodesAssigned++;
                }

                flowLegacyByName[flow] = legacyByName;
                flowAssignedIds[flow] = flowIds;
                if (flow.Name != null && !flowNameMaps.ContainsKey(flow.Name))
                {
                    var nameMap = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (KeyValuePair<ProjectNode, string> pair in flowIds)
                    {
                        nameMap[pair.Key.Name] = pair.Value;
                    }

                    flowNameMaps[flow.Name] = nameMap;
                }

                // 应用任何变更前预校验 v3 名称/ID 命名空间不变量；ID 分配已避开显示名，此处兜底并显式拒绝 '@' 名称。
                var flowAssignedSet = new HashSet<string>(flowIds.Values, StringComparer.Ordinal);
                foreach (ProjectNode node in flowNodes)
                {
                    if (!string.IsNullOrEmpty(node.Name) && node.Name[0] == NodeIds.ReferencePrefix)
                    {
                        errors.Add("NODE_NAME_INVALID: 节点显示名不得以 '@' 开头：" + node.Name);
                    }

                    if (flowAssignedSet.Contains(node.Name) || flowAssignedSet.Contains(NodeIds.ReferencePrefix + node.Name))
                    {
                        errors.Add("NODE_NAME_ID_CONFLICT: 节点显示名与节点 ID 冲突：" + node.Name);
                    }
                }

                var transformer = new LegacyToIdReferenceTransformer(legacyByName, flowIds);
                foreach (ProjectNode node in flowNodes)
                {
                    plannedParameters[node] = NodeReferenceSchema.TransformNodeParameters(
                        node, assignedIds[node], transformer, rewrites, errors);
                }
            }

            var layoutChanges = StudioLayoutService.PlanLegacyLayoutKeyMigration(document.Extensions, flowNameMaps, errors);

            foreach (ProjectFlow<TStation> flow in document.Flows)
            {
                var context = new ProjectReferenceMigrationContext(
                    flow.Name, flowLegacyByName[flow], flowAssignedIds[flow], rewrites, errors);
                foreach (IProjectReferenceExtension extension in participants)
                {
                    extension.ValidateFlowMigration(flow, context);
                }
            }

            if (errors.Count > 0)
            {
                throw new InvalidDataException("节点引用迁移失败，未修改工程：\n" + string.Join("\n", errors.Distinct().ToArray()));
            }

            // 应用阶段在独立工作副本（节点属性/参数引用、工站克隆、扩展字典克隆）上执行；
            // 任何扩展应用错误、异常或 v3 校验失败都完整回滚到原内存文档并保持可重试。
            int previousSchemaVersion = document.SchemaVersion;
            var nodeStates = new List<NodeState>();
            var originalStations = new Dictionary<ProjectFlow<TStation>, TStation>();
            var workingStations = new Dictionary<ProjectFlow<TStation>, TStation>();
            foreach (ProjectFlow<TStation> flow in document.Flows)
            {
                foreach (ProjectNode node in FlowNodeIdentity.WalkNodes(flow.Nodes))
                {
                    nodeStates.Add(new NodeState(node, node.Id, node.Parameters));
                }

                originalStations[flow] = flow.Station;
                workingStations[flow] = CloneStation(flow.Station);
            }

            Dictionary<string, JToken> originalExtensions = document.Extensions;
            Dictionary<string, JToken> workingExtensions = CloneExtensions(originalExtensions);

            try
            {
                foreach (ProjectFlow<TStation> flow in document.Flows)
                {
                    flow.Station = workingStations[flow];
                }

                document.Extensions = workingExtensions;
                foreach (ProjectFlow<TStation> flow in document.Flows)
                {
                    foreach (ProjectNode node in FlowNodeIdentity.WalkNodes(flow.Nodes))
                    {
                        node.Id = assignedIds[node];
                        JObject planned;
                        if (plannedParameters.TryGetValue(node, out planned))
                        {
                            node.Parameters = planned;
                        }
                    }
                }

                document.SchemaVersion = ProjectJson.NodeIdentitySchemaVersion;
                foreach (ProjectFlow<TStation> flow in document.Flows)
                {
                    var context = new ProjectReferenceMigrationContext(
                        flow.Name, flowLegacyByName[flow], flowAssignedIds[flow], rewrites, errors);
                    foreach (IProjectReferenceExtension extension in participants)
                    {
                        extension.ApplyFlowMigration(flow, context);
                    }
                }

                StudioLayoutService.ApplyLegacyLayoutKeyMigration(document.Extensions, layoutChanges);

                if (errors.Count > 0)
                {
                    throw new InvalidDataException("扩展迁移应用失败：\n" + string.Join("\n", errors.Distinct().ToArray()));
                }

                ProjectJson.ValidateDocument(document, ProjectJson.NodeIdentitySchemaVersion);
                foreach (ProjectFlow<TStation> flow in document.Flows)
                {
                    FlowNodeIdentity.Attach(flow);
                }

                return new ProjectIdentityMigrationReport(document.Flows.Count, nodesAssigned, rewrites);
            }
            catch (Exception ex)
            {
                foreach (NodeState state in nodeStates)
                {
                    state.Node.Id = state.Id;
                    state.Node.Parameters = state.Parameters;
                }

                foreach (ProjectFlow<TStation> flow in document.Flows)
                {
                    flow.Station = originalStations[flow];
                }

                document.Extensions = originalExtensions;
                document.SchemaVersion = previousSchemaVersion;

                if (ex is InvalidDataException)
                {
                    throw;
                }

                throw new InvalidDataException("节点引用迁移应用失败，已回滚：" + ex.Message, ex);
            }
        }

        private sealed class NodeState
        {
            internal NodeState(ProjectNode node, string id, JObject parameters)
            {
                Node = node;
                Id = id;
                Parameters = parameters;
            }

            internal ProjectNode Node { get; }

            internal string Id { get; }

            internal JObject Parameters { get; }
        }

        private static TStation CloneStation<TStation>(TStation station)
        {
            if (station == null)
            {
                return default(TStation);
            }

            try
            {
                return JToken.FromObject(station).ToObject<TStation>();
            }
            catch (Exception ex)
            {
                throw new InvalidDataException("无法快照工站配置以执行原子升级：" + ex.Message, ex);
            }
        }

        private static Dictionary<string, JToken> CloneExtensions(Dictionary<string, JToken> extensions)
        {
            if (extensions == null)
            {
                return null;
            }

            var clone = new Dictionary<string, JToken>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, JToken> pair in extensions)
            {
                clone[pair.Key] = pair.Value == null ? null : pair.Value.DeepClone();
            }

            return clone;
        }

        private sealed class LegacyToIdReferenceTransformer : IReferenceTextTransformer
        {
            private readonly Dictionary<string, ProjectNode> _legacyByName;
            private readonly Dictionary<ProjectNode, string> _assignedIds;

            internal LegacyToIdReferenceTransformer(
                Dictionary<string, ProjectNode> legacyByName,
                Dictionary<ProjectNode, string> assignedIds)
            {
                _legacyByName = legacyByName;
                _assignedIds = assignedIds;
            }

            public string TransformLink(string rawValue, string parameterPath)
            {
                if (NodeReferenceSchema.IsUnconfiguredLink(rawValue))
                {
                    return rawValue;
                }

                string trimmed = rawValue.Trim();
                if (trimmed.Length == 0 || trimmed[0] == '$')
                {
                    return rawValue;
                }

                int colon = trimmed.IndexOf(':');
                if (colon < 0)
                {
                    if (trimmed[0] == NodeIds.ReferencePrefix)
                    {
                        throw new NodeReferenceTextException("NODE_REF_INVALID", "引用格式无效：" + rawValue);
                    }

                    // 数字/布尔/普通文本字面量或变量名，保持原样。
                    return rawValue;
                }

                if (colon == 0 || colon >= trimmed.Length - 1)
                {
                    throw new NodeReferenceTextException("NODE_REF_MALFORMED", "引用缺少节点名或端口：" + rawValue);
                }

                string nodeName = trimmed.Substring(0, colon).Trim();
                string port = trimmed.Substring(colon + 1).Trim();
                if (nodeName.Length == 0 || port.Length == 0)
                {
                    throw new NodeReferenceTextException("NODE_REF_MALFORMED", "引用缺少节点名或端口：" + rawValue);
                }

                ProjectNode target;
                if (!_legacyByName.TryGetValue(nodeName, out target))
                {
                    throw new NodeReferenceTextException("NODE_REF_UNRESOLVED", "无法解析引用（未找到节点 " + nodeName + "）：" + rawValue);
                }

                return NodeIds.FormatReference(_assignedIds[target], port);
            }

            public string TransformExpression(string rawExpression, string parameterPath)
            {
                return NodeReferenceSchema.TransformExpressionTokens(
                    rawExpression,
                    delegate (string identifier)
                    {
                        if (string.IsNullOrEmpty(identifier) || identifier[0] == '$')
                        {
                            return identifier;
                        }

                        if (identifier.IndexOf(':') >= 0 || identifier[0] == NodeIds.ReferencePrefix)
                        {
                            return TransformLink(identifier, parameterPath);
                        }

                        return identifier;
                    },
                    delegate (string inner)
                    {
                        if (string.IsNullOrEmpty(inner) || inner[0] == '$')
                        {
                            return inner;
                        }

                        if (inner.IndexOf(':') >= 0 || inner[0] == NodeIds.ReferencePrefix)
                        {
                            return TransformLink(inner, parameterPath);
                        }

                        return inner;
                    });
            }
        }
    }
}
