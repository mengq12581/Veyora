using System;
using System.Collections.Generic;

using HalconDotNet;

using Veyora.Core;
using Veyora.Core.Contracts;
using Veyora.Core.Geometry;
using Veyora.Flow;
using Veyora.Platform.FlowAdapters;
using Veyora.Halcon;
using Veyora.Station6418.Domain.FlowAdapters;

namespace Veyora.Station6418.Domain.Inspection
{
    /// <summary>
    /// 单孔判定输入上下文：只读封装流程定义、运行报告、数据总线与运行期覆盖，彻底脱离全局可变状态。
    /// </summary>
    public sealed class SingleHoleEvaluationInput
    {
        /// <summary>
        /// 初始化单孔判定输入。
        /// </summary>
        public SingleHoleEvaluationInput(
            ProjectFlow<StationData> flow,
            FlowRunReport report,
            TypedDataBus dataBus,
            FlowRunOverrides overrides,
            string holeKey,
            string requestId,
            string preImagePath,
            string postImagePath,
            ScrewColor? targetColor = null,
            EffectiveLimitsSnapshot appliedLimits = null,
            DateTimeOffset? inspectedAtUtc = null)
        {
            Flow = flow ?? throw new ArgumentNullException(nameof(flow));
            Report = report;
            DataBus = dataBus ?? throw new ArgumentNullException(nameof(dataBus));
            Overrides = overrides ?? FlowRunOverrides.Empty;
            HoleKey = holeKey ?? string.Empty;
            RequestId = requestId;
            PreImagePath = preImagePath ?? string.Empty;
            PostImagePath = postImagePath ?? string.Empty;
            TargetColor = targetColor;
            AppliedLimits = appliedLimits;
            InspectedAtUtc = inspectedAtUtc ?? DateTimeOffset.UtcNow;
        }

        public ProjectFlow<StationData> Flow { get; }

        /// <summary>完整流程运行报告；独立节点模式可为 null。</summary>
        public FlowRunReport Report { get; }

        public TypedDataBus DataBus { get; }

        public FlowRunOverrides Overrides { get; }

        public string HoleKey { get; }

        public string RequestId { get; }

        public string PreImagePath { get; }

        public string PostImagePath { get; }

        public ScrewColor? TargetColor { get; }

        public EffectiveLimitsSnapshot AppliedLimits { get; }

        public DateTimeOffset InspectedAtUtc { get; }
    }

    /// <summary>
    /// 6418 单孔判定与阈值解析服务契约。
    /// </summary>
    public interface IScrewJudgeService
    {
        /// <summary>
        /// 按“孔位覆盖 → 产品配方 → 工程默认”三级继承解析并校验生效阈值（null 继承，0.0 显式覆盖）。
        /// </summary>
        OperationResult<EffectiveLimitsSnapshot> ResolveAndValidateLimits(
            ScrewSettings projectSettings,
            double projectPreLimitPx,
            double projectPostLimitPx,
            double projectSilverLower,
            double projectGlareUpper,
            double boreSearchRadiusPx,
            PartRecipe recipe,
            HolePoint point);

        /// <summary>
        /// 执行单孔锁前/锁后判定与可选空孔复核。业务 NG 通过 <c>FailWithValue</c> 保留完整实测载荷。
        /// </summary>
        OperationResult<HoleInspectionResult> EvaluateSingleHole(
            SingleHoleEvaluationInput input,
            Func<OperationResult<CircleMeasurementResult>> emptyHoleRecheck);
    }

    /// <summary>
    /// 无状态 6418 单孔判定引擎：严格对齐全部不等号方向、优先级、1-ULP 原始双精度比较与空孔复核规则。
    /// </summary>
    public sealed class ScrewJudgeService : IScrewJudgeService
    {
        private readonly IClock _clock;

        /// <summary>
        /// 初始化单孔判定服务。
        /// </summary>
        public ScrewJudgeService(IClock clock = null)
        {
            _clock = clock ?? SystemClock.Instance;
        }

        /// <inheritdoc />
        public OperationResult<EffectiveLimitsSnapshot> ResolveAndValidateLimits(
            ScrewSettings projectSettings,
            double projectPreLimitPx,
            double projectPostLimitPx,
            double projectSilverLower,
            double projectGlareUpper,
            double boreSearchRadiusPx,
            PartRecipe recipe,
            HolePoint point)
        {
            if (projectSettings == null)
            {
                return OperationResult<EffectiveLimitsSnapshot>.Fail(
                    OperationFailureKind.ValidationError,
                    "SCREW_SETTINGS_MISSING",
                    "工程缺少工站锁付设置。");
            }

            RecipeLimits recipeLimits = recipe != null ? recipe.Limits : null;
            double productPre = recipeLimits != null && recipeLimits.Pre.HasValue
                ? recipeLimits.Pre.Value
                : projectPreLimitPx;
            double productPost = recipeLimits != null && recipeLimits.Post.HasValue
                ? recipeLimits.Post.Value
                : projectPostLimitPx;
            double black = recipeLimits != null && recipeLimits.Black.HasValue
                ? recipeLimits.Black.Value
                : projectSettings.BlackLimit;
            double silver = recipeLimits != null && recipeLimits.Silver.HasValue
                ? recipeLimits.Silver.Value
                : projectSilverLower;
            double glare = recipeLimits != null && recipeLimits.Glare.HasValue
                ? recipeLimits.Glare.Value
                : projectGlareUpper;
            double tolerance = recipeLimits != null && recipeLimits.Tolerance.HasValue
                ? recipeLimits.Tolerance.Value
                : projectSettings.RadiusTolerance;

            double pre = point != null && point.PreLimit.HasValue ? point.PreLimit.Value : productPre;
            double post = point != null && point.PostLimit.HasValue ? point.PostLimit.Value : productPost;
            ScrewColor color = point != null ? point.Color : projectSettings.Color;

            if (!IsValidDistance(productPre) || !IsValidDistance(productPost)
                || !IsValidDistance(pre) || !IsValidDistance(post)
                || !PlatformFlowHelpers.IsFinite(black) || !PlatformFlowHelpers.IsFinite(silver)
                || !PlatformFlowHelpers.IsFinite(glare) || !PlatformFlowHelpers.IsFinite(tolerance)
                || !PlatformFlowHelpers.IsFinite(boreSearchRadiusPx)
                || !(black > 0.0 && black < silver && silver < glare && glare <= 255.0)
                || !(tolerance > 0.0 && tolerance < boreSearchRadiusPx))
            {
                return OperationResult<EffectiveLimitsSnapshot>.Fail(
                    OperationFailureKind.ValidationError,
                    "SCREW_INVALID_LIMITS",
                    "偏移须非负，黑色 < 银色 < 过曝 ≤ 255，空孔容差须小于孔半径且大于零");
            }

            if (!Enum.IsDefined(typeof(ScrewColor), color))
            {
                return OperationResult<EffectiveLimitsSnapshot>.Fail(
                    OperationFailureKind.ValidationError,
                    "SCREW_INVALID_COLOR",
                    "目标钉色枚举值无效。");
            }

            return OperationResult<EffectiveLimitsSnapshot>.Ok(
                new EffectiveLimitsSnapshot(pre, post, black, silver, glare, tolerance, color));
        }

