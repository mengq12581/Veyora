using System;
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
    /// 创建区域节点适配器：按圆或旋转矩形裁剪目标图像，
    /// 裁剪图以 <c>takeOwnership: true</c> 发布到总线 ROI 端口供下游亮度检查借用。
    /// </summary>
    public sealed class CreateRoiNodeHandler : IFlowNodeHandler
    {
        private readonly IRoiCreationService _roiService;

        /// <summary>
        /// 初始化创建区域节点适配器。
        /// </summary>
        public CreateRoiNodeHandler(IRoiCreationService roiService)
        {
            _roiService = roiService ?? throw new ArgumentNullException(nameof(roiService));
        }

        /// <inheritdoc />
        public string ToolTypeId => ToolTypeIds.CreateROI;

        /// <inheritdoc />
        public Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Canceled("创建区域已取消。"));
            }

            OperationResult<CreateRoiNodeParams> bound =
                NodeParameterBinder.BindCreateRoi(request.Node, request.Overrides);
            if (!bound.IsSuccess)
            {
                return Task.FromResult(OperationResult.Fail(bound.FailureKind, bound.ErrorCode, bound.Message));
            }

            CreateRoiNodeParams parameters = bound.Value;
            HImage image;
            if (!PlatformFlowHelpers.TryBorrowImage(request.DataBus, parameters.ImageLink, out image))
            {
                return Task.FromResult(OperationResult.Fail(
                    OperationFailureKind.AlgorithmFailed,
                    PlatformFlowErrorCodes.UpstreamImageMissing,
                    "节点 " + request.NodeName + " 缺少上游输入图像：" + parameters.ImageLink));
            }

            double centerX;
            double centerY;
            if (!TryResolveCenter(request, parameters, out centerX, out centerY))
            {
                return Task.FromResult(OperationResult.Fail(
                    OperationFailureKind.AlgorithmFailed,
                    PlatformFlowErrorCodes.UpstreamLinkMissing,
                    "节点 " + request.NodeName + " 无法解析中心坐标链接。"));
            }

            RoiShape shape;
            if (parameters.RoiType == 1)
            {
                if (parameters.Circle == null || parameters.Circle.Radius <= 0.0)
                {
                    return Task.FromResult(OperationResult.Fail(
                        OperationFailureKind.AlgorithmFailed,
                        PlatformFlowErrorCodes.CreateRoiFailed,
                        "节点 " + request.NodeName + " 的圆形 ROI 配置无效。"));
                }

                shape = new CircleRoiShape(request.NodeName, centerY, centerX, parameters.Circle.Radius);
            }
            else if (parameters.RoiType == 0)
            {
                if (parameters.Rectangle2 == null)
                {
                    return Task.FromResult(OperationResult.Fail(
                        OperationFailureKind.AlgorithmFailed,
                        PlatformFlowErrorCodes.CreateRoiFailed,
                        "节点 " + request.NodeName + " 的旋转矩形 ROI 配置无效。"));
                }

                shape = new Rectangle2RoiShape(
                    request.NodeName,
                    centerY,
                    centerX,
                    parameters.Rectangle2.Phi,
                    parameters.Rectangle2.Length1,
                    parameters.Rectangle2.Length2);
            }
            else
            {
                return Task.FromResult(OperationResult.Fail(
                    OperationFailureKind.ValidationError,
                    PlatformFlowErrorCodes.CreateRoiFailed,
                    "节点 " + request.NodeName + " 不支持的 ROI 类型：" + parameters.RoiType));
            }

            OperationResult<CreateRoiResult> created = _roiService.CreateRoi(image, new CreateRoiRequest(shape));
            if (!created.IsSuccess)
            {
                return Task.FromResult(OperationResult.Fail(
                    OperationFailureKind.AlgorithmFailed,
                    PlatformFlowErrorCodes.CreateRoiFailed,
                    "节点 " + request.NodeName + " 创建区域失败：" + created.Message));
            }

            CreateRoiResult value = created.Value;
            try
            {
                string nodeName = request.RuntimeNodeKey;
                request.DataBus.Set<HalconObjectGuard<HImage>>(
                    nodeName,
                    PlatformFlowPorts.Roi,
                    value.CroppedImage,
                    takeOwnership: true);
                request.DataBus.Set<RoiShape>(nodeName, PlatformFlowPorts.RoiShape, value.EffectiveShape);
                request.DataBus.Set<int>(nodeName, PlatformFlowPorts.Width, value.CroppedWidthPx);
                request.DataBus.Set<int>(nodeName, PlatformFlowPorts.Height, value.CroppedHeightPx);
                return Task.FromResult(OperationResult.Ok());
            }
            catch (Exception ex)
            {
                value.CroppedImage?.Dispose();
                return Task.FromResult(OperationResult.FromException(
                    ex,
                    "发布裁剪区域结果 " + request.NodeName,
                    OperationFailureKind.AlgorithmFailed));
            }
        }

        private static bool TryResolveCenter(
            FlowNodeExecutionRequest request,
            CreateRoiNodeParams parameters,
            out double centerX,
            out double centerY)
        {
            centerX = 0.0;
            centerY = 0.0;

            if (PlatformFlowHelpers.IsUnconfiguredLink(parameters.CenterXLink))
            {
                centerX = parameters.RoiType == 1 && parameters.Circle != null
                    ? parameters.Circle.CenterX
                    : (parameters.Rectangle2 != null ? parameters.Rectangle2.CenterX : 0.0);
            }
            else if (!request.DataBus.TryResolveNumber(parameters.CenterXLink, out centerX))
            {
                return false;
            }

            if (PlatformFlowHelpers.IsUnconfiguredLink(parameters.CenterYLink))
            {
                centerY = parameters.RoiType == 1 && parameters.Circle != null
                    ? parameters.Circle.CenterY
                    : (parameters.Rectangle2 != null ? parameters.Rectangle2.CenterY : 0.0);
            }
            else if (!request.DataBus.TryResolveNumber(parameters.CenterYLink, out centerY))
            {
                return false;
            }

            return PlatformFlowHelpers.IsFinite(centerX) && PlatformFlowHelpers.IsFinite(centerY);
        }
    }
}
