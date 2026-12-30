using System;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;

namespace Veyora.Flow
{
    /// <summary>
    /// 内置延时处理器：使用可取消的 <see cref="Task.Delay(int, CancellationToken)"/>，
    /// 取消时返回 <see cref="OperationResult.Canceled(string)"/>，不使用任何阻塞等待原语。
    /// </summary>
    public sealed class DelayNodeHandler : IFlowNodeHandler
    {
        /// <inheritdoc />
        public NodeType SupportedKind
        {
            get { return NodeType.Delay; }
        }

        /// <inheritdoc />
        public async Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            OperationResult<DelayNodeParams> bound = NodeParameterBinder.BindDelay(request.Node, request.Overrides);
            if (!bound.IsSuccess)
            {
                return OperationResult.Fail(bound.FailureKind, bound.ErrorCode, bound.Message);
            }

            int durationMs = Math.Max(0, bound.Value.DurationMs);
            try
            {
                await Task.Delay(durationMs, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return OperationResult.Canceled("延时已取消。");
            }

            return OperationResult.Ok();
        }
    }
}