        /// <inheritdoc />
        public OperationResult<HoleInspectionResult> EvaluateSingleHole(
            SingleHoleEvaluationInput input,
            Func<OperationResult<CircleMeasurementResult>> emptyHoleRecheck)
        {
            if (input == null)
            {
                throw new ArgumentNullException(nameof(input));
            }

            DateTimeOffset inspectedAt = input.InspectedAtUtc == default(DateTimeOffset)
                ? _clock.UtcNow
                : input.InspectedAtUtc;

            StationData station = input.Flow.Station;
            ScrewSettings cfg = station != null ? station.Settings : null;
            ScrewColor fallbackColor = input.TargetColor ?? (cfg != null ? cfg.Color : ScrewColor.Silver);
            EffectiveLimitsSnapshot appliedLimits = input.AppliedLimits;

            if (cfg == null)
            {
                return BuildNgResult(
                    input, fallbackColor, StageCodes.Invalid, StageCodes.Skip, "检查模块链接和参数 缺少工站锁付设置",
                    null, null, null, null, null, null, null, null, null, null, null, null, null, appliedLimits, inspectedAt);
            }

            Dictionary<string, ProjectNode> nodeMap = BuildUpstreamNodeMap(input.Flow);
            if (HasAnyDisabledUpstreamNode(input.Flow))
            {
                return BuildNgResult(
                    input, fallbackColor, StageCodes.Invalid, StageCodes.Skip, "上游有禁用模块",
                    null, null, null, null, null, null, null, null, null, null, null, null, null, appliedLimits, inspectedAt);
            }

            ProjectNode datumNode;
            ProjectNode boreNode;
            ProjectNode headNode;
            ProjectNode geometryNode;
            ProjectNode silverNode;
            if (!TryGetRequiredNode(nodeMap, cfg.Datum, out datumNode)
                || !TryGetRequiredNode(nodeMap, cfg.Bore, out boreNode)
                || !TryGetRequiredNode(nodeMap, cfg.Head, out headNode)
                || !TryGetRequiredNode(nodeMap, cfg.Geometry, out geometryNode)
                || !TryGetRequiredNode(nodeMap, cfg.Silver, out silverNode))
            {
                return BuildNgResult(
                    input, fallbackColor, StageCodes.Invalid, StageCodes.Skip, "检查模块链接和参数 缺少必要的上游模块",
                    null, null, null, null, null, null, null, null, null, null, null, null, null, appliedLimits, inspectedAt);
            }

            string preRimNodeName = TryFindRimNodeName(nodeMap, boreNode);
            string postRimNodeName = TryFindRimNodeName(nodeMap, headNode);

            // 1. 锁前基准判定
            if (!IsNodeGood(input, datumNode.Name))
            {
                string before = WasNodeExecutedFailure(input, datumNode.Name)
                    ? StageCodes.NoDatum
                    : StageCodes.Invalid;
                return BuildNgResult(
                    input, fallbackColor, before, StageCodes.Skip, "锁前基准不可用",
                    null, null, null, null, null, null, null, null, null, null, null, null, null, appliedLimits, inspectedAt);
            }

            ImageCirclePx? preRimCircle = TryReadCircleIfGood(input, preRimNodeName);

            // 2. 锁前孔判定
            if (!IsNodeGood(input, boreNode.Name))
            {
                string before = WasNodeNoFitFailure(input, boreNode.Name)
                    ? StageCodes.NoHole
                    : StageCodes.Invalid;
                return BuildNgResult(
                    input, fallbackColor, before, StageCodes.Skip, "锁前孔不可用",
                    preRimCircle, null, null, null, null, null, null, null, null, null, null, null, null, appliedLimits, inspectedAt);
            }

            // 3. 校验条件块链接与比较方向
            OperationResult<ConditionNodeParams> geoBound = NodeParameterBinder.BindCondition(geometryNode, input.Overrides);
            OperationResult<ConditionNodeParams> silverBound = NodeParameterBinder.BindCondition(silverNode, input.Overrides);
            if (!geoBound.IsSuccess || !silverBound.IsSuccess)
            {
                return BuildNgResult(
                    input, fallbackColor, StageCodes.Invalid, StageCodes.Skip, "条件链接或比较方向不符",
                    preRimCircle, null, null, null, null, null, null, null, null, null, null, null, null, appliedLimits, inspectedAt);
            }

            ConditionNodeParams geoParams = geoBound.Value;
            ConditionNodeParams silverParams = silverBound.Value;
            if (!ValidateConditionStructure(geoParams, silverParams))
            {
                return BuildNgResult(
                    input, fallbackColor, StageCodes.Invalid, StageCodes.Skip, "条件链接或比较方向不符",
                    preRimCircle, null, null, null, null, null, null, null, null, null, null, null, null, appliedLimits, inspectedAt);
            }

            // 4. 解析并校验原始 IEEE 754 double 阈值（禁止字符串中转丢失 1-ULP）
            double preLimit;
            double postLimit;
            double silverLower;
            double glareUpper;
            if (!TryReadConditionLimit(geoParams.First, out preLimit)
                || !TryReadConditionLimit(geoParams.Second, out postLimit)
                || !TryReadConditionLimit(silverParams.First, out silverLower)
                || !TryReadConditionLimit(silverParams.Second, out glareUpper))
            {
                return BuildNgResult(
                    input, fallbackColor, StageCodes.Invalid, StageCodes.Skip, "检查模块链接和参数 条件阈值数值无效",
                    preRimCircle, null, null, null, null, null, null, null, null, null, null, null, null, appliedLimits, inspectedAt);
            }

            OperationResult<MeasureCircleNodeParams> boreBound = NodeParameterBinder.BindMeasureCircle(boreNode, input.Overrides);
            if (!boreBound.IsSuccess || boreBound.Value.Circle == null)
            {
                return BuildNgResult(
                    input, fallbackColor, StageCodes.Invalid, StageCodes.Skip, "检查模块链接和参数 锁前孔参数无效",
                    preRimCircle, null, null, null, null, null, null, null, null, null, null, null, null, appliedLimits, inspectedAt);
            }

            double boreSearchRadiusPx = boreBound.Value.Circle.Radius;
            double blackLimit = appliedLimits != null ? appliedLimits.BlackMeanUpperLimit : cfg.BlackLimit;
            double radiusTolerance = appliedLimits != null ? appliedLimits.EmptyHoleRadiusTolerancePx : cfg.RadiusTolerance;
            ScrewColor targetColor = input.TargetColor ?? (appliedLimits != null ? appliedLimits.TargetColor : cfg.Color);

            if (!IsValidDistance(preLimit) || !IsValidDistance(postLimit)
                || !PlatformFlowHelpers.IsFinite(blackLimit) || !PlatformFlowHelpers.IsFinite(silverLower)
                || !PlatformFlowHelpers.IsFinite(glareUpper) || !PlatformFlowHelpers.IsFinite(radiusTolerance)
                || !(blackLimit > 0.0 && blackLimit < silverLower && silverLower < glareUpper && glareUpper <= 255.0)
                || !(radiusTolerance > 0.0 && radiusTolerance < boreSearchRadiusPx))
            {
                return BuildNgResult(
                    input, targetColor, StageCodes.Invalid, StageCodes.Skip, "灰度阈值或半径容差无效",
                    preRimCircle, null, null, null, null, null, null, null, null, null, null, null, null, appliedLimits, inspectedAt);
            }

            EffectiveLimitsSnapshot effectiveLimits = appliedLimits ?? new EffectiveLimitsSnapshot(
                preLimit,
                postLimit,
                blackLimit,
                silverLower,
                glareUpper,
                radiusTolerance,
                targetColor);

            // 5. 读取锁前距离与孔圆心（<= 为 OK，> 为 OFFSET）
            ImageCirclePx? boreCircle = TryReadCircleIfGood(input, boreNode.Name);
            double holeDistance;
            string preDistNode;
            if (!TryReadLinkedNonNegative(input, geoParams.First.LeftExpression, out holeDistance, out preDistNode))
            {
                return BuildNgResult(
                    input, targetColor, StageCodes.Invalid, StageCodes.Skip,
                    "检查模块链接和参数 " + geoParams.First.LeftExpression + " 未成功执行",
                    preRimCircle, boreCircle, null, null, null, null, null, null, null, null, null, null, null, effectiveLimits, inspectedAt);
            }

            double? holeDeltaX = TryReadOptionalDouble(input.DataBus, preDistNode, "DeltaX");
            double? holeDeltaY = TryReadOptionalDouble(input.DataBus, preDistNode, "DeltaY");
            string beforeStatus = holeDistance > preLimit ? StageCodes.Offset : StageCodes.Ok;

            // 6. 锁后外圈与钉头检测；钉头无拟合时执行空孔复核
            ImageCirclePx? postRimCircle = TryReadCircleIfGood(input, postRimNodeName);
            if (!IsNodeGood(input, headNode.Name))
            {
                OperationResult<MeasureCircleNodeParams> headBound = NodeParameterBinder.BindMeasureCircle(headNode, input.Overrides);
                string headImageProducer = null;
                if (headBound.IsSuccess)
                {
                    string unusedPort;
                    PlatformFlowHelpers.TrySplitLink(headBound.Value.ImageLink, out headImageProducer, out unusedPort);
                }

                bool canRecheckEmptyHole = WasNodeNoFitFailure(input, headNode.Name)
                    && !string.IsNullOrEmpty(headImageProducer)
                    && IsNodeGood(input, headImageProducer);
                if (!canRecheckEmptyHole)
                {
                    return BuildNgResult(
                        input, targetColor, beforeStatus, StageCodes.Invalid, "锁后定位或测圆失败",
                        preRimCircle, boreCircle, postRimCircle, null,
                        holeDistance, holeDeltaX, holeDeltaY,
                        null, null, null, null, null, null,
                        effectiveLimits, inspectedAt);
                }

                OperationResult<CircleMeasurementResult> recheck = emptyHoleRecheck != null
                    ? emptyHoleRecheck()
                    : OperationResult<CircleMeasurementResult>.Fail(
                        OperationFailureKind.AlgorithmFailed,
                        "EMPTY_RECHECK_UNAVAILABLE",
                        "未提供空孔复核回调。");

                // 空孔复核必须对照锁前孔初始搜索半径（如 37.0），且半径差严格小于容差才判 MISSING。
                bool confirmedEmptyHole = recheck != null
                    && recheck.IsSuccess
                    && recheck.Value != null
                    && recheck.Value.CirclePx.IsValid
                    && Math.Abs(recheck.Value.CirclePx.RadiusPx - boreSearchRadiusPx) < radiusTolerance;

                if (confirmedEmptyHole)
                {
                    return BuildNgResult(
                        input, targetColor, beforeStatus, StageCodes.Missing, "漏锁，已复核空孔",
                        preRimCircle, boreCircle, postRimCircle, null,
                        holeDistance, holeDeltaX, holeDeltaY,
                        null, null, null, null, null, null,
                        effectiveLimits, inspectedAt);
                }

                return BuildNgResult(
                    input, targetColor, beforeStatus, StageCodes.Invalid, "未找到钉头，也未确认空孔",
                    preRimCircle, boreCircle, postRimCircle, null,
                    holeDistance, holeDeltaX, holeDeltaY,
                    null, null, null, null, null, null,
                    effectiveLimits, inspectedAt);
            }

            // 7. 锁后钉头成功：读取锁后距离与亮度，并核验嵌套条件块执行一致性
            ImageCirclePx? headCircle = TryReadCircleIfGood(input, headNode.Name);
            double headDistance;
            string postDistNode;
            double mean;
            string lumaNode;
            double max;
            string lumaMaxNode;
            if (!TryReadLinkedNonNegative(input, geoParams.Second.LeftExpression, out headDistance, out postDistNode)
                || !TryReadLinkedNonNegative(input, silverParams.First.LeftExpression, out mean, out lumaNode)
                || !TryReadLinkedNonNegative(input, silverParams.Second.LeftExpression, out max, out lumaMaxNode))
            {
                return BuildNgResult(
                    input, targetColor, beforeStatus, StageCodes.Invalid, "检查模块链接和参数 锁后距离或亮度未成功执行",
                    preRimCircle, boreCircle, postRimCircle, headCircle,
                    holeDistance, holeDeltaX, holeDeltaY,
                    null, null, null, null, null, null,
                    effectiveLimits, inspectedAt);
            }

            double? headDeltaX = TryReadOptionalDouble(input.DataBus, postDistNode, "DeltaX");
            double? headDeltaY = TryReadOptionalDouble(input.DataBus, postDistNode, "DeltaY");
            double? validArea = TryReadOptionalDouble(input.DataBus, lumaNode, PlatformFlowPorts.ValidArea)
                ?? TryReadOptionalDouble(input.DataBus, lumaNode, PlatformFlowPorts.Area);

            bool aligned = string.Equals(beforeStatus, StageCodes.Ok, StringComparison.Ordinal)
                && headDistance <= postLimit;

            bool geometryConditionOk = CheckConditionOutcome(input, geometryNode.Name, aligned);
            bool silverConditionOk = !aligned
                || CheckConditionOutcome(input, silverNode.Name, mean > silverLower && max < glareUpper);

            if (!geometryConditionOk || !silverConditionOk)
            {
                return BuildNgResult(
                    input, targetColor, beforeStatus, StageCodes.Invalid, "条件执行异常",
                    preRimCircle, boreCircle, postRimCircle, headCircle,
                    holeDistance, holeDeltaX, holeDeltaY,
                    headDistance, headDeltaX, headDeltaY,
                    mean, max, validArea,
                    effectiveLimits, inspectedAt);
            }

            // 8. 优先级：先判过曝（>=）和不确定区间（[black, silver]），再判锁后偏移（>），最后判错钉颜色。
            if (max >= glareUpper || mean > max)
            {
                return BuildNgResult(
                    input, targetColor, beforeStatus, StageCodes.Invalid, "过曝或灰度无效",
                    preRimCircle, boreCircle, postRimCircle, headCircle,
                    holeDistance, holeDeltaX, holeDeltaY,
                    headDistance, headDeltaX, headDeltaY,
                    mean, max, validArea,
                    effectiveLimits, inspectedAt);
            }

            if (mean >= blackLimit && mean <= silverLower)
            {
                return BuildNgResult(
                    input, targetColor, beforeStatus, StageCodes.Invalid, "灰度落在不确定区间",
                    preRimCircle, boreCircle, postRimCircle, headCircle,
                    holeDistance, holeDeltaX, holeDeltaY,
                    headDistance, headDeltaX, headDeltaY,
                    mean, max, validArea,
                    effectiveLimits, inspectedAt);
            }

            ScrewColor actualColor = mean < blackLimit ? ScrewColor.Black : ScrewColor.Silver;
            string afterStatus = headDistance > postLimit
                ? StageCodes.Offset
                : (actualColor != targetColor ? StageCodes.Wrong : StageCodes.Ok);
            string detail = "实测" + FormatColor(actualColor) + "，期望" + FormatColor(targetColor);
            bool isPass = string.Equals(beforeStatus, StageCodes.Ok, StringComparison.Ordinal)
                && string.Equals(afterStatus, StageCodes.Ok, StringComparison.Ordinal);

            var result = new HoleInspectionResult(
                input.HoleKey,
                input.RequestId,
                targetColor,
                input.PreImagePath,
                input.PostImagePath,
                beforeStatus,
                afterStatus,
                isPass,
                detail,
                preRimCircle,
                boreCircle,
                postRimCircle,
                headCircle,
                holeDistance,
                holeDeltaX,
                holeDeltaY,
                headDistance,
                headDeltaX,
                headDeltaY,
                mean,
                max,
                validArea,
                effectiveLimits,
                inspectedAt);

            if (isPass)
            {
                return OperationResult<HoleInspectionResult>.Ok(result, detail);
            }

            return OperationResult<HoleInspectionResult>.FailWithValue(
                result,
                OperationFailureKind.BusinessNg,
                "SCREW_" + afterStatus,
                detail);
        }

