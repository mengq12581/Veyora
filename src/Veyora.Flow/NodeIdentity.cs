using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;

namespace Veyora.Flow
{
    /// <summary>
    /// 永久节点标识规则与引用文本格式：ID 为纯 ASCII 标识符，引用形式为 <c>@&lt;id&gt;:&lt;port&gt;</c>。
    /// 该格式可安全用于 JSON 键、表达式标识符与结构迁移，避免与显示名称空间混淆。
    /// </summary>
    public static class NodeIds
    {
        /// <summary>ID 引用前缀。</summary>
        public const char ReferencePrefix = '@';

        private const int MaxLength = 64;

        /// <summary>
        /// 校验节点 ID：首字符为 ASCII 字母，其余仅允许字母、数字与下划线，长度 1..64。
        /// </summary>
        public static bool IsValid(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > MaxLength)
            {
                return false;
            }

            char first = id[0];
            if (!IsAsciiLetter(first))
            {
                return false;
            }

            for (int i = 1; i < id.Length; i++)
            {
                char ch = id[i];
                if (!IsAsciiLetter(ch) && !(ch >= '0' && ch <= '9') && ch != '_')
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// 为文档分配下一个确定性未占用节点 ID（<c>n_0001</c> 递增，扫描全工程跨流程现有 ID 与显示名，
        /// 避免生成与现有节点 ID 或显示名冲突的候选）。调用方负责把返回值写入节点 <c>Id</c> 后再分配下一个。
        /// </summary>
        public static string AllocateNextId<TStation>(ProjectDocument<TStation> document)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            var reserved = new HashSet<string>(StringComparer.Ordinal);
            if (document.Flows != null)
            {
                foreach (ProjectFlow<TStation> flow in document.Flows)
                {
                    CollectAllocationReservations(flow == null ? null : flow.Nodes, reserved);
                }
            }

            return new NodeIdAllocator(reserved).NextId();
        }

        /// <summary>为单个流程分配下一个确定性未占用节点 ID（扫描该流程现有 ID 与显示名）。</summary>
        public static string AllocateNextId<TStation>(ProjectFlow<TStation> flow)
        {
            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            var reserved = new HashSet<string>(StringComparer.Ordinal);
            CollectAllocationReservations(flow.Nodes, reserved);
            return new NodeIdAllocator(reserved).NextId();
        }

        internal static void CollectAllocationReservations(IEnumerable<ProjectNode> nodes, HashSet<string> reserved)
        {
            if (nodes == null || reserved == null)
            {
                return;
            }

            foreach (ProjectNode node in FlowNodeIdentity.WalkNodes(nodes))
            {
                if (node == null)
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(node.Id))
                {
                    reserved.Add(node.Id);
                }

                if (!string.IsNullOrEmpty(node.Name))
                {
                    reserved.Add(node.Name);
                }
            }
        }

        /// <summary>格式化 ID 端口引用为 <c>@id:port</c>。</summary>
        public static string FormatReference(string id, string port)
        {
            if (!IsValid(id))
            {
                throw new ArgumentException("节点 ID 无效：" + (id ?? "(空)"), nameof(id));
            }

            if (string.IsNullOrWhiteSpace(port) || port.IndexOf(':') >= 0)
            {
                throw new ArgumentException("端口名无效：" + (port ?? "(空)"), nameof(port));
            }

            return ReferencePrefix + id + ":" + port.Trim();
        }

        /// <summary>解析严格的 <c>@id:port</c> 引用文本；不满足 ID 规则或端口为空时返回 false。</summary>
        public static bool TryParseIdReference(string raw, out string id, out string port)
        {
            id = null;
            port = null;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            string trimmed = raw.Trim();
            if (trimmed.Length < 4 || trimmed[0] != ReferencePrefix)
            {
                return false;
            }

            int colon = trimmed.IndexOf(':');
            if (colon <= 1 || colon >= trimmed.Length - 1)
            {
                return false;
            }

            string candidateId = trimmed.Substring(1, colon - 1).Trim();
            string candidatePort = trimmed.Substring(colon + 1).Trim();
            if (!IsValid(candidateId) || candidatePort.Length == 0)
            {
                return false;
            }

            id = candidateId;
            port = candidatePort;
            return true;
        }

        private static bool IsAsciiLetter(char ch)
        {
            return (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z');
        }
    }

