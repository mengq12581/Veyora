using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using HalconDotNet;
using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Core.Contracts;
using Veyora.Core.Geometry;
using Veyora.Core.Overlay;
using Veyora.Core.Roi;
using Veyora.Flow;
using Veyora.Platform.FlowAdapters;
using Veyora.Halcon;
using Veyora.Station6418.Domain.Archive;
using Veyora.Station6418.Domain.FlowAdapters;

namespace Veyora.Station6418.Domain.Inspection
{
    /// <summary>
    /// 整件逐孔检测请求（不可变）。
    /// </summary>
    public sealed class PartInspectionRequest
    {
        /// <summary>
        /// 初始化整件检测请求。
        /// </summary>
        public PartInspectionRequest(
            ProjectFlow<StationData> flow,
            string projectBaseDirectory,
            PartRecipe activeRecipe,
            string manifestOverridePath = null,
            bool generatePreviewSnapshots = false,
            string runId = null)
        {
            Flow = flow ?? throw new ArgumentNullException(nameof(flow));
            ProjectBaseDirectory = projectBaseDirectory ?? string.Empty;
            ActiveRecipe = activeRecipe ?? throw new ArgumentNullException(nameof(activeRecipe));
            ManifestOverridePath = manifestOverridePath;
            GeneratePreviewSnapshots = generatePreviewSnapshots;
            RunId = string.IsNullOrWhiteSpace(runId) ? null : runId.Trim();
        }

        public ProjectFlow<StationData> Flow { get; }

        /// <summary>用于解析 models/*.shm 与相对图像路径的工程基准目录。</summary>
        public string ProjectBaseDirectory { get; }

        public PartRecipe ActiveRecipe { get; }

        /// <summary>可选覆盖清单路径；为空时使用配方中的 Manifest。</summary>
        public string ManifestOverridePath { get; }

        /// <summary>是否为每孔生成归档/UI 预览快照（每孔回调结束后自动释放）。</summary>
        public bool GeneratePreviewSnapshots { get; }

        /// <summary>可选外部统一轮次标识（如由归档服务预先生成）；为空时由编排器自动生成。</summary>
        public string RunId { get; }
    }

    /// <summary>
    /// 单孔检测请求（用于无配方的单孔运行或 Demo 逐行回放）。
    /// </summary>
    public sealed class SingleHoleInspectionRequest
    {
        /// <summary>
        /// 初始化单孔检测请求。
        /// </summary>
        public SingleHoleInspectionRequest(
            ProjectFlow<StationData> flow,
            string projectBaseDirectory,
            string holeKey,
            string preImagePath,
            string postImagePath,
            ScrewColor targetColor,
            string requestId = null,
            PartRecipe recipe = null,
            HolePoint point = null,
            bool generatePreviewSnapshots = false)
        {
            Flow = flow ?? throw new ArgumentNullException(nameof(flow));
            ProjectBaseDirectory = projectBaseDirectory ?? string.Empty;
            HoleKey = holeKey ?? string.Empty;
            PreImagePath = preImagePath ?? string.Empty;
            PostImagePath = postImagePath ?? string.Empty;
            TargetColor = targetColor;
            RequestId = requestId;
            Recipe = recipe;
            Point = point;
            GeneratePreviewSnapshots = generatePreviewSnapshots;
        }

        public ProjectFlow<StationData> Flow { get; }

        public string ProjectBaseDirectory { get; }

        public string HoleKey { get; }

        public string PreImagePath { get; }

        public string PostImagePath { get; }

        public ScrewColor TargetColor { get; }

        public string RequestId { get; }

        public PartRecipe Recipe { get; }

        public HolePoint Point { get; }

        public bool GeneratePreviewSnapshots { get; }
    }

    /// <summary>
    /// 逐孔进度回调载荷；快照句柄仅在本次回调期间有效，回调返回后由编排器统一释放。
    /// </summary>
    public sealed class HoleProgressEvent
    {
        /// <summary>
        /// 初始化逐孔进度事件。
        /// </summary>
        public HoleProgressEvent(
            bool isCompleted,
            int holeIndex,
            int totalHoles,
            string carrierId,
            string partSerial,
            HoleInspectionResult result,
            VisionFrameSnapshot preRawSnapshot,
            VisionFrameSnapshot postRawSnapshot,
            VisionFrameSnapshot preAnnotatedSnapshot,
            VisionFrameSnapshot postAnnotatedSnapshot,
            string runId = "")
        {
            IsCompleted = isCompleted;
            HoleIndex = holeIndex;
            TotalHoles = totalHoles;
            CarrierId = carrierId ?? string.Empty;
            PartSerial = partSerial ?? string.Empty;
            RunId = runId ?? string.Empty;
            Result = result;
            PreRawSnapshot = preRawSnapshot;
            PostRawSnapshot = postRawSnapshot;
            PreAnnotatedSnapshot = preAnnotatedSnapshot;
            PostAnnotatedSnapshot = postAnnotatedSnapshot;
        }

        public bool IsCompleted { get; }

        public int HoleIndex { get; }

        public int TotalHoles { get; }

        public string CarrierId { get; }

        public string PartSerial { get; }

        /// <summary>本次整件检测的轮次唯一标识（与归档写入器 RunId 统一）。</summary>
        public string RunId { get; }

        public HoleInspectionResult Result { get; }

        public VisionFrameSnapshot PreRawSnapshot { get; }

        public VisionFrameSnapshot PostRawSnapshot { get; }

        public VisionFrameSnapshot PreAnnotatedSnapshot { get; }

        public VisionFrameSnapshot PostAnnotatedSnapshot { get; }
    }

