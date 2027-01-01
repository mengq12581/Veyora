using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;
using Veyora.Core.Contracts;

namespace Veyora.Flow
{
    /// <summary>
    /// 节点失败处理策略。
    /// </summary>
    public enum NodeFailurePolicy
    {
        /// <summary>通用流程默认：任意节点非成功即终止后续执行并显式传播失败。</summary>
        StopOnFailure = 0,

        /// <summary>
        /// 统一裁决模式：上游算子 AlgorithmFailed 时清空其端口并记录失败报告，继续运行至末尾由调用方统一裁决；
        /// DeviceFault / UserCanceled 等其他失败仍立即终止。6418 与通用编排均可按需选用。
        /// </summary>
        ContinueAlgorithmFailureForJudge = 1
    }

    /// <summary>
    /// 单次流程执行的不可变选项。
    /// </summary>
    public sealed class FlowExecutionOptions
    {
        /// <summary>默认选项：StopOnFailure 且无运行期覆盖。</summary>
        public static FlowExecutionOptions Default { get; } = new FlowExecutionOptions();

        private readonly FlowRunOverrides _overrides;

        /// <summary>
        /// 创建执行选项。
        /// </summary>
        /// <param name="failurePolicy">节点失败处理策略。</param>
        /// <param name="overrides">只读运行期覆盖表；为 null 时使用空表。</param>
        /// <param name="sessionId">会话标识；为空时由执行器生成。</param>
        public FlowExecutionOptions(
            NodeFailurePolicy failurePolicy = NodeFailurePolicy.StopOnFailure,
            FlowRunOverrides overrides = null,
            string sessionId = null)
        {
            if (!Enum.IsDefined(typeof(NodeFailurePolicy), failurePolicy))
            {
                throw new ArgumentOutOfRangeException(nameof(failurePolicy), "未知的节点失败处理策略。");
            }

            FailurePolicy = failurePolicy;
            _overrides = overrides ?? FlowRunOverrides.Empty;
            SessionId = sessionId;
        }

        /// <summary>节点失败处理策略。</summary>
        public NodeFailurePolicy FailurePolicy { get; }

        /// <summary>只读运行期覆盖表。</summary>
        public FlowRunOverrides Overrides
        {
            get { return _overrides; }
        }

        /// <summary>调用方指定的会话标识；为空时由执行器生成。</summary>
        public string SessionId { get; }
    }

    /// <summary>
    /// 单个节点的执行报告。
    /// </summary>
    public sealed class NodeExecutionReport
    {
        internal NodeExecutionReport(
            string nodeName,
            string toolTypeId,
            bool wasExecuted,
            bool isEnabled,
            OperationResult result,
            double elapsedMs,
            bool? conditionOutcome,
            string nodeId = null)
        {
            NodeName = nodeName ?? string.Empty;
            NodeId = nodeId ?? string.Empty;
            ToolTypeId = toolTypeId ?? string.Empty;
            WasExecuted = wasExecuted;
            IsEnabled = isEnabled;
            Result = result ?? OperationResult.Ok();
            ElapsedMs = elapsedMs;
            ConditionOutcome = conditionOutcome;
        }

        /// <summary>节点显示名（log/界面展示；不保证作为身份键）。</summary>
        public string NodeName { get; }

        /// <summary>节点持久 ID（schemaVersion 3）；legacy 流程为空字符串。</summary>
        public string NodeId { get; }

        /// <summary>稳定工具类型标识。</summary>
        public string ToolTypeId { get; }

        /// <summary>指示该节点本次是否实际执行（禁用、未选分支或被前序失败跳过时为 false）。</summary>
        public bool WasExecuted { get; }

        /// <summary>节点在工程配置中的启用状态。</summary>
        public bool IsEnabled { get; }

        /// <summary>节点执行结果；跳过节点为成功但 WasExecuted=false。</summary>
        public OperationResult Result { get; }

        /// <summary>节点执行耗时（单位：ms）。</summary>
        public double ElapsedMs { get; }

        /// <summary>仅条件块填充：条件求值布尔结果；未执行或未求值时为 null。</summary>
        public bool? ConditionOutcome { get; }
    }

    /// <summary>
    /// 单次流程运行报告。
    /// </summary>
    public sealed class FlowRunReport
    {
        private readonly NodeExecutionReport[] _nodeReports;

        internal FlowRunReport(
            string flowName,
            string sessionId,
            OperationResult overallResult,
            double totalElapsedMs,
            List<NodeExecutionReport> nodeReports)
        {
            FlowName = flowName ?? string.Empty;
            SessionId = sessionId ?? string.Empty;
            OverallResult = overallResult ?? OperationResult.Ok();
            TotalElapsedMs = totalElapsedMs;
            _nodeReports = nodeReports == null ? new NodeExecutionReport[0] : nodeReports.ToArray();
        }

        /// <summary>流程名。</summary>
        public string FlowName { get; }

        /// <summary>本次运行会话标识。</summary>
        public string SessionId { get; }

        /// <summary>流程整体结果。</summary>
        public OperationResult OverallResult { get; }

        /// <summary>流程总耗时（单位：ms）。</summary>
        public double TotalElapsedMs { get; }

        /// <summary>节点执行报告列表，按执行顺序排列（循环体每轮各自产生报告）。</summary>
        public IReadOnlyList<NodeExecutionReport> NodeReports
        {
            get { return _nodeReports; }
        }

