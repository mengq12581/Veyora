using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

using Veyora.Core;
using Veyora.Flow;

namespace Veyora.Studio.Wpf.Debugging
{
    /// <summary>整轮流程的 7 态映射结果（不可变快照）。</summary>
    public sealed class StudioFlowRunMapping
    {
        internal StudioFlowRunMapping(
            IReadOnlyDictionary<string, StudioNodeRunSnapshot> nodeSnapshots,
            StudioFirstIssueInfo firstIssue,
            string firstIssueSummary,
            StudioNodeRunState overallState,
            int executedNodeCount,
            int totalNodeCount)
        {
            NodeSnapshots = nodeSnapshots;
            FirstIssue = firstIssue;
            FirstIssueSummary = firstIssueSummary ?? string.Empty;
            OverallState = overallState;
            ExecutedNodeCount = executedNodeCount;
            TotalNodeCount = totalNodeCount;
        }

        /// <summary>按节点运行时键（v3 为 NodeId，legacy 为 NodeName）索引的全部节点快照（含嵌套子节点）。</summary>
        public IReadOnlyDictionary<string, StudioNodeRunSnapshot> NodeSnapshots { get; }

        /// <summary>按流程执行顺序定位到的首个 Canceled / AlgorithmFailed / BusinessNg 节点；无错为 null。</summary>
        public StudioFirstIssueInfo FirstIssue { get; }

        /// <summary>首错摘要：无错为“全部通过”，有错为“节点路径 [错误码] 简述”。</summary>
        public string FirstIssueSummary { get; }

        /// <summary>整轮流程汇总运行语义。</summary>
        public StudioNodeRunState OverallState { get; }

        /// <summary>实际执行过的节点数（按节点去重）。</summary>
        public int ExecutedNodeCount { get; }

        /// <summary>流程节点总数（含嵌套条件/循环子节点）。</summary>
        public int TotalNodeCount { get; }
    }

    /// <summary>
    /// Studio 节点 7 态运行语义纯映射器：无状态、无副作用、零静态可变状态。
    /// 单节点判定优先级严格为 <c>Disabled &gt; NotRun &gt; Skipped &gt; Canceled &gt; BusinessNg &gt; AlgorithmFailed &gt; Ok</c>；
    /// 嵌套条件/循环容器按 <c>Canceled &gt; AlgorithmFailed &gt; BusinessNg &gt; Ok &gt; Skipped &gt; Disabled &gt; NotRun</c>
    /// 汇总最严重状态，并按执行顺序定位首个出错节点（含嵌套路径）。
    /// </summary>
    public static class StudioNodeStateMapper
    {
        /// <summary>条件不满足映射为业务 NG 时使用的稳定错误码。</summary>
        public const string ConditionNotMetErrorCode = "CONDITION_NOT_MATCHED";

        /// <summary>条件不满足映射为业务 NG 时的状态说明文本。</summary>
        public const string ConditionNotMetMessage = "条件不满足";

        /// <summary>嵌套节点路径分隔符（“ › ”）。</summary>
        public const string NodePathSeparator = " › ";

        /// <summary>尚未运行时的首错摘要文本。</summary>
        public const string NotRunSummary = "尚未运行";

        /// <summary>无错误时的首错摘要文本。</summary>
        public const string AllPassedSummary = "全部通过";

        /// <summary>
        /// 按 7 态判定优先级把单个节点报告映射为统一运行语义。
        /// </summary>
        /// <param name="isEnabled">节点配置是否启用。</param>
        /// <param name="report">本轮节点执行报告；null 表示未运行。</param>
        public static StudioNodeRunState MapNodeState(bool isEnabled, NodeExecutionReport report)
        {
            if (report == null)
            {
                return isEnabled ? StudioNodeRunState.NotRun : StudioNodeRunState.Disabled;
            }

            StudioNodeRunState state;
            OperationFailureKind failureKind;
            string errorCode;
            string message;
            MapReport(isEnabled, report, out state, out failureKind, out errorCode, out message);
            return state;
        }