    /// <summary>
    /// 整件检测汇总结果（不可变）。
    /// </summary>
    public sealed class PartInspectionResult
    {
        /// <summary>
        /// 初始化整件检测结果。
        /// </summary>
        public PartInspectionResult(
            string runId,
            string productLabel,
            string carrierId,
            string partSerial,
            bool isPass,
            string failedHoleKeys,
            string summary,
            double totalElapsedMs,
            IReadOnlyList<HoleInspectionResult> holes)
        {
            RunId = runId ?? string.Empty;
            ProductLabel = productLabel ?? string.Empty;
            CarrierId = carrierId ?? string.Empty;
            PartSerial = partSerial ?? string.Empty;
            IsPass = isPass;
            FailedHoleKeys = failedHoleKeys ?? string.Empty;
            Summary = summary ?? string.Empty;
            TotalElapsedMs = totalElapsedMs;
            Holes = holes ?? new ReadOnlyCollection<HoleInspectionResult>(new List<HoleInspectionResult>());
        }

        public string RunId { get; }

        public string ProductLabel { get; }

        public string CarrierId { get; }

        public string PartSerial { get; }

        public bool IsPass { get; }

        public string FailedHoleKeys { get; }

        public string Summary { get; }

        public double TotalElapsedMs { get; }

        public IReadOnlyList<HoleInspectionResult> Holes { get; }
    }

    /// <summary>
    /// 6418 逐孔检测编排器契约：全程通过只读 <see cref="FlowRunOverrides"/> 驱动流水线，严禁篡改流程定义。
    /// </summary>
    public interface IPartInspectionOrchestrator
    {
        /// <summary>
        /// 执行整件（含双件 54 孔载具的左/右单件）逐孔检测，每轮独立隔离内存态与非托管资源。
        /// </summary>
        Task<OperationResult<PartInspectionResult>> InspectPartAsync(
            PartInspectionRequest request,
            Func<HoleProgressEvent, CancellationToken, Task> onHoleProgressAsync,
            CancellationToken ct);

        /// <summary>
        /// 执行单孔检测（适用于单图演示或无配方调试），可选复用调用方持有的模板缓存。
        /// </summary>
        Task<OperationResult<HoleInspectionResult>> InspectSingleHoleAsync(
            SingleHoleInspectionRequest request,
            HalconModelCache sharedModelCache = null,
            CancellationToken ct = default(CancellationToken));
    }

    /// <summary>
    /// 6418 逐孔检测编排器实现：零静态状态、严格按 (CarrierId, PartSerial, RunId) 隔离，
    /// 每孔结束即刻释放临时 <see cref="VisionFrameSnapshot"/> 与总线接管图像。
    /// </summary>
    public sealed class PartInspectionOrchestrator : IPartInspectionOrchestrator
    {
        private static readonly HashSet<string> AllowedOfflineKinds = new HashSet<string>(StringComparer.Ordinal)
        {
            ToolTypeIds.Camera,
            ToolTypeIds.Matching,
            ToolTypeIds.PositionCorrection,
            ToolTypeIds.MeasureCircle,
            ToolTypeIds.BuildPp,
            ToolTypeIds.CreateROI,
            ToolTypeIds.LumaCheck,
            ToolTypeIds.Condition,
            Station6418ToolIds.ScrewResult
        };

        private readonly StationFlowDependencies _dependencies;
        private readonly IScrewJudgeService _judgeService;
        private readonly ICircleMeasurementService _circleService;
        private readonly Func<HImage, string, IReadOnlyList<OverlayShapeDescriptor>, bool, OperationResult<VisionFrameSnapshot>> _snapshotFactory;
        private readonly IVeyoraLogger _logger;
        private readonly IClock _clock;

        /// <summary>
        /// 初始化逐孔检测编排器。
        /// </summary>
        public PartInspectionOrchestrator(
            StationFlowDependencies dependencies = null,
            IVeyoraLogger logger = null,
            IClock clock = null)
        {
            _dependencies = dependencies ?? new StationFlowDependencies();
            _clock = clock ?? SystemClock.Instance;
            _judgeService = _dependencies.ScrewJudgeService ?? new ScrewJudgeService(_clock);
            _circleService = _dependencies.CircleMeasurementService ?? new CircleMeasurementService();
            _snapshotFactory = _dependencies.SnapshotFactory ?? DefaultCreateSnapshot;
            _logger = logger ?? NullVeyoraLogger.Instance;
        }

        /// <inheritdoc />
        public async Task<OperationResult<PartInspectionResult>> InspectPartAsync(
            PartInspectionRequest request,
            Func<HoleProgressEvent, CancellationToken, Task> onHoleProgressAsync,
            CancellationToken ct)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            if (ct.IsCancellationRequested)
            {
                return OperationResult<PartInspectionResult>.Canceled("检测停止");
            }

            Stopwatch totalWatch = Stopwatch.StartNew();
            OperationResult<OfflineChainLayout> layoutResult = ValidateAndInspectOfflineChain(request.Flow);
            if (!layoutResult.IsSuccess)
            {
                return OperationResult<PartInspectionResult>.Fail(
                    layoutResult.FailureKind,
                    layoutResult.ErrorCode,
                    layoutResult.Message);
            }

            OfflineChainLayout layout = layoutResult.Value;
            PartRecipe recipe = request.ActiveRecipe;
            ScrewSettings settings = request.Flow.Station.Settings;

            // 先校验配方默认阈值与全部孔位阈值，任何无效配置在采图前即刻拒绝。
            OperationResult<EffectiveLimitsSnapshot> recipeCheck = _judgeService.ResolveAndValidateLimits(
                settings,
                layout.Defaults.PreLimitPx,
                layout.Defaults.PostLimitPx,
                layout.Defaults.SilverLower,
                layout.Defaults.GlareUpper,
                layout.Defaults.BoreSearchRadiusPx,
                recipe,
                point: null);
            if (!recipeCheck.IsSuccess)
            {
                return OperationResult<PartInspectionResult>.Fail(
                    recipeCheck.FailureKind,
                    recipeCheck.ErrorCode,
                    recipeCheck.Message);
            }

