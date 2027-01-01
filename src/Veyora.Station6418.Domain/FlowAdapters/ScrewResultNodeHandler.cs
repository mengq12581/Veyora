using System;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Platform.FlowAdapters;
using Veyora.Halcon;
using Veyora.Station6418.Domain.Inspection;

namespace Veyora.Station6418.Domain.FlowAdapters
{
    /// <summary>
    /// 锁付判定节点适配器：在编排器模式下交由编排器结合完整 <see cref="FlowRunReport"/> 统一裁决；
    /// 在独立执行流程模式下直接基于当前总线状态执行单孔判定并发布结果端口。
    /// </summary>
    public sealed class ScrewResultNodeHandler : IFlowNodeHandler
    {
        private readonly IScrewJudgeService _judgeService;
        private readonly ICircleMeasurementService _circleService;

        /// <summary>
        /// 初始化锁付判定节点适配器。
        /// </summary>
        public ScrewResultNodeHandler(
            IScrewJudgeService judgeService,
            ICircleMeasurementService circleService)
        {
            _judgeService = judgeService ?? throw new ArgumentNullException(nameof(judgeService));
            _circleService = circleService ?? throw new ArgumentNullException(nameof(circleService));
        }

        /// <inheritdoc />
        public string ToolTypeId => Station6418ToolIds.ScrewResult;

        /// <inheritdoc />
        public Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Canceled("锁付判定已取消。"));
            }

            bool skipInline;
            if (request.Overrides.TryGetAmbientValue<bool>(StationAmbientKeys.SkipInlineScrewResult, out skipInline) && skipInline)
            {
                // 编排器将在 FlowExecutor 返回包含完整后序 NodeReports 的 FlowRunReport 后统一调用 ScrewJudgeService。
                return Task.FromResult(OperationResult.Ok("交由编排器统一裁决"));
            }

            ProjectFlow<StationData> flow;
            if (!request.Overrides.TryGetAmbientValue<ProjectFlow<StationData>>(StationAmbientKeys.FlowDefinition, out flow)
                || flow == null)
            {
                return Task.FromResult(OperationResult.Fail(
                    OperationFailureKind.ValidationError,
                    "SCREW_FLOW_CONTEXT_MISSING",
                    "独立执行锁付判定节点 " + request.NodeName + " 时需要在 AmbientValues 提供 FlowDefinition。"));
            }

            ScrewColor targetColorValue;
            ScrewColor? targetColor = request.Overrides.TryGetAmbientValue<ScrewColor>(StationAmbientKeys.TargetColor, out targetColorValue)
                ? (ScrewColor?)targetColorValue
                : null;

            EffectiveLimitsSnapshot appliedLimits;
            request.Overrides.TryGetAmbientValue<EffectiveLimitsSnapshot>(StationAmbientKeys.AppliedLimits, out appliedLimits);

            string holeKey;
            request.Overrides.TryGetAmbientValue<string>(StationAmbientKeys.HoleKey, out holeKey);
            string requestId;
            request.Overrides.TryGetAmbientValue<string>(StationAmbientKeys.RequestId, out requestId);
            string preImagePath;
            request.Overrides.TryGetAmbientValue<string>(StationAmbientKeys.PreImagePath, out preImagePath);
            string postImagePath;
            request.Overrides.TryGetAmbientValue<string>(StationAmbientKeys.PostImagePath, out postImagePath);

            var evalInput = new SingleHoleEvaluationInput(
                flow,
                report: null,
                dataBus: request.DataBus,
                overrides: request.Overrides,
                holeKey: holeKey ?? string.Empty,
                requestId: requestId,
                preImagePath: preImagePath ?? string.Empty,
                postImagePath: postImagePath ?? string.Empty,
                targetColor: targetColor,
                appliedLimits: appliedLimits,
                inspectedAtUtc: request.Clock != null ? request.Clock.UtcNow : DateTimeOffset.UtcNow);

            OperationResult<HoleInspectionResult> evaluated = _judgeService.EvaluateSingleHole(
                evalInput,
                () => ScrewJudgeService.RunEmptyHoleRecheckFromBus(flow, request.DataBus, request.Overrides, _circleService));

            if (evaluated.Value != null)
            {
                PublishToBus(request.DataBus, request.RuntimeNodeKey, evaluated.Value);
            }

            if (evaluated.IsSuccess)
            {
                return Task.FromResult(OperationResult.Ok(evaluated.Value.Detail));
            }

            return Task.FromResult(OperationResult.Fail(evaluated.FailureKind, evaluated.ErrorCode, evaluated.Message));
        }

        /// <summary>
        /// 将单孔判定结果发布到数据总线标准端口，供外部订阅或验证读取。
        /// </summary>
        public static void PublishToBus(TypedDataBus bus, string nodeName, HoleInspectionResult result)
        {
            if (bus == null || string.IsNullOrWhiteSpace(nodeName) || result == null)
            {
                return;
            }

            bus.Set<string>(nodeName, StationFlowPorts.Before, result.BeforeStatus);
            bus.Set<string>(nodeName, StationFlowPorts.After, result.AfterStatus);
            bus.Set<string>(nodeName, StationFlowPorts.Detail, result.Detail);
            bus.Set<bool>(nodeName, StationFlowPorts.Pass, result.IsPass);
            bus.Set<double?>(nodeName, StationFlowPorts.HoleDistance, result.HoleDistancePx);
            bus.Set<double?>(nodeName, StationFlowPorts.HeadDistance, result.HeadDistancePx);
            bus.Set<double?>(nodeName, PlatformFlowPorts.Mean, result.LumaMean);
            bus.Set<double?>(nodeName, PlatformFlowPorts.Max, result.LumaMax);
            bus.Set<double?>(nodeName, PlatformFlowPorts.ValidArea, result.LumaValidAreaPx);
            bus.Set<HoleInspectionResult>(nodeName, StationFlowPorts.HoleResult, result);
        }
    }
}
