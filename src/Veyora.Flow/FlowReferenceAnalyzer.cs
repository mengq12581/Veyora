using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

using Newtonsoft.Json.Linq;

namespace Veyora.Flow
{
    /// <summary>参数绑定阶段：区分计算期输入与展示期叠加绑定。</summary>
    public enum BindingPhase
    {
        /// <summary>计算期输入：仅允许当前节点执行前可达的上游输出与流程变量；禁止自引用与下游引用。</summary>
        ComputeInput = 0,

        /// <summary>展示期叠加绑定（如圆查找文本位置绑定自身圆心）：在 ComputeInput 基础上额外允许引用当前节点自身输出。</summary>
        DisplayOverlay = 1
    }

    /// <summary>上游节点输出对目标节点的可达性级别。</summary>
    public enum ReferenceReachability
    {
        /// <summary>必然可达：位于同一控制流前缀路径上且节点启用。</summary>
        Guaranteed = 0,

        /// <summary>条件可达：位于前序 Condition.Then/Else 分支、Loop.Body（可能 0 次）、前序节点被禁用、或端口本身为 IsConditional。</summary>
        Conditional = 1,

        /// <summary>不可达：位于目标节点之后、位于互斥兄弟分支（Then vs Else）、或节点不存在。</summary>
        Unreachable = 2,

        /// <summary>自身输出：仅在 DisplayOverlay 阶段合法；在 ComputeInput 阶段视为不可达。</summary>
        SelfOutput = 3
    }

    /// <summary>从节点参数中按结构化白名单提取出的单条输入引用。</summary>
    public sealed class NodeInputReference
    {
        /// <summary>初始化单条输入引用诊断记录；空文本归一化为空串。</summary>
        public NodeInputReference(
            string sourceNodeId,
            string parameterPath,
            string rawText,
            bool isVariable,
            string targetNodeId,
            string targetPortName,
            ReferenceReachability reachability,
            string diagnosticMessage)
        {
            SourceNodeId = sourceNodeId ?? string.Empty;
            ParameterPath = parameterPath ?? string.Empty;
            RawText = rawText ?? string.Empty;
            IsVariable = isVariable;
            TargetNodeId = targetNodeId ?? string.Empty;
            TargetPortName = targetPortName ?? string.Empty;
            Reachability = reachability;
            DiagnosticMessage = diagnosticMessage ?? string.Empty;
        }

        /// <summary>包含该引用的消费节点运行时键（v3 为节点 ID，legacy 为节点显示名）。</summary>
        public string SourceNodeId { get; }

        /// <summary>参数结构化路径，如 <c>Parameters.mImages</c>。</summary>
        public string ParameterPath { get; }

        /// <summary>原始引用文本或表达式中的链接 token。</summary>
        public string RawText { get; }

        /// <summary>是否为流程变量引用（<c>$变量名</c>）。</summary>
        public bool IsVariable { get; }

        /// <summary>目标节点 ID（legacy 流程为节点显示名）；变量引用为空串。</summary>
        public string TargetNodeId { get; }

        /// <summary>目标端口名；变量引用为变量名（不含 <c>$</c> 前缀）。</summary>
        public string TargetPortName { get; }

        /// <summary>该引用相对消费节点在指定绑定阶段的可达性。</summary>
        public ReferenceReachability Reachability { get; }

        /// <summary>正常为空串；条件可达、悬空、不可达时给出中文原因。</summary>
        public string DiagnosticMessage { get; }
    }

    /// <summary>面向选源器的强类型候选项描述（纯 C#，零 WPF）。</summary>
    public sealed class LinkCandidateDescriptor
    {
        /// <summary>初始化选源候选项描述；空文本归一化为空串。</summary>
        public LinkCandidateDescriptor(
            bool isVariable,
            string sourceNodeId,
            string sourceNodeName,
            string portName,
            string portDisplayName,
            string groupName,
            ToolPortValueKind valueKind,
            string unit,
            bool isConditionalOutput,
            ReferenceReachability reachability,
            string expression,
            string reachabilityNote)
        {
            IsVariable = isVariable;
            SourceNodeId = sourceNodeId ?? string.Empty;
            SourceNodeName = sourceNodeName ?? string.Empty;
            PortName = portName ?? string.Empty;
            PortDisplayName = portDisplayName ?? string.Empty;
            GroupName = groupName ?? string.Empty;
            ValueKind = valueKind;
            Unit = unit ?? string.Empty;
            IsConditionalOutput = isConditionalOutput;
            Reachability = reachability;
            Expression = expression ?? string.Empty;
            ReachabilityNote = reachabilityNote ?? string.Empty;
        }