        /// <summary>
        /// 使用当前数据总线中锁后修正图与锁前孔搜索参数执行隔离的空孔复核，绝不修改原流程节点。
        /// </summary>
        public static OperationResult<CircleMeasurementResult> RunEmptyHoleRecheckFromBus(
            ProjectFlow<StationData> flow,
            TypedDataBus dataBus,
            FlowRunOverrides overrides,
            ICircleMeasurementService circleService)
        {
            if (flow == null || flow.Station == null || flow.Station.Settings == null
                || dataBus == null || circleService == null)
            {
                return OperationResult<CircleMeasurementResult>.Fail(
                    OperationFailureKind.ValidationError,
                    "EMPTY_RECHECK_INVALID_CONTEXT",
                    "空孔复核上下文无效。");
            }

            Dictionary<string, ProjectNode> nodeMap = BuildUpstreamNodeMap(flow);
            ProjectNode boreNode;
            ProjectNode headNode;
            if (!TryGetRequiredNode(nodeMap, flow.Station.Settings.Bore, out boreNode)
                || !TryGetRequiredNode(nodeMap, flow.Station.Settings.Head, out headNode))
            {
                return OperationResult<CircleMeasurementResult>.Fail(
                    OperationFailureKind.ValidationError,
                    "EMPTY_RECHECK_NODE_MISSING",
                    "未找到锁前孔或锁后钉头节点。");
            }

            OperationResult<MeasureCircleNodeParams> boreBound = NodeParameterBinder.BindMeasureCircle(boreNode, overrides);
            OperationResult<MeasureCircleNodeParams> headBound = NodeParameterBinder.BindMeasureCircle(headNode, overrides);
            if (!boreBound.IsSuccess || !headBound.IsSuccess
                || boreBound.Value.Circle == null || boreBound.Value.MeasureInfo == null)
            {
                return OperationResult<CircleMeasurementResult>.Fail(
                    OperationFailureKind.ValidationError,
                    "EMPTY_RECHECK_PARAMS_INVALID",
                    "空孔复核参数绑定失败。");
            }

            HImage postAlignedImage;
            if (!PlatformFlowHelpers.TryBorrowImage(dataBus, headBound.Value.ImageLink, out postAlignedImage))
            {
                return OperationResult<CircleMeasurementResult>.Fail(
                    OperationFailureKind.AlgorithmFailed,
                    PlatformFlowErrorCodes.UpstreamImageMissing,
                    "锁后外圈对齐图不可用，无法复核空孔。");
            }

            var initialBoreCircle = new ImageCirclePx(
                boreBound.Value.Circle.CenterY,
                boreBound.Value.Circle.CenterX,
                boreBound.Value.Circle.Radius);
            CircleMeasureInfoParams info = boreBound.Value.MeasureInfo;

            return circleService.MeasureCircle(
                postAlignedImage,
                new CircleMeasurementRequest(
                    initialBoreCircle,
                    info.Length1,
                    info.Length2,
                    info.Threshold,
                    info.PointsOrder,
                    legacyFourDecimalRounding: true));
        }