        /// <summary>
        /// 按节点显示名查找最近一次报告；未命中时兼容节点 ID、<c>@ID</c> 引用形式与 <c>@ID:端口</c> 形式。
        /// 同名节点多次执行时返回最后一条。
        /// </summary>
        public bool TryGetNodeReport(string nodeName, out NodeExecutionReport report)
        {
            report = null;
            if (string.IsNullOrEmpty(nodeName))
            {
                return false;
            }

            for (int i = _nodeReports.Length - 1; i >= 0; i--)
            {
                if (string.Equals(_nodeReports[i].NodeName, nodeName, StringComparison.Ordinal))
                {
                    report = _nodeReports[i];
                    return true;
                }
            }

            string candidateId = nodeName;
            if (candidateId.Length > 0 && candidateId[0] == NodeIds.ReferencePrefix)
            {
                candidateId = candidateId.Substring(1);
            }

            int colon = candidateId.IndexOf(':');
            if (colon > 0)
            {
                candidateId = candidateId.Substring(0, colon);
            }

            return TryGetNodeReportById(candidateId, out report);
        }

        /// <summary>按节点持久 ID（兼容 <c>@ID</c> 前缀形式）查找最近一次报告。</summary>
        public bool TryGetNodeReportById(string nodeId, out NodeExecutionReport report)
        {
            report = null;
            if (string.IsNullOrWhiteSpace(nodeId))
            {
                return false;
            }

            string candidate = nodeId.Trim();
            if (candidate.Length > 1 && candidate[0] == NodeIds.ReferencePrefix)
            {
                candidate = candidate.Substring(1);
            }

            for (int i = _nodeReports.Length - 1; i >= 0; i--)
            {
                if (!string.IsNullOrEmpty(_nodeReports[i].NodeId)
                    && string.Equals(_nodeReports[i].NodeId, candidate, StringComparison.Ordinal))
                {
                    report = _nodeReports[i];
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// 子序列执行器：供内置条件块/循环块处理器驱动分支与循环体，
    /// 由 <see cref="FlowExecutor"/> 在单次运行内提供，保证报告收集与失败策略一致。
    /// </summary>
    public interface IFlowSequenceRunner
    {
        /// <summary>顺序执行一组节点并返回结果。</summary>
        Task<OperationResult> ExecuteSequenceAsync(IReadOnlyList<ProjectNode> nodes, CancellationToken ct);

        /// <summary>记录未执行分支的节点报告（WasExecuted=false，含递归子节点）。</summary>
        void RecordSkipped(IReadOnlyList<ProjectNode> nodes);
    }

    /// <summary>
    /// 节点处理器执行请求：只读暴露节点、总线、变量表、覆盖表与上下文作用域日志器。
    /// </summary>
    public sealed class FlowNodeExecutionRequest
    {
        internal FlowNodeExecutionRequest(
            ProjectNode node,
            TypedDataBus dataBus,
            RuntimeVariableTable variables,
            FlowRunOverrides overrides,
            string sessionId,
            object station,
            IFlowSequenceRunner sequenceRunner,
            IVeyoraLogger logger,
            IClock clock)
        {
            Node = node;
            DataBus = dataBus;
            Variables = variables;
            Overrides = overrides;
            SessionId = sessionId;
            Station = station;
            SequenceRunner = sequenceRunner;
            Logger = logger;
            Clock = clock;
        }

        /// <summary>当前待执行节点。</summary>
        public ProjectNode Node { get; }

        /// <summary>当前运行会话的强类型数据总线。</summary>
        public TypedDataBus DataBus { get; }

        /// <summary>当前运行会话的变量表。</summary>
        public RuntimeVariableTable Variables { get; }

        /// <summary>本次运行的只读覆盖表。</summary>
        public FlowRunOverrides Overrides { get; }

        /// <summary>本次运行会话标识。</summary>
        public string SessionId { get; }

        /// <summary>流程绑定的工站配置对象（无工站配置时为 null）。</summary>
        public object Station { get; }

        /// <summary>子序列执行器（条件块/循环块使用；普通处理器可为 null）。</summary>
        public IFlowSequenceRunner SequenceRunner { get; }

        /// <summary>已绑定会话与节点上下文作用域的日志器。</summary>
        public IVeyoraLogger Logger { get; }

        /// <summary>注入时钟。</summary>
        public IClock Clock { get; }

        /// <summary>当前节点显示名快捷属性（用于错误消息/日志与覆盖表键）。</summary>
        public string NodeName
        {
            get { return Node == null ? string.Empty : Node.Name; }
        }

        /// <summary>当前节点持久 ID（legacy 流程为空字符串）。</summary>
        public string NodeId
        {
            get { return Node == null ? string.Empty : (Node.Id ?? string.Empty); }
        }

        /// <summary>当前节点运行时键：ID 模式为节点 ID，legacy 流程回退显示名；处理器发布数据总线必须使用该键。</summary>
        public string RuntimeNodeKey
        {
            get { return FlowNodeIdentity.GetRuntimeKey(Node); }
        }
    }

    /// <summary>
    /// 节点处理器契约：按稳定字符串工具类型标识索引，由 <see cref="Veyora.Flow"/> 内置
    /// （Condition/Loop/Assign/DataCompute/Delay/BuildPp）、平台装配（Camera/Matching/...）或外部扩展模块注册。
    /// </summary>
    public interface IFlowNodeHandler
    {
        /// <summary>该处理器支持的稳定工具类型标识。</summary>
        string ToolTypeId { get; }

        /// <summary>执行节点逻辑。</summary>
        Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct);
    }

    /// <summary>
    /// 节点处理器注册表契约。
    /// </summary>
    public interface IFlowNodeHandlerRegistry
    {
        /// <summary>注册处理器；同一工具类型重复注册将抛出异常。</summary>
        void Register(IFlowNodeHandler handler);

        /// <summary>按稳定工具类型标识查找处理器。</summary>
        bool TryGetHandler(string toolTypeId, out IFlowNodeHandler handler);
    }
}
