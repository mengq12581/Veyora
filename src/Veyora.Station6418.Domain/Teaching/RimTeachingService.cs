using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using HalconDotNet;

using Veyora.Core;
using Veyora.Core.Geometry;
using Veyora.Core.Roi;
using Veyora.Flow;
using Veyora.Platform.FlowAdapters;
using Veyora.Halcon;
using Veyora.Station6418.Domain.FlowAdapters;
using Veyora.Station6418.Domain.Inspection;

namespace Veyora.Station6418.Domain.Teaching
{
    /// <summary>
    /// 独立只读外圈示教会话：持有按模板修正后的锁前图像副本与测圆参数，
    /// 与运行中流程完全隔离；调用方须在示教结束后释放。
    /// </summary>
    public sealed class RimTeachingSession : IDisposable
    {
        private HalconObjectGuard<HImage> _alignedImage;
        private VisionFrameSnapshot _displayFrame;
        private int _disposed;

        internal RimTeachingSession(
            HalconObjectGuard<HImage> alignedImage,
            VisionFrameSnapshot displayFrame,
            int imageWidthPx,
            int imageHeightPx,
            ImageCirclePx defaultRimCirclePx,
            CircleMeasureInfoParams rimMeasureInfo,
            ImagePosePx matchedDatumPosePx,
            string sourceImagePath)
        {
            _alignedImage = alignedImage ?? throw new ArgumentNullException(nameof(alignedImage));
            _displayFrame = displayFrame ?? throw new ArgumentNullException(nameof(displayFrame));
            ImageWidthPx = imageWidthPx;
            ImageHeightPx = imageHeightPx;
            DefaultRimCirclePx = defaultRimCirclePx;
            RimMeasureInfo = rimMeasureInfo ?? throw new ArgumentNullException(nameof(rimMeasureInfo));
            MatchedDatumPosePx = matchedDatumPosePx;
            SourceImagePath = sourceImagePath ?? string.Empty;
        }

        /// <summary>示教图像宽度（px）。</summary>
        public int ImageWidthPx { get; }

        /// <summary>示教图像高度（px）。</summary>
        public int ImageHeightPx { get; }

        /// <summary>流程默认的初始外圈搜索圆（px）。</summary>
        public ImageCirclePx DefaultRimCirclePx { get; }

        /// <summary>来自锁前外圈测圆节点的只读卡尺测量参数。</summary>
        public CircleMeasureInfoParams RimMeasureInfo { get; }

        /// <summary>模板匹配命中的基准位姿（px/rad）。</summary>
        public ImagePosePx MatchedDatumPosePx { get; }

        /// <summary>源锁前图像完整路径。</summary>
        public string SourceImagePath { get; }

        /// <summary>指示会话是否已释放。</summary>
        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        /// <summary>供画布显示的已展开全图域帧快照。</summary>
        public VisionFrameSnapshot DisplayFrame
        {
            get
            {
                ThrowIfDisposed();
                return Volatile.Read(ref _displayFrame);
            }
        }

        /// <summary>保留原始算法定义域的修正图，仅限示教拟合内部借用。</summary>
        internal HImage AlignedImage
        {
            get
            {
                ThrowIfDisposed();
                HalconObjectGuard<HImage> guard = Volatile.Read(ref _alignedImage);
                if (guard == null || !guard.HasValue)
                {
                    throw new ObjectDisposedException(nameof(RimTeachingSession));
                }

                return guard.Value;
            }
        }

        /// <summary>释放会话持有的修正图与显示帧快照（幂等）。</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            Interlocked.Exchange(ref _displayFrame, null)?.Dispose();
            Interlocked.Exchange(ref _alignedImage, null)?.Dispose();
        }

