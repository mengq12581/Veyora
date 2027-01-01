using System;
using System.Threading;
using System.Threading.Tasks;

using HalconDotNet;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Halcon;

namespace Veyora.Platform.FlowAdapters
{
    /// <summary>
    /// 亮度检查节点适配器：发布 Mean/Max/Min/ValidArea/Area/GrayRange，严格对齐迁移工程的端口名。
    /// </summary>
    public sealed class LumaCheckNodeHandler : IFlowNodeHandler
    {
        private readonly ILumaCheckService _lumaService;

        /// <summary>
        /// 初始化亮度检查节点适配器。
        /// </summary>
        public LumaCheckNodeHandler(ILumaCheckService lumaService)
        {
            _lumaService = lumaService ?? throw new ArgumentNullException(nameof(lumaService));
        }

        /// <inheritdoc />
        public string ToolTypeId => ToolTypeIds.LumaCheck;

        /// <inheritdoc />
        public Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Canceled("亮度检查已取消。"));
            }

            OperationResult<LumaCheckNodeParams> bound =
                NodeParameterBinder.BindLumaCheck(request.Node, request.Overrides);
            if (!bound.IsSuccess)
            {
                return Task.FromResult(OperationResult.Fail(bound.FailureKind, bound.ErrorCode, bound.Message));
            }

            LumaCheckNodeParams parameters = bound.Value;
            if (!PlatformFlowHelpers.IsUnconfiguredLink(parameters.ImageLink))
            {
                HImage sourceImage;
                if (!PlatformFlowHelpers.TryBorrowImage(request.DataBus, parameters.ImageLink, out sourceImage))
                {
                    return Task.FromResult(OperationResult.Fail(
                        OperationFailureKind.AlgorithmFailed,
                        PlatformFlowErrorCodes.UpstreamImageMissing,
                        "节点 " + request.NodeName + " 缺少上游源图像：" + parameters.ImageLink));
                }
            }

            string targetLink = PlatformFlowHelpers.IsUnconfiguredLink(parameters.RoiLink)
                ? parameters.ImageLink
                : parameters.RoiLink;
            HImage roiImage;
            if (!PlatformFlowHelpers.TryBorrowImage(request.DataBus, targetLink, out roiImage))
            {
                return Task.FromResult(OperationResult.Fail(
                    OperationFailureKind.AlgorithmFailed,
                    PlatformFlowErrorCodes.UpstreamImageMissing,
                    "节点 " + request.NodeName + " 缺少裁剪区域图像：" + targetLink));
            }

            OperationResult<LumaCheckResult> checkedResult = _lumaService.CheckLuma(
                roiImage,
                new LumaCheckRequest(parameters.MinThreshold, parameters.MaxThreshold));
            if (!checkedResult.IsSuccess)
            {
                return Task.FromResult(OperationResult.Fail(
                    OperationFailureKind.AlgorithmFailed,
                    PlatformFlowErrorCodes.LumaCheckFailed,
                    "节点 " + request.NodeName + " 亮度检查失败：" + checkedResult.Message));
            }

            LumaCheckResult value = checkedResult.Value;
            string nodeName = request.RuntimeNodeKey;
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.Mean, value.MeanGray);
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.Max, value.MaxGray);
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.Min, value.MinGray);
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.ValidArea, value.ValidAreaPx);
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.Area, value.ValidAreaPx);
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.GrayRange, value.GrayRange);
            return Task.FromResult(OperationResult.Ok());
        }
    }
}
