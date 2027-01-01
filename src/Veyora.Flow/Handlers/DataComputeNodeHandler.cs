using System;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;

namespace Veyora.Flow
{
    /// <summary>
    /// 内置数据计算处理器：求值双精度公式或旧 mChar_Info 运算列表，结果以原始 double 发布到
    /// (NodeName, "Result")，可选写入输出变量；除零、非有限数与非法表达式显式返回 AlgorithmFailed。
    /// </summary>
    public sealed class DataComputeNodeHandler : IFlowNodeHandler
    {
        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.DataCompute; }
        }

        /// <inheritdoc />
        public Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            OperationResult<DataComputeNodeParams> bound = NodeParameterBinder.BindDataCompute(request.Node, request.Overrides);
            if (!bound.IsSuccess)
            {
                return Task.FromResult(OperationResult.Fail(bound.FailureKind, bound.ErrorCode, bound.Message));
            }

            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Canceled("数据计算已取消。"));
            }

            DataComputeNodeParams parameters = bound.Value;
            double result;
            if (parameters.HasExpression)
            {
                try
                {
                    result = new DataComputeExpressionEvaluator(parameters.Expression, request.DataBus).Evaluate();
                }
                catch (DataComputeEvaluationException ex)
                {
                    return Task.FromResult(OperationResult.Fail(OperationFailureKind.AlgorithmFailed, ex.ErrorCode,
                        "节点 " + request.NodeName + " 数据计算失败: " + ex.Message));
                }
            }
            else if (parameters.LegacyOperations.Count > 0)
            {
                string error;
                if (!FlowArithmetic.TryEvaluateLegacyOperations(parameters.LegacyOperations, request.DataBus, out result, out error))
                {
                    return Task.FromResult(OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "COMPUTE_INVALID_OPERAND",
                        "节点 " + request.NodeName + " 数据计算失败: " + error));
                }
            }
            else
            {
                return Task.FromResult(OperationResult.Fail(OperationFailureKind.ValidationError, "COMPUTE_EXPRESSION_MISSING",
                    "节点 " + request.NodeName + " 缺少计算公式或旧运算列表。"));
            }

            if (double.IsNaN(result) || double.IsInfinity(result))
            {
                return Task.FromResult(OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "COMPUTE_NON_FINITE",
                    "节点 " + request.NodeName + " 计算结果为非有限数。"));
            }

            request.DataBus.Set<double>(request.RuntimeNodeKey, "Result", result);
            if (!string.IsNullOrWhiteSpace(parameters.OutputVariable))
            {
                request.Variables.SetNumber(parameters.OutputVariable.Trim(), result);
            }

            return Task.FromResult(OperationResult.Ok());
        }
    }
}