        /// <summary>
        /// 按节点配置与执行报告映射统一运行语义。
        /// </summary>
        /// <param name="node">流程节点（为 null 视为启用）。</param>
        /// <param name="report">本轮节点执行报告；null 表示未运行。</param>
        public static StudioNodeRunState MapNodeState(ProjectNode node, NodeExecutionReport report)
        {
            return MapNodeState(node == null || node.IsEnabled, report);
        }

        /// <summary>
        /// 纯函数形态的 7 态判定（无外部依赖，直接供单测与映射内部共用）。
        /// 判定顺序：禁用 → 未运行 → 跳过 → 未成功（取消/业务 NG/算法失败）→ 条件不满足（业务 NG）→ OK。
        /// </summary>
        /// <param name="isEnabled">节点配置是否启用。</param>
        /// <param name="hasReport">是否存在本轮执行报告。</param>
        /// <param name="reportIsEnabled">报告中记录的启用状态。</param>
        /// <param name="wasExecuted">报告是否标记为实际执行。</param>
        /// <param name="isSuccess">节点执行结果是否成功。</param>
        /// <param name="failureKind">节点执行结果失败分类（成功时为 None）。</param>
        /// <param name="conditionOutcome">条件块求值结果；非条件节点为 null。</param>
        public static StudioNodeRunState MapRunState(
            bool isEnabled,
            bool hasReport,
            bool reportIsEnabled,
            bool wasExecuted,
            bool isSuccess,
            OperationFailureKind failureKind,
            bool? conditionOutcome)
        {
            if (!isEnabled)
            {
                return StudioNodeRunState.Disabled;
            }

            if (!hasReport)
            {
                return StudioNodeRunState.NotRun;
            }

            if (!reportIsEnabled)
            {
                return StudioNodeRunState.Disabled;
            }

            if (!wasExecuted)
            {
                return StudioNodeRunState.Skipped;
            }

            if (!isSuccess)
            {
                switch (failureKind)
                {
                    case OperationFailureKind.UserCanceled:
                        return StudioNodeRunState.Canceled;
                    case OperationFailureKind.BusinessNg:
                        return StudioNodeRunState.BusinessNg;
                    default:
                        return StudioNodeRunState.AlgorithmFailed;
                }
            }

            if (conditionOutcome == false)
            {
                return StudioNodeRunState.BusinessNg;
            }

            return StudioNodeRunState.Ok;
        }

        /// <summary>
        /// 按汇总严重度顺序 <c>Canceled &gt; AlgorithmFailed &gt; BusinessNg &gt; Ok &gt; Skipped &gt; Disabled &gt; NotRun</c>
        /// 返回更严重的一方（相等时返回 left）。
        /// </summary>
        public static StudioNodeRunState GetMoreSevere(StudioNodeRunState left, StudioNodeRunState right)
        {
            return Severity(left) >= Severity(right) ? left : right;
        }

        /// <summary>
        /// 把整轮流程报告映射为节点快照字典、首错定位与整体状态。
        /// </summary>
        /// <param name="flow">流程定义（含嵌套条件/循环子树）。</param>
        /// <param name="report">流程执行报告；为 null 表示未运行或流程在建立报告前即失败。</param>
        /// <param name="overallResult">流程整体结果；为 null 时回退 <see cref="FlowRunReport.OverallResult"/>。</param>
        public static StudioFlowRunMapping MapFlow<TStation>(
            ProjectFlow<TStation> flow,
            FlowRunReport report,
            OperationResult overallResult = null)
        {
            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            OperationResult overall = overallResult ?? (report == null ? null : report.OverallResult);
            Dictionary<string, List<NodeExecutionReport>> reportsByKey = GroupReportsByKey(report);

            var snapshots = new Dictionary<string, StudioNodeRunSnapshot>(StringComparer.Ordinal);
            var locations = new Dictionary<string, NodeLocation>(StringComparer.Ordinal);
            var topLevelKeys = new List<string>();

            if (flow.Nodes != null)
            {
                for (int i = 0; i < flow.Nodes.Count; i++)
                {
                    ProjectNode topLevel = flow.Nodes[i];
                    if (topLevel == null)
                    {
                        continue;
                    }

                    string pathText = topLevel.Name ?? string.Empty;
                    NodeEvaluation evaluation = EvaluateNode(topLevel, topLevel, pathText, reportsByKey, snapshots, locations);
                    if (!string.IsNullOrEmpty(evaluation.Key))
                    {
                        topLevelKeys.Add(evaluation.Key);
                    }
                }
            }

            int executedCount = 0;
            foreach (StudioNodeRunSnapshot snapshot in snapshots.Values)
            {
                if (snapshot.WasExecuted)
                {
                    executedCount++;
                }
            }

            StudioNodeRunState overallState;
            if (overall == null)
            {
                overallState = StudioNodeRunState.NotRun;
            }
            else
            {
                overallState = overall.IsSuccess ? StudioNodeRunState.Ok : MapFailureKind(overall.FailureKind);
                for (int i = 0; i < topLevelKeys.Count; i++)
                {
                    StudioNodeRunSnapshot topLevelSnapshot;
                    if (snapshots.TryGetValue(topLevelKeys[i], out topLevelSnapshot))
                    {
                        overallState = GetMoreSevere(overallState, topLevelSnapshot.State);
                    }
                }
            }

            StudioFirstIssueInfo firstIssue = FindFirstIssue(report, locations);
            string summary = FormatIssueSummary(firstIssue, overall);
            var readOnlySnapshots = new ReadOnlyDictionary<string, StudioNodeRunSnapshot>(snapshots);
            return new StudioFlowRunMapping(readOnlySnapshots, firstIssue, summary, overallState, executedCount, snapshots.Count);
        }