            string rawManifestPath = !string.IsNullOrWhiteSpace(request.ManifestOverridePath)
                ? request.ManifestOverridePath
                : recipe.Manifest;
            string resolvedManifestPath;
            string manifestPathError;
            if (!PlatformFlowHelpers.TryResolvePath(rawManifestPath, request.ProjectBaseDirectory, out resolvedManifestPath, out manifestPathError))
            {
                return OperationResult<PartInspectionResult>.Fail(
                    OperationFailureKind.ValidationError,
                    "MANIFEST_PATH_INVALID",
                    manifestPathError);
            }

            OperationResult<LoadedPartManifest> manifestResult = PartManifestLoader.Load(recipe, resolvedManifestPath, ct);
            if (!manifestResult.IsSuccess)
            {
                return OperationResult<PartInspectionResult>.Fail(
                    manifestResult.FailureKind,
                    manifestResult.ErrorCode,
                    manifestResult.Message);
            }

            LoadedPartManifest manifest = manifestResult.Value;
            var resolvedLimitsByIndex = new EffectiveLimitsSnapshot[manifest.Entries.Count];
            for (int i = 0; i < manifest.Entries.Count; i++)
            {
                PartManifestEntry entry = manifest.Entries[i];
                OperationResult<EffectiveLimitsSnapshot> pointLimits = _judgeService.ResolveAndValidateLimits(
                    settings,
                    layout.Defaults.PreLimitPx,
                    layout.Defaults.PostLimitPx,
                    layout.Defaults.SilverLower,
                    layout.Defaults.GlareUpper,
                    layout.Defaults.BoreSearchRadiusPx,
                    recipe,
                    entry.Point);
                if (!pointLimits.IsSuccess)
                {
                    return OperationResult<PartInspectionResult>.Fail(
                        pointLimits.FailureKind,
                        pointLimits.ErrorCode,
                        entry.HoleKey + " 偏移上限无效：" + pointLimits.Message);
                }

                resolvedLimitsByIndex[i] = pointLimits.Value;
            }

            string runId = string.IsNullOrWhiteSpace(request.RunId)
                ? Guid.NewGuid().ToString("N")
                : request.RunId;
            if (!TraceArchivePaths.IsSafeRunId(runId))
            {
                return OperationResult<PartInspectionResult>.Fail(
                    OperationFailureKind.ValidationError,
                    "ORCH_INVALID_RUN_ID",
                    "轮次标识包含非法字符：" + runId);
            }

            string productLabel = recipe.ProductName + " · " + recipe.Version;
            var holeResults = new List<HoleInspectionResult>(manifest.Entries.Count);

            // 每件独立创建并释放模型缓存与流程执行器，彻底隔离双件 54 孔的左件与右件状态。
            using (var modelCache = new HalconModelCache())
            {
                FlowNodeHandlerRegistry registry = StationFlowRegistry.Create(
                    modelCache,
                    request.ProjectBaseDirectory,
                    _dependencies);

                using (var executor = new FlowExecutor(registry, _logger, _clock))
                {
                    for (int i = 0; i < manifest.Entries.Count; i++)
                    {
                        if (ct.IsCancellationRequested)
                        {
                            return OperationResult<PartInspectionResult>.Canceled("检测停止");
                        }

                        PartManifestEntry entry = manifest.Entries[i];
                        EffectiveLimitsSnapshot limits = resolvedLimitsByIndex[i];

                        if (onHoleProgressAsync != null)
                        {
                            var startedEvent = new HoleProgressEvent(
                                isCompleted: false,
                                holeIndex: i,
                                totalHoles: manifest.Entries.Count,
                                carrierId: manifest.CarrierId,
                                partSerial: manifest.PartSerial,
                                result: null,
                                preRawSnapshot: null,
                                postRawSnapshot: null,
                                preAnnotatedSnapshot: null,
                                postAnnotatedSnapshot: null,
                                runId: runId);
                            await onHoleProgressAsync(startedEvent, ct).ConfigureAwait(false);
                        }

                        HoleInspectionResult holeResult;
                        VisionFrameSnapshot preRaw = null;
                        VisionFrameSnapshot postRaw = null;
                        VisionFrameSnapshot preAnnotated = null;
                        VisionFrameSnapshot postAnnotated = null;

                        try
                        {
                            if (string.IsNullOrEmpty(entry.RequestId))
                            {
                                holeResult = BuildSkippedHole(entry, limits, "缺少请求");
                            }
                            else if (!File.Exists(entry.PreImagePath) || !File.Exists(entry.PostImagePath))
                            {
                                holeResult = BuildSkippedHole(entry, limits, "缺少图像");
                            }
                            else
                            {
                                OperationResult<HoleInspectionResult> singleResult = await ExecuteSingleHoleCoreAsync(
                                    executor,
                                    request.Flow,
                                    layout,
                                    request.ProjectBaseDirectory,
                                    entry.HoleKey,
                                    entry.RequestId,
                                    entry.PreImagePath,
                                    entry.PostImagePath,
                                    limits,
                                    entry.Point.Rim,
                                    runId + "_" + i,
                                    ct).ConfigureAwait(false);

                                if (singleResult.FailureKind == OperationFailureKind.UserCanceled)
                                {
                                    return OperationResult<PartInspectionResult>.Canceled(singleResult.Message);
                                }

                                if (singleResult.Value == null)
                                {
                                    return OperationResult<PartInspectionResult>.Fail(
                                        singleResult.FailureKind,
                                        singleResult.ErrorCode,
                                        singleResult.Message);
                                }

                                holeResult = singleResult.Value;

                                if (request.GeneratePreviewSnapshots)
                                {
                                    OperationResult snapshotResult = CreateHoleSnapshots(
                                        executor.DataBus,
                                        layout,
                                        holeResult,
                                        out preRaw,
                                        out postRaw,
                                        out preAnnotated,
                                        out postAnnotated);
                                    if (!snapshotResult.IsSuccess)
                                    {
                                        return OperationResult<PartInspectionResult>.Fail(
                                            snapshotResult.FailureKind,
                                            snapshotResult.ErrorCode,
                                            entry.HoleKey + " 生成预览/归档快照失败：" + snapshotResult.Message);
                                    }
                                }
                            }

                            holeResults.Add(holeResult);

                            if (onHoleProgressAsync != null)
                            {
                                var completedEvent = new HoleProgressEvent(
                                    isCompleted: true,
                                    holeIndex: i,
                                    totalHoles: manifest.Entries.Count,
                                    carrierId: manifest.CarrierId,
                                    partSerial: manifest.PartSerial,
                                    result: holeResult,
                                    preRawSnapshot: preRaw,
                                    postRawSnapshot: postRaw,
                                    preAnnotatedSnapshot: preAnnotated,
                                    postAnnotatedSnapshot: postAnnotated,
                                    runId: runId);
                                await onHoleProgressAsync(completedEvent, ct).ConfigureAwait(false);
                            }
                        }
                        finally
                        {
                            DisposeSnapshotQuietly(preRaw);
                            DisposeSnapshotQuietly(postRaw);
                            DisposeSnapshotQuietly(preAnnotated);
                            DisposeSnapshotQuietly(postAnnotated);
                            // 每孔收尾立即清空数据总线，保证临时 HImage 守卫不跨孔累积。
                            executor.DataBus.ResetCycle();
                        }
                    }
                }
            }