    /// <summary>
    /// 单次流程内节点身份快照：提供 ID/显示名索引、运行时键与别名冲突校验。
    /// 只读快照可安全绑定到节点或数据总线；节点改动后需重新 Attach 刷新。
    /// </summary>
    public sealed class NodeIdentitySnapshot
    {
        private readonly Dictionary<string, ProjectNode> _byId;
        private readonly Dictionary<string, ProjectNode> _byName;
        private readonly IReadOnlyList<ProjectNode> _nodes;

        private NodeIdentitySnapshot(
            bool isIdMode,
            IReadOnlyList<ProjectNode> nodes,
            Dictionary<string, ProjectNode> byId,
            Dictionary<string, ProjectNode> byName)
        {
            IsIdMode = isIdMode;
            _nodes = nodes;
            _byId = byId;
            _byName = byName;
        }

        /// <summary>流程是否处于节点 ID 模式（所有节点均带持久 ID）。</summary>
        public bool IsIdMode { get; }

        /// <summary>流程内全部节点（含嵌套条件/循环，先序）。</summary>
        public IReadOnlyList<ProjectNode> Nodes
        {
            get { return _nodes; }
        }

        /// <summary>按节点 ID 查找。</summary>
        public bool TryGetById(string id, out ProjectNode node)
        {
            node = null;
            return !string.IsNullOrEmpty(id) && _byId.TryGetValue(id, out node);
        }

        /// <summary>按流程内唯一显示名查找。</summary>
        public bool TryGetByName(string name, out ProjectNode node)
        {
            node = null;
            return !string.IsNullOrEmpty(name) && _byName.TryGetValue(name, out node);
        }

        /// <summary>取节点运行时键：有持久 ID 用 ID，否则回退显示名（legacy 兼容）。</summary>
        public string GetRuntimeKey(ProjectNode node)
        {
            if (node == null)
            {
                return string.Empty;
            }

            return !string.IsNullOrEmpty(node.Id) ? node.Id : (node.Name ?? string.Empty);
        }

        /// <summary>
        /// 构建流程身份快照并校验：同流程显示名唯一、ID 格式与唯一性、ID 与显示名别名空间不冲突。
        /// </summary>
        internal static NodeIdentitySnapshot Build(IReadOnlyList<ProjectNode> nodes)
        {
            if (nodes == null)
            {
                throw new ArgumentNullException(nameof(nodes));
            }

            bool anyId = false;
            bool allId = nodes.Count > 0;
            foreach (ProjectNode node in nodes)
            {
                if (!string.IsNullOrEmpty(node.Id))
                {
                    anyId = true;
                }
                else
                {
                    allId = false;
                }
            }

            if (anyId && !allId)
            {
                throw new InvalidDataException("NODE_ID_PARTIAL: 流程中仅部分节点带节点 ID，必须全部升级或全部保持旧模式。");
            }

            bool isIdMode = anyId && allId;
            var byId = new Dictionary<string, ProjectNode>(StringComparer.Ordinal);
            var byName = new Dictionary<string, ProjectNode>(StringComparer.Ordinal);
            foreach (ProjectNode node in nodes)
            {
                if (node == null)
                {
                    continue;
                }

                string name = node.Name ?? string.Empty;
                if (string.IsNullOrWhiteSpace(name))
                {
                    throw new InvalidDataException("NODE_NAME_EMPTY: 流程节点名称不能为空。");
                }

                if (byName.ContainsKey(name))
                {
                    if (isIdMode)
                    {
                        throw new InvalidDataException("NODE_NAME_DUPLICATE: 同一流程内节点重名（歧义）：" + name);
                    }

                    // legacy 无 ID 内存流程保留既有 ClearNode 行为（测试与旧调用方依赖同名清理语义），
                    // 持久化文件仍由 ProjectJson 校验拒绝同流程重名。
                }
                else
                {
                    byName[name] = node;
                }

                if (isIdMode)
                {
                    if (!NodeIds.IsValid(node.Id))
                    {
                        throw new InvalidDataException("NODE_ID_INVALID: 节点 " + name + " 的 ID 无效：" + (node.Id ?? "(空)"));
                    }

                    if (name[0] == NodeIds.ReferencePrefix)
                    {
                        throw new InvalidDataException("NODE_NAME_INVALID: 节点显示名不得以 '@' 开头：" + name);
                    }

                    if (byId.ContainsKey(node.Id))
                    {
                        throw new InvalidDataException("NODE_ID_DUPLICATE: 节点 ID 重复：" + node.Id);
                    }

                    byId[node.Id] = node;
                }
            }

            if (isIdMode)
            {
                foreach (ProjectNode node in nodes)
                {
                    if (node == null)
                    {
                        continue;
                    }

                    string name = node.Name;
                    if (byId.ContainsKey(name) || byId.ContainsKey(NodeIds.ReferencePrefix + name))
                    {
                        throw new InvalidDataException("NODE_NAME_ID_CONFLICT: 节点显示名与节点 ID 的引用命名空间冲突：" + name);
                    }
                }
            }

            return new NodeIdentitySnapshot(
                isIdMode,
                new ReadOnlyCollection<ProjectNode>(new List<ProjectNode>(nodes)),
                byId,
                byName);
        }
    }

