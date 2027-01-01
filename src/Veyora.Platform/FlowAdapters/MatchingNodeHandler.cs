using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using HalconDotNet;

using Veyora.Core;
using Veyora.Core.Geometry;
using Veyora.Core.Overlay;
using Veyora.Core.Roi;
using Veyora.Flow;
using Veyora.Halcon;

namespace Veyora.Platform.FlowAdapters
{
    /// <summary>
    /// 模板匹配节点适配器：只读借用模型缓存与上游图像，发布 Coord/X/Y/Phi/Score/Scale/Overlays。
    /// </summary>
    public sealed class MatchingNodeHandler : IFlowNodeHandler
    {
        private readonly IMatchingService _matchingService;
        private readonly HalconModelCache _modelCache;
        private readonly string _projectBaseDirectory;

        /// <summary>
        /// 初始化模板匹配节点适配器。
        /// </summary>
        public MatchingNodeHandler(
            IMatchingService matchingService,
            HalconModelCache modelCache,
            string projectBaseDirectory = null)
        {
            _matchingService = matchingService ?? throw new ArgumentNullException(nameof(matchingService));
            _modelCache = modelCache ?? throw new ArgumentNullException(nameof(modelCache));
            _projectBaseDirectory = projectBaseDirectory;
        }

        /// <inheritdoc />
        public string ToolTypeId => ToolTypeIds.Matching;