        /// <summary>是否为流程变量候选。</summary>
        public bool IsVariable { get; }

        /// <summary>来源节点 ID（v3 为节点 ID，legacy 为节点显示名）；变量候选固定为 <c>$Variables</c>。</summary>
        public string SourceNodeId { get; }

        /// <summary>来源节点友好显示名（变量候选为“流程变量”）。</summary>
        public string SourceNodeName { get; }

        /// <summary>来源端口名（变量候选为变量名）。</summary>
        public string PortName { get; }

        /// <summary>来源端口显示名（变量候选为变量名）。</summary>
        public string PortDisplayName { get; }

        /// <summary>端口分组名；无分组为空串。</summary>
        public string GroupName { get; }

        /// <summary>端口强类型值种类。</summary>
        public ToolPortValueKind ValueKind { get; }

        /// <summary>工程单位；无量纲为空串。</summary>
        public string Unit { get; }

        /// <summary>来源端口是否为条件输出。</summary>
        public bool IsConditionalOutput { get; }

        /// <summary>该候选相对目标节点在指定绑定阶段的可达性。</summary>
        public ReferenceReachability Reachability { get; }

        /// <summary>v3 为 <c>@nodeId:port</c> 或 <c>$var</c>；legacy 为 <c>nodeName:port</c> 或 <c>$var</c>。</summary>
        public string Expression { get; }

        /// <summary>条件可达、自身输出或不可达时的中文说明；必然可达为空串。</summary>
        public string ReachabilityNote { get; }
    }

    /// <summary>单个目标节点在指定绑定阶段的候选与既有引用诊断报告。</summary>
    public sealed class NodeReachabilityReport
    {
        /// <summary>初始化可达性分析报告；空集合归一化为空只读列表。</summary>
        public NodeReachabilityReport(
            string targetNodeId,
            BindingPhase phase,
            IEnumerable<LinkCandidateDescriptor> candidates,
            IEnumerable<NodeInputReference> existingReferences)
        {
            TargetNodeId = targetNodeId ?? string.Empty;
            Phase = phase;
            Candidates = CopyItems(candidates);
            ExistingReferences = CopyItems(existingReferences);
        }

        /// <summary>目标节点运行时键（v3 为节点 ID，legacy 为节点显示名）。</summary>
        public string TargetNodeId { get; }

        /// <summary>本次分析采用的绑定阶段。</summary>
        public BindingPhase Phase { get; }

        /// <summary>可选上游候选（默认不含不可达项）。</summary>
        public IReadOnlyList<LinkCandidateDescriptor> Candidates { get; }

        /// <summary>目标节点既有参数中提取出的结构化引用诊断。</summary>
        public IReadOnlyList<NodeInputReference> ExistingReferences { get; }

        private static IReadOnlyList<T> CopyItems<T>(IEnumerable<T> items)
        {
            var list = new List<T>();
            if (items != null)
            {
                foreach (T item in items)
                {
                    if (item != null)
                    {
                        list.Add(item);
                    }
                }
            }

            return new ReadOnlyCollection<T>(list);
        }
    }

    /// <summary>
    /// 纯静态只读 AST 数据依赖可达性分析器（线程安全、零副作用、零静态可变状态）。
    /// 复用 internal <see cref="NodeReferenceSchema"/> 提取内置 15 工具的结构化参数引用，不做全局文本替换。
    /// </summary>
    public static class FlowReferenceAnalyzer
    {
        private const string VariablesSourceId = "$Variables";
        private const string VariablesSourceName = "流程变量";
        private const string VariablesGroupName = "流程变量";

        private const int BranchRoot = 0;
        private const int BranchThen = 1;
        private const int BranchElse = 2;
        private const int BranchBody = 3;