            totalWatch.Stop();
            int passCount = holeResults.Count(h => h.IsPass);
            bool allPass = holeResults.Count > 0 && passCount == holeResults.Count;
            string failedKeys = string.Join(", ", holeResults.Where(h => !h.IsPass).Select(h => h.HoleKey));
            string summary = productLabel + "   " + manifest.CarrierId + "  " + manifest.PartSerial
                + "   " + (allPass ? "OK" : "NG")
                + "   合格 " + passCount + " / " + holeResults.Count + "   "
                + (allPass ? string.Empty : "未通过 " + failedKeys);

            var partResult = new PartInspectionResult(
                runId,
                productLabel,
                manifest.CarrierId,
                manifest.PartSerial,
                allPass,
                failedKeys,
                summary,
                totalWatch.Elapsed.TotalMilliseconds,
                new ReadOnlyCollection<HoleInspectionResult>(holeResults));

            return OperationResult<PartInspectionResult>.Ok(partResult, summary);
        }

        /// <inheritdoc />
        public async Task<OperationResult<HoleInspectionResult>> InspectSingleHoleAsync(
            SingleHoleInspectionRequest request,
            HalconModelCache sharedModelCache = null,
            CancellationToken ct = default(CancellationToken))
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            if (ct.IsCancellationRequested)
            {
                return OperationResult<HoleInspectionResult>.Canceled("检测停止");
            }

            OperationResult<OfflineChainLayout> layoutResult = ValidateAndInspectOfflineChain(request.Flow);
            if (!layoutResult.IsSuccess)
            {
                return OperationResult<HoleInspectionResult>.Fail(
                    layoutResult.FailureKind,
                    layoutResult.ErrorCode,
                    layoutResult.Message);
            }

            if (request.Point != null && request.Point.Rim != null)
            {
                OperationResult rimValid = Teaching.RimTeachingService.ValidateTaughtRim(request.Point.Rim);
                if (!rimValid.IsSuccess)
                {
                    return OperationResult<HoleInspectionResult>.Fail(
                        rimValid.FailureKind,
                        rimValid.ErrorCode,
                        rimValid.Message);
                }
            }

            OfflineChainLayout layout = layoutResult.Value;
            HolePoint effectivePoint = request.Point ?? new HolePoint
            {
                Face = "S",
                Hole = string.IsNullOrWhiteSpace(request.HoleKey) ? "01" : request.HoleKey,
                Color = request.TargetColor
            };

            OperationResult<EffectiveLimitsSnapshot> limitsResult = _judgeService.ResolveAndValidateLimits(
                request.Flow.Station.Settings,
                layout.Defaults.PreLimitPx,
                layout.Defaults.PostLimitPx,
                layout.Defaults.SilverLower,
                layout.Defaults.GlareUpper,
                layout.Defaults.BoreSearchRadiusPx,
                request.Recipe,
                effectivePoint);
            if (!limitsResult.IsSuccess)
            {
                return OperationResult<HoleInspectionResult>.Fail(
                    limitsResult.FailureKind,
                    limitsResult.ErrorCode,
                    limitsResult.Message);
            }

            // 若显式传入 TargetColor 与 point 不一致，以请求的 TargetColor 为准。
            EffectiveLimitsSnapshot limits = limitsResult.Value.TargetColor == request.TargetColor
                ? limitsResult.Value
                : new EffectiveLimitsSnapshot(
                    limitsResult.Value.PreOffsetLimitPx,
                    limitsResult.Value.PostOffsetLimitPx,
                    limitsResult.Value.BlackMeanUpperLimit,
                    limitsResult.Value.SilverMeanLowerLimit,
                    limitsResult.Value.GlareMaxLowerLimit,
                    limitsResult.Value.EmptyHoleRadiusTolerancePx,
                    request.TargetColor);

