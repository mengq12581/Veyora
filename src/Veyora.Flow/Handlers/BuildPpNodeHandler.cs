using System;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;
using Veyora.Core.Geometry;

namespace Veyora.Flow
{
    /// <summary>
    /// 内置点点构建处理器：调用纯几何 <see cref="GeometryMath.MeasurePointToPoint"/>，
    /// 发布 MidX/MidY/DeltaX/DeltaY/Distance/AngleRad/AngleDeg（并保留旧端口别名 Dis = Distance）。
    /// </summary>
    public sealed class BuildPpNodeHandler : IFlowNodeHandler
    {
        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.BuildPp; }
        }

        /// <inheritdoc />
        public Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            OperationResult<BuildPpNodeParams> bound = NodeParameterBinder.BindBuildPp(request.Node, request.Overrides);
            if (!bound.IsSuccess)
            {
                return Task.FromResult(OperationResult.Fail(bound.FailureKind, bound.ErrorCode, bound.Message));
            }

            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Canceled("点点构建已取消。"));
            }

            BuildPpNodeParams parameters = bound.Value;
            double x1;
            double y1;
            double x2;
            double y2;
            OperationResult failure;
            if (!TryResolvePoint(request, parameters.PointX1, "X1", out x1, out failure)
                || !TryResolvePoint(request, parameters.PointY1, "Y1", out y1, out failure)
                || !TryResolvePoint(request, parameters.PointX2, "X2", out x2, out failure)
                || !TryResolvePoint(request, parameters.PointY2, "Y2", out y2, out failure))
            {
                return Task.FromResult(failure);
            }

            // GeometryMath.MeasurePointToPoint 参数顺序为 (x=列方向, y=行方向)，
            // 本节点参数 mPointX/mPointY 即图像平面 X（列方向）与 Y（行方向），直接按轴传入。
            PointToPointMeasurement measurement;
            try
            {
                measurement = GeometryMath.MeasurePointToPoint(x1, y1, x2, y2);
            }
            catch (ArgumentOutOfRangeException ex)
            {
                return Task.FromResult(OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "BUILDPP_INVALID_POINT",
                    "节点 " + request.NodeName + " 点点输入非有限: " + ex.Message));
            }

            if (!IsFinite(measurement.MidXPx) || !IsFinite(measurement.MidYPx) ||
                !IsFinite(measurement.DeltaXPx) || !IsFinite(measurement.DeltaYPx) ||
                !IsFinite(measurement.DistancePx) || !IsFinite(measurement.AngleRad) ||
                !IsFinite(measurement.AngleDeg))
            {
                return Task.FromResult(OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "BUILDPP_NON_FINITE",
                    "节点 " + request.NodeName + " 点点计算结果包含非有限数。"));
            }

            string nodeName = request.RuntimeNodeKey;
            request.DataBus.Set<double>(nodeName, "MidX", measurement.MidXPx);
            request.DataBus.Set<double>(nodeName, "MidY", measurement.MidYPx);
            request.DataBus.Set<double>(nodeName, "DeltaX", measurement.DeltaXPx);
            request.DataBus.Set<double>(nodeName, "DeltaY", measurement.DeltaYPx);
            request.DataBus.Set<double>(nodeName, "Distance", measurement.DistancePx);
            request.DataBus.Set<double>(nodeName, "AngleRad", measurement.AngleRad);
            request.DataBus.Set<double>(nodeName, "AngleDeg", measurement.AngleDeg);
            // 旧工程条件表达式引用 "点点构建X:Dis"，保留距离别名以兼容迁移工程。
            request.DataBus.Set<double>(nodeName, "Dis", measurement.DistancePx);

            return Task.FromResult(OperationResult.Ok());
        }

        private static bool TryResolvePoint(FlowNodeExecutionRequest request, string expression, string label,
            out double value, out OperationResult failure)
        {
            value = 0.0;
            failure = null;
            if (!request.DataBus.TryResolveNumber(expression, out value))
            {
                failure = OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "BUILDPP_INVALID_POINT",
                    "节点 " + request.NodeName + " 的点坐标 " + label + " 无法解析为有限数: " + expression);
                return false;
            }

            return true;
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }
}