        private static int Severity(StudioNodeRunState state)
        {
            switch (state)
            {
                case StudioNodeRunState.Canceled:
                    return 6;
                case StudioNodeRunState.AlgorithmFailed:
                    return 5;
                case StudioNodeRunState.BusinessNg:
                    return 4;
                case StudioNodeRunState.Ok:
                    return 3;
                case StudioNodeRunState.Skipped:
                    return 2;
                case StudioNodeRunState.Disabled:
                    return 1;
                default:
                    return 0;
            }
        }

        private static StudioNodeRunState MapFailureKind(OperationFailureKind failureKind)
        {
            switch (failureKind)
            {
                case OperationFailureKind.UserCanceled:
                    return StudioNodeRunState.Canceled;
                case OperationFailureKind.BusinessNg:
                    return StudioNodeRunState.BusinessNg;
                default:
                    return StudioNodeRunState.AlgorithmFailed;
            }
        }

        private static Dictionary<string, List<NodeExecutionReport>> GroupReportsByKey(FlowRunReport report)
        {
            var grouped = new Dictionary<string, List<NodeExecutionReport>>(StringComparer.Ordinal);
            if (report == null || report.NodeReports == null)
            {
                return grouped;
            }

            for (int i = 0; i < report.NodeReports.Count; i++)
            {
                NodeExecutionReport nodeReport = report.NodeReports[i];
                if (nodeReport == null)
                {
                    continue;
                }

                string key = ReportKey(nodeReport);
                if (string.IsNullOrEmpty(key))
                {
                    continue;
                }

                List<NodeExecutionReport> list;
                if (!grouped.TryGetValue(key, out list))
                {
                    list = new List<NodeExecutionReport>();
                    grouped.Add(key, list);
                }

                list.Add(nodeReport);
            }

            return grouped;
        }

        private static string ReportKey(NodeExecutionReport report)
        {
            return !string.IsNullOrEmpty(report.NodeId) ? report.NodeId : (report.NodeName ?? string.Empty);
        }

