using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using HalconDotNet;

using Veyora.Core;
using Veyora.Core.Geometry;
using Veyora.Core.Overlay;
using Veyora.Flow;
using Veyora.Halcon;

namespace Veyora.Platform.FlowAdapters
{
    /// <summary>
    /// 测圆节点适配器：发布 CenterX/CenterY/Radius/Circle/IsNoFit/EdgePointCount/Overlays，
    /// 支持示教外圈覆盖与 ExpectedWidth/ExpectedHeight 尺寸核验，且不依赖 mIntCircle.Status 标志。
    /// </summary>
    public sealed class MeasureCircleNodeHandler : IFlowNodeHandler
    {
        private readonly ICircleMeasurementService _circleService;

        /// <summary>
        /// 初始化测圆节点适配器。
        /// </summary>
        public MeasureCircleNodeHandler(ICircleMeasurementService circleService)
        {
            _circleService = circleService ?? throw new ArgumentNullException(nameof(circleService));
        }

        /// <inheritdoc />
        public string ToolTypeId => ToolTypeIds.MeasureCircle;

        /// <inheritdoc />
        public Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Canceled("测圆已取消。"));
            }

            OperationResult<MeasureCircleNodeParams> bound =
                NodeParameterBinder.BindMeasureCircle(request.Node, request.Overrides);
            if (!bound.IsSuccess)
            {
                return Task.FromResult(OperationResult.Fail(bound.FailureKind, bound.ErrorCode, bound.Message));
            }

            MeasureCircleNodeParams parameters = bound.Value;
            HImage image;
            if (!PlatformFlowHelpers.TryBorrowImage(request.DataBus, parameters.ImageLink, out image))
            {
                return Task.FromResult(OperationResult.Fail(
                    OperationFailureKind.AlgorithmFailed,
                    PlatformFlowErrorCodes.UpstreamImageMissing,
                    "节点 " + request.NodeName + " 缺少上游输入图像：" + parameters.ImageLink));
            }

            if (parameters.Circle == null || parameters.MeasureInfo == null)
            {
                return Task.FromResult(OperationResult.Fail(
                    OperationFailureKind.ValidationError,
                    PlatformFlowErrorCodes.CircleFitFailed,
                    "节点 " + request.NodeName + " 缺少初始圆或卡尺测量参数。"));
            }

            int expectedWidth;
            int expectedHeight;
            bool hasWidth = request.Overrides.TryGetNodeOverride<int>(request.NodeName, "ExpectedWidth", out expectedWidth);
            bool hasHeight = request.Overrides.TryGetNodeOverride<int>(request.NodeName, "ExpectedHeight", out expectedHeight);
            if ((hasWidth && expectedWidth > 0) || (hasHeight && expectedHeight > 0))
            {
                image.GetImageSize(out int actualWidth, out int actualHeight);
                if (actualWidth != expectedWidth || actualHeight != expectedHeight)
                {
                    return Task.FromResult(OperationResult.Fail(
                        OperationFailureKind.AlgorithmFailed,
                        PlatformFlowErrorCodes.CircleImageSizeMismatch,
                        "图像尺寸与示教不一致"));
                }
            }

            // 覆盖 mIntCircle 时未显式填写 Status 字段会回落默认值 false，因此不检查 Status，仅校验几何有效性。
            var initialCircle = new ImageCirclePx(
                parameters.Circle.CenterY,
                parameters.Circle.CenterX,
                parameters.Circle.Radius);
            if (!initialCircle.IsValid)
            {
                return Task.FromResult(OperationResult.Fail(
                    OperationFailureKind.AlgorithmFailed,
                    PlatformFlowErrorCodes.CircleFitFailed,
                    "节点 " + request.NodeName + " 的初始搜索圆无效。"));
            }

            var measureRequest = new CircleMeasurementRequest(
                initialCircle,
                parameters.MeasureInfo.Length1,
                parameters.MeasureInfo.Length2,
                parameters.MeasureInfo.Threshold,
                parameters.MeasureInfo.PointsOrder,
                legacyFourDecimalRounding: true);

            OperationResult<CircleMeasurementResult> measured = _circleService.MeasureCircle(image, measureRequest);
            if (!measured.IsSuccess)
            {
                bool isNoFit = measured.Value != null && measured.Value.IsNoFit;
                string errorCode = isNoFit
                    ? PlatformFlowErrorCodes.CircleNoFit
                    : PlatformFlowErrorCodes.CircleFitFailed;
                OperationFailureKind failureKind = measured.FailureKind == OperationFailureKind.ValidationError
                    ? OperationFailureKind.ValidationError
                    : OperationFailureKind.AlgorithmFailed;
                return Task.FromResult(OperationResult.Fail(
                    failureKind,
                    errorCode,
                    "节点 " + request.NodeName + " 测圆失败：" + measured.Message));
            }

            CircleMeasurementResult value = measured.Value;
            string nodeName = request.RuntimeNodeKey;
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.CenterX, value.CirclePx.CenterColumnPx);
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.CenterY, value.CirclePx.CenterRowPx);
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.Radius, value.CirclePx.RadiusPx);
            request.DataBus.Set<ImageCirclePx>(nodeName, PlatformFlowPorts.Circle, value.CirclePx);
            request.DataBus.Set<bool>(nodeName, PlatformFlowPorts.IsNoFit, value.IsNoFit);
            request.DataBus.Set<int>(nodeName, PlatformFlowPorts.EdgePointCount, value.EdgePointCount);
            request.DataBus.Set<IReadOnlyList<OverlayShapeDescriptor>>(nodeName, PlatformFlowPorts.Overlays, value.Overlays);
            return Task.FromResult(OperationResult.Ok());
        }
    }
}
