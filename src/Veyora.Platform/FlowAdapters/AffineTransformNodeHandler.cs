using System;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;
using Veyora.Core.Geometry;
using Veyora.Flow;
using Veyora.Halcon;

namespace Veyora.Platform.FlowAdapters
{
    /// <summary>
    /// 仿射变换节点适配器：支持显式 2x3 矩阵或刚体起止位姿构造，并变换目标点坐标。
    /// </summary>
    public sealed class AffineTransformNodeHandler : IFlowNodeHandler
    {
        private readonly IAffineTransformService _affineService;

        /// <summary>
        /// 初始化仿射变换节点适配器。
        /// </summary>
        public AffineTransformNodeHandler(IAffineTransformService affineService)
        {
            _affineService = affineService ?? throw new ArgumentNullException(nameof(affineService));
        }

        /// <inheritdoc />
        public string ToolTypeId => ToolTypeIds.AffineTransform;

        /// <inheritdoc />
        public Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Canceled("仿射变换已取消。"));
            }

            OperationResult<AffineTransformNodeParams> bound =
                NodeParameterBinder.BindAffineTransform(request.Node, request.Overrides);
            if (!bound.IsSuccess)
            {
                return Task.FromResult(OperationResult.Fail(bound.FailureKind, bound.ErrorCode, bound.Message));
            }

            AffineTransformNodeParams parameters = bound.Value;
            AffineMatrix2D matrix;
            if (parameters.HasMatrix)
            {
                double[] m = parameters.Matrix;
                matrix = new AffineMatrix2D(m[0], m[1], m[2], m[3], m[4], m[5]);
            }
            else
            {
                double fromX;
                double fromY;
                double fromR;
                double toX;
                double toY;
                double toR;
                if (!request.DataBus.TryResolveNumber(parameters.FromX, out fromX)
                    || !request.DataBus.TryResolveNumber(parameters.FromY, out fromY)
                    || !request.DataBus.TryResolveNumber(parameters.FromR, out fromR)
                    || !request.DataBus.TryResolveNumber(parameters.ToX, out toX)
                    || !request.DataBus.TryResolveNumber(parameters.ToY, out toY)
                    || !request.DataBus.TryResolveNumber(parameters.ToR, out toR))
                {
                    return Task.FromResult(OperationResult.Fail(
                        OperationFailureKind.AlgorithmFailed,
                        PlatformFlowErrorCodes.UpstreamLinkMissing,
                        "节点 " + request.NodeName + " 无法解析刚体变换起止位姿。"));
                }

                OperationResult<AffineMatrix2D> built =
                    _affineService.BuildRigidMatrix(fromX, fromY, fromR, toX, toY, toR);
                if (!built.IsSuccess)
                {
                    return Task.FromResult(OperationResult.Fail(
                        built.FailureKind,
                        PlatformFlowErrorCodes.AffineTransformFailed,
                        "节点 " + request.NodeName + " 构造仿射矩阵失败：" + built.Message));
                }

                matrix = built.Value;
            }

            string nodeName = request.RuntimeNodeKey;
            request.DataBus.Set<AffineMatrix2D>(nodeName, PlatformFlowPorts.Matrix, matrix);
            request.DataBus.Set<AffineMatrix2D>(nodeName, PlatformFlowPorts.HomMat2D, matrix);

            if (!PlatformFlowHelpers.IsUnconfiguredLink(parameters.MapPointX)
                && !PlatformFlowHelpers.IsUnconfiguredLink(parameters.MapPointY))
            {
                double pointX;
                double pointY;
                if (!request.DataBus.TryResolveNumber(parameters.MapPointX, out pointX)
                    || !request.DataBus.TryResolveNumber(parameters.MapPointY, out pointY))
                {
                    return Task.FromResult(OperationResult.Fail(
                        OperationFailureKind.AlgorithmFailed,
                        PlatformFlowErrorCodes.UpstreamLinkMissing,
                        "节点 " + request.NodeName + " 无法解析待变换点坐标。"));
                }

                OperationResult<(double OutX, double OutY)> mapped = _affineService.TransformPoint(matrix, pointX, pointY);
                if (!mapped.IsSuccess)
                {
                    return Task.FromResult(OperationResult.Fail(
                        mapped.FailureKind,
                        PlatformFlowErrorCodes.AffineTransformFailed,
                        "节点 " + request.NodeName + " 点仿射变换失败：" + mapped.Message));
                }

                request.DataBus.Set<double>(nodeName, PlatformFlowPorts.OutX, mapped.Value.OutX);
                request.DataBus.Set<double>(nodeName, PlatformFlowPorts.OutY, mapped.Value.OutY);
            }

            return Task.FromResult(OperationResult.Ok());
        }
    }
}