        private static NodeEvaluation EvaluateNode(
            ProjectNode node,
            ProjectNode topLevelNode,
            string pathText,
            Dictionary<string, List<NodeExecutionReport>> reportsByKey,
            Dictionary<string, StudioNodeRunSnapshot> snapshots,
            Dictionary<string, NodeLocation> locations)
        {
            string key = FlowNodeIdentity.GetRuntimeKey(node);
            List<NodeExecutionReport> nodeReports = null;
            if (!string.IsNullOrEmpty(key))
            {
                reportsByKey.TryGetValue(key, out nodeReports);
            }

            NodeEvaluation evaluation = EvaluateOwn(node, nodeReports);
            evaluation.Key = key;

            List<ProjectNode> children = GetChildNodes(node);
            for (int i = 0; i < children.Count; i++)
            {
                ProjectNode child = children[i];
                if (child == null)
                {
                    continue;
                }

                string childPath = (pathText ?? string.Empty) + NodePathSeparator + (child.Name ?? string.Empty);
                NodeEvaluation childEvaluation = EvaluateNode(child, topLevelNode, childPath, reportsByKey, snapshots, locations);
                if (Severity(childEvaluation.AggregateState) > Severity(evaluation.AggregateState))
                {
                    evaluation.AggregateState = childEvaluation.AggregateState;
                    evaluation.FailureKind = childEvaluation.FailureKind;
                    evaluation.ErrorCode = childEvaluation.ErrorCode;
                    evaluation.Message = childEvaluation.Message;
                }
            }

            if (!string.IsNullOrEmpty(key))
            {
                snapshots[key] = new StudioNodeRunSnapshot(
                    key,
                    node.Id ?? string.Empty,
                    node.Name ?? string.Empty,
                    node.ToolTypeId ?? string.Empty,
                    evaluation.AggregateState,
                    evaluation.WasExecuted,
                    evaluation.ElapsedMs,
                    evaluation.FailureKind,
                    evaluation.ErrorCode,
                    evaluation.Message,
                    evaluation.ConditionOutcome);
                locations[key] = new NodeLocation(node, topLevelNode, pathText ?? string.Empty);
            }

            return evaluation;
        }

        private static NodeEvaluation EvaluateOwn(ProjectNode node, List<NodeExecutionReport> reports)
        {
            var evaluation = new NodeEvaluation
            {
                AggregateState = StudioNodeRunState.NotRun,
                WasExecuted = false,
                ElapsedMs = 0.0,
                FailureKind = OperationFailureKind.None,
                ErrorCode = string.Empty,
                Message = string.Empty,
                ConditionOutcome = null
            };

            if (!node.IsEnabled)
            {
                evaluation.AggregateState = StudioNodeRunState.Disabled;
                evaluation.Message = "节点已禁用。";
                return evaluation;
            }

            if (reports == null || reports.Count == 0)
            {
                evaluation.AggregateState = StudioNodeRunState.NotRun;
                return evaluation;
            }

            bool hasWorst = false;
            double elapsedMs = 0.0;
            bool? conditionOutcome = null;
            for (int i = 0; i < reports.Count; i++)
            {
                NodeExecutionReport report = reports[i];
                if (report == null)
                {
                    continue;
                }

                StudioNodeRunState state;
                OperationFailureKind failureKind;
                string errorCode;
                string message;
                MapReport(node.IsEnabled, report, out state, out failureKind, out errorCode, out message);

                if (report.WasExecuted)
                {
                    evaluation.WasExecuted = true;
                }

                elapsedMs += report.ElapsedMs;
                if (report.ConditionOutcome == false)
                {
                    conditionOutcome = false;
                }
                else if (report.ConditionOutcome == true && conditionOutcome == null)
                {
                    conditionOutcome = true;
                }

                if (!hasWorst || Severity(state) > Severity(evaluation.AggregateState))
                {
                    hasWorst = true;
                    evaluation.AggregateState = state;
                    evaluation.FailureKind = failureKind;
                    evaluation.ErrorCode = errorCode;
                    evaluation.Message = message;
                }
            }

            evaluation.ElapsedMs = elapsedMs;
            evaluation.ConditionOutcome = conditionOutcome;
            return evaluation;
        }

        private static void MapReport(
            bool nodeEnabled,
            NodeExecutionReport report,
            out StudioNodeRunState state,
            out OperationFailureKind failureKind,
            out string errorCode,
            out string message)
        {
            OperationResult result = report.Result ?? OperationResult.Ok();
            state = MapRunState(
                nodeEnabled,
                true,
                report.IsEnabled,
                report.WasExecuted,
                result.IsSuccess,
                result.FailureKind,
                report.ConditionOutcome);

            if (state == StudioNodeRunState.Disabled)
            {
                failureKind = OperationFailureKind.None;
                errorCode = string.Empty;
                message = "节点已禁用。";
                return;
            }

            if (state == StudioNodeRunState.BusinessNg && result.IsSuccess)
            {
                failureKind = OperationFailureKind.BusinessNg;
                errorCode = ConditionNotMetErrorCode;
                message = ConditionNotMetMessage;
                return;
            }

            failureKind = result.FailureKind;
            errorCode = result.ErrorCode ?? string.Empty;
            message = result.Message ?? string.Empty;
        }