    /// <summary>
    /// 节点身份辅助：统一遍历顺序、绑定/刷新节点快照，并提供显示名与运行时键分离的入口。
    /// </summary>
    public static class FlowNodeIdentity
    {
        /// <summary>按先序返回流程节点及嵌套条件/循环子节点（自身→Then→Else→Body）。</summary>
        public static IReadOnlyList<ProjectNode> WalkNodes(IEnumerable<ProjectNode> nodes)
        {
            var result = new List<ProjectNode>();
            Collect(nodes, result);
            return new ReadOnlyCollection<ProjectNode>(result);
        }

        /// <summary>
        /// 构建流程身份快照并绑定到流程内全部节点；重复显示名、重复 ID、部分 ID 或别名冲突显式抛出。
        /// </summary>
        public static NodeIdentitySnapshot Attach<TStation>(ProjectFlow<TStation> flow)
        {
            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            IReadOnlyList<ProjectNode> nodes = WalkNodes(flow.Nodes);
            NodeIdentitySnapshot snapshot = NodeIdentitySnapshot.Build(nodes);
            foreach (ProjectNode node in nodes)
            {
                if (node != null)
                {
                    node.IdentitySnapshot = snapshot;
                }
            }

            return snapshot;
        }

        /// <summary>取节点运行时键（ID 优先，无 ID 的 legacy 节点回退显示名）。</summary>
        public static string GetRuntimeKey(ProjectNode node)
        {
            if (node == null)
            {
                return string.Empty;
            }

            return !string.IsNullOrEmpty(node.Id) ? node.Id : (node.Name ?? string.Empty);
        }

        /// <summary>
        /// 解析节点引用令牌：<c>@id</c> 按 ID；否则先按 ID 再按唯一显示名。用于扩展层兼容解析。
        /// </summary>
        public static bool TryResolveNode<TStation>(ProjectFlow<TStation> flow, string nodeToken, out ProjectNode node)
        {
            node = null;
            if (flow == null || string.IsNullOrWhiteSpace(nodeToken))
            {
                return false;
            }

            string token = nodeToken.Trim();
            NodeIdentitySnapshot snapshot = NodeIdentitySnapshot.Build(WalkNodes(flow.Nodes));
            if (token[0] == NodeIds.ReferencePrefix)
            {
                string id = token.Substring(1);
                return snapshot.TryGetById(id, out node);
            }

            return snapshot.TryGetById(token, out node) || snapshot.TryGetByName(token, out node);
        }

        internal static void BindNodeSnapshots<TStation>(ProjectFlow<TStation> flow, NodeIdentitySnapshot snapshot)
        {
            if (flow == null || snapshot == null)
            {
                return;
            }

            foreach (ProjectNode node in snapshot.Nodes)
            {
                if (node != null)
                {
                    node.IdentitySnapshot = snapshot;
                }
            }
        }

        private static void Collect(IEnumerable<ProjectNode> nodes, List<ProjectNode> result)
        {
            if (nodes == null)
            {
                return;
            }

            foreach (ProjectNode node in nodes)
            {
                if (node == null)
                {
                    continue;
                }

                result.Add(node);
                ConditionBlockNode condition = node as ConditionBlockNode;
                if (condition != null)
                {
                    Collect(condition.Then, result);
                    Collect(condition.Else, result);
                    continue;
                }

                LoopBlockNode loop = node as LoopBlockNode;
                if (loop != null)
                {
                    Collect(loop.Body, result);
                }
            }
        }
    }
}