        /// <summary>
        /// 从流程节点中解析工程默认阈值与锁前孔搜索半径（供编排器与外圈示教复用）。
        /// </summary>
        public static OperationResult<ProjectDefaultLimits> ExtractProjectDefaults(ProjectFlow<StationData> flow)
        {
            if (flow == null || flow.Station == null || flow.Station.Settings == null)
            {
                return OperationResult<ProjectDefaultLimits>.Fail(
                    OperationFailureKind.ValidationError,
                    "SCREW_SETTINGS_MISSING",
                    "工程缺少工站锁付设置。");
            }

            ScrewSettings cfg = flow.Station.Settings;
            Dictionary<string, ProjectNode> nodeMap = BuildUpstreamNodeMap(flow);
            ProjectNode boreNode;
            ProjectNode geometryNode;
            ProjectNode silverNode;
            if (!TryGetRequiredNode(nodeMap, cfg.Bore, out boreNode)
                || !TryGetRequiredNode(nodeMap, cfg.Geometry, out geometryNode)
                || !TryGetRequiredNode(nodeMap, cfg.Silver, out silverNode))
            {
                return OperationResult<ProjectDefaultLimits>.Fail(
                    OperationFailureKind.ValidationError,
                    "SCREW_DEFAULT_NODE_MISSING",
                    "流程缺少锁前孔或条件判定节点。");
            }

            OperationResult<MeasureCircleNodeParams> boreBound = NodeParameterBinder.BindMeasureCircle(boreNode, null);
            OperationResult<ConditionNodeParams> geoBound = NodeParameterBinder.BindCondition(geometryNode, null);
            OperationResult<ConditionNodeParams> silverBound = NodeParameterBinder.BindCondition(silverNode, null);
            if (!boreBound.IsSuccess || !geoBound.IsSuccess || !silverBound.IsSuccess
                || boreBound.Value.Circle == null)
            {
                return OperationResult<ProjectDefaultLimits>.Fail(
                    OperationFailureKind.ValidationError,
                    "SCREW_DEFAULT_BIND_FAILED",
                    "绑定默认阈值节点参数失败。");
            }

            if (!ValidateConditionStructure(geoBound.Value, silverBound.Value))
            {
                return OperationResult<ProjectDefaultLimits>.Fail(
                    OperationFailureKind.ValidationError,
                    "SCREW_CONDITION_INVALID",
                    "条件链接或比较方向不符");
            }

            double preLimit;
            double postLimit;
            double silverLower;
            double glareUpper;
            if (!TryReadConditionLimit(geoBound.Value.First, out preLimit)
                || !TryReadConditionLimit(geoBound.Value.Second, out postLimit)
                || !TryReadConditionLimit(silverBound.Value.First, out silverLower)
                || !TryReadConditionLimit(silverBound.Value.Second, out glareUpper))
            {
                return OperationResult<ProjectDefaultLimits>.Fail(
                    OperationFailureKind.ValidationError,
                    "SCREW_DEFAULT_LIMIT_INVALID",
                    "条件块默认阈值数值无效。");
            }

            return OperationResult<ProjectDefaultLimits>.Ok(
                new ProjectDefaultLimits(
                    preLimit,
                    postLimit,
                    silverLower,
                    glareUpper,
                    boreBound.Value.Circle.Radius));
        }

