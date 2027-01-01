using System;
using System.Threading;
using System.Threading.Tasks;

using HalconDotNet;

using Veyora.Core;
using Veyora.Core.Geometry;
using Veyora.Flow;
using Veyora.Halcon;

namespace Veyora.Platform.FlowAdapters
{
    /// <summary>
    /// 位置修正节点适配器：支持 Coord 位姿链接与独立 X/Y/Phi 数值链接，
    /// 生成的等尺寸修正图通过 <c>takeOwnership: true</c> 交由总线释放。
    /// </summary>
    public sealed class PositionCorrectionNodeHandler : IFlowNodeHandler
    {
        private readonly IPositionCorrectionService _positionCorrectionService;

        /// <summary>
        /// 初始化位置修正节点适配器。
        /// </summary>
        public PositionCorrectionNodeHandler(IPositionCorrectionService positionCorrectionService)
        {
            _positionCorrectionService = positionCorrectionService ?? throw new ArgumentNullException(nameof(positionCorrectionService));
        }

        /// <inheritdoc />
        public string ToolTypeId => ToolTypeIds.PositionCorrection;

        /// <inheritdoc />
        public Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Canceled("位置修正已取消。"));
            }

            OperationResult<PositionCorrectionNodeParams> bound =
                NodeParameterBinder.BindPositionCorrection(request.Node, request.Overrides);
            if (!bound.IsSuccess)
            {
                return Task.FromResult(OperationResult.Fail(bound.FailureKind, bound.ErrorCode, bound.Message));
            }

            PositionCorrectionNodeParams parameters = bound.Value;
            if (parameters.ReferenceCoord == null)
            {
                return Task.FromResult(OperationResult.Fail(
                    OperationFailureKind.AlgorithmFailed,
                    PlatformFlowErrorCodes.PositionCorrectionFailed,
                    "节点 " + request.NodeName + " 缺少参考坐标配置。"));
            }

            if (!PlatformFlowHelpers.IsFinite(parameters.ReferenceCoord.X)
                || !PlatformFlowHelpers.IsFinite(parameters.ReferenceCoord.Y)
                || !PlatformFlowHelpers.IsFinite(parameters.ReferenceCoord.Phi))
            {
                return Task.FromResult(OperationResult.Fail(
                    OperationFailureKind.AlgorithmFailed,
                    PlatformFlowErrorCodes.PositionCorrectionFailed,
                    "节点 " + request.NodeName + " 参考坐标包含非有限数。"));
            }

            ImagePosePx reference = new ImagePosePx(
                parameters.ReferenceCoord.Y,
                parameters.ReferenceCoord.X,
                parameters.ReferenceCoord.Phi);

            ImagePosePx current;
            OperationResult poseError;
            if (!TryResolveCurrentPose(request, parameters, out current, out poseError))
            {
                return Task.FromResult(poseError);
            }

            HImage sourceImage = null;
            if (parameters.CorrectImage && !PlatformFlowHelpers.TryBorrowImage(request.DataBus, parameters.ImageLink, out sourceImage))
            {
                return Task.FromResult(OperationResult.Fail(
                    OperationFailureKind.AlgorithmFailed,
                    PlatformFlowErrorCodes.UpstreamImageMissing,
                    "节点 " + request.NodeName + " 缺少上游输入图像：" + parameters.ImageLink));
            }

            var correctionRequest = new PositionCorrectionRequest(
                reference,
                current,
                parameters.MaxOffsetX,
                parameters.MaxOffsetY,
                parameters.MaxOffsetPhi,
                parameters.CorrectImage);

            OperationResult<PositionCorrectionResult> corrected = _positionCorrectionService.Correct(sourceImage, correctionRequest);
            if (!corrected.IsSuccess)
            {
                OperationFailureKind failureKind = corrected.FailureKind == OperationFailureKind.ValidationError
                    ? OperationFailureKind.ValidationError
                    : OperationFailureKind.AlgorithmFailed;
                return Task.FromResult(OperationResult.Fail(
                    failureKind,
                    PlatformFlowErrorCodes.PositionCorrectionFailed,
                    "节点 " + request.NodeName + " 位置修正失败：" + corrected.Message));
            }

            PositionCorrectionResult value = corrected.Value;
            try
            {
                string nodeName = request.RuntimeNodeKey;
                if (value.CorrectedImage != null)
                {
                    request.DataBus.Set<HalconObjectGuard<HImage>>(
                        nodeName,
                        PlatformFlowPorts.Image,
                        value.CorrectedImage,
                        takeOwnership: true);
                }

                request.DataBus.Set<ImagePosePx>(nodeName, PlatformFlowPorts.Coord, value.CurrentPosePx);
                request.DataBus.Set<double>(nodeName, PlatformFlowPorts.X, value.CurrentPosePx.ColumnPx);
                request.DataBus.Set<double>(nodeName, PlatformFlowPorts.Y, value.CurrentPosePx.RowPx);
                request.DataBus.Set<double>(nodeName, PlatformFlowPorts.Phi, value.CurrentPosePx.AngleRad);
                request.DataBus.Set<double>(nodeName, PlatformFlowPorts.OffsetX, value.OffsetXPx);
                request.DataBus.Set<double>(nodeName, PlatformFlowPorts.OffsetY, value.OffsetYPx);
                request.DataBus.Set<double>(nodeName, PlatformFlowPorts.OffsetPhi, value.OffsetPhiDeg);
                request.DataBus.Set<AffineMatrix2D>(nodeName, PlatformFlowPorts.HomMat2D, value.ForwardMat);
                request.DataBus.Set<AffineMatrix2D>(nodeName, PlatformFlowPorts.CorrectionMat2D, value.CorrectionMat);
                request.DataBus.Set<bool>(nodeName, PlatformFlowPorts.Result, true);
                return Task.FromResult(OperationResult.Ok());
            }
            catch (Exception ex)
            {
                value.CorrectedImage?.Dispose();
                return Task.FromResult(OperationResult.FromException(
                    ex,
                    "发布位置修正结果 " + request.NodeName,
                    OperationFailureKind.AlgorithmFailed));
            }
        }

        private static bool TryResolveCurrentPose(
            FlowNodeExecutionRequest request,
            PositionCorrectionNodeParams parameters,
            out ImagePosePx pose,
            out OperationResult failure)
        {
            pose = default(ImagePosePx);
            failure = null;

            if (parameters.UseCoord)
            {
                string coordNode;
                string coordPort;
                if (!PlatformFlowHelpers.TrySplitLink(parameters.CoordLink, out coordNode, out coordPort))
                {
                    failure = OperationResult.Fail(
                        OperationFailureKind.AlgorithmFailed,
                        PlatformFlowErrorCodes.UpstreamLinkMissing,
                        "节点 " + request.NodeName + " 的坐标链接无效：" + parameters.CoordLink);
                    return false;
                }

                ImagePosePx linkedPose;
                if (!request.DataBus.TryGet<ImagePosePx>(coordNode, coordPort, out linkedPose))
                {
                    failure = OperationResult.Fail(
                        OperationFailureKind.AlgorithmFailed,
                        PlatformFlowErrorCodes.UpstreamLinkMissing,
                        "节点 " + request.NodeName + " 未找到上游位姿：" + parameters.CoordLink);
                    return false;
                }

                pose = linkedPose;
                return true;
            }

            double x;
            double y;
            double phi;
            if (!request.DataBus.TryResolveNumber(parameters.PositionXLink, out x)
                || !request.DataBus.TryResolveNumber(parameters.PositionYLink, out y)
                || !request.DataBus.TryResolveNumber(parameters.PositionPhiLink, out phi))
            {
                failure = OperationResult.Fail(
                    OperationFailureKind.AlgorithmFailed,
                    PlatformFlowErrorCodes.UpstreamLinkMissing,
                    "节点 " + request.NodeName + " 的独立坐标输入无效。");
                return false;
            }

            double phiRad = parameters.AngleInDegrees ? GeometryMath.DegToRad(phi) : phi;
            pose = new ImagePosePx(y, x, phiRad);
            return true;
        }
    }
}