        /// <summary>
        /// 分析给定流程中目标节点在指定绑定阶段的可选上游候选与既有入参引用诊断。
        /// </summary>
        public static NodeReachabilityReport AnalyzeNode<TStation>(
            ProjectFlow<TStation> flow,
            string targetNodeId,
            BindingPhase phase,
            IReadOnlyDictionary<string, VisionToolDescriptor> descriptors,
            bool includeUnreachableCandidates = false)
        {
            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            string requestedKey = string.IsNullOrWhiteSpace(targetNodeId) ? string.Empty : targetNodeId.Trim();
            NodeIdentitySnapshot snapshot = BuildSnapshot(flow);
            ProjectNode target = ResolveNode(snapshot, requestedKey);
            if (target == null)
            {
                return new NodeReachabilityReport(requestedKey, phase, null, null);
            }

            Dictionary<ProjectNode, NodePath> paths = BuildPathMap(flow.Nodes);
            string targetKey = GetRuntimeKey(target);
            var candidates = new List<LinkCandidateDescriptor>();

            foreach (ProjectNode producer in snapshot.Nodes)
            {
                if (producer == null)
                {
                    continue;
                }

                VisionToolDescriptor descriptor = LookupDescriptor(descriptors, producer.ToolTypeId);
                if (descriptor == null)
                {
                    continue;
                }

                NodePath producerPath;
                NodePath targetPath;
                bool hasProducerPath = paths.TryGetValue(producer, out producerPath);
                bool hasTargetPath = paths.TryGetValue(target, out targetPath);
                foreach (PortDescriptor port in descriptor.Outputs)
                {
                    if (port == null)
                    {
                        continue;
                    }

                    ReferenceReachability reachability;
                    string note;
                    if (!hasProducerPath || !hasTargetPath)
                    {
                        reachability = ReferenceReachability.Unreachable;
                        note = "无法在流程树中定位节点";
                    }
                    else
                    {
                        reachability = EvaluatePathPair(producerPath, targetPath, phase, out note);
                    }

                    if (reachability == ReferenceReachability.Guaranteed && port.IsConditional)
                    {
                        reachability = ReferenceReachability.Conditional;
                        note = "该输出端口为条件输出，仅在对应配置模式下才会产出";
                    }

                    if (reachability == ReferenceReachability.Unreachable && !includeUnreachableCandidates)
                    {
                        continue;
                    }

                    string expression;
                    if (string.IsNullOrEmpty(producer.Id))
                    {
                        expression = (producer.Name ?? string.Empty) + ":" + port.Name;
                    }
                    else
                    {
                        expression = NodeIds.FormatReference(producer.Id, port.Name);
                    }

                    candidates.Add(new LinkCandidateDescriptor(
                        false,
                        GetRuntimeKey(producer),
                        producer.Name ?? string.Empty,
                        port.Name,
                        port.DisplayName,
                        port.GroupName,
                        port.ValueKind,
                        port.Unit,
                        port.IsConditional,
                        reachability,
                        expression,
                        reachability == ReferenceReachability.Guaranteed ? string.Empty : note));
                }
            }

            AppendVariableCandidates(flow.Variables, candidates);
            IReadOnlyList<NodeInputReference> existing =
                ExtractReferencesWithSnapshot(snapshot, paths, target, target, phase, descriptors);
            return new NodeReachabilityReport(targetKey, phase, candidates, existing);
        }

        /// <summary>仅提取单个节点参数中的全部结构化引用（含草稿节点，不要求已挂入流程）。</summary>
        public static IReadOnlyList<NodeInputReference> ExtractNodeReferences<TStation>(
            ProjectFlow<TStation> flow,
            ProjectNode node,
            BindingPhase phase,
            IReadOnlyDictionary<string, VisionToolDescriptor> descriptors)
        {
            if (node == null)
            {
                return new ReadOnlyCollection<NodeInputReference>(new List<NodeInputReference>());
            }

            NodeIdentitySnapshot snapshot = flow == null
                ? NodeIdentitySnapshot.Build(new ReadOnlyCollection<ProjectNode>(new List<ProjectNode>()))
                : BuildSnapshot(flow);
            Dictionary<ProjectNode, NodePath> paths = BuildPathMap(flow == null ? null : flow.Nodes);
            ProjectNode consumerInFlow = ResolveNode(snapshot, GetRuntimeKey(node));
            return ExtractReferencesWithSnapshot(snapshot, paths, consumerInFlow, node, phase, descriptors);
        }