        /// <summary>
        /// 沿测圆节点的输入修正图与坐标链接反查外圈测圆节点名（对齐旧 Products.FindRim）。
        /// </summary>
        public static string TryFindRimNodeName(Dictionary<string, ProjectNode> nodeMap, ProjectNode circleNode)
        {
            if (nodeMap == null || circleNode == null || circleNode.ToolTypeId != ToolTypeIds.MeasureCircle)
            {
                return null;
            }

            OperationResult<MeasureCircleNodeParams> circleBound = NodeParameterBinder.BindMeasureCircle(circleNode, null);
            if (!circleBound.IsSuccess)
            {
                return null;
            }

            string alignNodeName;
            string unusedPort;
            if (!PlatformFlowHelpers.TrySplitLink(circleBound.Value.ImageLink, out alignNodeName, out unusedPort))
            {
                return null;
            }

            ProjectNode alignNode;
            if (!nodeMap.TryGetValue(alignNodeName, out alignNode) || alignNode.ToolTypeId != ToolTypeIds.PositionCorrection)
            {
                return null;
            }

            OperationResult<PositionCorrectionNodeParams> alignBound = NodeParameterBinder.BindPositionCorrection(alignNode, null);
            if (!alignBound.IsSuccess)
            {
                return null;
            }

            string rimNodeName;
            if (!PlatformFlowHelpers.TrySplitLink(alignBound.Value.PositionXLink, out rimNodeName, out unusedPort))
            {
                return null;
            }

            ProjectNode rimNode;
            if (!nodeMap.TryGetValue(rimNodeName, out rimNode) || rimNode.ToolTypeId != ToolTypeIds.MeasureCircle)
            {
                return null;
            }

            return !string.IsNullOrEmpty(rimNode.Id) ? rimNode.Id : rimNode.Name;
        }