            HalconModelCache ownedCache = null;
            try
            {
                HalconModelCache cache = sharedModelCache;
                if (cache == null)
                {
                    ownedCache = new HalconModelCache();
                    cache = ownedCache;
                }

                FlowNodeHandlerRegistry registry = StationFlowRegistry.Create(
                    cache,
                    request.ProjectBaseDirectory,
                    _dependencies);

                using (var executor = new FlowExecutor(registry, _logger, _clock))
                {
                    try
                    {
                        return await ExecuteSingleHoleCoreAsync(
                            executor,
                            request.Flow,
                            layout,
                            request.ProjectBaseDirectory,
                            request.HoleKey,
                            request.RequestId,
                            request.PreImagePath,
                            request.PostImagePath,
                            limits,
                            request.Point != null ? request.Point.Rim : null,
                            Guid.NewGuid().ToString("N"),
                            ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        executor.DataBus.ResetCycle();
                    }
                }
            }
            finally
            {
                ownedCache?.Dispose();
            }
        }

        private async Task<OperationResult<HoleInspectionResult>> ExecuteSingleHoleCoreAsync(
            FlowExecutor executor,
            ProjectFlow<StationData> flow,
            OfflineChainLayout layout,
            string projectBaseDirectory,
            string holeKey,
            string requestId,
            string preImagePath,
            string postImagePath,
            EffectiveLimitsSnapshot limits,
            TaughtRim taughtRim,
            string sessionId,
            CancellationToken ct)
        {
            FlowRunOverrides overrides = BuildHoleOverrides(
                layout,
                projectBaseDirectory,
                preImagePath,
                postImagePath,
                limits,
                taughtRim);

            var options = new FlowExecutionOptions(
                NodeFailurePolicy.ContinueAlgorithmFailureForJudge,
                overrides,
                sessionId);

            OperationResult<FlowRunReport> flowRun = await executor.ExecuteFlowAsync(flow, options, ct).ConfigureAwait(false);
            if (flowRun.FailureKind == OperationFailureKind.UserCanceled)
            {
                return OperationResult<HoleInspectionResult>.Canceled(flowRun.Message);
            }

            // 遵守 Slice 1C 约束 #3：启动前取消、总线重置失败、DeviceFault 或 ValidationError 时立即向上传播。
            if (flowRun.Value == null
                || flowRun.FailureKind == OperationFailureKind.DeviceFault
                || flowRun.FailureKind == OperationFailureKind.ValidationError)
            {
                return OperationResult<HoleInspectionResult>.Fail(
                    flowRun.FailureKind == OperationFailureKind.None ? OperationFailureKind.DeviceFault : flowRun.FailureKind,
                    string.IsNullOrWhiteSpace(flowRun.ErrorCode) ? "FLOW_RUN_ABORTED" : flowRun.ErrorCode,
                    flowRun.Message);
            }

            var evalInput = new SingleHoleEvaluationInput(
                flow,
                flowRun.Value,
                executor.DataBus,
                overrides,
                holeKey,
                requestId,
                preImagePath,
                postImagePath,
                limits.TargetColor,
                limits,
                _clock.UtcNow);

            OperationResult<HoleInspectionResult> evaluated = _judgeService.EvaluateSingleHole(
                evalInput,
                () => ScrewJudgeService.RunEmptyHoleRecheckFromBus(flow, executor.DataBus, overrides, _circleService));

            if (evaluated.Value != null)
            {
                ScrewResultNodeHandler.PublishToBus(executor.DataBus, layout.ScrewResultNodeName, evaluated.Value);
            }

            return evaluated;
        }

