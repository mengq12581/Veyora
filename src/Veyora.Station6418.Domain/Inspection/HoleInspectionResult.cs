using System;

using Veyora.Core.Geometry;

namespace Veyora.Station6418.Domain.Inspection
{
    /// <summary>
    /// 单孔检测的完整不可变实测与判定结果。
    /// </summary>
    public sealed class HoleInspectionResult
    {
        /// <summary>
        /// 初始化单孔检测结果。
        /// </summary>
        public HoleInspectionResult(
            string holeKey,
            string requestId,
            ScrewColor targetColor,
            string preImagePath,
            string postImagePath,
            string beforeStatus,
            string afterStatus,
            bool isPass,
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
            HoleKey = holeKey ?? string.Empty;
            RequestId = requestId;
            TargetColor = targetColor;
            PreImagePath = preImagePath ?? string.Empty;
            PostImagePath = postImagePath ?? string.Empty;
            BeforeStatus = beforeStatus ?? StageCodes.Invalid;
            AfterStatus = afterStatus ?? StageCodes.Skip;
            IsPass = isPass;
            Detail = detail ?? string.Empty;
            PreRimCirclePx = preRimCirclePx;
            BoreCirclePx = boreCirclePx;
            PostRimCirclePx = postRimCirclePx;
            HeadCirclePx = headCirclePx;
            HoleDistancePx = holeDistancePx;
            HoleDeltaXPx = holeDeltaXPx;
            HoleDeltaYPx = holeDeltaYPx;
            HeadDistancePx = headDistancePx;
            HeadDeltaXPx = headDeltaXPx;
            HeadDeltaYPx = headDeltaYPx;
            LumaMean = lumaMean;
            LumaMax = lumaMax;
            LumaValidAreaPx = lumaValidAreaPx;
            AppliedLimits = appliedLimits;
            InspectedAtUtc = inspectedAtUtc;
        }

        /// <summary>孔位联合键（如 "A/01"，保留前导零）。</summary>
        public string HoleKey { get; }

        /// <summary>清单请求号；单孔模式或缺失请求时为 null。</summary>
        public string RequestId { get; }

        /// <summary>本孔期望钉色。</summary>
        public ScrewColor TargetColor { get; }

        /// <summary>锁前原图路径。</summary>
        public string PreImagePath { get; }

        /// <summary>锁后原图路径。</summary>
        public string PostImagePath { get; }

        /// <summary>锁前状态码（<see cref="StageCodes"/>）。</summary>
        public string BeforeStatus { get; }

        /// <summary>锁后状态码（<see cref="StageCodes"/>）。</summary>
        public string AfterStatus { get; }

        /// <summary>本孔是否通过（仅当 Before=="OK" 且 After=="OK" 为 true）。</summary>
        public bool IsPass { get; }

        /// <summary>判定原因说明。</summary>
        public string Detail { get; }

        /// <summary>锁前外圈拟合圆（px）。</summary>
        public ImageCirclePx? PreRimCirclePx { get; }

        /// <summary>锁前孔拟合圆（px）。</summary>
        public ImageCirclePx? BoreCirclePx { get; }

        /// <summary>锁后外圈拟合圆（px）。</summary>
        public ImageCirclePx? PostRimCirclePx { get; }

        /// <summary>锁后钉头拟合圆（px）。</summary>
        public ImageCirclePx? HeadCirclePx { get; }

        /// <summary>锁前孔偏移距离（px）。</summary>
        public double? HoleDistancePx { get; }

        /// <summary>锁前孔偏移 X 分量（px）。</summary>
        public double? HoleDeltaXPx { get; }

        /// <summary>锁前孔偏移 Y 分量（px）。</summary>
        public double? HoleDeltaYPx { get; }

        /// <summary>锁后钉偏移距离（px）。</summary>
        public double? HeadDistancePx { get; }

        /// <summary>锁后钉偏移 X 分量（px）。</summary>
        public double? HeadDeltaXPx { get; }

        /// <summary>锁后钉偏移 Y 分量（px）。</summary>
        public double? HeadDeltaYPx { get; }

        /// <summary>锁后钉头区域灰度均值。</summary>
        public double? LumaMean { get; }

        /// <summary>锁后钉头区域灰度峰值。</summary>
        public double? LumaMax { get; }

        /// <summary>锁后亮度阈值内有效像素面积（px²）。</summary>
        public double? LumaValidAreaPx { get; }

        /// <summary>本孔实际生效的阈值快照。</summary>
        public EffectiveLimitsSnapshot AppliedLimits { get; }

        /// <summary>检测完成时间（UTC）。</summary>
        public DateTimeOffset InspectedAtUtc { get; }
    }
}