        internal static Dictionary<string, ProjectNode> BuildUpstreamNodeMap(ProjectFlow<StationData> flow)
        {
            var map = new Dictionary<string, ProjectNode>(StringComparer.Ordinal);
            if (flow == null || flow.Nodes == null)
            {
                return map;
            }

            bool idMode = false;
            foreach (ProjectNode node in FlowNodeIdentity.WalkNodes(flow.Nodes))
            {
                if (node != null && !string.IsNullOrEmpty(node.Id))
                {
                    idMode = true;
                    break;
                }
            }

            CollectNodesUntilScrewResult(flow.Nodes, map, idMode);
            return map;
        }

        internal static string FormatColor(ScrewColor color)
        {
            return color == ScrewColor.Black ? "黑色" : "银色";
        }

        private static bool CollectNodesUntilScrewResult(List<ProjectNode> nodes, Dictionary<string, ProjectNode> map, bool idMode)
        {
            if (nodes == null)
            {
                return false;
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                ProjectNode node = nodes[i];
                if (node == null)
                {
                    continue;
                }

                if (node.ToolTypeId == Station6418ToolIds.ScrewResult)
                {
                    return true;
                }

                if (idMode)
                {
                    // v3 只按永久节点 ID 建索引，避免显示名恰为旧 ID 的新节点占用已删节点键造成静默错绑。
                    if (!string.IsNullOrEmpty(node.Id))
                    {
                        map[node.Id] = node;
                        map["@" + node.Id] = node;
                    }
                }
                else if (!string.IsNullOrEmpty(node.Name))
                {
                    map[node.Name] = node;
                }

                ConditionBlockNode condition = node as ConditionBlockNode;
                if (condition != null)
                {
                    if (CollectNodesUntilScrewResult(condition.Then, map, idMode)
                        || CollectNodesUntilScrewResult(condition.Else, map, idMode))
                    {
                        return true;
                    }
                }
                else
                {
                    LoopBlockNode loop = node as LoopBlockNode;
                    if (loop != null && CollectNodesUntilScrewResult(loop.Body, map, idMode))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool HasAnyDisabledUpstreamNode(ProjectFlow<StationData> flow)
        {
            if (flow == null || flow.Nodes == null)
            {
                return false;
            }

            bool reachedScrewResult;
            return HasDisabledNode(flow.Nodes, out reachedScrewResult);
        }

        private static bool HasDisabledNode(List<ProjectNode> nodes, out bool reachedScrewResult)
        {
            reachedScrewResult = false;
            if (nodes == null)
            {
                return false;
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                ProjectNode node = nodes[i];
                if (node == null)
                {
                    continue;
                }

                if (node.ToolTypeId == Station6418ToolIds.ScrewResult)
                {
                    reachedScrewResult = true;
                    return false;
                }

                if (!node.IsEnabled)
                {
                    return true;
                }

                ConditionBlockNode condition = node as ConditionBlockNode;
                if (condition != null)
                {
                    bool childReached;
                    if (HasDisabledNode(condition.Then, out childReached))
                    {
                        return true;
                    }

                    if (childReached)
                    {
                        reachedScrewResult = true;
                        return false;
                    }

                    if (HasDisabledNode(condition.Else, out childReached))
                    {
                        return true;
                    }

                    if (childReached)
                    {
                        reachedScrewResult = true;
                        return false;
                    }
                }
                else
                {
                    LoopBlockNode loop = node as LoopBlockNode;
                    if (loop != null)
                    {
                        bool childReached;
                        if (HasDisabledNode(loop.Body, out childReached))
                        {
                            return true;
                        }

                        if (childReached)
                        {
                            reachedScrewResult = true;
                            return false;
                        }
                    }
                }
            }

            return false;
        }

        private static bool TryGetRequiredNode(
            Dictionary<string, ProjectNode> nodeMap,
            string name,
            out ProjectNode node)
        {
            node = null;
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            return nodeMap.TryGetValue(name, out node) && node != null;
        }

        private static bool ValidateConditionStructure(ConditionNodeParams geo, ConditionNodeParams silver)
        {
            if (geo == null || silver == null || geo.First == null || !geo.HasSecondClause
                || silver.First == null || !silver.HasSecondClause)
            {
                return false;
            }

            string geoLeft1 = (geo.First.LeftExpression ?? string.Empty).Trim();
            string geoLeft2 = (geo.Second.LeftExpression ?? string.Empty).Trim();
            string silverLeft1 = (silver.First.LeftExpression ?? string.Empty).Trim();
            string silverLeft2 = (silver.Second.LeftExpression ?? string.Empty).Trim();

            if (geo.First.Comparison != ConditionComparison.LessThanOrEqual
                || geo.Second.Comparison != ConditionComparison.LessThanOrEqual
                || !geoLeft1.EndsWith(":Dis", StringComparison.Ordinal)
                || !geoLeft2.EndsWith(":Dis", StringComparison.Ordinal)
                || string.Equals(geoLeft1, geoLeft2, StringComparison.Ordinal))
            {
                return false;
            }

            int colon = silverLeft1.IndexOf(':');
            if (colon <= 0)
            {
                return false;
            }

            string lumaPrefix = silverLeft1.Substring(0, colon);
            return silver.First.Comparison == ConditionComparison.GreaterThan
                && silver.Second.Comparison == ConditionComparison.LessThan
                && silverLeft1.EndsWith(":Mean", StringComparison.Ordinal)
                && string.Equals(silverLeft2, lumaPrefix + ":Max", StringComparison.Ordinal);
        }

        private static bool TryReadConditionLimit(ConditionClauseParams clause, out double value)
        {
            value = 0.0;
            if (clause == null)
            {
                return false;
            }

            if (clause.RightLiteral.HasValue)
            {
                value = clause.RightLiteral.Value;
                return PlatformFlowHelpers.IsFinite(value);
            }

            double parsed;
            if (double.TryParse(
                clause.RightExpression,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out parsed) && PlatformFlowHelpers.IsFinite(parsed))
            {
                value = parsed;
                return true;
            }

            return false;
        }

        private static bool IsNodeGood(SingleHoleEvaluationInput input, string nodeName)
        {
            if (string.IsNullOrEmpty(nodeName))
            {
                return false;
            }

            if (input.Report != null)
            {
                NodeExecutionReport report;
                if (!input.Report.TryGetNodeReport(nodeName, out report))
                {
                    return false;
                }

                return report.WasExecuted && report.IsEnabled && report.Result != null && report.Result.IsSuccess;
            }

            // 独立执行无 FlowRunReport 时按总线有效输出回退判定。
            ImagePosePx pose;
            if (input.DataBus.TryGet<ImagePosePx>(nodeName, PlatformFlowPorts.Coord, out pose))
            {
                return true;
            }

            ImageCirclePx circle;
            if (input.DataBus.TryGet<ImageCirclePx>(nodeName, PlatformFlowPorts.Circle, out circle))
            {
                return circle.IsValid;
            }

            double dis;
            if (input.DataBus.TryGet<double>(nodeName, "Dis", out dis))
            {
                return true;
            }

            double mean;
            if (input.DataBus.TryGet<double>(nodeName, PlatformFlowPorts.Mean, out mean))
            {
                return true;
            }

            bool condResult;
            if (input.DataBus.TryGet<bool>(nodeName, PlatformFlowPorts.Result, out condResult))
            {
                return true;
            }

            HalconObjectGuard<HImage> img;
            return input.DataBus.TryGet<HalconObjectGuard<HImage>>(nodeName, PlatformFlowPorts.Image, out img)
                && img != null && img.HasValue;
        }

        private static bool WasNodeExecutedFailure(SingleHoleEvaluationInput input, string nodeName)
        {
            if (input.Report == null)
            {
                return true;
            }

            NodeExecutionReport report;
            return input.Report.TryGetNodeReport(nodeName, out report)
                && report.WasExecuted
                && report.Result != null
                && !report.Result.IsSuccess;
        }

        private static bool WasNodeNoFitFailure(SingleHoleEvaluationInput input, string nodeName)
        {
            if (input.Report == null)
            {
                return false;
            }

            NodeExecutionReport report;
            return input.Report.TryGetNodeReport(nodeName, out report)
                && report.WasExecuted
                && report.Result != null
                && !report.Result.IsSuccess
                && string.Equals(report.Result.ErrorCode, PlatformFlowErrorCodes.CircleNoFit, StringComparison.Ordinal);
        }

        private static bool CheckConditionOutcome(SingleHoleEvaluationInput input, string nodeName, bool expected)
        {
            if (input.Report != null)
            {
                NodeExecutionReport report;
                if (!input.Report.TryGetNodeReport(nodeName, out report)
                    || !report.WasExecuted
                    || !report.IsEnabled
                    || report.Result == null
                    || !report.Result.IsSuccess
                    || !report.ConditionOutcome.HasValue)
                {
                    return false;
                }

                return report.ConditionOutcome.Value == expected;
            }

            bool actual;
            return input.DataBus.TryGet<bool>(nodeName, PlatformFlowPorts.Result, out actual) && actual == expected;
        }

        private static ImageCirclePx? TryReadCircleIfGood(SingleHoleEvaluationInput input, string nodeName)
        {
            if (string.IsNullOrEmpty(nodeName) || !IsNodeGood(input, nodeName))
            {
                return null;
            }

            ImageCirclePx circle;
            if (input.DataBus.TryGet<ImageCirclePx>(nodeName, PlatformFlowPorts.Circle, out circle) && circle.IsValid)
            {
                return circle;
            }

            return null;
        }

        private static bool TryReadLinkedNonNegative(
            SingleHoleEvaluationInput input,
            string link,
            out double value,
            out string producerNodeName)
        {
            value = 0.0;
            producerNodeName = null;
            string portName;
            if (!PlatformFlowHelpers.TrySplitLink(link, out producerNodeName, out portName))
            {
                return false;
            }

            if (!IsNodeGood(input, producerNodeName))
            {
                return false;
            }

            double resolved;
            if (!input.DataBus.TryResolveNumber(link, out resolved) || !IsValidDistance(resolved))
            {
                return false;
            }

            value = resolved;
            return true;
        }

        private static double? TryReadOptionalDouble(TypedDataBus bus, string nodeName, string portName)
        {
            double value;
            if (!string.IsNullOrEmpty(nodeName)
                && bus.TryGet<double>(nodeName, portName, out value)
                && PlatformFlowHelpers.IsFinite(value))
            {
                return value;
            }

            return null;
        }

        private static bool IsValidDistance(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value) && value >= 0.0;
        }

        private static OperationResult<HoleInspectionResult> BuildNgResult(
            SingleHoleEvaluationInput input,
            ScrewColor targetColor,
            string beforeStatus,
            string afterStatus,
            string detail,
            ImageCirclePx? preRimCirclePx,
            ImageCirclePx? boreCirclePx,
            ImageCirclePx? postRimCirclePx,
            ImageCirclePx? headCirclePx,
            double? holeDistancePx,
            double? holeDeltaXPx,
            double? holeDeltaYPx,
            double? headDistancePx,
            double? headDeltaXPx,
            double? headDeltaYPx,
            double? lumaMean,
            double? lumaMax,
            double? lumaValidAreaPx,
            EffectiveLimitsSnapshot appliedLimits,
            DateTimeOffset inspectedAtUtc)
        {
            var result = new HoleInspectionResult(
                input.HoleKey,
                input.RequestId,
                targetColor,
                input.PreImagePath,
                input.PostImagePath,
                beforeStatus,
                afterStatus,
                isPass: false,
                detail: detail,
                preRimCirclePx: preRimCirclePx,
                boreCirclePx: boreCirclePx,
                postRimCirclePx: postRimCirclePx,
                headCirclePx: headCirclePx,
                holeDistancePx: holeDistancePx,
                holeDeltaXPx: holeDeltaXPx,
                holeDeltaYPx: holeDeltaYPx,
                headDistancePx: headDistancePx,
                headDeltaXPx: headDeltaXPx,
                headDeltaYPx: headDeltaYPx,
                lumaMean: lumaMean,
                lumaMax: lumaMax,
                lumaValidAreaPx: lumaValidAreaPx,
                appliedLimits: appliedLimits,
                inspectedAtUtc: inspectedAtUtc);

            string code = string.Equals(beforeStatus, StageCodes.Ok, StringComparison.Ordinal)
                ? "SCREW_" + afterStatus
                : "SCREW_" + beforeStatus;
            return OperationResult<HoleInspectionResult>.FailWithValue(
                result,
                OperationFailureKind.BusinessNg,
                code,
                detail);
        }
    }

    /// <summary>
    /// 从流程节点中解析出的工程默认阈值与锁前孔初始搜索半径。
    /// </summary>
    public sealed class ProjectDefaultLimits
    {
        public ProjectDefaultLimits(
            double preLimitPx,
            double postLimitPx,
            double silverLower,
            double glareUpper,
            double boreSearchRadiusPx)
        {
            PreLimitPx = preLimitPx;
            PostLimitPx = postLimitPx;
            SilverLower = silverLower;
            GlareUpper = glareUpper;
            BoreSearchRadiusPx = boreSearchRadiusPx;
        }

        public double PreLimitPx { get; }

        public double PostLimitPx { get; }

        public double SilverLower { get; }

        public double GlareUpper { get; }

        public double BoreSearchRadiusPx { get; }
    }
}