        private static List<ProjectNode> GetChildNodes(ProjectNode node)
        {
            var children = new List<ProjectNode>();
            ConditionBlockNode condition = node as ConditionBlockNode;
            if (condition != null)
            {
                AddRange(children, condition.Then);
                AddRange(children, condition.Else);
                return children;
            }

            LoopBlockNode loop = node as LoopBlockNode;
            if (loop != null)
            {
                AddRange(children, loop.Body);
            }

            return children;
        }

        private static void AddRange(List<ProjectNode> target, List<ProjectNode> source)
        {
            if (source == null)
            {
                return;
            }

            for (int i = 0; i < source.Count; i++)
            {
                if (source[i] != null)
                {
                    target.Add(source[i]);
                }
            }
        }

        private static StudioFirstIssueInfo FindFirstIssue(
            FlowRunReport report,
            Dictionary<string, NodeLocation> locations)
        {
            if (report == null || report.NodeReports == null)
            {
                return null;
            }

            for (int i = 0; i < report.NodeReports.Count; i++)
            {
                NodeExecutionReport nodeReport = report.NodeReports[i];
                if (nodeReport == null)
                {
                    continue;
                }

                string key = ReportKey(nodeReport);
                NodeLocation location;
                if (string.IsNullOrEmpty(key) || !locations.TryGetValue(key, out location))
                {
                    continue;
                }

                StudioNodeRunState state;
                OperationFailureKind failureKind;
                string errorCode;
                string message;
                MapReport(location.Node.IsEnabled, nodeReport, out state, out failureKind, out errorCode, out message);
                if (!IsIssueState(state))
                {
                    continue;
                }

                return new StudioFirstIssueInfo(
                    key,
                    location.Node.Name ?? string.Empty,
                    FlowNodeIdentity.GetRuntimeKey(location.TopLevelNode),
                    location.PathText,
                    state,
                    failureKind,
                    errorCode,
                    message);
            }

            return null;
        }

        private static bool IsIssueState(StudioNodeRunState state)
        {
            return state == StudioNodeRunState.Canceled
                || state == StudioNodeRunState.AlgorithmFailed
                || state == StudioNodeRunState.BusinessNg;
        }

        private static string FormatIssueSummary(StudioFirstIssueInfo firstIssue, OperationResult overall)
        {
            if (firstIssue != null)
            {
                string detail = string.IsNullOrWhiteSpace(firstIssue.ErrorCode)
                    ? (firstIssue.Message ?? string.Empty)
                    : "[" + firstIssue.ErrorCode + "] " + (firstIssue.Message ?? string.Empty);
                detail = detail.Trim();
                string path = firstIssue.NodePathText ?? string.Empty;
                if (detail.Length == 0)
                {
                    return path;
                }

                return path.Length == 0 ? detail : path + " " + detail;
            }

            if (overall == null)
            {
                return NotRunSummary;
            }

            if (overall.IsSuccess)
            {
                return AllPassedSummary;
            }

            string fallback = string.IsNullOrWhiteSpace(overall.ErrorCode)
                ? (overall.Message ?? string.Empty)
                : "[" + overall.ErrorCode + "] " + (overall.Message ?? string.Empty);
            fallback = fallback.Trim();
            return fallback.Length == 0 ? "执行失败" : fallback;
        }

        private sealed class NodeEvaluation
        {
            public string Key;
            public StudioNodeRunState AggregateState;
            public bool WasExecuted;
            public double ElapsedMs;
            public string ErrorCode;
            public string Message;
            public OperationFailureKind FailureKind;
            public bool? ConditionOutcome;
        }

        private sealed class NodeLocation
        {
            public NodeLocation(ProjectNode node, ProjectNode topLevelNode, string pathText)
            {
                Node = node;
                TopLevelNode = topLevelNode;
                PathText = pathText;
            }

            public ProjectNode Node { get; }

            public ProjectNode TopLevelNode { get; }

            public string PathText { get; }
        }
    }
}