        /// <summary>判定单个生产者节点对目标节点在 AST 控制流上的可达性。</summary>
        public static ReferenceReachability EvaluateNodeReachability<TStation>(
            ProjectFlow<TStation> flow,
            string producerNodeId,
            string consumerNodeId,
            BindingPhase phase,
            out string reason)
        {
            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            if (string.IsNullOrWhiteSpace(producerNodeId))
            {
                reason = "上游节点标识为空";
                return ReferenceReachability.Unreachable;
            }

            if (string.IsNullOrWhiteSpace(consumerNodeId))
            {
                reason = "目标节点标识为空";
                return ReferenceReachability.Unreachable;
            }

            NodeIdentitySnapshot snapshot = BuildSnapshot(flow);
            ProjectNode producer = ResolveNode(snapshot, producerNodeId);
            if (producer == null)
            {
                reason = "引用的上游节点不存在：" + producerNodeId.Trim();
                return ReferenceReachability.Unreachable;
            }

            ProjectNode consumer = ResolveNode(snapshot, consumerNodeId);
            if (consumer == null)
            {
                reason = "目标节点不存在：" + consumerNodeId.Trim();
                return ReferenceReachability.Unreachable;
            }

            if (ReferenceEquals(producer, consumer))
            {
                return EvaluateSelf(phase, out reason);
            }

            Dictionary<ProjectNode, NodePath> paths = BuildPathMap(flow.Nodes);
            NodePath producerPath;
            NodePath consumerPath;
            if (!paths.TryGetValue(producer, out producerPath) || !paths.TryGetValue(consumer, out consumerPath))
            {
                reason = "无法在流程树中定位节点";
                return ReferenceReachability.Unreachable;
            }

            return EvaluatePathPair(producerPath, consumerPath, phase, out reason);
        }

        private static NodeIdentitySnapshot BuildSnapshot<TStation>(ProjectFlow<TStation> flow)
        {
            IEnumerable<ProjectNode> nodes = flow.Nodes ?? new List<ProjectNode>();
            return NodeIdentitySnapshot.Build(FlowNodeIdentity.WalkNodes(nodes));
        }

        private static ProjectNode ResolveNode(NodeIdentitySnapshot snapshot, string token)
        {
            if (snapshot == null || string.IsNullOrWhiteSpace(token))
            {
                return null;
            }

            string trimmed = token.Trim();
            ProjectNode node;
            if (snapshot.TryGetById(trimmed, out node))
            {
                return node;
            }

            return snapshot.TryGetByName(trimmed, out node) ? node : null;
        }

        private static string GetRuntimeKey(ProjectNode node)
        {
            if (node == null)
            {
                return string.Empty;
            }

            return !string.IsNullOrEmpty(node.Id) ? node.Id : (node.Name ?? string.Empty);
        }

        private static VisionToolDescriptor LookupDescriptor(
            IReadOnlyDictionary<string, VisionToolDescriptor> descriptors,
            string toolTypeId)
        {
            if (descriptors == null || string.IsNullOrEmpty(toolTypeId))
            {
                return null;
            }

            VisionToolDescriptor descriptor;
            return descriptors.TryGetValue(toolTypeId, out descriptor) ? descriptor : null;
        }

        private static ReferenceReachability EvaluateSelf(BindingPhase phase, out string reason)
        {
            if (phase == BindingPhase.DisplayOverlay)
            {
                reason = "自身输出（仅展示期叠加允许自绑定）";
                return ReferenceReachability.SelfOutput;
            }

            reason = "计算期输入禁止引用当前节点自身输出（仅展示期叠加允许自绑定）";
            return ReferenceReachability.Unreachable;
        }

        private static ReferenceReachability EvaluatePathPair(
            NodePath producerPath,
            NodePath consumerPath,
            BindingPhase phase,
            out string reason)
        {
            List<PathFrame> producerFrames = producerPath.Frames;
            List<PathFrame> consumerFrames = consumerPath.Frames;
            ProjectNode producerNode = producerFrames[producerFrames.Count - 1].Node;
            ProjectNode consumerNode = consumerFrames[consumerFrames.Count - 1].Node;
            if (ReferenceEquals(producerNode, consumerNode))
            {
                return EvaluateSelf(phase, out reason);
            }

            int common = 0;
            int limit = Math.Min(producerFrames.Count, consumerFrames.Count);
            while (common < limit && SameFrame(producerFrames[common], consumerFrames[common]))
            {
                common++;
            }

            if (common == producerFrames.Count)
            {
                // 生产者是消费者的容器祖先节点（如条件/循环块本身），先于容器内部子节点执行。
                return EvaluatePriorProducer(producerFrames, out reason);
            }

            if (common == consumerFrames.Count)
            {
                reason = "引用的节点位于当前节点之后（嵌套于当前节点内部），执行时尚无输出";
                return ReferenceReachability.Unreachable;
            }

            PathFrame producerFrame = producerFrames[common];
            PathFrame consumerFrame = consumerFrames[common];
            if (producerFrame.BranchKind != consumerFrame.BranchKind)
            {
                reason = "引用的节点位于互斥兄弟分支（条件 Then/Else 不会同时执行），运行时不可用";
                return ReferenceReachability.Unreachable;
            }

            if (producerFrame.Index > consumerFrame.Index)
            {
                reason = "引用的节点位于当前节点之后，执行时尚无输出";
                return ReferenceReachability.Unreachable;
            }

            return EvaluatePriorProducer(producerFrames, out reason);
        }

