using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;
using Veyora.Core.Geometry;
using Veyora.Flow;
using Veyora.Halcon;

namespace Veyora.Platform.FlowAdapters
{
    /// <summary>
    /// 九点标定节点适配器：调用 <see cref="INinePointCalibrationService"/> 拟合像素到机械坐标仿射映射。
    /// </summary>
    public sealed class CalibCoordNodeHandler : IFlowNodeHandler
    {
        private readonly INinePointCalibrationService _calibrationService;

        /// <summary>
        /// 初始化九点标定节点适配器。
        /// </summary>
        public CalibCoordNodeHandler(INinePointCalibrationService calibrationService)
        {
            _calibrationService = calibrationService ?? throw new ArgumentNullException(nameof(calibrationService));
        }

        /// <inheritdoc />
        public string ToolTypeId => ToolTypeIds.CalibCoord;

        /// <inheritdoc />
        public Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Canceled("九点标定已取消。"));
            }

            OperationResult<CalibCoordNodeParams> bound =
                NodeParameterBinder.BindCalibCoord(request.Node, request.Overrides);
            if (!bound.IsSuccess)
            {
                return Task.FromResult(OperationResult.Fail(bound.FailureKind, bound.ErrorCode, bound.Message));
            }

            NinePointCalibRequest calibRequest;
            if (!TryResolveRequest(request, bound.Value, out calibRequest))
            {
                return Task.FromResult(OperationResult.Fail(
                    OperationFailureKind.ValidationError,
                    PlatformFlowErrorCodes.CalibCoordFailed,
                    "节点 " + request.NodeName + " 缺少九点标定对应点集合。"));
            }

            OperationResult<NinePointCalibResult> result = _calibrationService.Calibrate(calibRequest);
            if (!result.IsSuccess)
            {
                return Task.FromResult(OperationResult.Fail(
                    result.FailureKind,
                    PlatformFlowErrorCodes.CalibCoordFailed,
                    "节点 " + request.NodeName + " 九点标定失败：" + result.Message));
            }

            NinePointCalibResult value = result.Value;
            string nodeName = request.RuntimeNodeKey;
            request.DataBus.Set<AffineMatrix2D>(nodeName, PlatformFlowPorts.PixelToRobotMat, value.PixelToRobotMat);
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.Rms, value.Rms);
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.ScaleX, value.ScaleX);
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.ScaleY, value.ScaleY);
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.RotationDeg, value.RotationDeg);
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.TiltDeg, value.TiltDeg);
            request.DataBus.Set<AffineMatrix2D?>(nodeName, PlatformFlowPorts.RotationMat, value.RotationMat);
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.RotationCenterX, value.RotationCenterX);
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.RotationCenterY, value.RotationCenterY);
            return Task.FromResult(OperationResult.Ok());
        }

        private static bool TryResolveRequest(
            FlowNodeExecutionRequest request,
            CalibCoordNodeParams parameters,
            out NinePointCalibRequest calibRequest)
        {
            if (request.Overrides.TryGetNodeOverride<NinePointCalibRequest>(request.NodeName, "Request", out calibRequest)
                && calibRequest != null)
            {
                return true;
            }

            IReadOnlyList<ImageCoordinate> pixels;
            IReadOnlyList<Point2D> robot;
            if (request.Overrides.TryGetNodeOverride<IReadOnlyList<ImageCoordinate>>(request.NodeName, "Pixels", out pixels)
                && request.Overrides.TryGetNodeOverride<IReadOnlyList<Point2D>>(request.NodeName, "Robot", out robot)
                && pixels != null
                && robot != null)
            {
                IReadOnlyList<ImageCoordinate> rotationPoints;
                request.Overrides.TryGetNodeOverride<IReadOnlyList<ImageCoordinate>>(request.NodeName, "RotationPoints", out rotationPoints);
                calibRequest = new NinePointCalibRequest(
                    pixels,
                    robot,
                    rotationPoints,
                    GeometryMath.DegToRad(parameters.BaseAngle),
                    new ImageCoordinate(parameters.MarkY, parameters.MarkX));
                return true;
            }

            calibRequest = null;
            return false;
        }
    }
}