        /// <inheritdoc />
        public Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Canceled("模板匹配已取消。"));
            }

            OperationResult<MatchingNodeParams> bound = NodeParameterBinder.BindMatching(request.Node, request.Overrides);
            if (!bound.IsSuccess)
            {
                return Task.FromResult(OperationResult.Fail(bound.FailureKind, bound.ErrorCode, bound.Message));
            }

            MatchingNodeParams parameters = bound.Value;
            HImage image;
            if (!PlatformFlowHelpers.TryBorrowImage(request.DataBus, parameters.ImageLink, out image))
            {
                return Task.FromResult(OperationResult.Fail(
                    OperationFailureKind.AlgorithmFailed,
                    PlatformFlowErrorCodes.UpstreamImageMissing,
                    "节点 " + request.NodeName + " 缺少上游输入图像：" + parameters.ImageLink));
            }

            MatchingRoiParams searchRoi = FindSearchRoi(request.NodeName, parameters.Rois);
            if (searchRoi == null)
            {
                return Task.FromResult(OperationResult.Fail(
                    OperationFailureKind.AlgorithmFailed,
                    PlatformFlowErrorCodes.MatchingRoiMissing,
                    "节点 " + request.NodeName + " 缺少搜索区域配置。"));
            }

            string modelPath;
            if (!request.Overrides.TryGetNodeOverride<string>(request.NodeName, "modelPath", out modelPath)
                || string.IsNullOrWhiteSpace(modelPath))
            {
                modelPath = request.Node.ModelPath;
            }

            if (string.IsNullOrWhiteSpace(modelPath))
            {
                return Task.FromResult(OperationResult.Fail(
                    OperationFailureKind.ValidationError,
                    PlatformFlowErrorCodes.MatchingModelMissing,
                    "节点 " + request.NodeName + " 未配置模板文件路径。"));
            }

            string baseDir = PlatformFlowHelpers.ResolveBaseDirectory(request.Overrides, _projectBaseDirectory);
            string fullModelPath = PlatformFlowHelpers.ResolvePath(modelPath, baseDir);
            MatchingModelKind kind = ResolveModelKind(parameters.ModelType);
            var borrowedModel = _modelCache.Rent(fullModelPath, kind);
            if (!borrowedModel.IsSuccess)
            {
                return Task.FromResult(OperationResult.Fail(
                    borrowedModel.FailureKind,
                    PlatformFlowErrorCodes.MatchingModelMissing,
                    "节点 " + request.NodeName + " 加载模板失败：" + borrowedModel.Message));
            }

            OperationResult<MatchingResult> matched;
            using (var lease = borrowedModel.Value)
            {
                bool useLegacyDefaults = true;
                bool overrideLegacyDefaults;
                if (request.Overrides.TryGetNodeOverride<bool>(request.NodeName, "useLegacyLoadedDefaults", out overrideLegacyDefaults))
                {
                    useLegacyDefaults = overrideLegacyDefaults;
                }

                double originPhi = parameters.OriginCoord != null ? parameters.OriginCoord.Phi : 0.0;
                var searchShape = new Rectangle1RoiShape(
                    searchRoi.Name,
                    searchRoi.Row1,
                    searchRoi.Column1,
                    searchRoi.Row2,
                    searchRoi.Column2);

                var findRequest = new MatchingFindRequest(
                    searchShape,
                    originPhi,
                    parameters.MinScore,
                    parameters.MatchCount > 0 ? parameters.MatchCount : 1,
                    parameters.MaxOverlap,
                    parameters.GreedDeg,
                    legacyFourDecimalRounding: true,
                    useLegacyLoadedDefaults: useLegacyDefaults,
                    startDeg: parameters.StartPhiDeg,
                    endDeg: parameters.EndPhiDeg,
                    minScale: parameters.MinScale,
                    maxScale: parameters.MaxScale,
                    levels: parameters.StartLevels);

                matched = _matchingService.FindModel(image, lease.Value, findRequest);
            }

            if (!matched.IsSuccess)
            {
                OperationFailureKind failureKind = matched.FailureKind == OperationFailureKind.ValidationError
                    ? OperationFailureKind.ValidationError
                    : OperationFailureKind.AlgorithmFailed;
                return Task.FromResult(OperationResult.Fail(
                    failureKind,
                    PlatformFlowErrorCodes.MatchingFailed,
                    "节点 " + request.NodeName + " 匹配失败：" + matched.Message));
            }

            MatchingResult value = matched.Value;
            string nodeName = request.RuntimeNodeKey;
            request.DataBus.Set<ImagePosePx>(nodeName, PlatformFlowPorts.Coord, value.MatchedPosePx);
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.X, value.MatchedPosePx.ColumnPx);
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.Y, value.MatchedPosePx.RowPx);
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.Phi, value.MatchedPosePx.AngleRad);
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.Score, value.Score);
            request.DataBus.Set<double>(nodeName, PlatformFlowPorts.Scale, value.Scale);
            request.DataBus.Set<IReadOnlyList<OverlayShapeDescriptor>>(nodeName, PlatformFlowPorts.Overlays, value.Overlays);
            return Task.FromResult(OperationResult.Ok());
        }

        /// <summary>
        /// 按优先顺序选择搜索 ROI：优先 "节点名Search"，其次任意以 Search 结尾的 ROI，最后取首个 ROI；
        /// 列表为空或 null 时返回 null。
        /// </summary>
        public static MatchingRoiParams FindSearchRoi(string nodeName, IReadOnlyList<MatchingRoiParams> rois)
        {
            if (rois == null || rois.Count == 0)
            {
                return null;
            }

            string preferredName = (nodeName ?? string.Empty) + "Search";
            for (int i = 0; i < rois.Count; i++)
            {
                if (string.Equals(rois[i].Name, preferredName, StringComparison.OrdinalIgnoreCase))
                {
                    return rois[i];
                }
            }

            for (int i = 0; i < rois.Count; i++)
            {
                if (rois[i].Name.EndsWith("Search", StringComparison.OrdinalIgnoreCase))
                {
                    return rois[i];
                }
            }

            return rois[0];
        }

        /// <summary>把工程中的模板类型文本映射为算法枚举；空值或未知文本回退形状模板。</summary>
        public static MatchingModelKind ResolveModelKind(string modelType)
        {
            if (!string.IsNullOrWhiteSpace(modelType))
            {
                string trimmed = modelType.Trim();
                if (string.Equals(trimmed, "灰度模板", StringComparison.Ordinal)
                    || string.Equals(trimmed, "NCC", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(trimmed, "Ncc", StringComparison.OrdinalIgnoreCase))
                {
                    return MatchingModelKind.Ncc;
                }
            }

            return MatchingModelKind.Shape;
        }
    }
}