        private static ReferenceReachability EvaluatePriorProducer(List<PathFrame> producerFrames, out string reason)
        {
            ProjectNode producerNode = producerFrames[producerFrames.Count - 1].Node;
            if (!producerNode.IsEnabled)
            {
                reason = "引用的上游节点已禁用，运行时不会产出输出";
                return ReferenceReachability.Conditional;
            }

            int branchKind = BranchRoot;
            for (int i = 0; i < producerFrames.Count; i++)
            {
                if (producerFrames[i].BranchKind != BranchRoot)
                {
                    branchKind = producerFrames[i].BranchKind;
                }
            }

            if (branchKind == BranchThen || branchKind == BranchElse)
            {
                reason = "引用的节点位于条件分支内，仅在该分支执行时才有输出";
                return ReferenceReachability.Conditional;
            }

            if (branchKind == BranchBody)
            {
                reason = "引用的节点位于循环体内，循环可能执行零次或仅在迭代内产出";
                return ReferenceReachability.Conditional;
            }

            reason = string.Empty;
            return ReferenceReachability.Guaranteed;
        }

        private static bool SameFrame(PathFrame left, PathFrame right)
        {
            return ReferenceEquals(left.Node, right.Node)
                && ReferenceEquals(left.Container, right.Container)
                && left.BranchKind == right.BranchKind
                && left.Index == right.Index;
        }

        private static Dictionary<ProjectNode, NodePath> BuildPathMap(IEnumerable<ProjectNode> rootNodes)
        {
            var map = new Dictionary<ProjectNode, NodePath>();
            CollectPathFrames(rootNodes, null, BranchRoot, new List<PathFrame>(), map);
            return map;
        }

        private static void CollectPathFrames(
            IEnumerable<ProjectNode> nodes,
            ProjectNode container,
            int branchKind,
            List<PathFrame> parentFrames,
            Dictionary<ProjectNode, NodePath> map)
        {
            if (nodes == null)
            {
                return;
            }

            int index = 0;
            foreach (ProjectNode node in nodes)
            {
                int currentIndex = index;
                index++;
                if (node == null)
                {
                    continue;
                }

                var frames = new List<PathFrame>(parentFrames.Count + 1);
                frames.AddRange(parentFrames);
                frames.Add(new PathFrame(container, branchKind, currentIndex, node));
                map[node] = new NodePath(frames);

                ConditionBlockNode condition = node as ConditionBlockNode;
                if (condition != null)
                {
                    CollectPathFrames(condition.Then, node, BranchThen, frames, map);
                    CollectPathFrames(condition.Else, node, BranchElse, frames, map);
                    continue;
                }

                LoopBlockNode loop = node as LoopBlockNode;
                if (loop != null)
                {
                    CollectPathFrames(loop.Body, node, BranchBody, frames, map);
                }
            }
        }

