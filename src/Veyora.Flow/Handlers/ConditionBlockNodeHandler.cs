using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;
using Veyora.Core.Contracts;

namespace Veyora.Flow
{
    /// <summary>
    /// 内置条件块处理器：支持单条件或双条件 AND；数值比较直接读取原始 IEEE 754 double，
    /// 文本比较忽略大小写。分支为 false 时条件块自身仍成功，并写入 (NodeName, "Result") = matched。
    /// </summary>
    public sealed class ConditionBlockNodeHandler : IFlowNodeHandler
    {
        private const string LinkSentinel = "数据链接";

        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.Condition; }
        }

        /// <inheritdoc />
        public async Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            OperationResult<ConditionNodeParams> bound = NodeParameterBinder.BindCondition(request.Node, request.Overrides);
            if (!bound.IsSuccess)
            {
                return OperationResult.Fail(bound.FailureKind, bound.ErrorCode, bound.Message);
            }

            ConditionBlockNode block = request.Node as ConditionBlockNode;
            if (block == null)
            {
                return OperationResult.Fail(OperationFailureKind.ValidationError, "CONDITION_NODE_INVALID",
                    "节点 " + request.NodeName + " 类型为 Condition，但不是 ConditionBlockNode。");
            }

            if (request.SequenceRunner == null)
            {
                return OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "CONDITION_RUNNER_MISSING",
                    "条件块 " + request.NodeName + " 缺少子序列执行器。");
            }

            ct.ThrowIfCancellationRequested();

            bool matched;
            OperationResult evaluated = Evaluate(request.DataBus, bound.Value, out matched);
            if (!evaluated.IsSuccess)
            {
                return evaluated;
            }

            request.DataBus.Set<bool>(request.RuntimeNodeKey, "Result", matched);
            if (request.Logger != null && request.Logger.IsEnabled(VeyoraLogLevel.Debug))
            {
                request.Logger.Log(VeyoraLogLevel.Debug, "条件求值结果: " + (matched ? "true" : "false"));
            }

            List<ProjectNode> thenNodes = block.Then ?? new List<ProjectNode>();
            List<ProjectNode> elseNodes = block.Else ?? new List<ProjectNode>();
            IReadOnlyList<ProjectNode> selected = matched ? (IReadOnlyList<ProjectNode>)thenNodes : elseNodes;
            IReadOnlyList<ProjectNode> skipped = matched ? (IReadOnlyList<ProjectNode>)elseNodes : thenNodes;
            request.SequenceRunner.RecordSkipped(skipped);
            return await request.SequenceRunner.ExecuteSequenceAsync(selected, ct).ConfigureAwait(false);
        }

        private static OperationResult Evaluate(TypedDataBus bus, ConditionNodeParams parameters, out bool matched)
        {
            matched = false;
            if (parameters == null || parameters.First == null)
            {
                return OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "CONDITION_MISSING",
                    "条件块缺少条件表达式。");
            }

            bool firstValue;
            OperationResult firstResult = EvaluateClause(bus, parameters.First, out firstValue);
            if (!firstResult.IsSuccess)
            {
                return firstResult;
            }

            if (!parameters.HasSecondClause)
            {
                matched = firstValue;
                return OperationResult.Ok();
            }

            bool secondValue;
            OperationResult secondResult = EvaluateClause(bus, parameters.Second, out secondValue);
            if (!secondResult.IsSuccess)
            {
                return secondResult;
            }

            matched = firstValue && secondValue;
            return OperationResult.Ok();
        }

        private static OperationResult EvaluateClause(TypedDataBus bus, ConditionClauseParams clause, out bool outcome)
        {
            outcome = false;
            if (clause == null || IsMissingLeftExpression(clause.LeftExpression))
            {
                return OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "CONDITION_MISSING",
                    "条件表达式缺失或仍为未配置的占位链接。");
            }

            switch (clause.Comparison)
            {
                case ConditionComparison.GreaterThan:
                case ConditionComparison.GreaterThanOrEqual:
                case ConditionComparison.LessThan:
                case ConditionComparison.LessThanOrEqual:
                    return EvaluateNumeric(bus, clause, out outcome);
                default:
                    return EvaluateText(bus, clause, out outcome);
            }
        }

        private static OperationResult EvaluateNumeric(TypedDataBus bus, ConditionClauseParams clause, out bool outcome)
        {
            outcome = false;
            double left;
            if (clause.LeftLiteral.HasValue)
            {
                // 绑定期已保留原始 double，避免经文本格式化损失 1-ULP。
                left = clause.LeftLiteral.Value;
            }
            else if (!bus.TryResolveNumber(clause.LeftExpression, out left))
            {
                return OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "CONDITION_INVALID_LINK",
                    "条件左表达式无法解析为有限数值: " + clause.LeftExpression);
            }

            double right;
            if (clause.RightLiteral.HasValue)
            {
                right = clause.RightLiteral.Value;
            }
            else if (!bus.TryResolveNumber(clause.RightExpression, out right))
            {
                return OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "CONDITION_INVALID_OPERAND",
                    "条件右操作数无法解析为有限数值: " + clause.RightExpression);
            }

            switch (clause.Comparison)
            {
                case ConditionComparison.GreaterThan:
                    outcome = left > right;
                    break;
                case ConditionComparison.GreaterThanOrEqual:
                    outcome = left >= right;
                    break;
                case ConditionComparison.LessThan:
                    outcome = left < right;
                    break;
                default:
                    outcome = left <= right;
                    break;
            }

            return OperationResult.Ok();
        }

        private static OperationResult EvaluateText(TypedDataBus bus, ConditionClauseParams clause, out bool outcome)
        {
            outcome = false;
            string left;
            if (!TryResolveTextOperand(bus, clause.LeftExpression, out left))
            {
                return OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "CONDITION_INVALID_LINK",
                    "条件文本链接无效: " + clause.LeftExpression);
            }

            string right;
            if (!TryResolveTextOperand(bus, clause.RightExpression, out right))
            {
                return OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "CONDITION_INVALID_OPERAND",
                    "条件文本操作数无效: " + clause.RightExpression);
            }

            switch (clause.Comparison)
            {
                case ConditionComparison.Equals:
                    outcome = string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
                    break;
                case ConditionComparison.NotEquals:
                    outcome = !string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
                    break;
                case ConditionComparison.Contains:
                    outcome = left.IndexOf(right, StringComparison.OrdinalIgnoreCase) >= 0;
                    break;
               default:
                    outcome = left.IndexOf(right, StringComparison.OrdinalIgnoreCase) < 0;
                    break;
            }

            return OperationResult.Ok();
        }

        /// <summary>
        /// 文本操作数解析：链接形态（"节点:端口" 或 "$变量"）解析失败时视为链接无效；
        /// 普通字面量（含直接变量名）先尝试变量解析，未命中时按原始字面量比较。
        /// </summary>
        private static bool TryResolveTextOperand(TypedDataBus bus, string expression, out string value)
        {
            value = null;
            if (expression == null)
            {
                value = string.Empty;
                return true;
            }

            string trimmed = expression.Trim();
            string resolved;
            if (bus.TryResolveLink<string>(trimmed, out resolved))
            {
                value = resolved ?? string.Empty;
                return true;
            }

            if (trimmed.IndexOf(':') >= 0 || trimmed.StartsWith("$", StringComparison.Ordinal))
            {
                return false;
            }

            value = trimmed;
            return true;
        }

        private static bool IsMissingLeftExpression(string expression)
        {
            if (string.IsNullOrWhiteSpace(expression))
            {
                return true;
            }

            return string.Equals(expression.Trim(), LinkSentinel, StringComparison.Ordinal);
        }
    }
}