        private static FlowRunOverrides BuildHoleOverrides(
            OfflineChainLayout layout,
            string projectBaseDirectory,
            string preImagePath,
            string postImagePath,
            EffectiveLimitsSnapshot limits,
            TaughtRim taughtRim)
        {
            var nodeOverrides = new Dictionary<string, IReadOnlyDictionary<string, object>>(StringComparer.Ordinal);

            nodeOverrides[layout.PreCameraNodeName] = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["mImagePath"] = preImagePath
            };
            nodeOverrides[layout.PostCameraNodeName] = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["mImagePath"] = postImagePath
            };

            // 遵守 Slice 1C 约束 #1：直接传入原始 IEEE 754 double，严禁经格式化文本中转。
            nodeOverrides[layout.GeometryNodeName] = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["mFuncData1"] = limits.PreOffsetLimitPx,
                ["mFuncData2"] = limits.PostOffsetLimitPx
            };
            nodeOverrides[layout.SilverNodeName] = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["mFuncData1"] = limits.SilverMeanLowerLimit,
                ["mFuncData2"] = limits.GlareMaxLowerLimit
            };

            if (taughtRim != null)
            {
                var rimCircle = new JObject
                {
                    ["CenterX"] = taughtRim.CenterColumnPx,
                    ["CenterY"] = taughtRim.CenterRowPx,
                    ["Radius"] = taughtRim.RadiusPx
                };

                if (!string.IsNullOrEmpty(layout.PreRimNodeName))
                {
                    nodeOverrides[layout.PreRimNodeName] = new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        ["mIntCircle"] = rimCircle.DeepClone(),
                        ["ExpectedWidth"] = taughtRim.ImageWidthPx,
                        ["ExpectedHeight"] = taughtRim.ImageHeightPx
                    };
                }

                if (!string.IsNullOrEmpty(layout.PostRimNodeName))
                {
                    nodeOverrides[layout.PostRimNodeName] = new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        ["mIntCircle"] = rimCircle.DeepClone(),
                        ["ExpectedWidth"] = taughtRim.ImageWidthPx,
                        ["ExpectedHeight"] = taughtRim.ImageHeightPx
                    };
                }
            }

            var ambient = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                [PlatformAmbientKeys.ProjectBaseDirectory] = projectBaseDirectory ?? string.Empty,
                [StationAmbientKeys.SkipInlineScrewResult] = true,
                [StationAmbientKeys.TargetColor] = limits.TargetColor,
                [StationAmbientKeys.AppliedLimits] = limits
            };

            return new FlowRunOverrides(nodeOverrides, ambient);
        }

        private HoleInspectionResult BuildSkippedHole(
            PartManifestEntry entry,
            EffectiveLimitsSnapshot limits,
            string detail)
        {
            return new HoleInspectionResult(
                entry.HoleKey,
                entry.RequestId,
                entry.Point.Color,
                entry.PreImagePath,
                entry.PostImagePath,
                StageCodes.Skip,
                StageCodes.Skip,
                isPass: false,
                detail: detail,
                preRimCirclePx: null,
                boreCirclePx: null,
                postRimCirclePx: null,
                headCirclePx: null,
                holeDistancePx: null,
                holeDeltaXPx: null,
                holeDeltaYPx: null,
                headDistancePx: null,
                headDeltaXPx: null,
                headDeltaYPx: null,
                lumaMean: null,
                lumaMax: null,
                lumaValidAreaPx: null,
                appliedLimits: limits,
                inspectedAtUtc: _clock.UtcNow);
        }

        private OperationResult CreateHoleSnapshots(
            TypedDataBus bus,
            OfflineChainLayout layout,
            HoleInspectionResult holeResult,
            out VisionFrameSnapshot preRaw,
            out VisionFrameSnapshot postRaw,
            out VisionFrameSnapshot preAnnotated,
            out VisionFrameSnapshot postAnnotated)
        {
            preRaw = null;
            postRaw = null;
            preAnnotated = null;
            postAnnotated = null;

            HImage preCameraImage;
            if (!PlatformFlowHelpers.TryBorrowImage(bus, layout.PreCameraNodeName + ":" + PlatformFlowPorts.Image, out preCameraImage))
            {
                return OperationResult.Fail(
                    OperationFailureKind.AlgorithmFailed,
                    "SNAPSHOT_PRE_IMAGE_MISSING",
                    "未找到锁前相机图像，无法生成预览或归档快照。");
            }

            OperationResult<VisionFrameSnapshot> preRawCopy = _snapshotFactory(
                preCameraImage,
                layout.PreCameraNodeName,
                null,
                true);
            if (!preRawCopy.IsSuccess || preRawCopy.Value == null)
            {
                return OperationResult.Fail(
                    preRawCopy.FailureKind == OperationFailureKind.None ? OperationFailureKind.AlgorithmFailed : preRawCopy.FailureKind,
                    string.IsNullOrWhiteSpace(preRawCopy.ErrorCode) ? "SNAPSHOT_CREATE_FAILED" : preRawCopy.ErrorCode,
                    "创建锁前原图快照失败：" + preRawCopy.Message);
            }

            preRaw = preRawCopy.Value;

            HImage preDisplaySource;
            if (!PlatformFlowHelpers.TryBorrowImage(bus, layout.BoreImageLink, out preDisplaySource))
            {
                preDisplaySource = preCameraImage;
            }

            var preOverlays = new List<OverlayShapeDescriptor>();
            if (holeResult.BoreCirclePx.HasValue && holeResult.BoreCirclePx.Value.IsValid)
            {
                ImageCirclePx c = holeResult.BoreCirclePx.Value;
                preOverlays.Add(new OverlayShapeDescriptor(
                    OverlayLayer.ResultContour,
                    string.Equals(holeResult.BeforeStatus, StageCodes.Ok, StringComparison.Ordinal) ? "#00FF7F" : "#FF4500",
                    2.0,
                    new CircleRoiShape("bore", c.CenterRowPx, c.CenterColumnPx, c.RadiusPx)));
            }

            OperationResult<VisionFrameSnapshot> preAnnCopy = _snapshotFactory(
                preDisplaySource,
                layout.BoreNodeName,
                preOverlays,
                true);
            if (!preAnnCopy.IsSuccess || preAnnCopy.Value == null)
            {
                return OperationResult.Fail(
                    preAnnCopy.FailureKind == OperationFailureKind.None ? OperationFailureKind.AlgorithmFailed : preAnnCopy.FailureKind,
                    string.IsNullOrWhiteSpace(preAnnCopy.ErrorCode) ? "SNAPSHOT_CREATE_FAILED" : preAnnCopy.ErrorCode,
                    "创建锁前标注快照失败：" + preAnnCopy.Message);
            }

            preAnnotated = preAnnCopy.Value;

            // 锁后跳过（如 NO_DATUM / NO_HOLE）时不生成锁后快照，确保归档文件数 = stages*2 + 1。
            if (string.Equals(holeResult.AfterStatus, StageCodes.Skip, StringComparison.Ordinal))
            {
                return OperationResult.Ok();
            }

            HImage postCameraImage;
            if (!PlatformFlowHelpers.TryBorrowImage(bus, layout.PostCameraNodeName + ":" + PlatformFlowPorts.Image, out postCameraImage))
            {
                return OperationResult.Fail(
                    OperationFailureKind.AlgorithmFailed,
                    "SNAPSHOT_POST_IMAGE_MISSING",
                    "未找到锁后相机图像，无法生成预览或归档快照。");
            }

            OperationResult<VisionFrameSnapshot> postRawCopy = _snapshotFactory(
                postCameraImage,
                layout.PostCameraNodeName,
                null,
                true);
            if (!postRawCopy.IsSuccess || postRawCopy.Value == null)
            {
                return OperationResult.Fail(
                    postRawCopy.FailureKind == OperationFailureKind.None ? OperationFailureKind.AlgorithmFailed : postRawCopy.FailureKind,
                    string.IsNullOrWhiteSpace(postRawCopy.ErrorCode) ? "SNAPSHOT_CREATE_FAILED" : postRawCopy.ErrorCode,
                    "创建锁后原图快照失败：" + postRawCopy.Message);
            }

            postRaw = postRawCopy.Value;

            HImage postDisplaySource;
            if (!PlatformFlowHelpers.TryBorrowImage(bus, layout.HeadImageLink, out postDisplaySource))
            {
                postDisplaySource = postCameraImage;
            }

            var postOverlays = new List<OverlayShapeDescriptor>();
            if (holeResult.HeadCirclePx.HasValue && holeResult.HeadCirclePx.Value.IsValid)
            {
                ImageCirclePx c = holeResult.HeadCirclePx.Value;
                postOverlays.Add(new OverlayShapeDescriptor(
                    OverlayLayer.ResultContour,
                    string.Equals(holeResult.AfterStatus, StageCodes.Ok, StringComparison.Ordinal) ? "#00FF7F" : "#FF4500",
                    2.0,
                    new CircleRoiShape("head", c.CenterRowPx, c.CenterColumnPx, c.RadiusPx)));
            }

            OperationResult<VisionFrameSnapshot> postAnnCopy = _snapshotFactory(
                postDisplaySource,
                layout.HeadNodeName,
                postOverlays,
                true);
            if (!postAnnCopy.IsSuccess || postAnnCopy.Value == null)
            {
                return OperationResult.Fail(
                    postAnnCopy.FailureKind == OperationFailureKind.None ? OperationFailureKind.AlgorithmFailed : postAnnCopy.FailureKind,
                    string.IsNullOrWhiteSpace(postAnnCopy.ErrorCode) ? "SNAPSHOT_CREATE_FAILED" : postAnnCopy.ErrorCode,
                    "创建锁后标注快照失败：" + postAnnCopy.Message);
            }

            postAnnotated = postAnnCopy.Value;
            return OperationResult.Ok();
        }

        private static OperationResult<VisionFrameSnapshot> DefaultCreateSnapshot(
            HImage source,
            string sourceNodeName,
            IReadOnlyList<OverlayShapeDescriptor> overlays,
            bool normalizeDisplayDomain)
        {
            return VisionFrameSnapshot.CreateOwnedCopy(
                source,
                sourceNodeName,
                overlays,
                null,
                normalizeDisplayDomain);
        }

        private static void DisposeSnapshotQuietly(VisionFrameSnapshot snapshot)
        {
            if (snapshot != null)
            {
                snapshot.Dispose();
            }
        }

        private static OperationResult<OfflineChainLayout> ValidateAndInspectOfflineChain(ProjectFlow<StationData> flow)
        {
            if (flow == null || flow.Nodes == null || flow.Nodes.Count == 0)
            {
                return OperationResult<OfflineChainLayout>.Fail(
                    OperationFailureKind.ValidationError,
                    "ORCH_EMPTY_FLOW",
                    "多孔回放需完整离线检测链且判定模块在末尾");
            }

            ProjectNode lastNode = flow.Nodes[flow.Nodes.Count - 1];
            if (lastNode == null || lastNode.ToolTypeId != Station6418ToolIds.ScrewResult || !lastNode.IsEnabled)
            {
                return OperationResult<OfflineChainLayout>.Fail(
                    OperationFailureKind.ValidationError,
                    "ORCH_INVALID_CHAIN",
                    "多孔回放需完整离线检测链且判定模块在末尾");
            }

            var cameras = new List<ProjectNode>();
            if (!ValidateChainNodes(flow.Nodes, cameras))
            {
                return OperationResult<OfflineChainLayout>.Fail(
                    OperationFailureKind.ValidationError,
                    "ORCH_INVALID_CHAIN",
                    "多孔回放需完整离线检测链且判定模块在末尾");
            }

            if (cameras.Count != 2)
            {
                return OperationResult<OfflineChainLayout>.Fail(
                    OperationFailureKind.ValidationError,
                    "ORCH_CAMERA_COUNT",
                    "需按锁前、锁后顺序设置两次指定图像采集");
            }

            for (int i = 0; i < cameras.Count; i++)
            {
                OperationResult<CameraNodeParams> camBound = NodeParameterBinder.BindCamera(cameras[i], null);
                if (!camBound.IsSuccess
                    || (!string.Equals(camBound.Value.Source, "指定图像", StringComparison.Ordinal)
                        && !string.Equals(camBound.Value.Source, "File", StringComparison.OrdinalIgnoreCase)))
                {
                    return OperationResult<OfflineChainLayout>.Fail(
                        OperationFailureKind.ValidationError,
                        "ORCH_CAMERA_SOURCE",
                        "需按锁前、锁后顺序设置两次指定图像采集");
                }
            }

            OperationResult<ProjectDefaultLimits> defaultsResult = ScrewJudgeService.ExtractProjectDefaults(flow);
            if (!defaultsResult.IsSuccess)
            {
                return OperationResult<OfflineChainLayout>.Fail(
                    defaultsResult.FailureKind,
                    defaultsResult.ErrorCode,
                    defaultsResult.Message);
            }

            ScrewSettings settings = flow.Station.Settings;
            Dictionary<string, ProjectNode> nodeMap = ScrewJudgeService.BuildUpstreamNodeMap(flow);
            ProjectNode datumNode;
            ProjectNode boreNode;
            ProjectNode headNode;
            if (string.IsNullOrWhiteSpace(settings.Datum) || !nodeMap.TryGetValue(settings.Datum, out datumNode))
            {
                return OperationResult<OfflineChainLayout>.Fail(
                    OperationFailureKind.ValidationError,
                    "ORCH_REQUIRED_NODE_MISSING",
                    "流程缺少锁前基准节点：" + (settings.Datum ?? "(空)"));
            }

            if (string.IsNullOrWhiteSpace(settings.Bore)
                || !nodeMap.TryGetValue(settings.Bore, out boreNode)
                || boreNode.ToolTypeId != ToolTypeIds.MeasureCircle)
            {
                return OperationResult<OfflineChainLayout>.Fail(
                    OperationFailureKind.ValidationError,
                    "ORCH_REQUIRED_NODE_MISSING",
                    "流程缺少有效的锁前孔测圆节点：" + (settings.Bore ?? "(空)"));
            }

            if (string.IsNullOrWhiteSpace(settings.Head)
                || !nodeMap.TryGetValue(settings.Head, out headNode)
                || headNode.ToolTypeId != ToolTypeIds.MeasureCircle)
            {
                return OperationResult<OfflineChainLayout>.Fail(
                    OperationFailureKind.ValidationError,
                    "ORCH_REQUIRED_NODE_MISSING",
                    "流程缺少有效的锁后钉头测圆节点：" + (settings.Head ?? "(空)"));
            }

            ProjectNode geometryNode = null;
            string geometryNodeName = settings.Geometry;
            if (!string.IsNullOrWhiteSpace(settings.Geometry) && nodeMap.TryGetValue(settings.Geometry, out geometryNode))
            {
                geometryNodeName = geometryNode.Name;
            }

            ProjectNode silverNode = null;
            string silverNodeName = settings.Silver;
            if (!string.IsNullOrWhiteSpace(settings.Silver) && nodeMap.TryGetValue(settings.Silver, out silverNode))
            {
                silverNodeName = silverNode.Name;
            }

            string preRim = ResolveDisplayName(nodeMap, ScrewJudgeService.TryFindRimNodeName(nodeMap, boreNode));
            string postRim = ResolveDisplayName(nodeMap, ScrewJudgeService.TryFindRimNodeName(nodeMap, headNode));

            OperationResult<MeasureCircleNodeParams> boreBound = NodeParameterBinder.BindMeasureCircle(boreNode, null);
            OperationResult<MeasureCircleNodeParams> headBound = NodeParameterBinder.BindMeasureCircle(headNode, null);
            if (!boreBound.IsSuccess || !headBound.IsSuccess)
            {
                return OperationResult<OfflineChainLayout>.Fail(
                    OperationFailureKind.ValidationError,
                    "ORCH_NODE_PARAMS_INVALID",
                    "锁前孔或锁后钉头节点参数无效。");
            }

            return OperationResult<OfflineChainLayout>.Ok(
                new OfflineChainLayout(
                    cameras[0].Name,
                    cameras[1].Name,
                    preRim,
                    postRim,
                    boreNode.Name,
                    headNode.Name,
                    boreBound.IsSuccess ? boreBound.Value.ImageLink : string.Empty,
                    headBound.IsSuccess ? headBound.Value.ImageLink : string.Empty,
                    geometryNodeName,
                    silverNodeName,
                    lastNode.Name,
                    defaultsResult.Value));
        }

        private static string ResolveDisplayName(Dictionary<string, ProjectNode> nodeMap, string nodeKey)
        {
            if (string.IsNullOrEmpty(nodeKey))
            {
                return nodeKey;
            }

            ProjectNode node;
            return nodeMap.TryGetValue(nodeKey, out node) && node != null ? node.Name : nodeKey;
        }

        private static bool ValidateChainNodes(List<ProjectNode> nodes, List<ProjectNode> cameras)
        {
            if (nodes == null)
            {
                return true;
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                ProjectNode node = nodes[i];
                if (node == null || !node.IsEnabled || !AllowedOfflineKinds.Contains(node.ToolTypeId))
                {
                    return false;
                }

                if (node.ToolTypeId == ToolTypeIds.Camera)
                {
                    cameras.Add(node);
                }

                ConditionBlockNode condition = node as ConditionBlockNode;
                if (condition != null)
                {
                    if (!ValidateChainNodes(condition.Then, cameras) || !ValidateChainNodes(condition.Else, cameras))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private sealed class OfflineChainLayout
        {
            public OfflineChainLayout(
                string preCameraNodeName,
                string postCameraNodeName,
                string preRimNodeName,
                string postRimNodeName,
                string boreNodeName,
                string headNodeName,
                string boreImageLink,
                string headImageLink,
                string geometryNodeName,
                string silverNodeName,
                string screwResultNodeName,
                ProjectDefaultLimits defaults)
            {
                PreCameraNodeName = preCameraNodeName;
                PostCameraNodeName = postCameraNodeName;
                PreRimNodeName = preRimNodeName;
                PostRimNodeName = postRimNodeName;
                BoreNodeName = boreNodeName;
                HeadNodeName = headNodeName;
                BoreImageLink = boreImageLink;
                HeadImageLink = headImageLink;
                GeometryNodeName = geometryNodeName;
                SilverNodeName = silverNodeName;
                ScrewResultNodeName = screwResultNodeName;
                Defaults = defaults;
            }

            public string PreCameraNodeName { get; }

            public string PostCameraNodeName { get; }

            public string PreRimNodeName { get; }

            public string PostRimNodeName { get; }

            public string BoreNodeName { get; }

            public string HeadNodeName { get; }

            public string BoreImageLink { get; }

            public string HeadImageLink { get; }

            public string GeometryNodeName { get; }

            public string SilverNodeName { get; }

            public string ScrewResultNodeName { get; }

            public ProjectDefaultLimits Defaults { get; }
        }
    }
}