        private static IReadOnlyList<NodeInputReference> ExtractReferencesWithSnapshot(
            NodeIdentitySnapshot snapshot,
            Dictionary<ProjectNode, NodePath> paths,
            ProjectNode consumerInFlow,
            ProjectNode ownerNode,
            BindingPhase phase,
            IReadOnlyDictionary<string, VisionToolDescriptor> descriptors)
        {
            var results = new List<NodeInputReference>();
            if (ownerNode == null)
            {
                return new ReadOnlyCollection<NodeInputReference>(results);
            }

            ToolReferenceSpec spec;
            if (!NodeReferenceSchema.TryGetSpec(ownerNode.ToolTypeId, out spec))
            {
                return new ReadOnlyCollection<NodeInputReference>(results);
            }

            string sourceKey = GetRuntimeKey(ownerNode);
            var context = new ExtractionContext
            {
                Snapshot = snapshot,
                Paths = paths,
                ConsumerInFlow = consumerInFlow,
                OwnerNode = ownerNode,
                SourceKey = sourceKey,
                Phase = phase,
                Descriptors = descriptors,
                Results = results
            };

            foreach (NodeReferenceFieldSpec field in spec.Fields)
            {
                foreach (string key in field.Keys)
                {
                    string raw = ReadStringParameter(ownerNode.Parameters, key);
                    if (raw == null)
                    {
                        continue;
                    }

                    string path = "Parameters." + key;
                    if (field.Kind == NodeReferenceFieldKind.Expression)
                    {
                        ExtractExpression(raw, path, context);
                    }
                    else
                    {
                        ExtractLink(raw, path, context);
                    }
                }
            }

            string[] leftKeys = { "Link1", "link1", "left" };
            string[] rightKeys = { "Link2", "link2", "right" };
            foreach (string operationsKey in spec.LegacyOperationKeys)
            {
                JArray array = ReadArrayParameter(ownerNode.Parameters, operationsKey);
                if (array == null)
                {
                    continue;
                }

                for (int i = 0; i < array.Count; i++)
                {
                    JObject entry = array[i] as JObject;
                    if (entry == null)
                    {
                        continue;
                    }

                    ExtractLegacyOperationField(entry, leftKeys,
                        "Parameters." + operationsKey + "[" + i + "].Link1", context);
                    ExtractLegacyOperationField(entry, rightKeys,
                        "Parameters." + operationsKey + "[" + i + "].Link2", context);
                }
            }

            return new ReadOnlyCollection<NodeInputReference>(results);
        }

        private static void ExtractLegacyOperationField(
            JObject entry,
            string[] keys,
            string path,
            ExtractionContext context)
        {
            foreach (string key in keys)
            {
                string raw = ReadStringToken(entry, key);
                if (raw != null)
                {
                    ExtractLink(raw, path, context);
                }
            }
        }

        private static void ExtractExpression(string raw, string path, ExtractionContext context)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return;
            }

