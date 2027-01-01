using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using HalconDotNet;

using Veyora.Core;
using Veyora.Core.Roi;
using Veyora.Flow;
using Veyora.Halcon;

namespace Veyora.Platform.FlowAdapters
{
    /// <summary>
    /// 测量标定节点适配器：调用 <see cref="IMeasureCalibrationService"/> 在自有灰度副本上执行可取消的圆孔阵列标定。
    /// </summary>
    public sealed class MeasureCalibNodeHandler : IFlowNodeHandler
    {
        private readonly IMeasureCalibrationService _calibrationService;

        /// <summary>
        /// 初始化测量标定节点适配器。
        /// </summary>
        public MeasureCalibNodeHandler(IMeasureCalibrationService calibrationService)
        {
            _calibrationService = calibrationService ?? throw new ArgumentNullException(nameof(calibrationService));
        }

        /// <inheritdoc />
        public string ToolTypeId => ToolTypeIds.MeasureCalib;

        /// <inheritdoc />
        public async Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            if (ct.IsCancellationRequested)
            {
                return OperationResult.Canceled("测量标定已取消。");
            }

            OperationResult<MeasureCalibNodeParams> bound =
                NodeParameterBinder.BindMeasureCalib(request.Node, request.Overrides);
            if (!bound.IsSuccess)
            {
                return OperationResult.Fail(bound.FailureKind, bound.ErrorCode, bound.Message);
            }

            MeasureCalibNodeParams parameters = bound.Value;
            HImage image;
            if (!PlatformFlowHelpers.TryBorrowImage(request.DataBus, parameters.ImageLink, out image))
            {
                return OperationResult.Fail(
                    OperationFailureKind.AlgorithmFailed,
                    PlatformFlowErrorCodes.UpstreamImageMissing,
                    "节点 " + request.NodeName + " 缺少上游标定图像：" + parameters.ImageLink);
            }

            RoiShape detectRegion;
            request.Overrides.TryGetNodeOverride<RoiShape>(request.NodeName, "DetectRegion", out detectRegion);
            RoiShape disableRegion;
            request.Overrides.TryGetNodeOverride<RoiShape>(request.NodeName, "DisableRegion", out disableRegion);

            var calibRequest = new MeasureCalibRequest(
                parameters.Distance,
                parameters.Threshold,
                detectRegion,
                disableRegion,
                parameters.BoardType);

            OperationResult<MeasureCalibResult> result =
                await _calibrationService.CalibrateGridAsync(image, calibRequest, ct).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                if (result.FailureKind == OperationFailureKind.UserCanceled)
                {
                    return OperationResult.Canceled(result.Message);
                }

                return OperationResult.Fail(
                    result.FailureKind,
                    PlatformFlowErrorCodes.MeasureCalibFailed,
                    "节点 " + request.NodeName + " 测量标定失败：" + result.Message);
            }

            MeasureCalibResult value = result.Value;
            string nodeName = request.RuntimeNodeKey;
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.ScaleX, value.ScaleXMmPerPx);
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.ScaleY, value.ScaleYMmPerPx);
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.Rms, value.RmsPx);
            request.DataBus.Set<int>(nodeName, PlatformFlowPorts.ValidDotCount, value.ValidDotCount);
            request.DataBus.Set<IReadOnlyList<BoardPoint>>(nodeName, PlatformFlowPorts.BoardPoints, value.BoardPoints);
            return OperationResult.Ok();
        }
    }
}
