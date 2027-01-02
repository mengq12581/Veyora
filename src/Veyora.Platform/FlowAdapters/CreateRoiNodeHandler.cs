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
    /// 创建区域节点适配器：按 6 种 ROI 形状（0=Rectangle2、1=Circle、2=Rectangle1、3=Annulus、4=Line、5=Point）
    /// 裁剪目标图像，裁剪图以 <c>takeOwnership: true</c> 发布到总线 ROI 端口供下游亮度检查借用；
    /// 0/1 分支保持历史语义不变。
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

            RoiShape shape;
            if (parameters.RoiType == 1)
            {
                double centerX;
                double centerY;
                if (!TryResolveCenter(request, parameters, out centerX, out centerY))
                {
                    return Task.FromResult(OperationResult.Fail(
                        OperationFailureKind.AlgorithmFailed,
                        PlatformFlowErrorCodes.UpstreamLinkMissing,
                        "节点 " + request.NodeName + " 无法解析中心坐标链接。"));
                }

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
                double centerX;
                double centerY;
                if (!TryResolveCenter(request, parameters, out centerX, out centerY))
                {
                    return Task.FromResult(OperationResult.Fail(
                        OperationFailureKind.AlgorithmFailed,
                        PlatformFlowErrorCodes.UpstreamLinkMissing,
                        "节点 " + request.NodeName + " 无法解析中心坐标链接。"));
                }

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
            else if (parameters.RoiType == 2)
            {
                AxisAlignedRectParams rectangle1 = parameters.Rectangle1;
                if (rectangle1 == null
                    || !PlatformFlowHelpers.IsFinite(rectangle1.Row1)
                    || !PlatformFlowHelpers.IsFinite(rectangle1.Column1)
                    || !PlatformFlowHelpers.IsFinite(rectangle1.Row2)
                    || !PlatformFlowHelpers.IsFinite(rectangle1.Column2)
                    || rectangle1.Row2 <= rectangle1.Row1
                    || rectangle1.Column2 <= rectangle1.Column1)
                {
                    return Task.FromResult(OperationResult.Fail(
                        OperationFailureKind.AlgorithmFailed,
                        PlatformFlowErrorCodes.CreateRoiFailed,
                        "节点 " + request.NodeName + " 的轴对齐矩形 ROI 配置无效。"));
                }

                shape = new Rectangle1RoiShape(
                    request.NodeName,
                    rectangle1.Row1,
                    rectangle1.Column1,
                    rectangle1.Row2,
                    rectangle1.Column2);
            }
            else if (parameters.RoiType == 3)
            {
                double centerX;
                double centerY;
                if (!TryResolveCenter(request, parameters, out centerX, out centerY))
                {
                    return Task.FromResult(OperationResult.Fail(
                        OperationFailureKind.AlgorithmFailed,
                        PlatformFlowErrorCodes.UpstreamLinkMissing,
                        "节点 " + request.NodeName + " 无法解析中心坐标链接。"));
                }

                AnnulusRoiParams annulus = parameters.Annulus;
                if (annulus == null
                    || !PlatformFlowHelpers.IsFinite(annulus.InnerRadius)
                    || !PlatformFlowHelpers.IsFinite(annulus.OuterRadius)
                    || annulus.InnerRadius < 0.0
                    || annulus.OuterRadius <= 0.0
                    || annulus.OuterRadius <= annulus.InnerRadius)
                {
                    return Task.FromResult(OperationResult.Fail(
                        OperationFailureKind.AlgorithmFailed,
                        PlatformFlowErrorCodes.CreateRoiFailed,
                        "节点 " + request.NodeName + " 的圆环 ROI 配置无效。"));
                }

                shape = new AnnulusRoiShape(request.NodeName, centerY, centerX, annulus.InnerRadius, annulus.OuterRadius);
            }
            else if (parameters.RoiType == 4)
            {
                LineRoiParams line = parameters.Line;
                if (line == null
                    || !PlatformFlowHelpers.IsFinite(line.StartRow)
                    || !PlatformFlowHelpers.IsFinite(line.StartColumn)
                    || !PlatformFlowHelpers.IsFinite(line.EndRow)
                    || !PlatformFlowHelpers.IsFinite(line.EndColumn)
                    || (line.StartRow == line.EndRow && line.StartColumn == line.EndColumn))
                {
                    return Task.FromResult(OperationResult.Fail(
                        OperationFailureKind.AlgorithmFailed,
                        PlatformFlowErrorCodes.CreateRoiFailed,
                        "节点 " + request.NodeName + " 的线段 ROI 配置无效。"));
                }

                shape = new LineRoiShape(
                    request.NodeName,
                    line.StartRow,
                    line.StartColumn,
                    line.EndRow,
                    line.EndColumn);
            }
            else if (parameters.RoiType == 5)
            {
                double centerX;
                double centerY;
                if (!TryResolveCenter(request, parameters, out centerX, out centerY))
                {
                    return Task.FromResult(OperationResult.Fail(
                        OperationFailureKind.AlgorithmFailed,
                        PlatformFlowErrorCodes.UpstreamLinkMissing,
                        "节点 " + request.NodeName + " 无法解析中心坐标链接。"));
                }

                if (parameters.Point == null)
                {
                    return Task.FromResult(OperationResult.Fail(
                        OperationFailureKind.AlgorithmFailed,
                        PlatformFlowErrorCodes.CreateRoiFailed,
                        "节点 " + request.NodeName + " 的点 ROI 配置无效。"));
                }

                shape = new PointRoiShape(request.NodeName, centerY, centerX);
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
                centerX = ResolveFallbackCenter(parameters, isXAxis: true);
            }
            else if (!request.DataBus.TryResolveNumber(parameters.CenterXLink, out centerX))
            {
                return false;
            }

            if (PlatformFlowHelpers.IsUnconfiguredLink(parameters.CenterYLink))
            {
                centerY = ResolveFallbackCenter(parameters, isXAxis: false);
            }
            else if (!request.DataBus.TryResolveNumber(parameters.CenterYLink, out centerY))
            {
                return false;
            }

            return PlatformFlowHelpers.IsFinite(centerX) && PlatformFlowHelpers.IsFinite(centerY);
        }

        private static double ResolveFallbackCenter(CreateRoiNodeParams parameters, bool isXAxis)
        {
            if (parameters.RoiType == 1 && parameters.Circle != null)
            {
                return isXAxis ? parameters.Circle.CenterX : parameters.Circle.CenterY;
            }

            if (parameters.RoiType == 3 && parameters.Annulus != null)
            {
                return isXAxis ? parameters.Annulus.CenterX : parameters.Annulus.CenterY;
            }

            if (parameters.RoiType == 5 && parameters.Point != null)
            {
                // 点几何以 Row/Col 存储：X 轴对应列坐标，Y 轴对应行坐标。
                return isXAxis ? parameters.Point.Column : parameters.Point.Row;
            }

            return isXAxis
                ? (parameters.Rectangle2 != null ? parameters.Rectangle2.CenterX : 0.0)
                : (parameters.Rectangle2 != null ? parameters.Rectangle2.CenterY : 0.0);
        }
    }
}