            NodeReferenceSchema.TransformExpressionTokens(
                raw,
                delegate (string identifier)
                {
                    HandleExpressionIdentifier(identifier, false, path, context);
                    return identifier;
                },
                delegate (string inner)
                {
                    HandleExpressionIdentifier(inner, true, path, context);
                    return inner;
                });
        }

        private static void HandleExpressionIdentifier(
            string identifier,
            bool quotedInner,
            string path,
            ExtractionContext context)
        {
            if (string.IsNullOrEmpty(identifier))
            {
                return;
            }

            if (identifier[0] == '$')
            {
                if (!quotedInner)
                {
                    AddVariableReference(identifier, identifier, path, context);
                }

                return;
            }

            if (identifier.IndexOf(':') >= 0 || identifier[0] == NodeIds.ReferencePrefix)
            {
                ExtractLinkToken(identifier, path, context);
            }
        }

        private static void ExtractLink(string raw, string path, ExtractionContext context)
        {
            if (NodeReferenceSchema.IsUnconfiguredLink(raw))
            {
                return;
            }

            string trimmed = raw.Trim();
            if (trimmed.Length == 0)
            {
                return;
            }

            ExtractLinkToken(trimmed, path, context);
        }

        private static void ExtractLinkToken(string token, string path, ExtractionContext context)
        {
            if (string.IsNullOrEmpty(token))
            {
                return;
            }

            if (token[0] == '$')
            {
                AddVariableReference(token, token, path, context);
                return;
            }

            if (token[0] == NodeIds.ReferencePrefix)
            {
                string id;
                string port;
                if (!NodeIds.TryParseIdReference(token, out id, out port))
                {
                    context.Results.Add(new NodeInputReference(
                        context.SourceKey,
                        path,
                        token,
                        false,
                        string.Empty,
                        string.Empty,
                        ReferenceReachability.Unreachable,
                        "引用格式无效：" + token + "（应为 @节点ID:端口）"));
                    return;
                }

                AddNodeReference(id, port, token, false, path, context);
                return;
            }

            int colon = token.IndexOf(':');
            if (colon <= 0 || colon >= token.Length - 1)
            {
                if (colon >= 0)
                {
                    context.Results.Add(new NodeInputReference(
                        context.SourceKey,
                        path,
                        token,
                        false,
                        string.Empty,
                        string.Empty,
                        ReferenceReachability.Unreachable,
                        "引用格式无效：" + token + "（应为 节点名:端口）"));
                }

                return;
            }

            string nodeToken = token.Substring(0, colon).Trim();
            string legacyPort = token.Substring(colon + 1).Trim();
            if (nodeToken.Length == 0 || legacyPort.Length == 0)
            {
                context.Results.Add(new NodeInputReference(
                    context.SourceKey,
                    path,
                    token,
                    false,
                    string.Empty,
                    string.Empty,
                    ReferenceReachability.Unreachable,
                    "引用格式无效：" + token + "（应为 节点名:端口）"));
                return;
            }

            if (context.Snapshot.IsIdMode)
            {
                context.Results.Add(new NodeInputReference(
                    context.SourceKey,
                    path,
                    token,
                    false,
                    nodeToken,
                    legacyPort,
                    ReferenceReachability.Unreachable,
                    "schemaVersion 3 禁止旧名称引用：" + token + "（请升级为 @节点ID:端口）"));
                return;
            }

            AddNodeReference(nodeToken, legacyPort, token, true, path, context);
        }

        private static void AddVariableReference(string token, string rawText, string path, ExtractionContext context)
        {
            string variableName = token.Length > 0 ? token.Substring(1).Trim() : string.Empty;
            if (variableName.Length == 0)
            {
                context.Results.Add(new NodeInputReference(
                    context.SourceKey,
                    path,
                    rawText,
                    true,
                    string.Empty,
                    string.Empty,
                    ReferenceReachability.Unreachable,
                    "流程变量引用缺少变量名"));
                return;
            }

            context.Results.Add(new NodeInputReference(
                context.SourceKey,
                path,
                rawText,
                true,
                string.Empty,
                variableName,
                ReferenceReachability.Guaranteed,
                string.Empty));
        }

        private static void AddNodeReference(
            string targetToken,
            string portName,
            string rawText,
            bool legacySyntax,
            string path,
            ExtractionContext context)
        {
            ProjectNode target = null;
            if (legacySyntax)
            {
                context.Snapshot.TryGetByName(targetToken, out target);
            }
            else
            {
                context.Snapshot.TryGetById(targetToken, out target);
            }

            if (target == null)
            {
                context.Results.Add(new NodeInputReference(
                    context.SourceKey,
                    path,
                    rawText,
                    false,
                    targetToken,
                    portName,
                    ReferenceReachability.Unreachable,
                    "引用的节点不存在：" + targetToken));
                return;
            }

            string resolvedTargetKey = GetRuntimeKey(target);
            ReferenceReachability reachability;
            string reason;
            if (context.ConsumerInFlow != null && ReferenceEquals(target, context.ConsumerInFlow))
            {
                reachability = EvaluateSelf(context.Phase, out reason);
            }
            else if (context.ConsumerInFlow == null)
            {
                // 草稿节点尚未挂入流程：上游节点存在且流程可定位时无法判定顺序，按可用处理。
                reachability = ReferenceReachability.Guaranteed;
                reason = string.Empty;
            }
            else
            {
                NodePath producerPath;
                NodePath consumerPath;
                if (!context.Paths.TryGetValue(target, out producerPath)
                    || !context.Paths.TryGetValue(context.ConsumerInFlow, out consumerPath))
                {
                    reachability = ReferenceReachability.Unreachable;
                    reason = "无法在流程树中定位引用节点";
                }
                else
                {
                    reachability = EvaluatePathPair(producerPath, consumerPath, context.Phase, out reason);
                }
            }

            ApplyConditionalPort(context.Descriptors, target, portName, ref reachability, ref reason);
            string diagnostic = (reachability == ReferenceReachability.Guaranteed
                || reachability == ReferenceReachability.SelfOutput)
                ? string.Empty
                : reason;
            context.Results.Add(new NodeInputReference(
                context.SourceKey,
                path,
                rawText,
                false,
                resolvedTargetKey,
                portName,
                reachability,
                diagnostic));
        }

        private static void ApplyConditionalPort(
            IReadOnlyDictionary<string, VisionToolDescriptor> descriptors,
            ProjectNode target,
            string portName,
            ref ReferenceReachability reachability,
            ref string reason)
        {
            if (reachability != ReferenceReachability.Guaranteed || target == null || string.IsNullOrEmpty(portName))
            {
                return;
            }

            VisionToolDescriptor descriptor = LookupDescriptor(descriptors, target.ToolTypeId);
            if (descriptor == null)
            {
                return;
            }

            foreach (PortDescriptor port in descriptor.Outputs)
            {
                if (port != null
                    && port.IsConditional
                    && string.Equals(port.Name, portName, StringComparison.Ordinal))
                {
                    reachability = ReferenceReachability.Conditional;
                    reason = "引用的输出端口为条件输出，仅在对应配置模式下才会产出";
                    return;
                }
            }
        }

        private static void AppendVariableCandidates(VariableTable variables, List<LinkCandidateDescriptor> candidates)
        {
            if (variables == null)
            {
                return;
            }

            var entries = new List<VariableEntry>();
            if (variables.Numbers != null)
            {
                foreach (KeyValuePair<string, double> pair in variables.Numbers)
                {
                    entries.Add(new VariableEntry(pair.Key, ToolPortValueKind.Number));
                }
            }

            if (variables.Integers != null)
            {
                foreach (KeyValuePair<string, long> pair in variables.Integers)
                {
                    entries.Add(new VariableEntry(pair.Key, ToolPortValueKind.Integer));
                }
            }

            if (variables.Flags != null)
            {
                foreach (KeyValuePair<string, bool> pair in variables.Flags)
                {
                    entries.Add(new VariableEntry(pair.Key, ToolPortValueKind.Boolean));
                }
            }

            if (variables.Text != null)
            {
                foreach (KeyValuePair<string, string> pair in variables.Text)
                {
                    entries.Add(new VariableEntry(pair.Key, ToolPortValueKind.Text));
                }
            }

            entries.Sort(delegate (VariableEntry left, VariableEntry right)
            {
                return string.CompareOrdinal(left.Name, right.Name);
            });

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (VariableEntry entry in entries)
            {
                if (string.IsNullOrWhiteSpace(entry.Name) || !seen.Add(entry.Name))
                {
                    continue;
                }

                candidates.Add(new LinkCandidateDescriptor(
                    true,
                    VariablesSourceId,
                    VariablesSourceName,
                    entry.Name,
                    entry.Name,
                    VariablesGroupName,
                    entry.ValueKind,
                    string.Empty,
                    false,
                    ReferenceReachability.Guaranteed,
                    "$" + entry.Name,
                    string.Empty));
            }
        }

        private static string ReadStringParameter(JObject parameters, string key)
        {
            return ReadStringToken(parameters, key);
        }

        private static string ReadStringToken(JObject container, string key)
        {
            if (container == null || string.IsNullOrEmpty(key))
            {
                return null;
            }

            JToken token;
            if (!container.TryGetValue(key, out token))
            {
                return null;
            }

            JValue value = token as JValue;
            if (value == null || value.Type != JTokenType.String)
            {
                return null;
            }

            return (string)value.Value;
        }

        private static JArray ReadArrayParameter(JObject parameters, string key)
        {
            if (parameters == null || string.IsNullOrEmpty(key))
            {
                return null;
            }

            JToken token;
            if (!parameters.TryGetValue(key, out token))
            {
                return null;
            }

            return token as JArray;
        }

        private sealed class ExtractionContext
        {
            internal NodeIdentitySnapshot Snapshot { get; set; }

            internal Dictionary<ProjectNode, NodePath> Paths { get; set; }

            internal ProjectNode ConsumerInFlow { get; set; }

            internal ProjectNode OwnerNode { get; set; }

            internal string SourceKey { get; set; }

            internal BindingPhase Phase { get; set; }

            internal IReadOnlyDictionary<string, VisionToolDescriptor> Descriptors { get; set; }

            internal List<NodeInputReference> Results { get; set; }
        }

        private sealed class PathFrame
        {
            internal PathFrame(ProjectNode container, int branchKind, int index, ProjectNode node)
            {
                Container = container;
                BranchKind = branchKind;
                Index = index;
                Node = node;
            }

            internal ProjectNode Container { get; }

            internal int BranchKind { get; }

            internal int Index { get; }

            internal ProjectNode Node { get; }
        }

        private sealed class NodePath
        {
            internal NodePath(List<PathFrame> frames)
            {
                Frames = frames;
            }

            internal List<PathFrame> Frames { get; }
        }

        private sealed class VariableEntry
        {
            internal VariableEntry(string name, ToolPortValueKind valueKind)
            {
                Name = name ?? string.Empty;
                ValueKind = valueKind;
            }

            internal string Name { get; }

            internal ToolPortValueKind ValueKind { get; }
        }
    }
}