        private void ThrowIfDisposed()
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                throw new ObjectDisposedException(nameof(RimTeachingSession));
            }
        }
    }

    /// <summary>
    /// 独立只读外圈示教服务契约：只读复用模板，绝不触碰或修改运行中流程。
    /// </summary>
    public interface IRimTeachingService
    {
        /// <summary>
        /// 加载指定锁前标准图，按流程中同源模板匹配 + 位置修正生成示教会话。
        /// </summary>
        Task<OperationResult<RimTeachingSession>> PrepareSessionAsync(
            ProjectFlow<StationData> flow,
            string projectBaseDirectory,
            string preImagePath,
            CancellationToken ct);

        /// <summary>
        /// 在示教修正图坐标系下拟合外圈，并严格校验外圈完整落在图内（右/下边界严格 &lt;）。
        /// </summary>
        OperationResult<TaughtRim> FitRim(
            RimTeachingSession session,
            double centerColumnPx,
            double centerRowPx,
            double searchRadiusPx);
    }

    /// <summary>
    /// 独立只读外圈示教服务实现：零静态状态、只读借用工程配置、单次会话完即释放所有中间 HALCON 句柄。
    /// </summary>
    public sealed class RimTeachingService : IRimTeachingService
    {
        private readonly IHalconImageService _imageService;
        private readonly IMatchingService _matchingService;
        private readonly IPositionCorrectionService _positionService;
        private readonly ICircleMeasurementService _circleService;
        private readonly Func<HImage, string, OperationResult<VisionFrameSnapshot>> _snapshotFactory;

        /// <summary>
        /// 初始化外圈示教服务。
        /// </summary>
        public RimTeachingService(
            IHalconImageService imageService = null,
            IMatchingService matchingService = null,
            IPositionCorrectionService positionService = null,
            ICircleMeasurementService circleService = null,
            Func<HImage, string, OperationResult<VisionFrameSnapshot>> snapshotFactory = null)
        {
            _imageService = imageService ?? new HalconImageService();
            _matchingService = matchingService ?? new MatchingService();
            _positionService = positionService ?? new PositionCorrectionService();
            _circleService = circleService ?? new CircleMeasurementService();
            _snapshotFactory = snapshotFactory
                ?? ((img, name) => VisionFrameSnapshot.CreateOwnedCopy(img, name, normalizeDisplayDomain: true));
        }

        /// <inheritdoc />
        public Task<OperationResult<RimTeachingSession>> PrepareSessionAsync(
            ProjectFlow<StationData> flow,
            string projectBaseDirectory,
            string preImagePath,
            CancellationToken ct)
        {
            // 不向 Task.Run 传 ct，确保取消时稳定返回 OperationResult.Canceled 而非抛出 TaskCanceledException。
            return Task.Run(() => PrepareSessionCore(flow, projectBaseDirectory, preImagePath, ct));
        }

        /// <inheritdoc />
        public OperationResult<TaughtRim> FitRim(
            RimTeachingSession session,
            double centerColumnPx,
            double centerRowPx,
            double searchRadiusPx)
        {
            if (session == null || session.IsDisposed)
            {
                return OperationResult<TaughtRim>.Fail(
                    OperationFailureKind.ValidationError,
                    "TEACH_SESSION_INVALID",
                    "外圈示教会话为空或已释放。");
            }

            OperationResult searchBounds = ValidateRimBounds(
                centerColumnPx,
                centerRowPx,
                searchRadiusPx,
                session.ImageWidthPx,
                session.ImageHeightPx);
            if (!searchBounds.IsSuccess)
            {
                return OperationResult<TaughtRim>.Fail(
                    searchBounds.FailureKind,
                    searchBounds.ErrorCode,
                    searchBounds.Message);
            }

            CircleMeasureInfoParams info = session.RimMeasureInfo;
            var request = new CircleMeasurementRequest(
                new ImageCirclePx(centerRowPx, centerColumnPx, searchRadiusPx),
                info.Length1,
                info.Length2,
                info.Threshold,
                info.PointsOrder,
                legacyFourDecimalRounding: true);

            OperationResult<CircleMeasurementResult> measured = _circleService.MeasureCircle(session.AlignedImage, request);
            if (!measured.IsSuccess || measured.Value == null || !measured.Value.CirclePx.IsValid)
            {
                return OperationResult<TaughtRim>.Fail(
                    OperationFailureKind.AlgorithmFailed,
                    "TEACH_FIT_FAILED",
                    "圆心测量失败，请核对图片和模板：" + measured.Message);
            }

            ImageCirclePx fit = measured.Value.CirclePx;
            OperationResult fitBounds = ValidateRimBounds(
                fit.CenterColumnPx,
                fit.CenterRowPx,
                fit.RadiusPx,
                session.ImageWidthPx,
                session.ImageHeightPx);
            if (!fitBounds.IsSuccess)
            {
                return OperationResult<TaughtRim>.Fail(
                    fitBounds.FailureKind,
                    fitBounds.ErrorCode,
                    fitBounds.Message);
            }

            var rim = new TaughtRim
            {
                CenterColumnPx = fit.CenterColumnPx,
                CenterRowPx = fit.CenterRowPx,
                RadiusPx = fit.RadiusPx,
                ImageWidthPx = session.ImageWidthPx,
                ImageHeightPx = session.ImageHeightPx
            };
            return OperationResult<TaughtRim>.Ok(rim);
        }

        /// <summary>
        /// 校验示教外圈几何参数是否完整落在图内（左/上边界 &gt;=，右/下边界严格 &lt;）。
        /// </summary>
        public static OperationResult ValidateTaughtRim(TaughtRim rim)
        {
            if (rim == null)
            {
                return OperationResult.Fail(
                    OperationFailureKind.ValidationError,
                    "TEACH_RIM_NULL",
                    "示教外圈为空。");
            }

            return ValidateRimBounds(
                rim.CenterColumnPx,
                rim.CenterRowPx,
                rim.RadiusPx,
                rim.ImageWidthPx,
                rim.ImageHeightPx);
        }

        /// <summary>
        /// 校验圆心与半径是否完整落在指定尺寸图内：
        /// <c>radius &gt; 0 &amp;&amp; x &gt;= radius &amp;&amp; y &gt;= radius &amp;&amp; x + radius &lt; width &amp;&amp; y + radius &lt; height</c>。
        /// </summary>
        public static OperationResult ValidateRimBounds(
            double centerColumnPx,
            double centerRowPx,
            double radiusPx,
            int imageWidthPx,
            int imageHeightPx)
        {
            bool valid = PlatformFlowHelpers.IsFinite(centerColumnPx)
                && PlatformFlowHelpers.IsFinite(centerRowPx)
                && PlatformFlowHelpers.IsFinite(radiusPx)
                && imageWidthPx > 0
                && imageHeightPx > 0
                && radiusPx > 0.0
                && centerColumnPx >= radiusPx
                && centerRowPx >= radiusPx
                && centerColumnPx + radiusPx < imageWidthPx
                && centerRowPx + radiusPx < imageHeightPx;

            if (!valid)
            {
                return OperationResult.Fail(
                    OperationFailureKind.ValidationError,
                    "TEACH_RIM_OUT_OF_BOUNDS",
                    "外圈必须完整落在图内");
            }

            return OperationResult.Ok();
        }

        private OperationResult<RimTeachingSession> PrepareSessionCore(
            ProjectFlow<StationData> flow,
            string projectBaseDirectory,
            string preImagePath,
            CancellationToken ct)
        {
            if (ct.IsCancellationRequested)
            {
                return OperationResult<RimTeachingSession>.Canceled("准备外圈示教已取消。");
            }

            if (flow == null || flow.Station == null || flow.Station.Settings == null)
            {
                return OperationResult<RimTeachingSession>.Fail(
                    OperationFailureKind.ValidationError,
                    "TEACH_FLOW_INVALID",
                    "工程缺少工站锁付设置，无法进入外圈示教。");
            }

            string resolvedImagePath;
            string imagePathError;
            if (!PlatformFlowHelpers.TryResolvePath(preImagePath, projectBaseDirectory, out resolvedImagePath, out imagePathError))
            {
                return OperationResult<RimTeachingSession>.Fail(
                    OperationFailureKind.ValidationError,
                    "TEACH_PATH_INVALID",
                    "锁前标准图" + imagePathError);
            }

            if (string.IsNullOrWhiteSpace(resolvedImagePath) || !File.Exists(resolvedImagePath))
            {
                return OperationResult<RimTeachingSession>.Fail(
                    OperationFailureKind.DeviceFault,
                    "TEACH_IMAGE_NOT_FOUND",
                    "未找到锁前图，请选择标准图");
            }

            Dictionary<string, ProjectNode> nodeMap = ScrewJudgeService.BuildUpstreamNodeMap(flow);
            ProjectNode boreNode;
            if (!nodeMap.TryGetValue(flow.Station.Settings.Bore ?? string.Empty, out boreNode))
            {
                return OperationResult<RimTeachingSession>.Fail(
                    OperationFailureKind.ValidationError,
                    "TEACH_BORE_MISSING",
                    "未找到锁前孔节点。");
            }

            string preRimName = ScrewJudgeService.TryFindRimNodeName(nodeMap, boreNode);
            ProjectNode preRimNode;
            if (string.IsNullOrEmpty(preRimName) || !nodeMap.TryGetValue(preRimName, out preRimNode))
            {
                return OperationResult<RimTeachingSession>.Fail(
                    OperationFailureKind.ValidationError,
                    "TEACH_RIM_NODE_MISSING",
                    "未找到锁前外圈测圆节点。");
            }

            OperationResult<MeasureCircleNodeParams> rimBound = NodeParameterBinder.BindMeasureCircle(preRimNode, null);
            if (!rimBound.IsSuccess || rimBound.Value.Circle == null || rimBound.Value.MeasureInfo == null)
            {
                return OperationResult<RimTeachingSession>.Fail(
                    OperationFailureKind.ValidationError,
                    "TEACH_RIM_PARAMS_INVALID",
                    "锁前外圈测圆参数无效。");
            }

            string correctionName;
            string unusedPort;
            ProjectNode correctionNode;
            if (!PlatformFlowHelpers.TrySplitLink(rimBound.Value.ImageLink, out correctionName, out unusedPort)
                || !nodeMap.TryGetValue(correctionName, out correctionNode)
                || correctionNode.ToolTypeId != ToolTypeIds.PositionCorrection)
            {
                return OperationResult<RimTeachingSession>.Fail(
                    OperationFailureKind.ValidationError,
                    "TEACH_CORRECTION_MISSING",
                    "示教需要同源的模板匹配和位置修正");
            }

            OperationResult<PositionCorrectionNodeParams> corrBound =
                NodeParameterBinder.BindPositionCorrection(correctionNode, null);
            if (!corrBound.IsSuccess || corrBound.Value.ReferenceCoord == null)
            {
                return OperationResult<RimTeachingSession>.Fail(
                    OperationFailureKind.ValidationError,
                    "TEACH_CORRECTION_INVALID",
                    "位置修正节点参数无效。");
            }

            string matchingName;
            ProjectNode matchingNode;
            if (!PlatformFlowHelpers.TrySplitLink(corrBound.Value.CoordLink, out matchingName, out unusedPort)
                || !nodeMap.TryGetValue(matchingName, out matchingNode)
                || matchingNode.ToolTypeId != ToolTypeIds.Matching)
            {
                return OperationResult<RimTeachingSession>.Fail(
                    OperationFailureKind.ValidationError,
                    "TEACH_MATCHING_MISSING",
                    "示教需要同源的模板匹配和位置修正");
            }

            OperationResult<MatchingNodeParams> matchBound = NodeParameterBinder.BindMatching(matchingNode, null);
            if (!matchBound.IsSuccess)
            {
                return OperationResult<RimTeachingSession>.Fail(
                    OperationFailureKind.ValidationError,
                    "TEACH_MATCHING_INVALID",
                    "模板匹配节点参数无效。");
            }

            if (!corrBound.Value.UseCoord
                || !corrBound.Value.CorrectImage
                || !string.Equals(matchBound.Value.ImageLink, corrBound.Value.ImageLink, StringComparison.Ordinal))
            {
                return OperationResult<RimTeachingSession>.Fail(
                    OperationFailureKind.ValidationError,
                    "TEACH_SOURCE_MISMATCH",
                    "示教需要同源的模板匹配和位置修正");
            }

            MatchingRoiParams searchRoi = MatchingNodeHandler.FindSearchRoi(matchingNode.Name, matchBound.Value.Rois);
            if (searchRoi == null || string.IsNullOrWhiteSpace(matchingNode.ModelPath))
            {
                return OperationResult<RimTeachingSession>.Fail(
                    OperationFailureKind.ValidationError,
                    "TEACH_MODEL_MISSING",
                    "模板匹配节点缺少搜索区域或模板路径。");
            }

            string fullModelPath;
            string modelPathError;
            if (!PlatformFlowHelpers.TryResolvePath(matchingNode.ModelPath, projectBaseDirectory, out fullModelPath, out modelPathError))
            {
                return OperationResult<RimTeachingSession>.Fail(
                    OperationFailureKind.ValidationError,
                    "TEACH_PATH_INVALID",
                    "模板" + modelPathError);
            }

            MatchingModelKind modelKind = MatchingNodeHandler.ResolveModelKind(matchBound.Value.ModelType);

            if (ct.IsCancellationRequested)
            {
                return OperationResult<RimTeachingSession>.Canceled("准备外圈示教已取消。");
            }

            OperationResult<HalconObjectGuard<HImage>> loadedImage = _imageService.ReadImageFromFile(resolvedImagePath);
            if (!loadedImage.IsSuccess)
            {
                return OperationResult<RimTeachingSession>.Fail(
                    OperationFailureKind.DeviceFault,
                    "TEACH_IMAGE_READ_FAILED",
                    "读取锁前标准图失败：" + loadedImage.Message);
            }

            using (HalconObjectGuard<HImage> rawImage = loadedImage.Value)
            {
                OperationResult<HalconHandleGuard<HHandle>> loadedModel = _matchingService.LoadModel(fullModelPath, modelKind);
                if (!loadedModel.IsSuccess)
                {
                    return OperationResult<RimTeachingSession>.Fail(
                        loadedModel.FailureKind,
                        "TEACH_MODEL_LOAD_FAILED",
                        "加载模板失败：" + loadedModel.Message);
                }

                MatchingResult matchValue;
                using (HalconHandleGuard<HHandle> modelGuard = loadedModel.Value)
                {
                    double originPhi = matchBound.Value.OriginCoord != null ? matchBound.Value.OriginCoord.Phi : 0.0;
                    var searchShape = new Rectangle1RoiShape(
                        searchRoi.Name,
                        searchRoi.Row1,
                        searchRoi.Column1,
                        searchRoi.Row2,
                        searchRoi.Column2);
                    var findRequest = new MatchingFindRequest(
                        searchShape,
                        originPhi,
                        matchBound.Value.MinScore,
                        matchBound.Value.MatchCount > 0 ? matchBound.Value.MatchCount : 1,
                        matchBound.Value.MaxOverlap,
                        matchBound.Value.GreedDeg,
                        legacyFourDecimalRounding: true,
                        useLegacyLoadedDefaults: true);

                    OperationResult<MatchingResult> matched = _matchingService.FindModel(rawImage.Value, modelGuard.Value, findRequest);
                    if (!matched.IsSuccess)
                    {
                        return OperationResult<RimTeachingSession>.Fail(
                            OperationFailureKind.AlgorithmFailed,
                            "TEACH_MATCHING_FAILED",
                            "模板匹配失败，请核对图片和模板：" + matched.Message);
                    }

                    matchValue = matched.Value;
                }

                if (ct.IsCancellationRequested)
                {
                    return OperationResult<RimTeachingSession>.Canceled("准备外圈示教已取消。");
                }

                var referencePose = new ImagePosePx(
                    corrBound.Value.ReferenceCoord.Y,
                    corrBound.Value.ReferenceCoord.X,
                    corrBound.Value.ReferenceCoord.Phi);
                var corrRequest = new PositionCorrectionRequest(
                    referencePose,
                    matchValue.MatchedPosePx,
                    corrBound.Value.MaxOffsetX,
                    corrBound.Value.MaxOffsetY,
                    corrBound.Value.MaxOffsetPhi,
                    correctImage: true);

                OperationResult<PositionCorrectionResult> corrected = _positionService.Correct(rawImage.Value, corrRequest);
                if (!corrected.IsSuccess || corrected.Value.CorrectedImage == null)
                {
                    return OperationResult<RimTeachingSession>.Fail(
                        OperationFailureKind.AlgorithmFailed,
                        "TEACH_CORRECTION_FAILED",
                        "位置修正失败，请核对图片和模板：" + corrected.Message);
                }

                HalconObjectGuard<HImage> alignedGuard = corrected.Value.CorrectedImage;
                VisionFrameSnapshot ownedSnapshot = null;
                bool ownershipTransferred = false;
                try
                {
                    alignedGuard.Value.GetImageSize(out int width, out int height);
                    OperationResult<VisionFrameSnapshot> displaySnapshot = _snapshotFactory(
                        alignedGuard.Value,
                        correctionNode.Name);
                    if (!displaySnapshot.IsSuccess || displaySnapshot.Value == null)
                    {
                        return OperationResult<RimTeachingSession>.Fail(
                            displaySnapshot.FailureKind == OperationFailureKind.None
                                ? OperationFailureKind.AlgorithmFailed
                                : displaySnapshot.FailureKind,
                            string.IsNullOrWhiteSpace(displaySnapshot.ErrorCode)
                                ? "TEACH_SNAPSHOT_FAILED"
                                : displaySnapshot.ErrorCode,
                            displaySnapshot.Message);
                    }

                    ownedSnapshot = displaySnapshot.Value;
                    var defaultRim = new ImageCirclePx(
                        rimBound.Value.Circle.CenterY,
                        rimBound.Value.Circle.CenterX,
                        rimBound.Value.Circle.Radius);

                    var session = new RimTeachingSession(
                        alignedGuard,
                        ownedSnapshot,
                        width,
                        height,
                        defaultRim,
                        rimBound.Value.MeasureInfo,
                        matchValue.MatchedPosePx,
                        resolvedImagePath);
                    ownershipTransferred = true;
                    return OperationResult<RimTeachingSession>.Ok(session);
                }
                catch (Exception ex)
                {
                    return OperationResult<RimTeachingSession>.FromException(
                        ex,
                        "构建外圈示教会话",
                        OperationFailureKind.AlgorithmFailed);
                }
                finally
                {
                    // 仅当会话完整构造成功并接管所有权后跳过释放；任意失败或异常路径确保双句柄零泄漏。
                    if (!ownershipTransferred)
                    {
                        ownedSnapshot?.Dispose();
                        alignedGuard.Dispose();
                    }
                }
            }
        }
    }
}
