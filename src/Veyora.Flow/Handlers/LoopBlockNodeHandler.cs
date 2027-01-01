using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;

namespace Veyora.Flow
{
    /// <summary>
    /// 内置循环块处理器：支持递增（start..end 含边界）、递减（end..start 含边界）与无限循环；
    /// 每轮先检查取消令牌，写入 (NodeName, "Index") / (NodeName, "Result") 后执行循环体，
    /// 可选 MaxIterations 为无限循环提供显式安全上限。
    /// </summary>
    public sealed class LoopBlockNodeHandler : IFlowNodeHandler
    {
        private const int YieldInterval = 1024;

        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.Loop; }
        }

        /// <inheritdoc />
        public async Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            OperationResult<LoopNodeParams> bound = NodeParameterBinder.BindLoop(request.Node, request.Overrides);
            if (!bound.IsSuccess)
            {
                return OperationResult.Fail(bound.FailureKind, bound.ErrorCode, bound.Message);
            }

            LoopBlockNode block = request.Node as LoopBlockNode;
            if (block == null)
            {
                return OperationResult.Fail(OperationFailureKind.ValidationError, "LOOP_NODE_INVALID",
                    "节点 " + request.NodeName + " 类型为 Loop，但不是 LoopBlockNode。");
            }

            if (request.SequenceRunner == null)
            {
                return OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "LOOP_RUNNER_MISSING",
                    "循环块 " + request.NodeName + " 缺少子序列执行器。");
            }

            LoopNodeParams parameters = bound.Value;
            double start = 0.0;
            double end = 0.0;
            if (parameters.Mode != LoopMode.Infinite)
            {
                if (!request.DataBus.TryResolveNumber(parameters.StartExpression, out start))
                {
                    return OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "LOOP_INVALID_BOUNDS",
                        "循环 " + request.NodeName + " 起始边界无法解析: " + parameters.StartExpression);
                }

                if (!request.DataBus.TryResolveNumber(parameters.EndExpression, out end))
                {
                    return OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "LOOP_INVALID_BOUNDS",
                        "循环 " + request.NodeName + " 结束边界无法解析: " + parameters.EndExpression);
                }
            }

            IReadOnlyList<ProjectNode> body = block.Body ?? new List<ProjectNode>();

            // 让出一次执行权，保证调用方拿到 Task 后可在其他线程取消无限循环。
            await Task.Yield();

            double current = parameters.Mode == LoopMode.Increment
                ? start
                : (parameters.Mode == LoopMode.Decrement ? end : 0.0);
            int executed = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();

                if (parameters.Mode == LoopMode.Increment && current > end)
                {
                    break;
                }

                if (parameters.Mode == LoopMode.Decrement && current < start)
                {
                    break;
                }

                if (parameters.MaxIterations > 0 && executed >= parameters.MaxIterations)
                {
                    return OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "LOOP_MAX_ITERATIONS",
                        "循环 " + request.NodeName + " 超过最大迭代次数 " + parameters.MaxIterations + "。");
                }

                request.DataBus.Set<double>(request.RuntimeNodeKey, "Index", current);
                request.DataBus.Set<double>(request.RuntimeNodeKey, "Result", current);

                OperationResult bodyResult = await request.SequenceRunner.ExecuteSequenceAsync(body, ct).ConfigureAwait(false);
                if (!bodyResult.IsSuccess)
                {
                    return bodyResult;
                }

                executed++;
                if (parameters.Mode == LoopMode.Infinite)
                {
                    current = executed;
                }
                else
                {
                    double step = parameters.Mode == LoopMode.Increment ? 1.0 : -1.0;
                    double next = current + step;
                    if (next == current)
                    {
                        return OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "LOOP_INVALID_BOUNDS",
                            "循环 " + request.NodeName + " 边界过大导致步进无进展。");
                    }

                    current = next;
                }

                if ((executed & (YieldInterval - 1)) == 0)
                {
                    await Task.Yield();
                }
            }

            if (executed == 0)
            {
                request.SequenceRunner.RecordSkipped(body);
            }

            return OperationResult.Ok();
        }
    }
}
